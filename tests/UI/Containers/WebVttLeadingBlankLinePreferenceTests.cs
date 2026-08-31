using Nikse.SubtitleEdit.Containers;
using Nikse.SubtitleEdit.Logic.Config;

namespace UITests.Containers;

public class WebVttLeadingBlankLinePreferenceTests
{
    [Fact]
    public void PreferenceDefaultsToEnabled()
    {
        Assert.True(new SeContainers().TrimLeadingWebVttBlankLines);
    }

    [Theory]
    [InlineData("D_WEBVTT/SUBTITLES")]
    [InlineData("S_TEXT/WEBVTT")]
    public void EnabledTrimsLeadingWebVttWhitespace(string codecId)
    {
        using var scope = new SettingsScope("Containers.TrimLeadingWebVttBlankLines");
        Se.Settings.Containers.TrimLeadingWebVttBlankLines = true;

        var result = WebVttTrackCodec.ApplyLeadingBlankLinePreference("\r\n  Hello", codecId);

        Assert.Equal("Hello", result);
    }

    [Fact]
    public void DisabledPreservesLeadingWebVttWhitespace()
    {
        using var scope = new SettingsScope("Containers.TrimLeadingWebVttBlankLines");
        Se.Settings.Containers.TrimLeadingWebVttBlankLines = false;

        var result = WebVttTrackCodec.ApplyLeadingBlankLinePreference(
            "\r\n  Hello", "D_WEBVTT/SUBTITLES");

        Assert.Equal("\r\n  Hello", result);
    }

    [Theory]
    [InlineData("S_TEXT/UTF8")]
    [InlineData("S_TEXT/ASS")]
    public void EnabledDoesNotTrimOtherMatroskaTextFormats(string codecId)
    {
        using var scope = new SettingsScope("Containers.TrimLeadingWebVttBlankLines");
        Se.Settings.Containers.TrimLeadingWebVttBlankLines = true;

        var result = WebVttTrackCodec.ApplyLeadingBlankLinePreference("\r\n  Hello", codecId);

        Assert.Equal("\r\n  Hello", result);
    }
}
