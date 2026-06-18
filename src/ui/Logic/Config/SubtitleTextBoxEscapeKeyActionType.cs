namespace Nikse.SubtitleEdit.Logic.Config;

// What pressing Escape does WHILE EDITING a cue's text. Either way, focus returns to the subtitle
// list; "RevertText" additionally restores the cue's text to its value when the cue was entered.
public enum SubtitleTextBoxEscapeKeyActionType
{
    SaveText,
    RevertText,
}
