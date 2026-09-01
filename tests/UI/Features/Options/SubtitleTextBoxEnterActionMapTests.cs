using System;
using System.Collections.Generic;
using System.Linq;
using Nikse.SubtitleEdit.Features.Options.Settings;
using Nikse.SubtitleEdit.Logic.Config;
using Xunit;

namespace UITests.Features.Options;

public class SubtitleTextBoxEnterActionMapTests
{
    private static readonly Dictionary<SubtitleTextBoxEnterKeyActionType, Func<string>> ExpectedTexts = new()
    {
        [SubtitleTextBoxEnterKeyActionType.AddLineBreak] = () => Se.Language.Options.Settings.SubtitleTextBoxEnterActionAddLineBreak,
        [SubtitleTextBoxEnterKeyActionType.FocusGrid] = () => Se.Language.Options.Settings.SubtitleTextBoxEnterActionFocusGrid,
        [SubtitleTextBoxEnterKeyActionType.InsertNewCueBefore] = () => Se.Language.Options.Settings.SubtitleTextBoxEnterActionInsertNewCueBefore,
        [SubtitleTextBoxEnterKeyActionType.InsertNewCueAfter] = () => Se.Language.Options.Settings.SubtitleTextBoxEnterActionInsertNewCueAfter,
        [SubtitleTextBoxEnterKeyActionType.GoToNextLine] = () => Se.Language.Options.Settings.GridGoToNextLine,
    };

    [Fact]
    public void EveryActionHasAnExpectedText()
    {
        var missing = Enum.GetValues<SubtitleTextBoxEnterKeyActionType>()
            .Where(a => !ExpectedTexts.ContainsKey(a))
            .ToList();

        Assert.True(missing.Count == 0,
            "These editor Enter actions have no expected text: " + string.Join(", ", missing));
    }

    [Theory]
    [MemberData(nameof(AllActions))]
    public void ActionTextMapsBackToTheAction(SubtitleTextBoxEnterKeyActionType action)
    {
        var text = ExpectedTexts[action]();

        Assert.False(string.IsNullOrEmpty(text), $"{action} has no English text");
        Assert.Equal(action.ToString(), SettingsViewModel.MapToSelectedSubtitleTextBoxEnterAction(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("unknown action")]
    public void UnknownTextFallsBackToAddLineBreak(string? text)
    {
        Assert.Equal(
            SubtitleTextBoxEnterKeyActionType.AddLineBreak.ToString(),
            SettingsViewModel.MapToSelectedSubtitleTextBoxEnterAction(text!));
    }

    public static TheoryData<SubtitleTextBoxEnterKeyActionType> AllActions()
    {
        var data = new TheoryData<SubtitleTextBoxEnterKeyActionType>();
        foreach (var action in Enum.GetValues<SubtitleTextBoxEnterKeyActionType>())
        {
            data.Add(action);
        }

        return data;
    }
}
