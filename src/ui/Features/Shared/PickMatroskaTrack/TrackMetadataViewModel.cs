using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Nikse.SubtitleEdit.Features.Shared.PickMatroskaTrack;

/// <summary>
/// Small modal for entering / editing a container subtitle track's metadata (language + title).
/// Used by the Track Picker's New, Import and Edit-metadata actions.
/// </summary>
public partial class TrackMetadataViewModel : ObservableObject
{
    [ObservableProperty] private string _title;
    [ObservableProperty] private string _language;
    [ObservableProperty] private string _trackName;

    public Window? Window { get; set; }
    public bool OkPressed { get; private set; }

    public TrackMetadataViewModel()
    {
        _title = string.Empty;
        _language = string.Empty;
        _trackName = string.Empty;
    }

    public void Initialize(string windowTitle, string language, string trackName)
    {
        Title = windowTitle;
        Language = language ?? string.Empty;
        TrackName = trackName ?? string.Empty;
    }

    [RelayCommand]
    private void Ok()
    {
        OkPressed = true;
        Window?.Close();
    }

    [RelayCommand]
    private void Cancel()
    {
        Window?.Close();
    }
}
