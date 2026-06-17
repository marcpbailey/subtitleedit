using CommunityToolkit.Mvvm.ComponentModel;
using Nikse.SubtitleEdit.Containers;

namespace Nikse.SubtitleEdit.Features.Main;

/// <summary>
/// FCCD: a toolbar-selector item wrapping a container <see cref="ContainerTrackInfo"/>.
/// <see cref="Label"/> is observable so the per-track dirty indicator (the leading "*"
/// from <see cref="ContainerTrackInfo.ToString"/>) updates live when a track is edited,
/// switched, or saved. A sentinel item (<see cref="IsNewTrackEntry"/>, <see cref="Track"/>
/// null) renders the "New track…" shortcut that opens the Track Picker in its New action.
/// </summary>
public sealed partial class ContainerTrackDisplay : ObservableObject
{
    /// <summary>The wrapped track, or <c>null</c> for the "New track…" sentinel.</summary>
    public ContainerTrackInfo? Track { get; }

    /// <summary>True for the "New track…" shortcut entry (no backing track).</summary>
    public bool IsNewTrackEntry => Track == null;

    [ObservableProperty] private string _label;

    public ContainerTrackDisplay(ContainerTrackInfo track)
    {
        Track = track;
        _label = track.ToString();
    }

    private ContainerTrackDisplay(string label)
    {
        Track = null;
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

    public static ContainerTrackDisplay NewTrackEntry(string label) => new(label);

    public override string ToString() => Label;
}
