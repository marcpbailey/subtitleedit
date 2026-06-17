// MainViewModel.Container.cs — FCCD container-document wiring for the editor.
//
// The standalone subtitle path is untouched; everything here is additive and only runs
// when a container document (_containerDocument, declared in MainViewModel.cs) is open.
// The loaded editor Subtitle is a *view* onto the active track; per-track edits live in
// the document's working buffers and are flushed by a single atomic Save.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nikse.SubtitleEdit.Containers;
using Nikse.SubtitleEdit.Core.Common;
using Nikse.SubtitleEdit.Core.ContainerFormats.Matroska;
using Nikse.SubtitleEdit.Core.SubtitleFormats;
using Nikse.SubtitleEdit.Features.Shared;
using Nikse.SubtitleEdit.Features.Shared.PickMatroskaTrack;
using Nikse.SubtitleEdit.Logic;
using Nikse.SubtitleEdit.Logic.Config;

namespace Nikse.SubtitleEdit.Features.Main;

public partial class MainViewModel
{
    // Labels for the toolbar selector's shortcut entries.
    private const string NewTrackEntryLabel = "New track…";
    private const string EditTracksEntryLabel = "Edit tracks…";

    // The container subtitle track currently shown in the editor (the active view), or null
    // on the standalone path / when an image (OCR) track is the current view.
    private ContainerTrackInfo? _activeContainerTrack;

    // Re-entrancy guard while the toolbar track-selector list / selection is set programmatically.
    private bool _switchingContainerTrack;

    // Guard so the "New track…" shortcut cannot open two Track Pickers on the same document.
    private bool _openingTrackPicker;

    // True while ANY Track Picker (toolbar New/Edit, multi-track open, or New Container) is modally
    // open. Opening another document then — e.g. a macOS app-icon / Finder activation, which fires
    // regardless of in-app modality — must be deferred (defer-and-prompt) or refused: it would
    // otherwise dispose the container the picker still holds, crashing on its OK.
    private bool _trackPickerOpen;

    // The Track Picker view-model currently shown, so the host can dismiss it (CancelFromHost) when an
    // OS open arrives mid-picker; and the file whose open was deferred until that picker closes.
    private PickMatroskaTrackViewModel? _activePickerVm;
    private string? _pendingActivationOpen;

    // The container subtitle tracks an editor codec can actually handle (text tracks today).
    // Image/OCR tracks (PGS/DVBSUB/VOBSUB/TextST) are preserved through muxing but never edited
    // through the document, so they are excluded from the selector and the active-view path.
    private System.Collections.Generic.List<ContainerTrackInfo> EditableContainerTracks() =>
        _containerDocument == null
            ? new System.Collections.Generic.List<ContainerTrackInfo>()
            : _containerDocument.SubtitleTracks
                .Where(t => !t.IsDeleted && TrackCodecRegistry.Default.Find(t.CodecId) != null)
                .ToList();

    // Toolbar track selector. Visible only for an open container document with more than one
    // subtitle track. Items are ContainerTrackDisplay wrappers (observable label = dirty "*").
    [ObservableProperty] private ObservableCollection<ContainerTrackDisplay> _containerTracks = new();
    [ObservableProperty] private ContainerTrackDisplay? _selectedContainerTrack;
    [ObservableProperty] private bool _isContainerTrackSelectorVisible;

    // Generated hook (CommunityToolkit): the toolbar ComboBox two-way-binds its SelectedItem
    // here, so a user track switch routes through OnContainerTrackSelected.
    partial void OnSelectedContainerTrackChanged(ContainerTrackDisplay? value)
    {
        OnContainerTrackSelected(value);
    }

    // FCCD: doc-type-aware toolbar tooltips. Bound by InitToolbar and recomputed when the open
    // document switches between a video container and a subtitle (track) document.
    [ObservableProperty] private string? _tooltipFileNew;
    [ObservableProperty] private string? _tooltipFileNewContainer;
    [ObservableProperty] private string? _tooltipFileOpen;
    [ObservableProperty] private string? _tooltipVideoOpen;
    [ObservableProperty] private string? _tooltipFileSave;
    [ObservableProperty] private string? _tooltipFileSaveAs;

    // The toolbar's resolved shortcut list, captured at build time for tooltip recomputation; and the
    // doc-type the title/tooltips last reflected (null = not yet computed, forces the first refresh).
    private List<ShortCut>? _toolbarShortcuts;
    private bool? _lastDocWasContainer;

    /// <summary>Captures the toolbar shortcut list and computes the initial (track-variant) tooltips.</summary>
    internal void InitToolbarTooltips(List<ShortCut> shortcuts)
    {
        _toolbarShortcuts = shortcuts;
        UpdateToolbarTooltips();
    }

    // True when a video container (not a standalone subtitle) is the active document.
    private bool IsContainerDocumentActive => _containerDocument != null && _activeContainerTrack != null;

    /// <summary>Recomputes the doc-type-aware toolbar tooltips for the current document type.</summary>
    private void UpdateToolbarTooltips()
    {
        if (_toolbarShortcuts == null)
        {
            return;
        }

        var isContainer = IsContainerDocumentActive;
        string Tip(string text, string commandName) => UiUtil.MakeToolTip(text, _toolbarShortcuts, commandName) ?? text;

        TooltipFileNew = Tip(isContainer ? "New subtitle document" : "New subtitle file", nameof(CommandFileNewCommand));
        TooltipFileNewContainer = Tip("New video container", nameof(CommandFileNewContainerCommand));
        TooltipFileOpen = Tip("Open subtitle document or video container…", nameof(CommandFileOpenCommand));
        TooltipVideoOpen = Tip(isContainer ? "Add video to this container…" : "Open a companion video…", nameof(CommandVideoOpenCommand));
        TooltipFileSave = Tip(isContainer ? "Save video container" : "Save subtitle document", nameof(CommandFileSaveCommand));
        TooltipFileSaveAs = Tip(isContainer ? "Save video container as…" : "Save subtitle document as…", nameof(CommandFileSaveAsCommand));
    }

    /// <summary>
    /// Loads <paramref name="track"/> as the active editor view via the container document
    /// (lazy parse / per-track buffer), reusing SE's existing editor-population path. Sets a
    /// clean dirty baseline for the track and refreshes the toolbar selector.
    /// </summary>
    private void LoadContainerTrack(ContainerTrackInfo track, bool closeVideo)
    {
        // Only codec-handled (text) tracks become the editor view; image/OCR tracks are never
        // loaded through the document (they would parse to empty and a Save would corrupt them).
        if (_containerDocument == null || TrackCodecRegistry.Default.Find(track.CodecId) == null)
        {
            return;
        }

        var (subtitle, format) = _containerDocument.OpenTrack(track);

        if (closeVideo)
        {
            VideoCloseFile();
        }

        ResetSubtitle(format);
        // Editor edits a copy; the document's per-track buffer stays an independent snapshot
        // (ResetSubtitle on a later switch clears _subtitle.Paragraphs).
        _subtitle = new Subtitle(subtitle);
        _subtitle.Renumber();
        ReplaceSubtitles(_subtitle.Paragraphs.Select(p => new SubtitleLineViewModel(p, SelectedSubtitleFormat)));
        _activeContainerTrack = track;
        _subtitleFileName = string.IsNullOrEmpty(_containerDocument.FilePath)
            ? "Untitled"
            : Path.GetFileNameWithoutExtension(_containerDocument.FilePath);
        _converted = true;

        EnsureContainerTrackSelector();

        // Refresh the doc-type toolbar tooltips immediately (a container track is now active) instead
        // of waiting up to 400 ms for the slow-timer backstop in UpdateTitleStatus.
        _lastDocWasContainer = IsContainerDocumentActive;
        UpdateToolbarTooltips();

        // Clean baseline so HasChanges()/dirty detection reflects edits made *after* this load.
        // _subtitleFileName is already final, so the hash is stable across the session.
        _changeSubtitleHash = GetFastHash();
    }

    /// <summary>
    /// Track switch from the toolbar selector: sync the outgoing track's edits into its buffer,
    /// then load the chosen track. Switching keeps the video/waveform open.
    /// </summary>
    internal void OnContainerTrackSelected(ContainerTrackDisplay? display)
    {
        if (_switchingContainerTrack || display == null || _containerDocument == null)
        {
            return;
        }

        if (display.IsSentinel)
        {
            // "New track…" / "Edit tracks…": restore the visible selection to the active track,
            // then open the Track Picker (New mode auto-triggers its New action). Guard against
            // double-open.
            var openInNew = display.Kind == ContainerTrackDisplayKind.NewTrack;
            // Snap the visible selection back to the active track. Re-assigning SelectedItem
            // synchronously inside this SelectionChanged callback is ignored by the ComboBox — the
            // sentinel label would stick, and re-picking the same sentinel fires no change so the
            // picker would not reopen — so defer it one UI tick.
            Dispatcher.UIThread.Post(EnsureContainerTrackSelector);
            if (_openingTrackPicker)
            {
                return;
            }

            Dispatcher.UIThread.Post(async void () =>
            {
                try
                {
                    await OpenTrackPicker(openInNew);
                }
                catch (Exception ex)
                {
                    Se.LogError(ex);
                }
            });
            return;
        }

        if (display.Track == null || ReferenceEquals(display.Track, _activeContainerTrack))
        {
            return;
        }

        SyncActiveContainerTrackIfDirty();
        LoadContainerTrack(display.Track, closeVideo: false);
    }

    /// <summary>
    /// Opens the Track Picker on the current container (the toolbar "New track…" / "Edit tracks…"
    /// shortcuts). When <paramref name="openInNewAction"/> is true the picker pre-triggers its New
    /// action. Re-opens the MKV read-only for the picker's existing-track preview; staged edits are
    /// reflected in the selector when it closes.
    /// </summary>
    private async Task OpenTrackPicker(bool openInNewAction)
    {
        if (_containerDocument == null)
        {
            return;
        }

        var path = _containerDocument.FilePath;
        var hasFile = File.Exists(path);

        _openingTrackPicker = true;
        _trackPickerOpen = true;
        // A not-yet-written New Container has no file to preview from — open the picker against the
        // in-memory document only (null MatroskaFile, no file tracks; the picker lists the document's
        // tracks in container mode). A saved container is opened read-only for its track preview.
        var matroska = hasFile ? new MatroskaFile(path) : null;
        try
        {
            var subtitleList = hasFile ? matroska!.GetTracks(true) : new List<MatroskaTrackInfo>();
            var fileName = hasFile ? path : "Untitled";
            var activeTrackNumber = _activeContainerTrack?.TrackNumber;
            var result = await ShowDialogAsync<PickMatroskaTrackWindow, PickMatroskaTrackViewModel>(
                vm => { _activePickerVm = vm; vm.Initialize(matroska, subtitleList, fileName, _containerDocument, openInNewAction, activeTrackNumber); });

            // Defensive: the _trackPickerOpen guard now prevents a concurrent open from disposing the
            // document while this picker was modal, but a null check here costs nothing.
            if (_containerDocument == null)
            {
                return;
            }

            if (result.OkPressed && result.SelectedMatroskaTrack != null)
            {
                var track = _containerDocument.SubtitleTracks
                    .FirstOrDefault(t => t.TrackNumber == result.SelectedMatroskaTrack.TrackNumber);
                if (track != null)
                {
                    SyncActiveContainerTrackIfDirty();
                    LoadContainerTrack(track, closeVideo: false);
                }
            }

            // If the active track was deleted in the picker, fall back to a valid one.
            EnsureActiveContainerTrackLoaded();
            EnsureContainerTrackSelector();
        }
        finally
        {
            matroska?.Dispose();
            _openingTrackPicker = false;
            ClearTrackPickerOpen();
        }
    }

    /// <summary>
    /// Clears the "track picker open" state when a picker closes, and runs any open that was deferred
    /// while it was modal (the defer-and-prompt path for an OS activation arriving mid-picker).
    /// </summary>
    private void ClearTrackPickerOpen()
    {
        _trackPickerOpen = false;
        _activePickerVm = null;

        var pending = _pendingActivationOpen;
        _pendingActivationOpen = null;
        if (string.IsNullOrEmpty(pending))
        {
            return;
        }

        // The picker has fully closed; now run the deferred open (has-changes gate + load) on a fresh
        // UI tick, so it no longer sees _trackPickerOpen.
        Dispatcher.UIThread.Post(async void () =>
        {
            try
            {
                await OpenFileFromActivation(pending);
            }
            catch (Exception ex)
            {
                Se.LogError(ex);
            }
        });
    }

    /// <summary>
    /// Ensures the active editor view points at a still-present editable track. If the active
    /// track was deleted (e.g. via the Picker), loads the first remaining editable track so the
    /// editor and selector never reference a removed track.
    /// </summary>
    private void EnsureActiveContainerTrackLoaded()
    {
        if (_containerDocument == null)
        {
            return;
        }

        var editable = EditableContainerTracks();
        if (_activeContainerTrack != null && !_activeContainerTrack.IsDeleted && editable.Contains(_activeContainerTrack))
        {
            return;
        }

        var first = editable.FirstOrDefault();
        if (first != null)
        {
            LoadContainerTrack(first, closeVideo: false);
        }
    }

    /// <summary>
    /// If the active track's editor content differs from its load/save baseline, sync it back
    /// into the document's per-track working buffer (marking the track dirty). No-op otherwise.
    /// </summary>
    private void SyncActiveContainerTrackIfDirty()
    {
        if (_containerDocument == null || _activeContainerTrack == null || IsEmpty)
        {
            return;
        }

        if (_activeContainerTrack.IsDeleted)
        {
            return; // never write editor content back into a track staged for deletion
        }

        if (_changeSubtitleHash == GetFastHash())
        {
            return; // unedited since it was opened
        }

        // Independent snapshot: the buffer must survive ResetSubtitle clearing _subtitle.
        var snapshot = new Subtitle(GetUpdateSubtitle());
        _containerDocument.SyncTrackBuffer(_activeContainerTrack, snapshot, SelectedSubtitleFormat);
    }

    /// <summary>
    /// (Re)builds the toolbar selector to match the document's current subtitle-track set,
    /// or just refreshes the per-track dirty labels when the set is unchanged. Sets the
    /// selected item to the active track and the selector's visibility.
    /// </summary>
    private void EnsureContainerTrackSelector()
    {
        _switchingContainerTrack = true;
        try
        {
            // Only editable (codec-handled text) tracks appear in the selector; image/OCR tracks
            // are preserved through muxing but not switchable here.
            var current = EditableContainerTracks();

            // Rebuild the items only when the track SET actually changed (add / delete / reorder).
            // When it is unchanged, keep the existing ContainerTrackDisplay items and just refresh
            // their dirty "*" labels in place. Rebuilding + re-selecting is what blanked the closed
            // combo's shown value: the old null-then-set hack left the selection null whenever the
            // active track was not in the freshly-rebuilt set.
            if (ContainerTrackSetChanged(current))
            {
                ContainerTracks.Clear();
                foreach (var t in current)
                {
                    ContainerTracks.Add(new ContainerTrackDisplay(t));
                }

                // Shortcut entries: "New track…" (opens the Picker in New) and "Edit tracks…"
                // (opens the Picker to delete / edit metadata).
                if (_containerDocument != null)
                {
                    ContainerTracks.Add(ContainerTrackDisplay.NewTrackEntry(NewTrackEntryLabel));
                    ContainerTracks.Add(ContainerTrackDisplay.EditTracksEntry(EditTracksEntryLabel));
                }
            }
            else
            {
                // Same set: refresh each per-track dirty "*" in place. The label is observable, so
                // the closed combo updates via its DisplayMemberBinding without disturbing selection.
                foreach (var d in ContainerTracks)
                {
                    d.Refresh();
                }
            }

            // Select the active track's display. Never leave the selection null — a null selected
            // item shows blank in the closed combo — so fall back to the first real (non-sentinel)
            // track when the active one is absent (e.g. just deleted).
            var activeDisplay = ContainerTracks.FirstOrDefault(d => ReferenceEquals(d.Track, _activeContainerTrack))
                                ?? ContainerTracks.FirstOrDefault(d => !d.IsSentinel);
            if (!ReferenceEquals(SelectedContainerTrack, activeDisplay))
            {
                SelectedContainerTrack = activeDisplay;
            }

            // Visible whenever a container is open (even single-track) so there is always a path to
            // the Track Picker (New / Edit tracks).
            IsContainerTrackSelectorVisible = _containerDocument != null;
        }
        finally
        {
            _switchingContainerTrack = false;
        }
    }

    // True when the toolbar selector's current real-track items no longer match (by reference and
    // order) the given editable-track set — i.e. a rebuild is needed rather than a label refresh.
    private bool ContainerTrackSetChanged(System.Collections.Generic.List<ContainerTrackInfo> current)
    {
        var existing = ContainerTracks.Where(d => !d.IsSentinel).Select(d => d.Track).ToList();
        if (existing.Count != current.Count)
        {
            return true;
        }

        for (var i = 0; i < current.Count; i++)
        {
            if (!ReferenceEquals(existing[i], current[i]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Live dirty-marker refresh for the *active* container track, driven from the same signal that
    /// updates the window-title "*" (<see cref="UpdateTitleStatus"/>, the 400 ms slow timer). It makes
    /// the toolbar selector's "*" — and, on its next open, the Track Picker's blue track number —
    /// appear as soon as the user edits a cue, without switching tracks or saving.
    /// Only ever SETS dirty, never clears: a track edited then switched-away keeps its buffered edits
    /// and must stay dirty; clearing happens on Save when the document commits its staged ops.
    /// No-op on the standalone path (no active container track).
    /// </summary>
    private void RefreshActiveContainerTrackDirty()
    {
        if (_containerDocument == null || _activeContainerTrack == null || _activeContainerTrack.IsDirty)
        {
            return; // standalone path, or already marked dirty (label already shows "*")
        }

        if (IsEmpty || _changeSubtitleHash == GetFastHash())
        {
            return; // unedited since this track was loaded / saved
        }

        _activeContainerTrack.IsDirty = true;

        // Refresh ONLY the active item's label in place — no rebuild, no SelectedItem reset (that is
        // the blank-selection bug). The label is observable, so the closed combo updates via binding.
        ContainerTracks.FirstOrDefault(d => ReferenceEquals(d.Track, _activeContainerTrack))?.Refresh();
    }

    /// <summary>
    /// FCCD Save (Cmd+S) for an open container: fold the active view's edits into its working
    /// buffer, then remux the union of dirty / added / deleted tracks back into the same .mkv
    /// in one atomic ffmpeg pass (temp file + rename), preserving subtitle stream order and
    /// per-track language/title. The standalone single-file Save path is unchanged.
    /// </summary>
    private async Task<bool> SaveContainerDocument()
    {
        if (_containerDocument == null)
        {
            return false;
        }

        // An untitled (File>New Container) document has no path yet — the first Save chooses one.
        if (string.IsNullOrEmpty(_containerDocument.FilePath))
        {
            return await SaveContainerAs();
        }

        SyncActiveContainerTrackIfDirty();

        if (!_containerDocument.IsDirty)
        {
            ShowStatus(Se.Language.Main.NothingToSave);
            return true;
        }

        var savePath = _containerDocument.FilePath;
        bool ok;
        try
        {
            ok = await _containerDocument.SaveAsync();
        }
        catch (Exception ex)
        {
            Se.LogError(ex);
            await ShowContainerSaveError(savePath, ex.Message);
            return false;
        }

        if (!ok)
        {
            await ShowContainerSaveError(savePath, _containerDocument.LastError ?? "ffmpeg remux failed");
            return false;
        }

        // Saved: the document cleared its dirty/staged state. Re-baseline the editor and refresh
        // the per-track dirty markers in the toolbar selector.
        _changeSubtitleHash = GetFastHash();
        EnsureContainerTrackSelector();
        ShowStatus(string.Format(Se.Language.General.SavedChangesToX, savePath));
        return true;
    }

    // Shows a save/remux failure with the ffmpeg detail (trimmed) for diagnosis.
    private async Task ShowContainerSaveError(string path, string? detail)
    {
        var d = string.IsNullOrWhiteSpace(detail) ? "unknown error" : detail.Trim();
        if (d.Length > 600)
        {
            d = d.Substring(d.Length - 600);
        }

        await MessageBox.Show(Window!, Se.Language.General.Error,
            string.Format(Se.Language.General.CouldNotSaveFileXErrorY, path, d),
            MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    /// <summary>
    /// FCCD Save As for an open container: write the whole container (all tracks + pending edits)
    /// to a new .mkv, then switch to editing that new file (standard Save As). The original file on
    /// disk is left untouched. This is NOT a single-track export (that lives in the Track Picker).
    /// </summary>
    private async Task<bool> SaveContainerAs()
    {
        if (_containerDocument == null)
        {
            return false;
        }

        var suggested = string.IsNullOrEmpty(_containerDocument.FilePath)
            ? "Untitled"
            : Path.GetFileNameWithoutExtension(_containerDocument.FilePath);
        var destination = await _fileHelper.PickSaveFile(
            Window!,
            new[] { ("Matroska", ".mkv") },
            suggested,
            Se.Language.General.SaveFileAsTitle);
        _shortcutManager.ClearKeys();
        if (string.IsNullOrEmpty(destination))
        {
            return false;
        }

        if (!destination.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase))
        {
            destination += ".mkv";
        }

        // For a new/untitled container with no base media yet, mux in the currently-open video
        // (e.g. one opened from the toolbar after declining a base at New Container time). No-op
        // for an already-written container.
        if (!string.IsNullOrEmpty(_videoFileName) && File.Exists(_videoFileName))
        {
            _containerDocument.SetSourceMedia(_videoFileName);
        }

        // Fold the active view's edits in so the new container includes them.
        SyncActiveContainerTrackIfDirty();

        bool ok;
        try
        {
            ok = await _containerDocument.SaveAsAsync(destination);
        }
        catch (Exception ex)
        {
            Se.LogError(ex);
            await ShowContainerSaveError(destination, ex.Message);
            return false;
        }

        if (!ok)
        {
            await ShowContainerSaveError(destination, _containerDocument.LastError ?? "ffmpeg remux failed");
            return false;
        }

        // Standard Save As: the new file becomes the open document (the original on disk is
        // untouched). Switch to it, keeping the active track if it still exists.
        var activeTrackNumber = _activeContainerTrack?.TrackNumber;
        DisposeContainerDocument();
        try
        {
            _containerDocument = ContainerFormatRegistry.Default.Open(destination, _ffmpegPathProvider, TrackCodecRegistry.Default);
        }
        catch (Exception ex)
        {
            Se.LogError(ex);
            _containerDocument = null;
        }

        var track = _containerDocument?.SubtitleTracks.FirstOrDefault(t => t.TrackNumber == activeTrackNumber)
                    ?? EditableContainerTracks().FirstOrDefault();
        if (track != null)
        {
            LoadContainerTrack(track, closeVideo: false);
        }

        ShowStatus(string.Format(Se.Language.General.SavedChangesToX, destination));
        return true;
    }

    /// <summary>Clears all container/track UI state. Called when the container is disposed.</summary>
    private void ClearContainerTrackSelector()
    {
        _switchingContainerTrack = true;
        try
        {
            _activeContainerTrack = null;
            ContainerTracks.Clear();
            SelectedContainerTrack = null;
            IsContainerTrackSelectorVisible = false;
        }
        finally
        {
            _switchingContainerTrack = false;
        }
    }

    /// <summary>
    /// File&gt;New Container (Option+Cmd+N): create a new MKV container. Choose a destination, then
    /// open the Track Picker (OK disabled until at least one track) to define the initial track(s).
    /// Confirming writes a valid container; cancelling — or adding no track — leaves no file behind
    /// (a zero-track MKV is invalid). Distinct from File&gt;New, which creates a standalone document.
    /// </summary>
    [RelayCommand]
    private async Task CommandFileNewContainer()
    {
        if (Window == null)
        {
            return;
        }

        var doContinue = await HasChangesContinue();
        if (!doContinue)
        {
            return;
        }

        // No up-front save dialog: a new container is an UNTITLED in-memory document, exactly like
        // File>New. The destination is chosen on the first Save (Save As). (The old fork showed the
        // dialog here only because it had to write immediately; FCCD defers the write.)

        // A new container has NO association with the currently-open document. Offer to add a base
        // video (don't inherit the old one); a subtitle-only MKV is allowed if declined.
        string? sourceMedia = null;
        var answer = await MessageBox.Show(Window, "New container",
            "Add a video file as the base for the new container?",
            MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (answer == MessageBoxResult.Cancel)
        {
            return;
        }

        // The user committed to a new container (Yes or No) — fully detach the old document and close
        // its video NOW, BEFORE the base-video picker, so the old movie doesn't keep playing behind it.
        AddToRecentFiles(true);
        ResetSubtitle();
        DisposeContainerDocument();
        VideoCloseFile();

        if (answer == MessageBoxResult.Yes)
        {
            var video = await _fileHelper.PickOpenVideoFile(Window, Se.Language.General.OpenVideoFileTitle);
            if (!string.IsNullOrEmpty(video))
            {
                sourceMedia = video;
            }
        }

        // Untitled (no path yet); the path is chosen on the first Save.
        _containerDocument = MkvContainerDocument.CreateNew(null, sourceMedia, _ffmpegPathProvider, TrackCodecRegistry.Default);

        if (Se.Settings.Containers.SkipTrackPicker)
        {
            // Skip the picker: seed a single WebVTT track (language "eng", name "Track 1"), mirroring
            // the picker's New action for an empty container. Default is optional, so the track is NOT
            // marked default. The track starts empty; the file is written on the first Save.
            var newTrack = new ContainerTrackInfo(1, 0, "eng", "Track 1", "S_TEXT/WEBVTT");
            var emptyContent = new Subtitle();
            var webvtt = new WebVTT();
            _containerDocument.StageAdd(newTrack, emptyContent, webvtt);
            _containerDocument.SyncTrackBuffer(newTrack, emptyContent, webvtt);
        }
        else
        {
            // Build the first track(s) via the picker; OK stays disabled until at least one exists.
            _trackPickerOpen = true;
            bool okPressed;
            try
            {
                var result = await ShowDialogAsync<PickMatroskaTrackWindow, PickMatroskaTrackViewModel>(
                    vm => { _activePickerVm = vm; vm.Initialize(null, new List<MatroskaTrackInfo>(), "Untitled", _containerDocument, openInNewAction: true); });
                okPressed = result.OkPressed;
            }
            finally
            {
                ClearTrackPickerOpen();
            }

            var hasTrack = _containerDocument.SubtitleTracks.Count(t => !t.IsDeleted) > 0;
            if (!okPressed || !hasTrack)
            {
                // Aborted or empty: discard and leave nothing behind (nothing was written).
                DisposeContainerDocument();
                return;
            }
        }

        // Do NOT write the file yet. The new track starts empty, and ffmpeg cannot mux an empty
        // subtitle stream; like any "New" document, the file is written on the first Save once the
        // user has added cues. Load the (blank) track for editing; the document is dirty until then.
        var firstTrack = EditableContainerTracks().FirstOrDefault()
                         ?? _containerDocument.SubtitleTracks.FirstOrDefault(t => !t.IsDeleted);
        if (firstTrack != null)
        {
            LoadContainerTrack(firstTrack, closeVideo: false);
            SelectAndScrollToRow(0);
        }

        // Render the chosen base video (it was used as the mux source). Best-effort.
        if (!string.IsNullOrEmpty(sourceMedia))
        {
            try
            {
                await VideoOpenFile(sourceMedia);
            }
            catch (Exception ex)
            {
                Se.LogError(ex);
            }
        }

        AddToRecentFiles(false);
        ShowStatus("New container created — add subtitles, then Save.");
    }
}
