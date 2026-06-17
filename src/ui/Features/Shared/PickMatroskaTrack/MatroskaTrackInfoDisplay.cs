using CommunityToolkit.Mvvm.ComponentModel;
using Nikse.SubtitleEdit.Containers;
using Nikse.SubtitleEdit.Core.Common;
using Nikse.SubtitleEdit.Core.ContainerFormats.Matroska;
using Nikse.SubtitleEdit.Core.SubtitleFormats;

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

    // True only for the grid's currently-selected row. The Language combo is hit-testable only when
    // selected, so the first click selects the row (like the Name cell) and a second click edits it.
    [ObservableProperty] private bool _isSelectedRow;

    public MatroskaTrackInfo MatroskaTrackInfo { get; set; }

    // FCCD: the container-document track this row maps to (an existing track, or — for a row added
    // in this picker session — a not-yet-staged ContainerTrackInfo). Null for the legacy picker.
    public ContainerTrackInfo? ContainerTrack { get; set; }

    // Transient: set on a freshly-added row so its Name cell focuses itself when realized.
    public bool FocusName { get; set; }

    // Deferred staging: a row added in this session is not staged on the document until OK is
    // pressed. PendingSubtitle/PendingFormat carry the content to StageAdd at that point.
    public bool IsSessionNew { get; set; }
    public Subtitle? PendingSubtitle { get; set; }
    public SubtitleFormat? PendingFormat { get; set; }

    /// <summary>True when this row represents an added or otherwise dirty track (status/debug aid).</summary>
    public bool IsDirtyTrack =>
        IsSessionNew || (ContainerTrack?.IsDirty ?? false) || (ContainerTrack?.IsAdded ?? false);

    public MatroskaTrackInfoDisplay()
    {
        Codec = string.Empty;
        _language = string.Empty;
        _name = string.Empty;
        MatroskaTrackInfo = new MatroskaTrackInfo();
    }
}
