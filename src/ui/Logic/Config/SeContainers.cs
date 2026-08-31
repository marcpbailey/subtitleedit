namespace Nikse.SubtitleEdit.Logic.Config;

/// <summary>
/// FCCD: preferences for first-class container documents (MKV today). Grouped on its own so
/// further container preferences can be added without disturbing unrelated settings.
/// </summary>
public class SeContainers
{
    /// <summary>
    /// When true, opening a container document whose subtitle tracks have exactly one default
    /// track opens that track directly and skips the Track Picker. Defaults to false (always
    /// show the picker).
    /// </summary>
    public bool SkipTrackPicker { get; set; } = false;

    /// <summary>
    /// When true, leading whitespace reconstructed in Matroska WebVTT cue text is removed while
    /// loading the editor and Track Picker preview. Defaults to true to preserve current behavior.
    /// </summary>
    public bool TrimLeadingWebVttBlankLines { get; set; } = true;

    /// <summary>
    /// ISO 639-2 code applied to a newly created subtitle track (Track Picker → New). Defaults to "eng".
    /// </summary>
    public string DefaultLanguageForNewTracks { get; set; } = "eng";
}
