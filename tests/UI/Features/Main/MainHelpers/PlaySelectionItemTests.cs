using Nikse.SubtitleEdit.Core.Common;
using Nikse.SubtitleEdit.Core.SubtitleFormats;
using Nikse.SubtitleEdit.Features.Main;
using Nikse.SubtitleEdit.Features.Main.MainHelpers;

namespace UITests.Features.Main.MainHelpers;

public class PlaySelectionItemTests
{
    [Fact]
    public void GetNextSubtitle_AtCurrentEnd_AdvancesToNextSubtitle()
    {
        var first = MakeSubtitle(1, 2);
        var second = MakeSubtitle(3, 4);
        var item = new PlaySelectionItem([first, second], first.EndTime, true);

        var next = item.GetNextSubtitle(first.EndTime.TotalSeconds, out _);

        Assert.Same(second, next);
        Assert.Equal(1, item.Index);
        Assert.Equal(second.EndTime.TotalSeconds, item.EndSeconds);
    }

    [Fact]
    public void GetNextSubtitle_AfterCurrentEnd_SkipsSubtitlesAlreadyPassed()
    {
        var first = MakeSubtitle(1, 2);
        var second = MakeSubtitle(3, 4);
        var third = MakeSubtitle(5, 6);
        var item = new PlaySelectionItem([first, second, third], first.EndTime, false);

        var next = item.GetNextSubtitle(4.5, out _);

        Assert.Same(third, next);
        Assert.Equal(2, item.Index);
        Assert.Equal(third.EndTime.TotalSeconds, item.EndSeconds);
    }

    [Fact]
    public void ShouldSeekToCurrentStart_WhenTimerLandsInsideNextSubtitle_DoesNotSeekBackward()
    {
        var first = MakeSubtitle(1, 2);
        var second = MakeSubtitle(3, 4);
        var item = new PlaySelectionItem([first, second], first.EndTime, false);
        const double playerPosition = 3.5;

        Assert.Same(second, item.GetNextSubtitle(playerPosition, out var seekPosition));

        Assert.Null(seekPosition);
    }

    [Fact]
    public void ShouldSeekToCurrentStart_WhenTimerLandsBeforeNextSubtitle_SeeksForward()
    {
        var first = MakeSubtitle(1, 2);
        var second = MakeSubtitle(3, 4);
        var item = new PlaySelectionItem([first, second], first.EndTime, false);
        const double playerPosition = 2.5;

        Assert.Same(second, item.GetNextSubtitle(playerPosition, out var seekPosition));

        Assert.Equal(second.StartTime.TotalSeconds, seekPosition);
    }

    [Fact]
    public void ShouldSeekToCurrentStart_JoltThreeTimesOvershoot_PreservesMonotonicPosition()
    {
        var first = MakeSubtitle(1, 3);
        var second = MakeSubtitle(5, 7.5);
        var third = MakeSubtitle(9, 12);
        var item = new PlaySelectionItem([first, second, third], first.EndTime, true);
        const double playerPosition = 5.08;

        var next = item.GetNextSubtitle(playerPosition, out var seekPosition);
        var commandedPosition = seekPosition ?? playerPosition;

        Assert.Same(second, next);
        Assert.True(commandedPosition >= playerPosition);
    }

    [Fact]
    public void TimerStream_AtOneTimesWithLateCallbacks_NeverCommandsABackwardPosition()
    {
        var fixturePath = Path.Combine(AppContext.BaseDirectory, "Files", "repeat-selection-backstep.vtt");
        var subtitle = Subtitle.Parse(fixturePath);
        var format = new WebVTT();
        var cues = subtitle.Paragraphs.Select(p => new SubtitleLineViewModel(p, format)).ToList();
        var item = new PlaySelectionItem(cues, cues[0].EndTime, false);

        // The 201 ms intervals model two delayed 50 ms callbacks at 1x. Each delayed callback
        // lands 50 ms inside the next cue, whose 101 ms gap still takes the seek path.
        double[] callbackPositions = [1.95, 2.151, 2.201, 2.951, 3.151];
        foreach (var callbackPosition in callbackPositions)
        {
            var commandedPosition = callbackPosition;
            if (callbackPosition >= item.EndSeconds)
            {
                var next = item.GetNextSubtitle(callbackPosition, out var seekPosition);
                Assert.NotNull(next);
                commandedPosition = seekPosition ?? callbackPosition;
            }

            Assert.True(
                commandedPosition >= callbackPosition,
                $"Callback at {callbackPosition:F3}s commanded {commandedPosition:F3}s");
        }
    }

    [Fact]
    public void GetNextSubtitle_AfterLastSubtitle_LoopsToFirst()
    {
        var first = MakeSubtitle(1, 2);
        var second = MakeSubtitle(3, 4);
        var item = new PlaySelectionItem([first, second], first.EndTime, true);

        Assert.Same(second, item.GetNextSubtitle(first.EndTime.TotalSeconds, out _));

        var next = item.GetNextSubtitle(second.EndTime.TotalSeconds, out var seekPosition);

        Assert.Same(first, next);
        Assert.Equal(0, item.Index);
        Assert.Equal(first.EndTime.TotalSeconds, item.EndSeconds);
        Assert.Equal(first.StartTime.TotalSeconds, seekPosition);
    }

    private static SubtitleLineViewModel MakeSubtitle(double startSeconds, double endSeconds) =>
        new()
        {
            StartTime = TimeSpan.FromSeconds(startSeconds),
            EndTime = TimeSpan.FromSeconds(endSeconds),
        };
}
