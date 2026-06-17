namespace Nikse.SubtitleEdit.Features.Shared.PickMatroskaTrack;

/// <summary>
/// A selectable language for the Track Picker's Language combo: the ISO 639-2 three-letter code
/// plus a human-readable display name (e.g. "English (eng)"). The combo's items are these, so a
/// language is picked from a list rather than typed — sidestepping the in-grid text-editor
/// instability the picker has a history of.
/// </summary>
public sealed class LanguageOption
{
    public string Code { get; }
    public string DisplayName { get; }

    public LanguageOption(string code, string displayName)
    {
        Code = code;
        DisplayName = displayName;
    }

    public override string ToString() => DisplayName;
}
