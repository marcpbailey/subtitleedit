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
using Nikse.SubtitleEdit.Features.Shared;
using Nikse.SubtitleEdit.Features.Shared.PickMatroskaTrack;
using Nikse.SubtitleEdit.Logic.Config;

namespace Nikse.SubtitleEdit.Features.Main;

public partial class MainViewModel
{
    // Label for the toolbar selector's "New track…" shortcut entry.
    private const string NewTrackEntryLabel = "New track…";

    // The container subtitle track currently shown in the editor (the active view), or null
    // on the standalone path / when an image (OCR) track is the current view.
    private ContainerTrackInfo? _activeContainerTrack;

    // Re-entrancy guard while the toolbar track-selector list / selection is set programmatically.
    private bool _switchingContainerTrack;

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

    /// <summary>
    /// Loads <paramref name="track"/> as the active editor view via the container document
    /// (lazy parse / per-track buffer), reusing SE's existing editor-population path. Sets a
    /// clean dirty baseline for the track and refreshes the toolbar selector.
    /// </summary>
    private void LoadContainerTrack(ContainerTrackInfo track, bool closeVideo)
    {
        if (_containerDocument == null)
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
        _subtitleFileName = Path.GetFileNameWithoutExtension(_containerDocument.FilePath);
        _converted = true;

        EnsureContainerTrackSelector();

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

        if (display.IsNewTrackEntry)
        {
            // "New track…": restore the visible selection to the active track, then open the
            // Track Picker pre-triggered into its New action.
            EnsureContainerTrackSelector();
            Dispatcher.UIThread.Post(async void () =>
            {
                try
                {
                    await OpenTrackPickerForNew();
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
    /// Opens the Track Picker on the current container, pre-triggered into the New action (the
    /// toolbar "New track…" shortcut). Re-opens the MKV read-only for the picker's existing-track
    /// preview; staged adds are reflected in the selector when it closes.
    /// </summary>
    private async Task OpenTrackPickerForNew()
    {
        if (_containerDocument == null)
        {
            return;
        }

        var path = _containerDocument.FilePath;
        if (!File.Exists(path))
        {
            return; // a not-yet-written New Container is handled by its own flow
        }

        var matroska = new MatroskaFile(path);
        try
        {
            var subtitleList = matroska.GetTracks(true);
            var result = await ShowDialogAsync<PickMatroskaTrackWindow, PickMatroskaTrackViewModel>(
                vm => vm.Initialize(matroska, subtitleList, path, _containerDocument, openInNewAction: true));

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

            EnsureContainerTrackSelector();
        }
        finally
        {
            matroska.Dispose();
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
            var current = _containerDocument?.SubtitleTracks.Where(t => !t.IsDeleted).ToList()
                          ?? new System.Collections.Generic.List<ContainerTrackInfo>();
            var existing = ContainerTracks.Where(d => d.Track != null).Select(d => d.Track!).ToList();
            var sameSet = existing.Count == current.Count && existing.All(current.Contains);

            if (sameSet)
            {
                foreach (var d in ContainerTracks)
                {
                    d.Refresh();
                }
            }
            else
            {
                ContainerTracks.Clear();
                foreach (var t in current)
                {
                    ContainerTracks.Add(new ContainerTrackDisplay(t));
                }

                // "New track…" shortcut: opens the Track Picker in its New action.
                if (_containerDocument != null)
                {
                    ContainerTracks.Add(ContainerTrackDisplay.NewTrackEntry(NewTrackEntryLabel));
                }
            }

            SelectedContainerTrack = ContainerTracks.FirstOrDefault(d => ReferenceEquals(d.Track, _activeContainerTrack));
            IsContainerTrackSelectorVisible = _containerDocument != null && current.Count > 1;
        }
        finally
        {
            _switchingContainerTrack = false;
        }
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

        SyncActiveContainerTrackIfDirty();

        if (!_containerDocument.IsDirty)
        {
            ShowStatus(Se.Language.Main.NothingToSave);
            return true;
        }

        bool ok;
        try
        {
            ok = await _containerDocument.SaveAsync();
        }
        catch (Exception ex)
        {
            Se.LogError(ex);
            await MessageBox.Show(Window!, Se.Language.General.Error,
                string.Format(Se.Language.General.CouldNotSaveFileXErrorY, _containerDocument.FilePath, ex.Message),
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }

        if (!ok)
        {
            await MessageBox.Show(Window!, Se.Language.General.Error,
                string.Format(Se.Language.General.CouldNotSaveFileXErrorY, _containerDocument.FilePath, "ffmpeg remux failed"),
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }

        // Saved: the document cleared its dirty/staged state. Re-baseline the editor and refresh
        // the per-track dirty markers in the toolbar selector.
        _changeSubtitleHash = GetFastHash();
        EnsureContainerTrackSelector();
        ShowStatus(string.Format(Se.Language.General.SavedChangesToX, _containerDocument.FilePath));
        return true;
    }

    /// <summary>
    /// FCCD Save As for an open container: write the whole container (all tracks + pending
    /// edits) to a new .mkv. The original file is untouched and stays the open document. This
    /// is NOT a single-track export (that lives in the Track Picker).
    /// </summary>
    private async Task<bool> SaveContainerAs()
    {
        if (_containerDocument == null)
        {
            return false;
        }

        var suggested = Path.GetFileNameWithoutExtension(_containerDocument.FilePath);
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

        // Fold the active view's edits in so the new container includes them; the original
        // document keeps its pending edits (Save As does not commit them).
        SyncActiveContainerTrackIfDirty();

        bool ok;
        try
        {
            ok = await _containerDocument.SaveAsAsync(destination);
        }
        catch (Exception ex)
        {
            Se.LogError(ex);
            await MessageBox.Show(Window!, Se.Language.General.Error,
                string.Format(Se.Language.General.CouldNotSaveFileXErrorY, destination, ex.Message),
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }

        if (!ok)
        {
            await MessageBox.Show(Window!, Se.Language.General.Error,
                string.Format(Se.Language.General.CouldNotSaveFileXErrorY, destination, "ffmpeg remux failed"),
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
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

        var path = await _fileHelper.PickSaveFile(Window, new[] { ("Matroska", ".mkv") }, "New", "New container");
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        if (!path.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase))
        {
            path += ".mkv";
        }

        // Reset to a clean slate, then create the (not-yet-written) container document.
        AddToRecentFiles(true);
        ResetSubtitle();
        DisposeContainerDocument();
        VideoCloseFile();

        _containerDocument = MkvContainerDocument.CreateNew(path, _ffmpegPathProvider, TrackCodecRegistry.Default);

        // Build the first track(s) via the picker; OK stays disabled until at least one exists.
        var result = await ShowDialogAsync<PickMatroskaTrackWindow, PickMatroskaTrackViewModel>(
            vm => vm.Initialize(null, new List<MatroskaTrackInfo>(), path, _containerDocument, openInNewAction: true));

        var hasTrack = _containerDocument.SubtitleTracks.Count(t => !t.IsDeleted) > 0;
        if (!result.OkPressed || !hasTrack)
        {
            // Aborted or empty: discard and leave nothing behind.
            DisposeContainerDocument();
            TryDeleteFile(path);
            return;
        }

        bool saved;
        try
        {
            saved = await _containerDocument.SaveAsync();
        }
        catch (Exception ex)
        {
            Se.LogError(ex);
            saved = false;
        }

        if (!saved)
        {
            await MessageBox.Show(Window!, Se.Language.General.Error,
                string.Format(Se.Language.General.CouldNotSaveFileXErrorY, path, "ffmpeg mux failed"),
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            DisposeContainerDocument();
            TryDeleteFile(path);
            return;
        }

        // Load the first track as the active editor view.
        var firstTrack = _containerDocument.SubtitleTracks.FirstOrDefault(t => !t.IsDeleted);
        if (firstTrack != null)
        {
            _subtitleFileName = Path.GetFileNameWithoutExtension(path);
            LoadContainerTrack(firstTrack, closeVideo: false);
            SelectAndScrollToRow(0);
        }

        AddToRecentFiles(false);
        ShowStatus(string.Format(Se.Language.General.SavedChangesToX, path));
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // best effort — Cancel must leave nothing behind
        }
    }
}
