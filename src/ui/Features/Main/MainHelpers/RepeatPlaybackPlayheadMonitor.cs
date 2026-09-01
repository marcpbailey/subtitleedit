using System;
using System.Globalization;

namespace Nikse.SubtitleEdit.Features.Main.MainHelpers;

public sealed class RepeatPlaybackPlayheadMonitor
{
    private const double PositionChangeEpsilonSeconds = 0.0005;
    private const double MinimumStallWallSeconds = 0.1;
    private const double StalledFrameCount = 3.0;
    private const double SeekLandingGraceSeconds = 0.1;
    private const double SeekTimeoutSeconds = 5.0;

    private readonly Action<string> _debug;
    private double _lastRawSeconds;
    private long _lastRawChangeTimestamp;
    private bool _hasSample;
    private bool _stallReported;
    private PendingSeek? _pendingSeek;

    public RepeatPlaybackPlayheadMonitor(Action<string> debug)
    {
        _debug = debug;
    }

    public bool HasPendingSeek => _pendingSeek != null;
    public long PendingSeekTimestamp => _pendingSeek?.CommandTimestamp ?? 0;

    public void Reset()
    {
        _hasSample = false;
        _stallReported = false;
        _pendingSeek = null;
    }

    public void BeginSeek(
        double rawSeconds,
        double targetSeconds,
        double speed,
        double framesPerSecond,
        long timestamp,
        bool loopWrap)
    {
        speed = NormalizeSpeed(speed);
        framesPerSecond = NormalizeFramesPerSecond(framesPerSecond);
        _pendingSeek = new PendingSeek(
            rawSeconds,
            targetSeconds,
            speed,
            framesPerSecond,
            timestamp,
            loopWrap);
        _lastRawSeconds = rawSeconds;
        _lastRawChangeTimestamp = timestamp;
        _hasSample = true;
        _stallReported = false;

        var toleranceSeconds = Math.Max(1.5 / framesPerSecond, 0.02);
        var expectedDeltaSeconds = targetSeconds - rawSeconds;
        if (!loopWrap && expectedDeltaSeconds < -toleranceSeconds)
        {
            Write("unexpected-seek-direction", rawSeconds, rawSeconds, targetSeconds, 0, 0,
                speed, framesPerSecond, false, expectedDeltaSeconds);
        }
    }

    public void Observe(
        double rawSeconds,
        bool isPlaying,
        double speed,
        double framesPerSecond,
        long timestamp,
        long timestampFrequency,
        bool playbackRestarted)
    {
        if (timestampFrequency <= 0)
        {
            return;
        }

        speed = NormalizeSpeed(speed);
        framesPerSecond = NormalizeFramesPerSecond(framesPerSecond);
        var toleranceSeconds = Math.Max(1.5 / framesPerSecond, 0.02);

        if (_pendingSeek is { } seek)
        {
            ObservePendingSeek(rawSeconds, isPlaying, timestamp, timestampFrequency, playbackRestarted,
                toleranceSeconds, seek);
            return;
        }

        if (!_hasSample)
        {
            Seed(rawSeconds, timestamp);
            return;
        }

        var deltaSeconds = rawSeconds - _lastRawSeconds;
        if (deltaSeconds < -toleranceSeconds)
        {
            Write("reverse-delta", rawSeconds, _lastRawSeconds, rawSeconds, deltaSeconds,
                ElapsedSeconds(_lastRawChangeTimestamp, timestamp, timestampFrequency), speed,
                framesPerSecond, false);
            Seed(rawSeconds, timestamp);
            return;
        }

        if (Math.Abs(deltaSeconds) > PositionChangeEpsilonSeconds)
        {
            Seed(rawSeconds, timestamp);
            return;
        }

        if (!isPlaying || _stallReported)
        {
            return;
        }

        var unchangedWallSeconds = ElapsedSeconds(_lastRawChangeTimestamp, timestamp, timestampFrequency);
        var minimumWallSeconds = Math.Max(MinimumStallWallSeconds, StalledFrameCount / framesPerSecond / speed);
        if (unchangedWallSeconds >= minimumWallSeconds)
        {
            Write("stall", rawSeconds, rawSeconds, rawSeconds, 0, unchangedWallSeconds, speed,
                framesPerSecond, false);
            _stallReported = true;
        }
    }

    private void ObservePendingSeek(
        double rawSeconds,
        bool isPlaying,
        long timestamp,
        long timestampFrequency,
        bool playbackRestarted,
        double toleranceSeconds,
        PendingSeek seek)
    {
        var elapsedSeconds = ElapsedSeconds(seek.CommandTimestamp, timestamp, timestampFrequency);
        var observedDeltaSeconds = rawSeconds - seek.SourceSeconds;
        var expectedDeltaSeconds = seek.TargetSeconds - seek.SourceSeconds;

        if (Math.Abs(rawSeconds - seek.TargetSeconds) <= toleranceSeconds)
        {
            _pendingSeek = null;
            Seed(rawSeconds, timestamp);
            return;
        }

        if (isPlaying && !seek.StallReported)
        {
            var minimumWallSeconds = Math.Max(MinimumStallWallSeconds,
                StalledFrameCount / seek.FramesPerSecond / seek.Speed);
            if (elapsedSeconds >= minimumWallSeconds &&
                Math.Abs(observedDeltaSeconds) <= PositionChangeEpsilonSeconds)
            {
                Write("seek-stall", rawSeconds, seek.SourceSeconds, seek.TargetSeconds,
                    observedDeltaSeconds, elapsedSeconds, seek.Speed, seek.FramesPerSecond, seek.LoopWrap,
                    expectedDeltaSeconds);
                seek.StallReported = true;
            }
        }

        if (playbackRestarted && elapsedSeconds >= SeekLandingGraceSeconds &&
            Math.Abs(observedDeltaSeconds) > toleranceSeconds)
        {
            Write("seek-mismatch", rawSeconds, seek.SourceSeconds, seek.TargetSeconds,
                observedDeltaSeconds, elapsedSeconds, seek.Speed, seek.FramesPerSecond, seek.LoopWrap,
                expectedDeltaSeconds);
            _pendingSeek = null;
            Seed(rawSeconds, timestamp);
            return;
        }

        if (elapsedSeconds >= SeekTimeoutSeconds)
        {
            Write("seek-timeout", rawSeconds, seek.SourceSeconds, seek.TargetSeconds,
                observedDeltaSeconds, elapsedSeconds, seek.Speed, seek.FramesPerSecond, seek.LoopWrap,
                expectedDeltaSeconds);
            _pendingSeek = null;
            Seed(rawSeconds, timestamp);
        }
    }

    private void Seed(double rawSeconds, long timestamp)
    {
        _lastRawSeconds = rawSeconds;
        _lastRawChangeTimestamp = timestamp;
        _hasSample = true;
        _stallReported = false;
    }

    private void Write(
        string anomaly,
        double rawSeconds,
        double sourceSeconds,
        double targetSeconds,
        double observedDeltaSeconds,
        double elapsedSeconds,
        double speed,
        double framesPerSecond,
        bool loopWrap,
        double? expectedDeltaSeconds = null)
    {
        var culture = CultureInfo.InvariantCulture;
        var expected = expectedDeltaSeconds.HasValue
            ? expectedDeltaSeconds.Value.ToString("0.000", culture)
            : "none";
        _debug(
            $"repeat-playback anomaly={anomaly} raw={rawSeconds.ToString("0.000", culture)} " +
            $"source={sourceSeconds.ToString("0.000", culture)} target={targetSeconds.ToString("0.000", culture)} " +
            $"expected_delta={expected} observed_delta={observedDeltaSeconds.ToString("0.000", culture)} " +
            $"elapsed_ms={(elapsedSeconds * 1000).ToString("0", culture)} " +
            $"speed={speed.ToString("0.###", culture)} fps={framesPerSecond.ToString("0.###", culture)} " +
            $"loop_wrap={loopWrap.ToString().ToLowerInvariant()}");
    }

    private static double ElapsedSeconds(long start, long end, long frequency) =>
        Math.Max(0, end - start) / (double)frequency;

    private static double NormalizeSpeed(double speed) => speed > 0 ? speed : 1.0;
    private static double NormalizeFramesPerSecond(double framesPerSecond) =>
        framesPerSecond >= 10 ? framesPerSecond : 25.0;

    private sealed class PendingSeek
    {
        public double SourceSeconds { get; }
        public double TargetSeconds { get; }
        public double Speed { get; }
        public double FramesPerSecond { get; }
        public long CommandTimestamp { get; }
        public bool LoopWrap { get; }
        public bool StallReported { get; set; }

        public PendingSeek(
            double sourceSeconds,
            double targetSeconds,
            double speed,
            double framesPerSecond,
            long commandTimestamp,
            bool loopWrap)
        {
            SourceSeconds = sourceSeconds;
            TargetSeconds = targetSeconds;
            Speed = speed;
            FramesPerSecond = framesPerSecond;
            CommandTimestamp = commandTimestamp;
            LoopWrap = loopWrap;
        }
    }
}
