using CommunityToolkit.Mvvm.ComponentModel;
using Nikse.SubtitleEdit.Containers;
using Nikse.SubtitleEdit.Core.ContainerFormats.Matroska;

namespace Nikse.SubtitleEdit.Features.Shared.PickMatroskaTrack;

public partial class MatroskaTrackInfoDisplay : ObservableObject
{
    public int TrackNumber { get; set; }
    public bool IsDefault { get; set; }
    public bool IsForced { get; set; }
    public string Codec { get; set; }

    // Language/Name/IsDefaultTrack are observable so inline edits refresh the grid row in place.
    [ObservableProperty] private string _language;
    [ObservableProperty] private string _name;
    [ObservableProperty] private bool _isDefaultTrack;

    public MatroskaTrackInfo MatroskaTrackInfo { get; set; }

    // FCCD: the container-document track this row maps to (an existing or staged-added track),
    // or null for the legacy/no-container picker. Used to stage delete / edit-metadata.
    public ContainerTrackInfo? ContainerTrack { get; set; }

    // Transient: set on a freshly-added row so its Name cell focuses itself when realized.
    public bool FocusName { get; set; }

    public MatroskaTrackInfoDisplay()
    {
        Codec = string.Empty;
        _language = string.Empty;
        _name = string.Empty;
        MatroskaTrackInfo = new MatroskaTrackInfo();
    }
}
