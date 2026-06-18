namespace Nikse.SubtitleEdit.Logic.Config;

// What pressing Enter does WHILE EDITING a cue's text (the reciprocal of
// SubtitleEnterKeyActionType, which governs Enter while the subtitle list is focused).
// Shift+Return always inserts a line break regardless of this setting.
public enum SubtitleTextBoxEnterKeyActionType
{
    AddLineBreak,
    FocusGrid,
    InsertNewCueBefore,
    InsertNewCueAfter,
    GoToNextLine,
}
