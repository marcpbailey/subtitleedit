// IContainerDocument.cs — the container-document abstraction (FCCD Milestone 1).
//
// A container document is the parallel, additive document class for media containers
// (MKV, etc.). The Subtitle loaded in the editor is a *view* onto the active track.
// Save / SaveAs / Close are atomic at the container. Track operations are second-class.

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Nikse.SubtitleEdit.Core.Common;
using Nikse.SubtitleEdit.Core.ContainerFormats.Matroska;
using Nikse.SubtitleEdit.Core.SubtitleFormats;

namespace Nikse.SubtitleEdit.Containers;

// ─── Event args ─────────────────────────────────────────────────────────────

/// <summary>Event data for <see cref="IContainerDocument.TrackOpened"/>.</summary>
public sealed class TrackOpenedEventArgs : EventArgs
{
    public ContainerTrackInfo Track { get; }
    public Subtitle Subtitle { get; }
    public SubtitleFormat Format { get; }

    public TrackOpenedEventArgs(ContainerTrackInfo track, Subtitle subtitle, SubtitleFormat format)
    {
        Track = track;
        Subtitle = subtitle;
        Format = format;
    }
}

/// <summary>Event data for <see cref="IContainerDocument.TrackAboutToSave"/>.</summary>
public sealed class TrackAboutToSaveEventArgs : EventArgs
{
    public ContainerTrackInfo Track { get; }
    public Subtitle Subtitle { get; }
    /// <summary>Set to <c>true</c> to cancel the save.</summary>
    public bool Cancel { get; set; }

    public TrackAboutToSaveEventArgs(ContainerTrackInfo track, Subtitle subtitle)
    {
        Track = track;
        Subtitle = subtitle;
    }
}

/// <summary>Event data for <see cref="IContainerDocument.TrackReplaced"/>.</summary>
public sealed class TrackReplacedEventArgs : EventArgs
{
    public ContainerTrackInfo Track { get; }
    public Subtitle NewSubtitle { get; }

    public TrackReplacedEventArgs(ContainerTrackInfo track, Subtitle newSubtitle)
    {
        Track = track;
        NewSubtitle = newSubtitle;
    }
}

/// <summary>Event data for <see cref="IContainerDocument.DocumentSaved"/>.</summary>
public sealed class DocumentSavedEventArgs : EventArgs
{
    public string Path { get; }

    public DocumentSavedEventArgs(string path)
    {
        Path = path;
    }
}

/// <summary>Event data for <see cref="IContainerDocument.DocumentClosed"/>.</summary>
public sealed class DocumentClosedEventArgs : EventArgs
{
    public string Path { get; }

    public DocumentClosedEventArgs(string path)
    {
        Path = path;
    }
}

// ─── ContainerTrackInfo ─────────────────────────────────────────────────────

/// <summary>
/// Describes a subtitle track inside a container document.
/// Wraps <see cref="MatroskaTrackInfo"/> for MKV; abstract enough for future formats.
/// </summary>
public sealed class ContainerTrackInfo
{
    /// <summary>Container-native track number (Matroska TrackNumber).</summary>
    public int TrackNumber { get; }

    /// <summary>0-based index among subtitle tracks in the container (ffmpeg subtitle stream index).</summary>
    public int SubtitleStreamIndex { get; }

    /// <summary>BCP-47 / ISO 639 language tag (may be empty).</summary>
    public string Language { get; set; }

    /// <summary>Human-readable track title / name (may be empty).</summary>
    public string Title { get; set; }

    /// <summary>Matroska CodecId (e.g. <c>"S_TEXT/WEBVTT"</c>).</summary>
    public string CodecId { get; }

    /// <summary>True when this track is the container's default subtitle track.</summary>
    public bool IsDefault { get; set; }

    /// <summary>True when this track has unsaved edits in the current session.</summary>
    public bool IsDirty { get; internal set; }

    /// <summary>True when this track was added in the current session (not yet in the container file).</summary>
    public bool IsAdded { get; internal set; }

    /// <summary>True when this track is staged for deletion.</summary>
    public bool IsDeleted { get; internal set; }

    public ContainerTrackInfo(int trackNumber, int subtitleStreamIndex, string language, string title, string codecId)
    {
        TrackNumber = trackNumber;
        SubtitleStreamIndex = subtitleStreamIndex;
        Language = language ?? string.Empty;
        Title = title ?? string.Empty;
        CodecId = codecId ?? string.Empty;
    }

    public override string ToString()
    {
        var dirty = IsDirty ? "*" : string.Empty;
        if (!string.IsNullOrWhiteSpace(Language) && !string.IsNullOrWhiteSpace(Title))
            return $"{dirty}{Language} – {Title}";
        if (!string.IsNullOrWhiteSpace(Language))
            return $"{dirty}{Language}";
        if (!string.IsNullOrWhiteSpace(Title))
            return $"{dirty}{Title}";
        return $"{dirty}Track {TrackNumber}";
    }
}

// ─── Staged operations ───────────────────────────────────────────────────────

/// <summary>Discriminated union of pending track operations staged for the next Save.</summary>
public abstract class StagedTrackOperation
{
    public ContainerTrackInfo Track { get; }

    protected StagedTrackOperation(ContainerTrackInfo track)
    {
        Track = track;
    }

    /// <summary>Replace the content of an existing subtitle stream.</summary>
    public sealed class Replace : StagedTrackOperation
    {
        public Subtitle Content { get; }
        public SubtitleFormat Format { get; }

        public Replace(ContainerTrackInfo track, Subtitle content, SubtitleFormat format)
            : base(track)
        {
            Content = content;
            Format = format;
        }
    }

    /// <summary>Add a new subtitle stream.</summary>
    public sealed class Add : StagedTrackOperation
    {
        public Subtitle Content { get; }
        public SubtitleFormat Format { get; }

        public Add(ContainerTrackInfo track, Subtitle content, SubtitleFormat format)
            : base(track)
        {
            Content = content;
            Format = format;
        }
    }

    /// <summary>Delete a subtitle stream.</summary>
    public sealed class Delete : StagedTrackOperation
    {
        public Delete(ContainerTrackInfo track) : base(track) { }
    }

    /// <summary>Edit a track's language / title metadata only (no content change).</summary>
    public sealed class EditMetadata : StagedTrackOperation
    {
        public string NewLanguage { get; }
        public string NewTitle { get; }

        public EditMetadata(ContainerTrackInfo track, string newLanguage, string newTitle)
            : base(track)
        {
            NewLanguage = newLanguage ?? string.Empty;
            NewTitle = newTitle ?? string.Empty;
        }
    }
}

// ─── IContainerDocument ──────────────────────────────────────────────────────

/// <summary>
/// A first-class container document (FCCD). Opening an MKV or completing
/// File&gt;New Container yields one of these. Save / SaveAs / Close are atomic at
/// the container; track edits are accumulated per-track and flushed by Save.
/// </summary>
public interface IContainerDocument : IDisposable
{
    // ── Identity ────────────────────────────────────────────────────────────

    /// <summary>Full path to the container file on disk.</summary>
    string FilePath { get; }

    /// <summary>True when any track in this document has unsaved edits.</summary>
    bool IsDirty { get; }

    /// <summary>The last save/remux error (e.g. ffmpeg stderr), or <c>null</c> if none.</summary>
    string? LastError { get; }

    /// <summary>
    /// For a not-yet-written (new) container with no base media yet, sets the media file whose
    /// video/audio streams are muxed in on the first Save. No-op once a base is set or the
    /// container has been written.
    /// </summary>
    void SetSourceMedia(string? path);

    // ── Track enumeration ────────────────────────────────────────────────────

    /// <summary>All subtitle tracks in the container (active + staged adds/deletes).</summary>
    IReadOnlyList<ContainerTrackInfo> SubtitleTracks { get; }

    /// <summary>
    /// All video and audio tracks (read-only; preserved through muxing but not editable).
    /// </summary>
    IReadOnlyList<MatroskaTrackInfo> NonSubtitleTracks { get; }

    // ── Track reading ────────────────────────────────────────────────────────

    /// <summary>
    /// Opens the specified track as the active view: loads (lazily) the track content
    /// into a <see cref="Subtitle"/>, fires <see cref="TrackOpened"/>, and returns
    /// the parsed result plus the detected format.
    /// </summary>
    (Subtitle subtitle, SubtitleFormat format) OpenTrack(ContainerTrackInfo track);

    /// <summary>
    /// Synchronises the given <paramref name="subtitle"/> (the active view) back into
    /// the per-track working buffer for <paramref name="track"/>, marking it dirty.
    /// Must be called before switching tracks and before Save/SaveAs.
    /// </summary>
    void SyncTrackBuffer(ContainerTrackInfo track, Subtitle subtitle, SubtitleFormat format);

    // ── Staging operations ───────────────────────────────────────────────────

    /// <summary>Stage a replace of <paramref name="track"/>'s subtitle content.</summary>
    void StageReplace(ContainerTrackInfo track, Subtitle subtitle, SubtitleFormat format);

    /// <summary>Stage addition of a new subtitle track.</summary>
    void StageAdd(ContainerTrackInfo track, Subtitle subtitle, SubtitleFormat format);

    /// <summary>Stage deletion of <paramref name="track"/>.</summary>
    void StageDelete(ContainerTrackInfo track);

    /// <summary>Stage a metadata-only edit (language / title) for <paramref name="track"/>.</summary>
    void StageEditMetadata(ContainerTrackInfo track, string newLanguage, string newTitle);

    /// <summary>
    /// Discards any staged operation for <paramref name="track"/>. If the track was a staged
    /// addition (not yet in the container file) it is removed from the document entirely.
    /// Used to cancel an add/delete/metadata edit before it is committed by Save.
    /// </summary>
    void RemoveStagedTrack(ContainerTrackInfo track);

    /// <summary>
    /// Returns all pending staged operations, in the order they were staged.
    /// </summary>
    IReadOnlyList<StagedTrackOperation> StagedOperations { get; }

    // ── Persistence ──────────────────────────────────────────────────────────

    /// <summary>
    /// Commit all staged operations back to the same container path in a single
    /// ffmpeg pass: write to a temp file then atomically rename over the original.
    /// Fires <see cref="TrackAboutToSave"/> (cancellable) then <see cref="DocumentSaved"/>.
    /// </summary>
    Task<bool> SaveAsync();

    /// <summary>
    /// Write the whole container (all tracks including pending staged ops) to
    /// <paramref name="destinationPath"/>. The original file is untouched.
    /// Fires <see cref="DocumentSaved"/> on success.
    /// </summary>
    Task<bool> SaveAsAsync(string destinationPath);

    // ── Lifecycle events (the Shim seam) ────────────────────────────────────

    /// <summary>A track has become the active view in the editor.</summary>
    event EventHandler<TrackOpenedEventArgs>? TrackOpened;

    /// <summary>
    /// A track is about to be written back into the container. Subscribers may set
    /// <see cref="TrackAboutToSaveEventArgs.Cancel"/> to abort the save.
    /// </summary>
    event EventHandler<TrackAboutToSaveEventArgs>? TrackAboutToSave;

    /// <summary>A track's bytes have been written into the (temp) container.</summary>
    event EventHandler<TrackReplacedEventArgs>? TrackReplaced;

    /// <summary>The container has been successfully saved to disk.</summary>
    event EventHandler<DocumentSavedEventArgs>? DocumentSaved;

    /// <summary>The container document has been closed.</summary>
    event EventHandler<DocumentClosedEventArgs>? DocumentClosed;
}
