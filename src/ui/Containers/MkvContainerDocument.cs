// MkvContainerDocument.cs — IContainerDocument implementation for Matroska (MKV) files.
//
// Design decisions (Milestone 1):
//  - Lazy per-track parse: raw bytes are stored on Open; a Subtitle is parsed only when
//    the track becomes the active view (OpenTrack). Large containers with many subtitle
//    tracks load quickly; memory footprint scales with tracks actually visited.
//  - Per-track working buffers: a Subtitle + dirty flag for every track touched. The view
//    is synced back via SyncTrackBuffer before every switch / save.
//  - Single-pass Save: all staged ops are composed into one ffmpeg invocation over a temp
//    file; the temp file is then atomically moved over the original. This is the truest
//    realisation of document-level atomicity.
//  - Stream-order preservation: replaced tracks keep their original subtitle stream index
//    (-map 0 -map -0:s:N -map <new>, then re-insert metadata at the original index N).
//    Deletions use -map 0 -map -0:s:N. Additions use -map 0 -map <new>.
//  - Metadata preservation: per-track language and title are set with
//    -metadata:s:s:<outIdx> language=… and -metadata:s:s:<outIdx> title=….
//  - ProcessStartInfo.ArgumentList is used throughout so paths with spaces are safe.
//  - ffmpeg is resolved via IFfmpegPathProvider; pass PathFfmpegProvider (the default)
//    or inject a bundled-binary provider from outside.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Nikse.SubtitleEdit.Core.Common;
using Nikse.SubtitleEdit.Core.ContainerFormats.Matroska;
using Nikse.SubtitleEdit.Core.SubtitleFormats;

namespace Nikse.SubtitleEdit.Containers;

/// <summary>
/// <see cref="IContainerDocument"/> implementation for Matroska (.mkv) containers.
/// </summary>
public sealed class MkvContainerDocument : IContainerDocument
{
    // ── Fields ───────────────────────────────────────────────────────────────

    private readonly IFfmpegPathProvider _ffmpegProvider;
    private readonly TrackCodecRegistry _codecRegistry;

    private string _filePath;
    private bool _disposed;
    private string? _lastError;

    // True until the first successful Save: the container file does not exist yet (File>New
    // Container). In this state Save muxes the source media (if any) plus the added tracks into a
    // brand-new .mkv. Cleared once the file is written.
    private bool _isNew;

    // For a new container, the base media file (video/audio) to mux the new subtitle tracks into,
    // or null for a subtitle-only container.
    private string? _sourceMediaPath;

    // All subtitle tracks as enumerated from the container.
    private readonly List<ContainerTrackInfo> _subtitleTracks = new();

    // Non-subtitle tracks preserved read-only through muxing.
    private readonly List<MatroskaTrackInfo> _nonSubtitleTracks = new();

    // Raw bytes for each track (loaded eagerly on Open; parsed lazily on OpenTrack).
    private readonly Dictionary<int, byte[]> _rawBytes = new(); // key = TrackNumber

    // Per-track working buffers (populated when a track is opened or synced).
    private readonly Dictionary<int, TrackBuffer> _buffers = new(); // key = TrackNumber

    // Ordered list of staged operations.
    private readonly List<StagedTrackOperation> _staged = new();

    // ── Inner type ───────────────────────────────────────────────────────────

    private sealed class TrackBuffer
    {
        public Subtitle Subtitle { get; set; } = new Subtitle();
        public SubtitleFormat Format { get; set; } = new WebVTT();
        public bool IsDirty { get; set; }
    }

    // ── Construction ─────────────────────────────────────────────────────────

    /// <summary>
    /// Opens an existing MKV file as a container document.
    /// </summary>
    /// <param name="filePath">Absolute path to the .mkv file.</param>
    /// <param name="ffmpegProvider">
    /// Resolves the ffmpeg binary. Pass <c>null</c> to use the default
    /// <see cref="PathFfmpegProvider"/> (searches PATH).
    /// </param>
    /// <param name="codecRegistry">
    /// Registry of subtitle codecs. Pass <c>null</c> to use
    /// <see cref="TrackCodecRegistry.Default"/>.
    /// </param>
    public MkvContainerDocument(
        string filePath,
        IFfmpegPathProvider? ffmpegProvider = null,
        TrackCodecRegistry? codecRegistry = null)
        : this(filePath, ffmpegProvider, codecRegistry, isNew: false)
    {
    }

    private MkvContainerDocument(
        string? filePath,
        IFfmpegPathProvider? ffmpegProvider,
        TrackCodecRegistry? codecRegistry,
        bool isNew)
    {
        // An untitled new container (File>New Container) has no path yet — it is chosen on the
        // first Save. An existing container must have a path.
        if (string.IsNullOrWhiteSpace(filePath) && !isNew)
            throw new ArgumentException("filePath must not be empty.", nameof(filePath));

        _filePath = string.IsNullOrWhiteSpace(filePath) ? string.Empty : Path.GetFullPath(filePath);
        _ffmpegProvider = ffmpegProvider ?? new PathFfmpegProvider();
        _codecRegistry = codecRegistry ?? TrackCodecRegistry.Default;
        _isNew = isNew;

        if (!isNew)
        {
            Load();
        }
    }

    /// <summary>
    /// Creates a brand-new (not-yet-written) MKV container document at <paramref name="filePath"/>.
    /// The file is not touched until the first <see cref="SaveAsync"/>, which muxes
    /// <paramref name="sourceMediaPath"/> (a base video/audio file, if given) plus the staged added
    /// tracks into a new container. Until then the document holds zero subtitle tracks, so callers
    /// (e.g. File&gt;New Container) must stage at least one track before saving; abandoning it
    /// writes nothing.
    /// </summary>
    public static MkvContainerDocument CreateNew(
        string? filePath = null,
        string? sourceMediaPath = null,
        IFfmpegPathProvider? ffmpegProvider = null,
        TrackCodecRegistry? codecRegistry = null)
    {
        var doc = new MkvContainerDocument(filePath, ffmpegProvider, codecRegistry, isNew: true);
        doc._sourceMediaPath = string.IsNullOrWhiteSpace(sourceMediaPath) ? null : sourceMediaPath;
        return doc;
    }

    // ── IContainerDocument: Identity ─────────────────────────────────────────

    /// <inheritdoc/>
    public string FilePath => _filePath;

    /// <inheritdoc/>
    public bool IsDirty => _subtitleTracks.Any(t => t.IsDirty || t.IsAdded || t.IsDeleted);

    /// <inheritdoc/>
    public string? LastError => _lastError;

    /// <inheritdoc/>
    public void SetSourceMedia(string? path)
    {
        if (_isNew && string.IsNullOrEmpty(_sourceMediaPath) && !string.IsNullOrWhiteSpace(path))
        {
            _sourceMediaPath = path;
        }
    }

    // ── IContainerDocument: Track enumeration ─────────────────────────────────

    /// <inheritdoc/>
    public IReadOnlyList<ContainerTrackInfo> SubtitleTracks => _subtitleTracks;

    /// <inheritdoc/>
    public IReadOnlyList<MatroskaTrackInfo> NonSubtitleTracks => _nonSubtitleTracks;

    // ── IContainerDocument: Track reading ─────────────────────────────────────

    /// <inheritdoc/>
    public (Subtitle subtitle, SubtitleFormat format) OpenTrack(ContainerTrackInfo track)
    {
        if (track == null) throw new ArgumentNullException(nameof(track));
        EnsureNotDisposed();

        // Return the working buffer if the track has already been opened/synced (this also
        // serves staged-added tracks, whose content is seeded into the buffer on add).
        if (_buffers.TryGetValue(track.TrackNumber, out var existing))
        {
            TrackOpened?.Invoke(this, new TrackOpenedEventArgs(track, existing.Subtitle, existing.Format));
            return (existing.Subtitle, existing.Format);
        }

        // Lazy parse via SE's Matroska machinery, which reconstructs each cue WITH its timing
        // from the container blocks. (The per-block text alone carries no timestamps, so decoding
        // concatenated block text through the WebVTT codec would yield zero cues.) The track
        // codec is used for serialization on save, not for this read.
        var subtitle = new Subtitle();
        var format = LoadTrackViaMatroskaFile(track, subtitle);

        var buf = new TrackBuffer { Subtitle = subtitle, Format = format, IsDirty = false };
        _buffers[track.TrackNumber] = buf;

        TrackOpened?.Invoke(this, new TrackOpenedEventArgs(track, subtitle, format));
        return (subtitle, format);
    }

    /// <inheritdoc/>
    public void SyncTrackBuffer(ContainerTrackInfo track, Subtitle subtitle, SubtitleFormat format)
    {
        if (track == null) throw new ArgumentNullException(nameof(track));
        if (subtitle == null) throw new ArgumentNullException(nameof(subtitle));
        EnsureNotDisposed();

        if (!_buffers.TryGetValue(track.TrackNumber, out var buf))
        {
            buf = new TrackBuffer();
            _buffers[track.TrackNumber] = buf;
        }

        buf.Subtitle = subtitle;
        buf.Format = format ?? buf.Format;
        buf.IsDirty = true;
        track.IsDirty = true;
    }

    // ── IContainerDocument: Staging ───────────────────────────────────────────

    /// <inheritdoc/>
    public void StageReplace(ContainerTrackInfo track, Subtitle subtitle, SubtitleFormat format)
    {
        if (track == null) throw new ArgumentNullException(nameof(track));
        EnsureNotDisposed();

        // Remove any prior staged op for this track, then append the new one.
        RemoveStagedForTrack(track.TrackNumber);
        _staged.Add(new StagedTrackOperation.Replace(track, subtitle, format));
        track.IsDirty = true;
    }

    /// <inheritdoc/>
    public void StageAdd(ContainerTrackInfo track, Subtitle subtitle, SubtitleFormat format)
    {
        if (track == null) throw new ArgumentNullException(nameof(track));
        EnsureNotDisposed();

        RemoveStagedForTrack(track.TrackNumber);
        _staged.Add(new StagedTrackOperation.Add(track, subtitle, format));
        track.IsAdded = true;
        if (!_subtitleTracks.Contains(track))
            _subtitleTracks.Add(track);
    }

    /// <inheritdoc/>
    public void StageDelete(ContainerTrackInfo track)
    {
        if (track == null) throw new ArgumentNullException(nameof(track));
        EnsureNotDisposed();

        RemoveStagedForTrack(track.TrackNumber);
        _staged.Add(new StagedTrackOperation.Delete(track));
        track.IsDeleted = true;
    }

    /// <inheritdoc/>
    public void StageEditMetadata(ContainerTrackInfo track, string newLanguage, string newTitle)
    {
        if (track == null) throw new ArgumentNullException(nameof(track));
        EnsureNotDisposed();

        // Metadata edits stack on top of content ops; keep both.
        // Remove any prior metadata-only staged op for this track.
        _staged.RemoveAll(op => op is StagedTrackOperation.EditMetadata m &&
                                m.Track.TrackNumber == track.TrackNumber);
        _staged.Add(new StagedTrackOperation.EditMetadata(track, newLanguage, newTitle));
        track.Language = newLanguage ?? string.Empty;
        track.Title = newTitle ?? string.Empty;
        track.IsDirty = true;
    }

    /// <inheritdoc/>
    public void RemoveStagedTrack(ContainerTrackInfo track)
    {
        if (track == null) throw new ArgumentNullException(nameof(track));
        EnsureNotDisposed();

        _staged.RemoveAll(op => op.Track.TrackNumber == track.TrackNumber);
        _buffers.Remove(track.TrackNumber);

        if (track.IsAdded)
        {
            _subtitleTracks.RemoveAll(t => t.TrackNumber == track.TrackNumber);
        }

        track.IsAdded = false;
        track.IsDirty = false;
        track.IsDeleted = false;
    }

    /// <inheritdoc/>
    public IReadOnlyList<StagedTrackOperation> StagedOperations => _staged;

    // ── IContainerDocument: Persistence ──────────────────────────────────────

    /// <inheritdoc/>
    public async Task<bool> SaveAsync()
    {
        EnsureNotDisposed();
        _lastError = null;

        // Fire pre-save notifications before any remux work. Added tracks use their staged
        // content even though they have not yet acquired a working buffer.
        var tracksToSave = GetTracksToSave();
        foreach (var item in tracksToSave)
        {
            var args = new TrackAboutToSaveEventArgs(item.track, item.subtitle);
            TrackAboutToSave?.Invoke(this, args);
            if (args.Cancel) return false;
        }

        var dir = Path.GetDirectoryName(_filePath)!;
        var tempMkv = Path.Combine(dir, Path.GetFileName(_filePath) + ".se-tmp-" + Guid.NewGuid().ToString("N")[..8] + ".mkv");

        try
        {
            var ok = await RunRemuxAsync(_filePath, tempMkv, saveAs: false);
            if (!ok || !File.Exists(tempMkv) || !HasStreams(tempMkv))
            {
                if (ok && File.Exists(tempMkv) && _lastError == null)
                {
                    _lastError = "ffmpeg produced an empty container (no streams were written).";
                }
                TryDelete(tempMkv);
                return false;
            }

            File.Move(tempMkv, _filePath, overwrite: true);
        }
        catch
        {
            TryDelete(tempMkv);
            throw;
        }

        foreach (var item in GetTracksReplaced())
        {
            FireTrackReplaced(item.track, item.subtitle);
        }

        // Clear dirty flags and staged ops after a successful save.
        CommitStagedOps();
        _isNew = false; // the file now exists; subsequent saves remux against it
        DocumentSaved?.Invoke(this, new DocumentSavedEventArgs(_filePath));
        return true;
    }

    /// <inheritdoc/>
    public async Task<bool> SaveAsAsync(string destinationPath)
    {
        if (string.IsNullOrWhiteSpace(destinationPath))
            throw new ArgumentException("destinationPath must not be empty.", nameof(destinationPath));
        EnsureNotDisposed();
        _lastError = null;

        // Save As has the same cancellable pre-save contract as Save. This happens before any
        // temporary output is created, so cancellation leaves both source and destination intact.
        var tracksToSave = GetTracksToSave();
        foreach (var item in tracksToSave)
        {
            var args = new TrackAboutToSaveEventArgs(item.track, item.subtitle);
            TrackAboutToSave?.Invoke(this, args);
            if (args.Cancel) return false;
        }

        var tracksReplaced = GetTracksReplaced();

        destinationPath = Path.GetFullPath(destinationPath);
        var dir = Path.GetDirectoryName(destinationPath)!;
        var tempMkv = Path.Combine(dir, Path.GetFileName(destinationPath) + ".se-tmp-" + Guid.NewGuid().ToString("N")[..8] + ".mkv");

        try
        {
            var ok = await RunRemuxAsync(_filePath, tempMkv, saveAs: true);
            if (!ok || !File.Exists(tempMkv) || !HasStreams(tempMkv))
            {
                if (ok && File.Exists(tempMkv) && _lastError == null)
                {
                    _lastError = "ffmpeg produced an empty container (no streams were written).";
                }
                TryDelete(tempMkv);
                return false;
            }

            File.Move(tempMkv, destinationPath, overwrite: true);
        }
        catch
        {
            TryDelete(tempMkv);
            throw;
        }

        foreach (var item in tracksReplaced)
        {
            FireTrackReplaced(item.track, item.subtitle);
        }

        // Clear the in-memory dirty/staged state, same as SaveAsync — the bytes are now on disk.
        // (Our Save As flow reopens the new file fresh, but the document object should still report
        // a clean, consistent state to any caller that keeps using it.)
        CommitStagedOps();
        DocumentSaved?.Invoke(this, new DocumentSavedEventArgs(destinationPath));
        return true;
    }

    // ── IContainerDocument: Events ────────────────────────────────────────────

    /// <inheritdoc/>
    public event EventHandler<TrackOpenedEventArgs>? TrackOpened;

    /// <inheritdoc/>
    public event EventHandler<TrackAboutToSaveEventArgs>? TrackAboutToSave;

    /// <inheritdoc/>
    public event EventHandler<TrackReplacedEventArgs>? TrackReplaced;

    /// <inheritdoc/>
    public event EventHandler<DocumentSavedEventArgs>? DocumentSaved;

    /// <inheritdoc/>
    public event EventHandler<DocumentClosedEventArgs>? DocumentClosed;

    // ── IDisposable ───────────────────────────────────────────────────────────

    /// <summary>
    /// Closes the document, fires <see cref="DocumentClosed"/>, and releases resources.
    /// Does NOT prompt the user about unsaved edits — callers are responsible for that.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DocumentClosed?.Invoke(this, new DocumentClosedEventArgs(_filePath));
        _rawBytes.Clear();
        _buffers.Clear();
        _staged.Clear();
    }

    // ── Private: loading ──────────────────────────────────────────────────────

    private void Load()
    {
        if (!File.Exists(_filePath))
            throw new FileNotFoundException("Container file not found.", _filePath);

        using var mkv = new MatroskaFile(_filePath);
        if (!mkv.IsValid)
            throw new InvalidOperationException($"Not a valid Matroska file: {_filePath}");

        var allTracks = mkv.GetTracks(subtitleOnly: false);
        int subStreamIndex = 0;

        foreach (var t in allTracks)
        {
            if (t.IsSubtitle)
            {
                var info = new ContainerTrackInfo(
                    trackNumber: t.TrackNumber,
                    subtitleStreamIndex: subStreamIndex,
                    language: t.Language,
                    title: t.Name,
                    codecId: t.CodecId)
                {
                    IsDefault = t.IsDefault,
                };
                _subtitleTracks.Add(info);

                // Eagerly fetch raw bytes so we can parse lazily later without
                // keeping the MatroskaFile open. GetSubtitle can be called multiple
                // times (it caches internally), so this is safe.
                var rawSubs = mkv.GetSubtitle(t.TrackNumber, null);
                _rawBytes[t.TrackNumber] = RawBytesFromSubtitleList(rawSubs, t);

                subStreamIndex++;
            }
            else
            {
                _nonSubtitleTracks.Add(t);
            }
        }
    }

    // Concatenate the text of all MatroskaSubtitle blocks into a single UTF-8 byte array.
    // For text codecs (WebVTT, SRT) this produces a parseable whole-file representation.
    private static byte[] RawBytesFromSubtitleList(
        List<MatroskaSubtitle> subs, MatroskaTrackInfo track)
    {
        if (subs == null || subs.Count == 0)
            return Array.Empty<byte>();

        // Build a concatenated text (each block separated by a blank line).
        var sb = new StringBuilder();
        foreach (var s in subs)
        {
            var text = s.GetText(track);
            if (!string.IsNullOrWhiteSpace(text))
            {
                sb.AppendLine(text);
                sb.AppendLine();
            }
        }

        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(sb.ToString());
    }

    // Fallback: parse a track via Utilities.LoadMatroskaTextSubtitle (SE machinery).
    private SubtitleFormat LoadTrackViaMatroskaFile(ContainerTrackInfo track, Subtitle subtitle)
    {
        using var mkv = new MatroskaFile(_filePath);
        var allTracks = mkv.GetTracks(subtitleOnly: false);
        var matroskaTrack = allTracks.FirstOrDefault(t => t.TrackNumber == track.TrackNumber);
        if (matroskaTrack == null)
            return new WebVTT();

        var rawSubs = mkv.GetSubtitle(track.TrackNumber, null);
        var format = Utilities.LoadMatroskaTextSubtitle(matroskaTrack, mkv, rawSubs, subtitle);

        // libse's LoadMatroskaTextSubtitle defaults a WebVTT track to SubRip; pick the format
        // from the CodecId so WebVTT round-trips as WebVTT, and trim the leading blank lines
        // Matroska WebVTT cues carry (design req 13).
        if (!string.IsNullOrEmpty(track.CodecId) &&
            track.CodecId.Contains("WEBVTT", StringComparison.OrdinalIgnoreCase))
        {
            format = new WebVTT();
            foreach (var p in subtitle.Paragraphs)
            {
                if (!string.IsNullOrEmpty(p.Text))
                {
                    p.Text = p.Text.TrimStart();
                }
            }
        }

        return format;
    }

    // ── Private: ffmpeg remux ─────────────────────────────────────────────────

    // Build and execute one ffmpeg pass that applies all staged ops to the source
    // MKV, writing the result to outputPath (a temp file). Returns true on exit 0.
    private async Task<bool> RunRemuxAsync(string sourcePath, string outputPath, bool saveAs)
    {
        var ffmpeg = _ffmpegProvider.GetFfmpegPath();
        if (string.IsNullOrWhiteSpace(ffmpeg))
            throw new InvalidOperationException("ffmpeg binary could not be located. Set a path via IFfmpegPathProvider.");

        // Temp subtitle files written for dirty / added tracks (caller deletes).
        var tempFiles = new List<string>();

        try
        {
            // Compute the ffmpeg argument list.
            var argList = BuildFfmpegArgs(sourcePath, outputPath, tempFiles, out var metadataArgs);
            argList.AddRange(metadataArgs);
            argList.Add(outputPath);

            // Run ffmpeg.
            return await ExecFfmpegAsync(ffmpeg, argList);
        }
        finally
        {
            foreach (var f in tempFiles)
                TryDelete(f);
        }
    }

    // Build the core ffmpeg argument list (inputs + stream maps) and the metadata args.
    // outputPath is NOT appended here — the caller appends it last.
    private List<string> BuildFfmpegArgs(
        string sourcePath,
        string outputPath,
        List<string> tempFilesOut,
        out List<string> metadataArgs)
    {
        // Collect replace/add ops (delete is expressed as a -map exclusion).
        var replaceOps = _staged.OfType<StagedTrackOperation.Replace>().ToList();
        var addOps = _staged.OfType<StagedTrackOperation.Add>().ToList();
        var deleteOps = _staged.OfType<StagedTrackOperation.Delete>().ToList();
        var metaOps = _staged.OfType<StagedTrackOperation.EditMetadata>().ToList();

        // Additionally, any track that is dirty (synced buffer) and not already staged
        // as an explicit Replace should be treated as a replace.
        var explicitReplaceNums = new HashSet<int>(replaceOps.Select(r => r.Track.TrackNumber));
        foreach (var kv in _buffers)
        {
            if (!kv.Value.IsDirty) continue;
            var track = _subtitleTracks.FirstOrDefault(t => t.TrackNumber == kv.Key);
            if (track == null || track.IsDeleted || track.IsAdded) continue;
            if (!explicitReplaceNums.Contains(kv.Key))
            {
                replaceOps.Add(new StagedTrackOperation.Replace(track, kv.Value.Subtitle, kv.Value.Format));
            }
        }

        // Index of deleted stream numbers (0-based subtitle stream index).
        var deletedStreamIndices = new HashSet<int>(
            deleteOps.Select(d => d.Track.SubtitleStreamIndex));

        // Index of replaced stream numbers → input slot (1-based; slot 0 = source MKV).
        // Maps subtitleStreamIndex → inputSlot (>= 1).
        var replacedStreamToInput = new Dictionary<int, int>();

        var args = new List<string> { "-y" };
        if (!_isNew)
        {
            args.Add("-i");
            args.Add(sourcePath);
        }
        else if (_sourceMediaPath != null)
        {
            // New container built on a base media file (video/audio); its streams are mapped below.
            args.Add("-i");
            args.Add(_sourceMediaPath);
        }

        // Add an input for each replaced track (in subtitle-stream-index order to preserve ordering).
        var replacedOrdered = replaceOps
            .OrderBy(r => r.Track.SubtitleStreamIndex)
            .ToList();

        foreach (var op in replacedOrdered)
        {
            var tempFile = WriteTempSubtitleFile(op.Content, op.Format, op.Track, out var codec);
            tempFilesOut.Add(tempFile);
            int inputSlot = args.Count(a => a == "-i"); // count existing -i flags; this is the next slot
            args.Add("-i");
            args.Add(tempFile);
            replacedStreamToInput[op.Track.SubtitleStreamIndex] = inputSlot;
        }

        // Add an input for each added track. Prefer the live working buffer (an added track may
        // have been edited in the editor after it was staged), falling back to the staged content.
        var addedToInput = new Dictionary<int, int>(); // TrackNumber → inputSlot
        foreach (var op in addOps)
        {
            var content = op.Content;
            var format = op.Format;
            if (_buffers.TryGetValue(op.Track.TrackNumber, out var buf))
            {
                content = buf.Subtitle;
                format = buf.Format;
            }

            var tempFile = WriteTempSubtitleFile(content, format, op.Track, out var codec);
            tempFilesOut.Add(tempFile);
            int inputSlot = args.Count(a => a == "-i");
            args.Add("-i");
            args.Add(tempFile);
            addedToInput[op.Track.TrackNumber] = inputSlot;
        }

        // Build stream maps so the ORIGINAL subtitle stream order is preserved:
        //   1. -map 0 -map -0:s  → take every source stream EXCEPT subtitles.
        //   2. Re-add the source subtitle streams one-by-one in their original index order:
        //        kept     → -map 0:s:N (copy from source, stays at its position),
        //        replaced → -map <inputSlot> (the temp file, inserted at the same position),
        //        deleted  → skipped.
        //   3. Append added tracks last: -map <inputSlot>.
        // This keeps a single-track edit from cosmetically reordering the other tracks.
        if (!_isNew)
        {
            args.Add("-map"); args.Add("0");
            args.Add("-map"); args.Add("-0:s");

            foreach (var t in _subtitleTracks
                         .Where(t => !t.IsAdded)
                         .OrderBy(t => t.SubtitleStreamIndex))
            {
                if (t.IsDeleted)
                {
                    continue;
                }

                if (replacedStreamToInput.TryGetValue(t.SubtitleStreamIndex, out var slot))
                {
                    args.Add("-map"); args.Add($"{slot}");
                }
                else
                {
                    args.Add("-map"); args.Add($"0:s:{t.SubtitleStreamIndex}");
                }
            }
        }
        else if (_sourceMediaPath != null)
        {
            // New container: take every stream from the base media (video/audio/...), then append
            // the added subtitle tracks below.
            args.Add("-map"); args.Add("0");
        }

        foreach (var kvp in addedToInput)
        {
            args.Add("-map"); args.Add($"{kvp.Value}");
        }

        args.Add("-c"); args.Add("copy");

        // Build metadata args: compute output subtitle stream indices for language/title.
        // Output subtitle order: original subs (minus deleted/replaced) in source order,
        // then replaced (in source-index order), then added.
        metadataArgs = new List<string>();
        BuildMetadataArgs(deletedStreamIndices, replacedStreamToInput, addedToInput, addOps, metaOps, metadataArgs);

        return args;
    }

    // Write a Subtitle to a temp file using the appropriate codec and return the path.
    private string WriteTempSubtitleFile(
        Subtitle subtitle, SubtitleFormat format, ContainerTrackInfo track, out ITrackCodec? codec)
    {
        codec = _codecRegistry.Find(track.CodecId);
        string ext;
        string content;

        if (codec != null)
        {
            ext = codec.TempFileExtension;
            var bytes = codec.Serialize(subtitle);
            var tempPath = Path.Combine(Path.GetTempPath(), "se-fccd-" + Guid.NewGuid().ToString("N") + ext);
            File.WriteAllBytes(tempPath, bytes);
            return tempPath;
        }

        // Fallback: use the SubtitleFormat.ToText path.
        ext = format?.Extension ?? ".vtt";
        content = format?.ToText(subtitle, string.Empty) ?? string.Empty;
        var path = Path.Combine(Path.GetTempPath(), "se-fccd-" + Guid.NewGuid().ToString("N") + ext);
        File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    // Compute the output subtitle stream indices and emit -metadata:s:s:<idx> args.
    private void BuildMetadataArgs(
        HashSet<int> deletedIndices,
        Dictionary<int, int> replacedStreamToInput,
        Dictionary<int, int> addedToInput,
        List<StagedTrackOperation.Add> addOps,
        List<StagedTrackOperation.EditMetadata> metaOps,
        List<string> metadataArgs)
    {
        // Output subtitle order matches the map order built above: every surviving source
        // subtitle in its original index order (kept or replaced in place), then appended adds.
        var sourceOutput = _subtitleTracks
            .Where(t => !t.IsDeleted && !t.IsAdded)
            .OrderBy(t => t.SubtitleStreamIndex)
            .ToList();

        var addedTracks = addOps.Select(op => op.Track).ToList();

        var outputOrder = sourceOutput
            .Concat(addedTracks)
            .ToList();

        // Build a lookup: TrackNumber → effective language/title (after any EditMetadata).
        var metaLookup = new Dictionary<int, (string lang, string title)>();
        foreach (var t in _subtitleTracks.Concat(addedTracks))
        {
            metaLookup[t.TrackNumber] = (t.Language, t.Title);
        }
        foreach (var m in metaOps)
        {
            metaLookup[m.Track.TrackNumber] = (m.NewLanguage, m.NewTitle);
        }

        for (int outIdx = 0; outIdx < outputOrder.Count; outIdx++)
        {
            var track = outputOrder[outIdx];
            if (!metaLookup.TryGetValue(track.TrackNumber, out var meta)) continue;

            if (!string.IsNullOrWhiteSpace(meta.lang))
            {
                metadataArgs.Add($"-metadata:s:s:{outIdx}");
                metadataArgs.Add($"language={meta.lang}");
            }
            if (!string.IsNullOrWhiteSpace(meta.title))
            {
                metadataArgs.Add($"-metadata:s:s:{outIdx}");
                metadataArgs.Add($"title={meta.title}");
            }
        }

        // Default disposition: written for EVERY subtitle stream using ffmpeg's additive form
        // (+default / -default). When NO track is marked default, all are explicitly cleared — which
        // stops the muxer from auto-marking the first subtitle stream as default — and the additive
        // form preserves other dispositions already on the stream (e.g. "forced") rather than wiping
        // them. Exactly one default (or zero) round-trips. (Requires ffmpeg >= 5.1 for the +/- form.)
        for (int outIdx = 0; outIdx < outputOrder.Count; outIdx++)
        {
            metadataArgs.Add($"-disposition:s:{outIdx}");
            metadataArgs.Add(outputOrder[outIdx].IsDefault ? "+default" : "-default");
        }
    }

    // Execute ffmpeg with the given argument list. Returns true on exit 0.
    private async Task<bool> ExecFfmpegAsync(string ffmpeg, List<string> argList)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ffmpeg,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in argList)
        {
            psi.ArgumentList.Add(a);
        }

        using var proc = new Process { StartInfo = psi };
        var stderr = new StringBuilder();
        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data != null) lock (stderr) { stderr.AppendLine(e.Data); }
        };
        proc.OutputDataReceived += (_, _) => { };

        proc.Start();
        proc.BeginErrorReadLine();
        proc.BeginOutputReadLine();

        await proc.WaitForExitAsync();

        if (proc.ExitCode != 0)
        {
            string tail;
            lock (stderr) { tail = stderr.ToString(); }
            _lastError = string.IsNullOrWhiteSpace(tail) ? $"ffmpeg exited with code {proc.ExitCode}." : tail.Trim();
        }

        return proc.ExitCode == 0;
    }

    // True when path is a Matroska file with at least one stream (guards the "Output file is
    // empty, nothing was encoded" case, where ffmpeg exits 0 but writes a stream-less file).
    private static bool HasStreams(string path)
    {
        try
        {
            using var mkv = new MatroskaFile(path);
            return mkv.IsValid && mkv.GetTracks(subtitleOnly: false).Count > 0;
        }
        catch
        {
            return false;
        }
    }

    // ── Private: helpers ──────────────────────────────────────────────────────

    private void CommitStagedOps()
    {
        foreach (var track in _subtitleTracks)
        {
            track.IsDirty = false;
            track.IsAdded = false;
        }
        // Remove deleted tracks from the list.
        _subtitleTracks.RemoveAll(t => t.IsDeleted);
        _staged.Clear();

        // Rebuild raw-bytes cache from current buffers (so a second Save works).
        foreach (var kv in _buffers)
        {
            if (!kv.Value.IsDirty) continue;
            var codec = _codecRegistry.Find(
                _subtitleTracks.FirstOrDefault(t => t.TrackNumber == kv.Key)?.CodecId);
            if (codec != null)
                _rawBytes[kv.Key] = codec.Serialize(kv.Value.Subtitle);
            kv.Value.IsDirty = false;
        }
    }

    // Return the content-bearing operations in document order. Save and Save As share this list
    // so their pre-save notifications cannot drift apart; staged additions are included even
    // before they have been opened in the editor.
    private List<(ContainerTrackInfo track, Subtitle subtitle)> GetTracksToSave()
    {
        var result = new List<(ContainerTrackInfo track, Subtitle subtitle)>();
        foreach (var track in _subtitleTracks.Where(t => !t.IsDeleted))
        {
            if (_buffers.TryGetValue(track.TrackNumber, out var buffer) && buffer.IsDirty)
            {
                result.Add((track, buffer.Subtitle));
                continue;
            }

            var add = _staged.OfType<StagedTrackOperation.Add>()
                .FirstOrDefault(op => op.Track.TrackNumber == track.TrackNumber);
            if (add != null)
            {
                result.Add((track, add.Content));
                continue;
            }

            var replace = _staged.OfType<StagedTrackOperation.Replace>()
                .FirstOrDefault(op => op.Track.TrackNumber == track.TrackNumber);
            if (replace != null)
            {
                result.Add((track, replace.Content));
            }
        }

        return result;
    }

    private List<(ContainerTrackInfo track, Subtitle subtitle)> GetTracksReplaced()
    {
        var result = new List<(ContainerTrackInfo track, Subtitle subtitle)>();
        foreach (var item in GetTracksToSave())
        {
            var track = item.track;
            var contentChanged = track.IsAdded ||
                (track.IsDirty && _buffers.TryGetValue(track.TrackNumber, out var buffer) && buffer.IsDirty) ||
                _staged.Any(op => op is StagedTrackOperation.Replace replace &&
                                  replace.Track.TrackNumber == track.TrackNumber);
            if (contentChanged)
            {
                result.Add(item);
            }
        }

        return result;
    }

    private void RemoveStagedForTrack(int trackNumber)
    {
        _staged.RemoveAll(op =>
            op is not StagedTrackOperation.EditMetadata &&
            op.Track.TrackNumber == trackNumber);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
    }

    private void EnsureNotDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(MkvContainerDocument));
    }

    // Fire TrackReplaced for subscribers after the ffmpeg temp-file pass completes.
    // (Called by the remux path; exposed for completeness of the event seam.)
    private void FireTrackReplaced(ContainerTrackInfo track, Subtitle subtitle)
    {
        TrackReplaced?.Invoke(this, new TrackReplacedEventArgs(track, subtitle));
    }
}
