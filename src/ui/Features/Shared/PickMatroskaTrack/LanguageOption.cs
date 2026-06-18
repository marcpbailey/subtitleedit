using System;
using System.Collections.Generic;
using System.Linq;
using Nikse.SubtitleEdit.Core.Common;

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

    /// <summary>
    /// The "code - name" options used by the Track Picker and the Containers settings: ISO 639-2 plus a
    /// few common subtitle codes not in the ISO list (zxx/und/mul/mis), deduped by code, sorted by code.
    /// </summary>
    public static List<LanguageOption> BuildList()
    {
        return Iso639Dash2LanguageCode.List
            .Where(l => !string.IsNullOrEmpty(l.ThreeLetterCode))
            .Select(l => new LanguageOption(l.ThreeLetterCode, l.EnglishName))
            .Concat(new[]
            {
                new LanguageOption("zxx", "No linguistic content"),
                new LanguageOption("und", "Undetermined"),
                new LanguageOption("mul", "Multiple languages"),
                new LanguageOption("mis", "Uncoded"),
            })
            .GroupBy(o => o.Code)
            .Select(g => g.First())
            .OrderBy(o => o.Code, StringComparer.Ordinal)
            .ToList();
    }
}
