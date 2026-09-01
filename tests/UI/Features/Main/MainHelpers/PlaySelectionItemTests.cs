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

        var next = item.GetNextSubtitle(first.EndTime.TotalSeconds);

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

        var next = item.GetNextSubtitle(4.5);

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

        Assert.Same(second, item.GetNextSubtitle(playerPosition));

        Assert.False(item.ShouldSeekToCurrentStart(playerPosition));
    }

    [Fact]
    public void ShouldSeekToCurrentStart_WhenTimerLandsBeforeNextSubtitle_SeeksForward()
    {
        var first = MakeSubtitle(1, 2);
        var second = MakeSubtitle(3, 4);
        var item = new PlaySelectionItem([first, second], first.EndTime, false);
        const double playerPosition = 2.5;

        Assert.Same(second, item.GetNextSubtitle(playerPosition));

        Assert.True(item.ShouldSeekToCurrentStart(playerPosition));
    }

    [Fact]
    public void ShouldSeekToCurrentStart_JoltThreeTimesOvershoot_PreservesMonotonicPosition()
    {
        var first = MakeSubtitle(1, 3);
        var second = MakeSubtitle(5, 7.5);
        var third = MakeSubtitle(9, 12);
        var item = new PlaySelectionItem([first, second, third], first.EndTime, true);
        const double playerPosition = 5.08;

        var next = item.GetNextSubtitle(playerPosition);
        var commandedPosition = item.ShouldSeekToCurrentStart(playerPosition)
            ? next!.StartTime.TotalSeconds
            : playerPosition;

        Assert.Same(second, next);
        Assert.True(commandedPosition >= playerPosition);
    }

    [Fact]
    public void GetNextSubtitle_AfterLastSubtitle_LoopsToFirst()
    {
        var first = MakeSubtitle(1, 2);
        var second = MakeSubtitle(3, 4);
        var item = new PlaySelectionItem([first, second], first.EndTime, true);

        Assert.Same(second, item.GetNextSubtitle(first.EndTime.TotalSeconds));

        var next = item.GetNextSubtitle(second.EndTime.TotalSeconds);

        Assert.Same(first, next);
        Assert.Equal(0, item.Index);
        Assert.Equal(first.EndTime.TotalSeconds, item.EndSeconds);
        Assert.True(item.ShouldSeekToCurrentStart(second.EndTime.TotalSeconds));
    }

    private static SubtitleLineViewModel MakeSubtitle(double startSeconds, double endSeconds) =>
        new()
        {
            StartTime = TimeSpan.FromSeconds(startSeconds),
            EndTime = TimeSpan.FromSeconds(endSeconds),
        };
}
