using Nikse.SubtitleEdit.UiLogic.Export;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nikse.SubtitleEdit.Containers;
using Nikse.SubtitleEdit.Core.BluRaySup;
using Nikse.SubtitleEdit.Core.Common;
using Nikse.SubtitleEdit.Core.ContainerFormats.Matroska;
using Nikse.SubtitleEdit.Core.SubtitleFormats;
using Nikse.SubtitleEdit.Core.VobSub;
using Nikse.SubtitleEdit.Features.Files.ExportImageBased;
using Nikse.SubtitleEdit.Features.Shared.PromptFileSaved;
using Nikse.SubtitleEdit.Logic;
using Nikse.SubtitleEdit.Logic.Config;
using Nikse.SubtitleEdit.Logic.Media;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Nikse.SubtitleEdit.Features.Shared.PickMatroskaTrack;

public partial class PickMatroskaTrackViewModel : ObservableObject
{
    [ObservableProperty] private ObservableCollection<MatroskaTrackInfoDisplay> _tracks;
    [ObservableProperty] private MatroskaTrackInfoDisplay? _selectedTrack;
    [ObservableProperty] private ObservableCollection<MatroskaSubtitleCueDisplay> _rows;
    [ObservableProperty] private string _subtitleCountText;

    // FCCD track CRUD: New/Import/Delete/Edit-metadata are available only when a container
    // document was supplied (IsContainerMode). OkEnabled gates confirm so a container can never
    // be left with zero tracks (the New Container flow opens with it false).
    [ObservableProperty] private bool _isContainerMode;
    [ObservableProperty] private bool _isTrackSelected;
    [ObservableProperty] private bool _okEnabled = true;

    public Window? Window { get; set; }
    public TableView TracksGrid { get; set; }
    public MatroskaTrackInfo? SelectedMatroskaTrack { get; set; }
    public bool OkPressed { get; private set; }
    public string WindowTitle { get; private set; }

    private readonly IFileHelper _fileHelper;
    private readonly IWindowService _windowService;

    private List<MatroskaTrackInfo> _matroskaTracks;
    private MatroskaFile? _matroskaFile;
    private string _fileName;
    private IContainerDocument? _containerDocument;
    private bool _openInNewAction;
    private int? _selectTrackNumber;

    // Existing tracks the user removed in this picker session; applied as StageDelete on OK.
    private readonly List<ContainerTrackInfo> _pendingDeletes = new();

    /// <summary>When true, the window auto-invokes the New action once loaded.</summary>
    public bool ShouldOpenInNewAction => _openInNewAction;

    // MatroskaFile is not thread-safe (single shared FileStream), so preview parsing must be
    // serialized. The token lets a newer selection discard a stale preview still queued behind it.
    private readonly SemaphoreSlim _previewLock = new(1, 1);
    private int _trackChangeToken;

    // GetSubtitle reads (and caches) the whole cluster data on its first call; that is the only
    // slow part, so the progress window is only shown until that initial read has completed.
    private bool _clusterLoaded;

    // Building the preview of a PGS track parses every cue - the exact same work the caller would
    // otherwise redo right after OK, for a second (and unprogressed) "parsing Matroska file" wait
    // on the very same data. Keep the parsed list so the caller can pick it up instead. (#14161)
    private List<BluRaySupParser.PcsData>? _previewBluRaySubtitles;
    private int _previewBluRayTrackNumber = -1;

    // Only bother with the progress window for files large enough that the read is noticeable.
    private const long MatroskaProgressWindowMinFileSize = 25 * 1024 * 1024; // 25 MB

    /// <summary>Codes shown in the Language AutoCompleteBox (ISO 639-2 + common subtitle codes).</summary>
    public List<string> LanguageCodes { get; }

    /// <summary>Language options for the picker's Language combo: dropdown shows "code - name", value is the code.</summary>
    public List<LanguageOption> LanguageOptions { get; }

    public PickMatroskaTrackViewModel(IFileHelper fileHelper, IWindowService windowService)
    {
        _fileHelper = fileHelper;
        _windowService = windowService;
        Tracks = new ObservableCollection<MatroskaTrackInfoDisplay>();
        TracksGrid = new TableView();
        WindowTitle = string.Empty;
        SubtitleCountText = string.Empty;
        Rows = new ObservableCollection<MatroskaSubtitleCueDisplay>();
        // ISO 639-2 codes plus a few common subtitle-specific codes that are not in the ISO list
        // (zxx = no linguistic content, und = undetermined, mul = multiple, mis = uncoded). Free
        // entry in the AutoCompleteBox still allows any other code.
        LanguageCodes = Iso639Dash2LanguageCode.List
            .Select(l => l.ThreeLetterCode)
            .Where(c => !string.IsNullOrEmpty(c))
            .Concat(new[] { "zxx", "und", "mul", "mis" })
            .Distinct()
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToList();
        // "code - name" options (ISO 639-2 + a few common subtitle codes not in the ISO list). Free
        // entry in the AutoCompleteBox still allows any other code.
        LanguageOptions = Iso639Dash2LanguageCode.List
            .Where(l => !string.IsNullOrEmpty(l.ThreeLetterCode))
            .Select(l => new LanguageOption(l.ThreeLetterCode, l.EnglishName))
            .Concat(new[]
            {
                new LanguageOption("zxx", "No linguistic content"),
                new LanguageOption("und", "Undetermined"),
                new LanguageOption("mul", "Multiple languages"),
                new LanguageOption("mis", "Uncoded"),
            })
            .GroupBy(o => o.Code)
            .Select(g => g.First())
            .OrderBy(o => o.Code, StringComparer.Ordinal)
            .ToList();
        _matroskaTracks = new List<MatroskaTrackInfo>();
        _fileName = string.Empty;
    }

    public void Initialize(MatroskaFile? matroskaFile, List<MatroskaTrackInfo> matroskaTracks, string fileName,
        IContainerDocument? containerDocument = null, bool openInNewAction = false, int? selectTrackNumber = null)
    {
        _matroskaFile = matroskaFile;
        _matroskaTracks = matroskaTracks;
        _fileName = fileName;
        _containerDocument = containerDocument;
        _openInNewAction = openInNewAction;
        _selectTrackNumber = selectTrackNumber;
        IsContainerMode = containerDocument != null;
        WindowTitle = string.Format(Se.Language.File.PickMatroskaTrackX, fileName);

        if (containerDocument != null)
        {
            // Container mode: list the document's CURRENT subtitle tracks (so staged-added tracks
            // reappear and staged-deleted ones stay gone), mapping each to the file's track for
            // preview/export when present (a staged-added track gets a synthetic one).
            foreach (var ct in containerDocument.SubtitleTracks)
            {
                if (ct.IsDeleted)
                {
                    continue;
                }

                var fileTrack = matroskaTracks.FirstOrDefault(t => t.TrackNumber == ct.TrackNumber);
                var display = new MatroskaTrackInfoDisplay
                {
                    TrackNumber = ct.TrackNumber,
                    IsDefault = ct.IsDefault,
                    IsForced = fileTrack?.IsForced ?? false,
                    Codec = ct.CodecId,
                    Language = ct.Language,
                    Name = ct.Title,
                    IsDefaultTrack = ct.IsDefault,
                    ContainerTrack = ct,
                    MatroskaTrackInfo = fileTrack ?? new MatroskaTrackInfo
                    {
                        TrackNumber = ct.TrackNumber,
                        CodecId = ct.CodecId,
                        Language = ct.Language,
                        Name = ct.Title,
                        IsSubtitle = true,
                    },
                };
                display.PropertyChanged += Row_PropertyChanged;
                Tracks.Add(display);
            }
        }
        else
        {
            // Legacy (no container): list the file's tracks (select/preview/export only).
            foreach (var track in matroskaTracks)
            {
                var display = new MatroskaTrackInfoDisplay
                {
                    TrackNumber = track.TrackNumber,
                    IsDefault = track.IsDefault,
                    IsForced = track.IsForced,
                    Codec = track.CodecId,
                    Language = track.Language,
                    Name = track.Name,
                    IsDefaultTrack = track.IsDefault,
                    MatroskaTrackInfo = track,
                };
                display.PropertyChanged += Row_PropertyChanged;
                Tracks.Add(display);
            }
        }

        // A container declares AT MOST one default — it is optional (zero or one). If the file marked
        // several, keep the first and clear the rest; if it marked none, leave none. "First, do no
        // harm": not inventing a default avoids the save's disposition pass clearing other flags
        // (e.g. "forced") on streams the user never chose to change.
        var firstDefault = Tracks.FirstOrDefault(t => t.IsDefaultTrack); // may be null = no default
        foreach (var t in Tracks)
        {
            t.IsDefaultTrack = firstDefault != null && ReferenceEquals(t, firstDefault);
            if (t.ContainerTrack != null)
            {
                t.ContainerTrack.IsDefault = t.IsDefaultTrack;
            }
        }

        UpdateOkEnabled();
    }

    /// <summary>Index of the row to select on open: the requested track, else the default, else 0.</summary>
    internal int InitialSelectionIndex()
    {
        if (_selectTrackNumber.HasValue)
        {
            var idx = Tracks.ToList().FindIndex(t => t.TrackNumber == _selectTrackNumber.Value);
            if (idx >= 0)
            {
                return idx;
            }
        }

        var defaultIdx = Tracks.ToList().FindIndex(t => t.IsDefaultTrack);
        return defaultIdx >= 0 ? defaultIdx : 0;
    }

    private void Close()
    {
        Dispatcher.UIThread.Post(() => { Window?.Close(); });
    }

    /// <summary>
    /// The PGS cues already parsed for the preview of <paramref name="trackNumber"/>, or null when
    /// that track was not previewed (or is not PGS) and the caller has to parse them itself.
    /// </summary>
    public List<BluRaySupParser.PcsData>? GetPreParsedBluRaySubtitles(int trackNumber)
    {
        return _previewBluRayTrackNumber == trackNumber ? _previewBluRaySubtitles : null;
    }

    /// <summary>
    /// Dismisses the picker as if Cancel were pressed (OkPressed stays false). Called by the host
    /// when an OS open arrives while the picker is modal, so the open can replace this document.
    /// </summary>
    internal void CancelFromHost() => Close();

    [RelayCommand]
    private async Task Export()
    {
        if (Window == null)
        {
            return;
        }

        var selectedTrack = SelectedTrack;
        if (selectedTrack == null)
        {
            return;
        }

        var trackInfo = selectedTrack.MatroskaTrackInfo!;
        var subtitles = _matroskaFile?.GetSubtitle(trackInfo.TrackNumber, null);
        if (trackInfo.CodecId == MatroskaTrackType.SubRip && subtitles != null)
        {
            await WriteTextSubtitleFile(Window, trackInfo, subtitles, new SubRip());
        }
        else if (trackInfo.CodecId is MatroskaTrackType.SubStationAlpha or MatroskaTrackType.SubStationAlpha2 && subtitles != null)
        {
            await WriteTextSubtitleFile(Window, trackInfo, subtitles, new SubStationAlpha());
        }
        else if (trackInfo.CodecId is MatroskaTrackType.AdvancedSubStationAlpha or MatroskaTrackType.AdvancedSubStationAlpha2 && subtitles != null)
        {
            await WriteTextSubtitleFile(Window, trackInfo, subtitles, new AdvancedSubStationAlpha());
        }
        else if (trackInfo.CodecId is MatroskaTrackType.WebVTT or MatroskaTrackType.WebVTT2 && subtitles != null)
        {
            await WriteTextSubtitleFile(Window, trackInfo, subtitles, new WebVTT());
        }
        else if (trackInfo.CodecId == MatroskaTrackType.BluRay && subtitles != null && _matroskaFile != null)
        {
            var suggestedFileName = Utilities.GetPathAndFileNameWithoutExtension(_fileName);
            var fileName = await _fileHelper.PickSaveSubtitleFile(Window, ".sup", suggestedFileName, Se.Language.General.SaveFileAsTitle);
            if (string.IsNullOrEmpty(fileName))
            {
                return;
            }

            var pcsData = BluRaySupParser.ParseBluRaySupFromMatroska(trackInfo, _matroskaFile);
            if (pcsData.Count == 0)
            {
                return;
            }

            var exportHandler = new ExportHandlerBluRaySup();
            exportHandler.WriteHeader(fileName, new ImageParameter
            {
                ScreenWidth = (int)Math.Round(pcsData[0].GetScreenSize().Width, MidpointRounding.AwayFromZero),
                ScreenHeight = (int)Math.Round(pcsData[0].GetScreenSize().Height, MidpointRounding.AwayFromZero),
            });
            var screenSize = pcsData[0].GetScreenSize();
            for (var i = 0; i < pcsData.Count; i++)
            {
                var item = pcsData[i];
                using var bitmap = item.GetBitmap();
                var ip = new ImageParameter
                {
                    Bitmap = bitmap,
                    StartTime = TimeSpan.FromMilliseconds(item.StartTimeCode.TotalMilliseconds),
                    EndTime = TimeSpan.FromMilliseconds(item.EndTimeCode.TotalMilliseconds),
                    ScreenWidth = (int)Math.Round(screenSize.Width, MidpointRounding.AwayFromZero),
                    ScreenHeight = (int)Math.Round(screenSize.Height, MidpointRounding.AwayFromZero),
                    Index = i + 1,
                    OverridePosition = new SKPointI(item.GetPosition().Left, item.GetPosition().Top),
                };

                // WriteParagraph only writes ImageParameter.Buffer, and CreateParagraph is what
                // fills it - without this every cue wrote zero bytes and the .sup came out empty.
                exportHandler.CreateParagraph(ip);
                exportHandler.WriteParagraph(ip);
            }

            exportHandler.WriteFooter();

            _ = await _windowService.ShowDialogAsync<PromptFileSavedWindow, PromptFileSavedViewModel>(Window,
                vm => { vm.Initialize(Se.Language.General.SubtitleFileSaved, string.Format(Se.Language.General.SubtitleFileSavedToX, fileName), fileName, true, true); });
        }
        else if (trackInfo.CodecId == MatroskaTrackType.TextSt && subtitles != null && _matroskaFile != null)
        {
            var subtitle = new Subtitle();
            Utilities.LoadMatroskaTextSubtitle(trackInfo, _matroskaFile, subtitles, subtitle);
            Utilities.ParseMatroskaTextSt(trackInfo, subtitles, subtitle);
            await WriteTextSubtitleFile(Window, trackInfo, subtitles, new SubRip());
        }
        else if (trackInfo.CodecId.Equals(MatroskaTrackType.VobSub, StringComparison.OrdinalIgnoreCase) && subtitles != null)
        {
            var packs = MatroskaImageSubtitleExtractor.ExtractVobSub(trackInfo, subtitles, out var idx);
            if (packs.Count == 0)
            {
                return;
            }

            var suggestedFileName = Utilities.GetPathAndFileNameWithoutExtension(_fileName);
            var fileName = await _fileHelper.PickSaveSubtitleFile(Window, ".sub", suggestedFileName, Se.Language.General.SaveFileAsTitle);
            if (string.IsNullOrEmpty(fileName))
            {
                return;
            }

            var screenSize = packs[0].GetScreenSize();
            var screenWidth = (int)Math.Round(screenSize.Width, MidpointRounding.AwayFromZero);
            var screenHeight = (int)Math.Round(screenSize.Height, MidpointRounding.AwayFromZero);
            if (idx is { ScreenWidth: > 0, ScreenHeight: > 0 })
            {
                // The pack default is NTSC 720x480; a PAL track declares 720x576 on the idx
                // "size:" line, and positions past y=480 would otherwise be discarded.
                screenWidth = idx.ScreenWidth;
                screenHeight = idx.ScreenHeight;
            }

            var exportHandler = new ExportHandlerVobSub();
            exportHandler.WriteHeader(fileName, new ImageParameter
            {
                ScreenWidth = screenWidth,
                ScreenHeight = screenHeight,
                // Pattern/emphasis of the written DVD palette. Left at the default (transparent
                // black) the four-color flatten maps every visible pixel to an invisible color.
                FontColor = SKColors.White,
                OutlineColor = SKColors.Black,
            });

            for (var i = 0; i < packs.Count; i++)
            {
                var pack = packs[i];
                if (idx != null)
                {
                    pack.Palette = idx.Palette;
                }

                using var packBitmap = pack.GetBitmap();
                exportHandler.WriteParagraph(new ImageParameter
                {
                    Bitmap = packBitmap,
                    StartTime = pack.StartTime,
                    EndTime = pack.EndTime,
                    ScreenWidth = screenWidth,
                    ScreenHeight = screenHeight,
                    Index = i + 1,
                    OverridePosition = GetCroppedPosition(pack),
                });
            }

            exportHandler.WriteFooter();

            _ = await _windowService.ShowDialogAsync<PromptFileSavedWindow, PromptFileSavedViewModel>(Window,
                vm => { vm.Initialize(Se.Language.General.SubtitleFileSaved, string.Format(Se.Language.General.SubtitleFileSavedToX, fileName), fileName, true, true); });
        }
        else
        {
            await MessageBox.Show(Window, Se.Language.General.Error, "Format not supported: " + trackInfo.CodecId);
        }
    }

    /// <summary>
    /// GetBitmap() crops the transparent borders away, so the display-area origin must be
    /// shifted by the cropped top/left margins - otherwise the text drifts up/left (a
    /// full-frame subpicture would jump to the top of the screen).
    /// </summary>
    private static SKPointI GetCroppedPosition(VobSubMergedPack pack)
    {
        var left = pack.SubPicture.ImageDisplayArea.Left;
        var top = pack.SubPicture.ImageDisplayArea.Top;
        using var uncropped = pack.SubPicture.GetBitmap(pack.Palette, SKColors.Transparent, SKColors.Black, SKColors.White, SKColors.Black, false, false);
        var nikseBitmap = new NikseBitmap(uncropped);
        top += nikseBitmap.CropTopTransparent(0);
        left += nikseBitmap.CalcLeftCroppingTransparent();
        return new SKPointI(left, top);
    }

    private async Task WriteTextSubtitleFile(Window window, MatroskaTrackInfo trackInfo, List<MatroskaSubtitle> subtitles, SubtitleFormat format)
    {
        var sub = new Subtitle();
        Utilities.LoadMatroskaTextSubtitle(trackInfo, _matroskaFile, subtitles, sub);
        var rawText = format.ToText(sub, string.Empty);
        var suggestedFileName = Utilities.GetPathAndFileNameWithoutExtension(_fileName);
        var fileName = await _fileHelper.PickSaveSubtitleFile(window, format.Extension, suggestedFileName, Se.Language.General.SaveFileAsTitle);

        if (!string.IsNullOrEmpty(fileName))
        {
            await File.WriteAllTextAsync(fileName, rawText, Encoding.UTF8);
            _ = await _windowService.ShowDialogAsync<PromptFileSavedWindow, PromptFileSavedViewModel>(window,
                vm => { vm.Initialize(Se.Language.General.SubtitleFileSaved, string.Format(Se.Language.General.SubtitleFileSavedToX, fileName), fileName, true, true); });
        }
    }

    [RelayCommand]
    private void Ok()
    {
        if (!OkEnabled)
        {
            return;
        }

        ApplyPickerChanges();
        SelectedMatroskaTrack = SelectedTrack?.MatroskaTrackInfo;
        OkPressed = true;
        Close();
    }

    [RelayCommand]
    private void Cancel()
    {
        // Nothing is staged on the document until OK, so cancelling discards every change.
        Close();
    }

    // ── FCCD track CRUD (container mode only) ────────────────────────────────────
    // Name/Language/Default are edited inline in the grid. Add/Delete/edit are accumulated on the
    // rows and applied to the document only on OK (ApplyPickerChanges) so Cancel discards cleanly.

    [RelayCommand]
    private void NewTrack()
    {
        if (_containerDocument == null)
        {
            return;
        }

        // A new track gets a sensible default language. The default-track flag is optional (zero or
        // one), so a new track is NOT auto-marked default — the user opts in via the radio.
        var track = CreateAddedTrack("eng", string.Empty);
        var row = AddTrackRow(track, isSessionNew: true, pending: new Subtitle(), format: new WebVTT());
        SelectRow(row);
    }

    [RelayCommand]
    private async Task ImportTrack()
    {
        if (_containerDocument == null || Window == null)
        {
            return;
        }

        var file = await _fileHelper.PickOpenSubtitleFile(Window, "Import subtitle as a new track", includeVideoFiles: false);
        if (string.IsNullOrEmpty(file))
        {
            return;
        }

        await ImportFileAsTrack(file, showError: true);
    }

    // Import a subtitle file as a new (session-added) track: parse it, add a row, and select it.
    // Returns true if the file produced a track. Shared by the Import button and file drag-drop.
    private async Task<bool> ImportFileAsTrack(string file, bool showError)
    {
        if (_containerDocument == null || Window == null)
        {
            return false;
        }

        var subtitle = Subtitle.Parse(file);
        if (subtitle == null || subtitle.Paragraphs.Count == 0)
        {
            if (showError)
            {
                await MessageBox.Show(Window, Se.Language.General.Error, "Could not read a subtitle from: " + file);
            }

            return false;
        }

        var (language, name) = ResolveImportLanguageAndName(file, subtitle);
        // WebVTT is the only MKV track codec today; the source is serialized through it on save.
        var track = CreateAddedTrack(language, name);
        var row = AddTrackRow(track, isSessionNew: true, pending: subtitle, format: new WebVTT());
        SelectRow(row);
        return true;
    }

    // Resolve an imported track's language + name. The filename's language suffix wins — it is an
    // explicit, reliable signal — and is stripped from the NAME. Otherwise fall back to best-effort
    // content auto-detect (statistical; may be null on short/ambiguous text, in which case the stem
    // is kept verbatim). Otherwise the configured default. Language is normalised to the picker's
    // 3-letter (ISO 639-2) convention.
    private (string language, string name) ResolveImportLanguageAndName(string file, Subtitle subtitle)
    {
        var stem = Path.GetFileNameWithoutExtension(file);

        var fileTag = Utilities.GetLanguageCodeFromFileName(file);
        if (!string.IsNullOrEmpty(fileTag))
        {
            var dot = stem.LastIndexOf('.');
            var name = dot > 0 ? stem.Substring(0, dot) : stem; // strip the matched suffix
            return (ToThreeLetterCode(fileTag) ?? NewTrackDefaultLanguage(), name);
        }

        var contentTag = LanguageAutoDetect.AutoDetectGoogleLanguageOrNull(subtitle);
        if (!string.IsNullOrWhiteSpace(contentTag))
        {
            return (ToThreeLetterCode(contentTag) ?? NewTrackDefaultLanguage(), stem);
        }

        return (NewTrackDefaultLanguage(), stem);
    }

    // Normalise a 2-letter / BCP-47 / 3-letter tag to the picker's 3-letter (ISO 639-2) code,
    // or null when it cannot be mapped.
    private static string? ToThreeLetterCode(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return null;
        }

        var primary = tag.Split('-', '_')[0].Trim().ToLowerInvariant();
        if (primary.Length == 3)
        {
            return primary; // already 3-letter (eng, zxx, und, …)
        }

        if (primary.Length == 2)
        {
            var three = Iso639Dash2LanguageCode.GetThreeLetterCodeFromTwoLetterCode(primary);
            return string.IsNullOrEmpty(three) ? null : three;
        }

        return null;
    }

    // Drag-and-drop: accept a subtitle-file drag onto the picker (container mode only).
    public void ImportFilesDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = IsContainerMode && e.DataTransfer.Contains(DataFormat.File)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    // Drop one or more subtitle files onto the picker → import each as a new track. Non-subtitle
    // files are skipped; if none of the dropped files parse, one error is shown.
    public async void ImportFilesDropped(object? sender, DragEventArgs e)
    {
        if (!IsContainerMode || !e.DataTransfer.Contains(DataFormat.File))
        {
            return;
        }

        e.Handled = true;

        // Materialize the file paths synchronously — the drag data is only valid in the handler.
        var paths = new List<string>();
        var files = e.DataTransfer.TryGetFiles();
        if (files != null)
        {
            foreach (var file in files)
            {
                var path = file.Path?.LocalPath;
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    paths.Add(path);
                }
            }
        }

        var imported = 0;
        foreach (var path in paths)
        {
            if (await ImportFileAsTrack(path, showError: false))
            {
                imported++;
            }
        }

        if (imported == 0 && paths.Count > 0 && Window != null)
        {
            await MessageBox.Show(Window, Se.Language.General.Error, "Could not read a subtitle from the dropped file(s).");
        }
    }

    [RelayCommand]
    private void DeleteTrack() => DeleteTrackRow(SelectedTrack);

    [RelayCommand]
    private void DeleteRow(MatroskaTrackInfoDisplay? row) => DeleteTrackRow(row);

    private void DeleteTrackRow(MatroskaTrackInfoDisplay? row)
    {
        if (row == null)
        {
            return;
        }

        // Existing tracks are remembered for a StageDelete on OK; session-new rows just vanish.
        if (!row.IsSessionNew && row.ContainerTrack != null)
        {
            _pendingDeletes.Add(row.ContainerTrack);
        }

        Tracks.Remove(row);
        row.PropertyChanged -= Row_PropertyChanged;
        if (ReferenceEquals(SelectedTrack, row))
        {
            SelectedTrack = null;
            IsTrackSelected = false;
        }

        UpdateOkEnabled();
    }

    private void SelectRow(MatroskaTrackInfoDisplay row)
    {
        SelectedTrack = row;
        IsTrackSelected = true;
        UpdateOkEnabled();
        SelectAndScrollToRow(Tracks.IndexOf(row));
    }

    // Apply the accumulated picker changes to the document. Called only on OK.
    private void ApplyPickerChanges()
    {
        if (_containerDocument == null)
        {
            return;
        }

        foreach (var row in Tracks)
        {
            var track = row.ContainerTrack;
            if (track == null)
            {
                continue;
            }

            var name = row.Name ?? string.Empty;
            var lang = row.Language ?? string.Empty;

            if (row.IsSessionNew)
            {
                track.Language = lang;
                track.Title = name;
                track.IsDefault = row.IsDefaultTrack;
                var content = row.PendingSubtitle ?? new Subtitle();
                var format = row.PendingFormat ?? new WebVTT();
                _containerDocument.StageAdd(track, content, format);
                _containerDocument.SyncTrackBuffer(track, content, format); // seed so it can be opened
            }
            else
            {
                if (track.Title != name || track.Language != lang)
                {
                    _containerDocument.StageEditMetadata(track, lang, name);
                }

                if (track.IsDefault != row.IsDefaultTrack)
                {
                    track.IsDefault = row.IsDefaultTrack;
                    track.IsDirty = true; // force a remux so the disposition is written
                }
            }
        }

        foreach (var track in _pendingDeletes)
        {
            // A track added (and staged) in a prior session is un-staged; a real file track is
            // staged for deletion.
            if (track.IsAdded)
            {
                _containerDocument.RemoveStagedTrack(track);
            }
            else
            {
                _containerDocument.StageDelete(track);
            }
        }
    }

    private ContainerTrackInfo CreateAddedTrack(string language, string title)
    {
        var existingNumbers = _containerDocument!.SubtitleTracks.Select(t => t.TrackNumber)
            .Concat(Tracks.Where(r => r.ContainerTrack != null).Select(r => r.ContainerTrack!.TrackNumber));
        var trackNumber = existingNumbers.DefaultIfEmpty(0).Max() + 1;
        var subtitleStreamIndex = Tracks.Count(r => !r.IsSessionNew) + Tracks.Count(r => r.IsSessionNew);
        // Match the container's existing WebVTT codec id (e.g. D_WEBVTT/SUBTITLES) so the picker
        // list is consistent; fall back to the canonical Matroska id for an empty container.
        var codecId = _containerDocument.SubtitleTracks
            .Select(t => t.CodecId)
            .FirstOrDefault(c => !string.IsNullOrEmpty(c) && c.Contains("WEBVTT", StringComparison.OrdinalIgnoreCase))
            ?? "S_TEXT/WEBVTT";
        // Default a blank name to "Track N" (helps users and testing); an explicit title (e.g. an
        // imported file's name) is kept as-is.
        var trackTitle = string.IsNullOrWhiteSpace(title) ? $"Track {trackNumber}" : title;
        return new ContainerTrackInfo(trackNumber, subtitleStreamIndex, language, trackTitle, codecId);
    }

    private MatroskaTrackInfoDisplay AddTrackRow(ContainerTrackInfo track, bool isSessionNew, Subtitle? pending, SubtitleFormat? format)
    {
        var row = new MatroskaTrackInfoDisplay
        {
            TrackNumber = track.TrackNumber,
            Codec = track.CodecId,
            Language = track.Language,
            Name = track.Title,
            IsDefaultTrack = track.IsDefault,
            ContainerTrack = track,
            IsSessionNew = isSessionNew,
            PendingSubtitle = pending,
            PendingFormat = format,
            MatroskaTrackInfo = new MatroskaTrackInfo
            {
                TrackNumber = track.TrackNumber,
                CodecId = track.CodecId,
                Language = track.Language,
                Name = track.Title,
                IsSubtitle = true,
            },
        };
        row.PropertyChanged += Row_PropertyChanged;
        Tracks.Add(row);
        return row;
    }

    private void Row_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MatroskaTrackInfoDisplay.Language)
            or nameof(MatroskaTrackInfoDisplay.Name)
            or nameof(MatroskaTrackInfoDisplay.IsDefaultTrack))
        {
            UpdateOkEnabled();
        }
    }

    private void UpdateOkEnabled()
    {
        if (!IsContainerMode)
        {
            OkEnabled = true;
            return;
        }

        // Confirm needs a single selected track that has a language. The default track is optional
        // (zero or one) — the radio already enforces "at most one" — so OK no longer requires one.
        var sel = SelectedTrack;
        OkEnabled = sel != null && !string.IsNullOrWhiteSpace(sel.Language);
    }

    internal void OnKeyDownHandler(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Cancel();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && TracksGrid.IsKeyboardFocusWithin)
        {
            Ok();
            e.Handled = true;
        }
    }

    internal void TracksGridSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        IsTrackSelected = SelectedTrack != null;
        foreach (var t in Tracks)
        {
            t.IsSelectedRow = ReferenceEquals(t, SelectedTrack);
        }

        UpdateOkEnabled();
        _ = TrackChangedAsync();
    }

    /// <summary>
    /// Builds the preview for the selected track. The actual parsing (which, on the first call,
    /// reads the whole file's cluster data) runs off the UI thread with a progress window so the
    /// dialog no longer freezes when picking a track in a large multi-subtitle file (#12193).
    /// </summary>
    /// <summary>Marks <paramref name="row"/> the single default track (radio behaviour).</summary>
    internal void SetDefaultTrack(MatroskaTrackInfoDisplay? row)
    {
        if (row == null)
        {
            return;
        }

        foreach (var r in Tracks)
        {
            r.IsDefaultTrack = ReferenceEquals(r, row);
        }
    }

    /// <summary>
    /// Toggles the optional default flag: clears it if already set on <paramref name="row"/> (zero
    /// defaults), otherwise makes <paramref name="row"/> the single default (one). Default is optional.
    /// </summary>
    internal void ToggleDefaultTrack(MatroskaTrackInfoDisplay? row)
    {
        if (row == null)
        {
            return;
        }

        if (row.IsDefaultTrack)
        {
            row.IsDefaultTrack = false;
        }
        else
        {
            SetDefaultTrack(row);
        }
    }

    private async Task TrackChangedAsync()
    {
        var selectedTrack = SelectedTrack;
        var token = ++_trackChangeToken;

        Rows.Clear();
        if (selectedTrack == null)
        {
            SubtitleCountText = string.Empty;
            return;
        }

        // Session-added tracks are not in the on-disk Matroska file yet. They carry
        // a synthetic MatroskaTrackInfo (so it is NOT null), and reading _matroskaFile for them returns
        // nothing. Preview their pending in-memory content instead.
        if (selectedTrack.IsSessionNew)
        {
            if (selectedTrack.PendingSubtitle != null)
            {
                AddTextCues(selectedTrack.PendingSubtitle);
                SubtitleCountText = FormatSubtitleCount(selectedTrack.PendingSubtitle.Paragraphs.Count, null);
            }

            return;
        }

        var trackInfo = selectedTrack.MatroskaTrackInfo;
        var matroskaFile = _matroskaFile;
        if (trackInfo == null || matroskaFile == null)
        {
            SubtitleCountText = string.Empty;
            return;
        }

        await _previewLock.WaitAsync();
        try
        {
            // A newer selection arrived while we were waiting for the previous preview to finish;
            // let that newer call build the preview instead.
            if (token != _trackChangeToken)
            {
                return;
            }

            PleaseWaitViewModel? pleaseWaitVm = null;
            if (!_clusterLoaded)
            {
                long fileSize = 0;
                try
                {
                    fileSize = new FileInfo(matroskaFile.Path).Length;
                }
                catch
                {
                    // ignore - just means no size-based gating
                }

                if (fileSize >= MatroskaProgressWindowMinFileSize && Window != null)
                {
                    pleaseWaitVm = _windowService.ShowWindow<PleaseWaitWindow, PleaseWaitViewModel>(Window);
                    pleaseWaitVm.StatusText = Se.Language.Main.ParsingMatroskaFile;
                }
            }

            try
            {
                var vm = pleaseWaitVm;
                var preview = await Task.Run(() => BuildPreview(trackInfo, matroskaFile, vm));
                _clusterLoaded = true;

                // Discard the result if the user moved on to another track meanwhile.
                if (token != _trackChangeToken)
                {
                    return;
                }

                _previewBluRaySubtitles = preview.BluRaySubtitles;
                _previewBluRayTrackNumber = preview.BluRaySubtitles != null ? trackInfo.TrackNumber : -1;

                foreach (var cue in preview.Cues)
                {
                    Rows.Add(new MatroskaSubtitleCueDisplay
                    {
                        Number = cue.Number,
                        Show = cue.Show,
                        Duration = cue.Duration,
                        Text = cue.Text ?? string.Empty,
                        Image = cue.Image != null ? new Image { Source = cue.Image } : null,
                    });
                }

                SubtitleCountText = FormatSubtitleCount(preview.Count, preview.ForcedCount);
            }
            catch (Exception exception)
            {
                Se.LogError(exception, "Error building Matroska track preview");
                SubtitleCountText = string.Empty;
            }
            finally
            {
                pleaseWaitVm?.Close();
            }
        }
        finally
        {
            _previewLock.Release();
        }
    }

    /// <summary>
    /// Parses the selected track into plain preview data. Runs on a background thread, so it must
    /// not touch any UI controls - the Avalonia <see cref="Bitmap"/> objects it creates are decoded
    /// here, but the <see cref="Image"/> controls that host them are built on the UI thread.
    /// </summary>
    private static PreviewResult BuildPreview(MatroskaTrackInfo trackInfo, MatroskaFile matroskaFile, PleaseWaitViewModel? pleaseWaitVm)
    {
        var cues = new List<PreviewCueData>();
        var count = 0;
        int? forcedCount = null;
        List<BluRaySupParser.PcsData>? bluRaySubtitles = null;

        MatroskaFile.LoadMatroskaCallback? callback =
            pleaseWaitVm != null ? (position, total) => pleaseWaitVm.ReportProgress(position, total) : null;
        var subtitles = matroskaFile.GetSubtitle(trackInfo.TrackNumber, callback);
        if (subtitles == null)
        {
            return new PreviewResult(0, null, cues, null);
        }

        if (trackInfo.CodecId is MatroskaTrackType.SubRip
            or MatroskaTrackType.SubStationAlpha or MatroskaTrackType.SubStationAlpha2
            or MatroskaTrackType.AdvancedSubStationAlpha or MatroskaTrackType.AdvancedSubStationAlpha2
            or MatroskaTrackType.WebVTT or MatroskaTrackType.WebVTT2)
        {
            var sub = new Subtitle();
            Utilities.LoadMatroskaTextSubtitle(trackInfo, matroskaFile, subtitles, sub);
            count = sub.Paragraphs.Count;
            foreach (var p in sub.Paragraphs)
            {
                cues.Add(new PreviewCueData
                {
                    Number = p.Number,
                    Text = p.Text,
                    Show = TimeSpan.FromMilliseconds(p.StartTime.TotalMilliseconds),
                    Duration = TimeSpan.FromMilliseconds(p.EndTime.TotalMilliseconds - p.StartTime.TotalMilliseconds),
                });
            }
        }
        else if (trackInfo.CodecId == MatroskaTrackType.BluRay)
        {
            var pcsData = BluRaySupParser.ParseBluRaySupFromMatroska(trackInfo, matroskaFile);
            bluRaySubtitles = pcsData;
            count = pcsData.Count;
            forcedCount = pcsData.Count(p => p.IsForced);
            for (var i = 0; i < 20 && i < pcsData.Count; i++)
            {
                var item = pcsData[i];

                // GetBitmap allocates a new native bitmap each call; ToAvaloniaBitmap copies out
                // of it, so it has to be released like the VobSub branch below does.
                using var previewBitmap = item.GetBitmap();
                cues.Add(new PreviewCueData
                {
                    Number = i + 1,
                    Show = TimeSpan.FromMilliseconds(item.StartTimeCode.TotalMilliseconds),
                    Duration = TimeSpan.FromMilliseconds(item.EndTimeCode.TotalMilliseconds - item.StartTimeCode.TotalMilliseconds),
                    Image = previewBitmap.ToAvaloniaBitmap(),
                });
            }
        }
        else if (trackInfo.CodecId == MatroskaTrackType.TextSt)
        {
            var subtitle = new Subtitle();
            Utilities.LoadMatroskaTextSubtitle(trackInfo, matroskaFile, subtitles, subtitle);
            Utilities.ParseMatroskaTextSt(trackInfo, subtitles, subtitle);
            count = subtitle.Paragraphs.Count;
            for (var i = 0; i < 20 && i < subtitle.Paragraphs.Count; i++)
            {
                var item = subtitle.Paragraphs[i];
                cues.Add(new PreviewCueData
                {
                    Number = i + 1,
                    Show = item.StartTime.TimeSpan,
                    Duration = TimeSpan.FromMilliseconds(item.EndTime.TotalMilliseconds - item.StartTime.TotalMilliseconds),
                    Text = item.Text,
                });
            }
        }
        else if (trackInfo.CodecId.Equals(MatroskaTrackType.VobSub, StringComparison.OrdinalIgnoreCase))
        {
            var packs = MatroskaImageSubtitleExtractor.ExtractVobSub(trackInfo, subtitles, out var idx);
            count = packs.Count;
            forcedCount = packs.Count(p => p.IsForced);
            for (var i = 0; i < 20 && i < packs.Count; i++)
            {
                var pack = packs[i];
                if (idx != null)
                {
                    pack.Palette = idx.Palette;
                }

                using var packBitmap = pack.GetBitmap();
                cues.Add(new PreviewCueData
                {
                    Number = i + 1,
                    Show = pack.StartTime,
                    Duration = pack.EndTime - pack.StartTime,
                    Image = packBitmap.ToAvaloniaBitmap(),
                });
            }
        }
        else if (trackInfo.CodecId.Equals(MatroskaTrackType.Dvb, StringComparison.OrdinalIgnoreCase))
        {
            var (dvbSubtitle, dvbImages) = MatroskaImageSubtitleExtractor.ExtractDvb(trackInfo, subtitles);
            count = dvbImages.Count;
            for (var i = 0; i < 20 && i < dvbImages.Count; i++)
            {
                var item = dvbSubtitle.Paragraphs[i];
                using var pesBitmap = dvbImages[i].GetImageFull();
                cues.Add(new PreviewCueData
                {
                    Number = i + 1,
                    Show = item.StartTime.TimeSpan,
                    Duration = TimeSpan.FromMilliseconds(item.EndTime.TotalMilliseconds - item.StartTime.TotalMilliseconds),
                    Image = pesBitmap.ToAvaloniaBitmap(),
                });
            }
        }

        return new PreviewResult(count, forcedCount, cues, bluRaySubtitles);
    }

    /// <summary>
    /// The count line below the preview. Image-based tracks carry a per-cue forced flag, so the
    /// number of forced cues is shown too - a movie can hold several tracks in the same language
    /// where only one is the forced/signs track, and until now the only way to tell them apart was
    /// to open each one (#13453). Text tracks have no such flag, so they get the plain count.
    /// </summary>
    internal static string FormatSubtitleCount(int count, int? forcedCount)
    {
        return forcedCount.HasValue
            ? string.Format(Se.Language.File.Import.NumberOfSubtitlesXForcedY, count, forcedCount.Value)
            : string.Format(Se.Language.File.Import.NumberOfSubtitlesX, count);
    }

    /// <summary><see cref="ForcedCount"/> is null for formats without a forced flag.</summary>
    private sealed record PreviewResult(int Count, int? ForcedCount, List<PreviewCueData> Cues, List<BluRaySupParser.PcsData>? BluRaySubtitles);

    private sealed class PreviewCueData
    {
        public int Number { get; init; }
        public TimeSpan Show { get; init; }
        public TimeSpan Duration { get; init; }
        public string? Text { get; init; }
        public Bitmap? Image { get; init; }
    }

    // Populate preview rows from a staged in-memory subtitle.
    private void AddTextCues(Subtitle sub)
    {
        for (var i = 0; i < sub.Paragraphs.Count; i++)
        {
            var p = sub.Paragraphs[i];
            var cue = new MatroskaSubtitleCueDisplay()
            {
                Number = p.Number,
                // Matroska WebVTT cues can carry leading blank lines (empty cue
                // settings/identifier); strip them so the preview matches the editor.
                Text = (p.Text ?? string.Empty).TrimStart(),
                Show = TimeSpan.FromMilliseconds(p.StartTime.TotalMilliseconds),
                Duration = TimeSpan.FromMilliseconds(p.EndTime.TotalMilliseconds - p.StartTime.TotalMilliseconds),
            };
            Rows.Add(cue);
        }
    }

    internal void SelectAndScrollToRow(int index)
    {
        if (index < 0 || index >= Tracks.Count)
        {
            return;
        }

        // Set the selection synchronously so Ok-enabling reflects it on first render; scroll async.
        SelectedTrack = Tracks[index];
        IsTrackSelected = true;
        UpdateOkEnabled();

        Dispatcher.UIThread.Post(() =>
        {
            // Select via the view model, not just the grid index: the tracks TableView is created
            // with SelectionMode.AlwaysSelected, so it auto-selects row 0 while its SelectedItem
            // binding is still being set up. Assigning the same index back is then a no-op that
            // raises no SelectionChanged, so SelectedTrack stayed null - the preview pane opened
            // empty (and OK picked nothing) until another track was clicked and back again.
            SelectedTrack = Tracks[index];
            TracksGrid.SelectedIndex = index;
            if (TracksGrid.SelectedItem is { } selectedItem)
            {
                TracksGrid.ScrollIntoView(selectedItem);
            }

            _ = TrackChangedAsync();
        }, DispatcherPriority.Background);
    }
}
