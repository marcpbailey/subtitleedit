namespace Nikse.SubtitleEdit.Features.Shared.PickMatroskaTrack;

/// <summary>
/// A selectable language for the Track Picker's Language AutoCompleteBox. The dropdown shows
/// <see cref="Display"/> ("code - name"); the selected value (the box text) is just the
/// <see cref="Code"/> (via the AutoCompleteBox ValueMemberBinding).
/// </summary>
public sealed class LanguageOption
{
    public string Code { get; }
    public string Name { get; }
    public string Display => string.IsNullOrEmpty(Name) ? Code : $"{Code} - {Name}";

    public LanguageOption(string code, string name)
    {
        Code = code;
        Name = name;
    }

    public override string ToString() => Code;
}
