// MainViewModel.Container.cs — FCCD container-document wiring for the editor.
//
// The standalone subtitle path is untouched; everything here is additive and only runs
// when a container document (_containerDocument, declared in MainViewModel.cs) is open.
// The loaded editor Subtitle is a *view* onto the active track; per-track edits live in
// the document's working buffers and are flushed by a single atomic Save.

using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Nikse.SubtitleEdit.Containers;
using Nikse.SubtitleEdit.Core.Common;

namespace Nikse.SubtitleEdit.Features.Main;

public partial class MainViewModel
{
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

        if (display.Track == null || ReferenceEquals(display.Track, _activeContainerTrack))
        {
            return;
        }

        SyncActiveContainerTrackIfDirty();
        LoadContainerTrack(display.Track, closeVideo: false);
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
            }

            SelectedContainerTrack = ContainerTracks.FirstOrDefault(d => ReferenceEquals(d.Track, _activeContainerTrack));
            IsContainerTrackSelectorVisible = _containerDocument != null && current.Count > 1;
        }
        finally
        {
            _switchingContainerTrack = false;
        }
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
}
