using System;
using System.Collections.Generic;

namespace Nikse.SubtitleEdit.Features.Main.MainHelpers;

public class PlaySelectionItem
{
    public double EndSeconds { get; set; } 
    public int Index { get; set; } 
    public bool Loop { get; set; }
    public List<SubtitleLineViewModel> Subtitles { get; set; }

    public PlaySelectionItem(List<SubtitleLineViewModel> subtitles, TimeSpan endTime, bool loop)
    {
        Subtitles = subtitles;
        EndSeconds = endTime.TotalSeconds;
        Index = 0;
        Loop = loop;
    }

    public SubtitleLineViewModel? GetNextSubtitle(
        double playerPositionInSeconds,
        out double? seekPositionInSeconds)
    {
        seekPositionInSeconds = null;

        // Start after the current subtitle and require the candidate to extend beyond the playhead.
        // At an exact end boundary, selecting the current subtitle again can seek back to its start.
        var nextIndex = Subtitles.FindIndex(Index + 1, s => s.EndTime.TotalSeconds > playerPositionInSeconds);
        if (nextIndex >= 0)
        {
            Index = nextIndex;
            var s = Subtitles[Index];
            EndSeconds = s.EndTime.TotalSeconds;
            seekPositionInSeconds = GetSeekPosition(playerPositionInSeconds);
            return s;
        }
        
        if (Loop)
        {
            Index = 0;
            var s = Subtitles[Index];
            EndSeconds = s.EndTime.TotalSeconds;
            seekPositionInSeconds = s.StartTime.TotalSeconds;
            return s;
        }

        return null;
    }

    public double GetCurrentStartSeconds()
    {
        if (Index < 0 || Index >= Subtitles.Count)
        {
            return 0;
        }

        return Subtitles[Index].StartTime.TotalSeconds;
    }

    private double? GetSeekPosition(double playerPositionInSeconds)
    {
        var previousEnd = Subtitles[Index-1].EndTime.TotalMilliseconds;
        var currentStart = Subtitles[Index].StartTime;
        
        // A late timer can already be inside the next cue. Seeking to that cue's start would
        // rewind by the variable overshoot amount, which grows more likely at higher speed.
        return currentStart.TotalMilliseconds - previousEnd > 100 &&
               currentStart.TotalSeconds > playerPositionInSeconds
            ? currentStart.TotalSeconds
            : null;
    }
}
