using System.Collections.Generic;
using Nikse.SubtitleEdit.Features.Main.MainHelpers;
using Xunit;

namespace Test.UI.Features.Main.MainHelpers;

public class RepeatPlaybackPlayheadMonitorTests
{
    private const long Frequency = 1000;

    [Fact]
    public void NormalPlaybackAndForwardGapSeekAreSilent()
    {
        var messages = new List<string>();
        var monitor = new RepeatPlaybackPlayheadMonitor(messages.Add);

        monitor.Observe(1.000, true, 1, 25, 0, Frequency, false);
        monitor.Observe(1.040, true, 1, 25, 40, Frequency, false);
        monitor.BeginSeek(3.020, 5.000, 1, 25, 100, false);
        monitor.Observe(5.000, true, 1, 25, 140, Frequency, true);
        monitor.Observe(5.040, true, 1, 25, 180, Frequency, false);

        Assert.Empty(messages);
    }

    [Fact]
    public void NormalLoopWrapIsSilent()
    {
        var messages = new List<string>();
        var monitor = new RepeatPlaybackPlayheadMonitor(messages.Add);

        monitor.BeginSeek(12.020, 1.000, 1, 25, 0, true);
        monitor.Observe(1.000, true, 1, 25, 40, Frequency, true);
        monitor.Observe(1.040, true, 1, 25, 80, Frequency, false);

        Assert.Empty(messages);
    }

    [Fact]
    public void UnexpectedReverseDeltaIsLoggedOnce()
    {
        var messages = new List<string>();
        var monitor = new RepeatPlaybackPlayheadMonitor(messages.Add);

        monitor.Observe(5.000, true, 1, 25, 0, Frequency, false);
        monitor.Observe(5.040, true, 1, 25, 40, Frequency, false);
        monitor.Observe(4.800, true, 1, 25, 80, Frequency, false);

        var message = Assert.Single(messages);
        Assert.Contains("anomaly=reverse-delta", message);
        Assert.Contains("observed_delta=-0.240", message);
    }

    [Fact]
    public void SeekLandingMismatchIncludesExpectedAndObservedDeltas()
    {
        var messages = new List<string>();
        var monitor = new RepeatPlaybackPlayheadMonitor(messages.Add);

        monitor.BeginSeek(3.000, 5.000, 1, 25, 0, false);
        monitor.Observe(4.500, true, 1, 25, 120, Frequency, true);

        var message = Assert.Single(messages);
        Assert.Contains("anomaly=seek-mismatch", message);
        Assert.Contains("expected_delta=2.000", message);
        Assert.Contains("observed_delta=1.500", message);
    }

    [Fact]
    public void BackwardSeekThatIsNotALoopWrapIsLoggedImmediately()
    {
        var messages = new List<string>();
        var monitor = new RepeatPlaybackPlayheadMonitor(messages.Add);

        monitor.BeginSeek(5.240, 5.000, 1, 25, 0, false);

        var message = Assert.Single(messages);
        Assert.Contains("anomaly=unexpected-seek-direction", message);
        Assert.Contains("expected_delta=-0.240", message);
        Assert.Contains("loop_wrap=false", message);
    }

    [Fact]
    public void SeekStallIsLoggedOnceAndCanStillSettleNormally()
    {
        var messages = new List<string>();
        var monitor = new RepeatPlaybackPlayheadMonitor(messages.Add);

        monitor.BeginSeek(3.000, 5.000, 1, 25, 0, false);
        monitor.Observe(3.000, true, 1, 25, 120, Frequency, false);
        monitor.Observe(3.000, true, 1, 25, 180, Frequency, false);
        monitor.Observe(5.000, true, 1, 25, 220, Frequency, true);

        var message = Assert.Single(messages);
        Assert.Contains("anomaly=seek-stall", message);
        Assert.Contains("elapsed_ms=120", message);
    }

    [Fact]
    public void PlaybackStallThresholdAccountsForSpeed()
    {
        var messages = new List<string>();
        var monitor = new RepeatPlaybackPlayheadMonitor(messages.Add);

        monitor.Observe(6.000, true, 2, 25, 0, Frequency, false);
        monitor.Observe(6.000, true, 2, 25, 99, Frequency, false);
        Assert.Empty(messages);

        monitor.Observe(6.000, true, 2, 25, 100, Frequency, false);
        var message = Assert.Single(messages);
        Assert.Contains("anomaly=stall", message);
        Assert.Contains("speed=2", message);
    }
}
