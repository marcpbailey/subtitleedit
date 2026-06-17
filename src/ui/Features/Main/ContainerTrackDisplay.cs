using CommunityToolkit.Mvvm.ComponentModel;
using Nikse.SubtitleEdit.Containers;

namespace Nikse.SubtitleEdit.Features.Main;

/// <summary>Kind of a toolbar track-selector entry.</summary>
public enum ContainerTrackDisplayKind
{
    /// <summary>A real subtitle track.</summary>
    Track,

    /// <summary>The "New track…" shortcut (opens the Track Picker in its New action).</summary>
    NewTrack,

    /// <summary>The "Edit tracks…" shortcut (opens the Track Picker for delete / metadata).</summary>
    EditTracks,
}

/// <summary>
/// FCCD: a toolbar-selector item wrapping a container <see cref="ContainerTrackInfo"/> or a
/// sentinel shortcut. <see cref="Label"/> is observable so the per-track dirty indicator (the
/// leading "*" from <see cref="ContainerTrackInfo.ToString"/>) updates live when a track is
/// edited, switched, or saved.
/// </summary>
public sealed partial class ContainerTrackDisplay : ObservableObject
{
    /// <summary>The wrapped track, or <c>null</c> for a sentinel entry.</summary>
    public ContainerTrackInfo? Track { get; }

    public ContainerTrackDisplayKind Kind { get; }

    public bool IsSentinel => Kind != ContainerTrackDisplayKind.Track;

    [ObservableProperty] private string _label;

    public ContainerTrackDisplay(ContainerTrackInfo track)
    {
        Track = track;
        Kind = ContainerTrackDisplayKind.Track;
        _label = track.ToString();
    }

    private ContainerTrackDisplay(ContainerTrackDisplayKind kind, string label)
    {
        Track = null;
        Kind = kind;
        _label = label;
    }

    /// <summary>Re-reads the label from the wrapped track (refreshes the dirty "*").</summary>
    public void Refresh()
    {
        if (Track != null)
        {
            Label = Track.ToString();
        }
    }

    public static ContainerTrackDisplay NewTrackEntry(string label) => new(ContainerTrackDisplayKind.NewTrack, label);

    public static ContainerTrackDisplay EditTracksEntry(string label) => new(ContainerTrackDisplayKind.EditTracks, label);

    public override string ToString() => Label;
}
