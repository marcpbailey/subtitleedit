using Nikse.SubtitleEdit.Containers;
using Nikse.SubtitleEdit.Core.SubtitleFormats;

namespace UITests.Logic.Containers;

public sealed class MkvContainerDocumentLifecycleTests
{
    [Fact]
    public async Task Save_emits_preSave_then_replaced_then_saved_for_added_track()
    {
        var source = CopySample();
        var events = new List<string>();
        using var document = new MkvContainerDocument(source);
        var track = NewTrack(document.SubtitleTracks.Count);
        document.StageAdd(track, NewSubtitle(), new WebVTT());
        Subscribe(document, events);

        Assert.True(await document.SaveAsync());
        Assert.Equal(new[] { "about:99", "replaced:99", "saved" }, events);
    }

    [Fact]
    public async Task SaveAs_emits_preSave_then_replaced_then_saved_and_failure_stops_after_preSave()
    {
        var source = CopySample();
        var destination = Path.Combine(Path.GetTempPath(), $"se-fccd-saveas-{Guid.NewGuid():N}.mkv");
        var events = new List<string>();
        using var document = new MkvContainerDocument(source);
        var track = NewTrack(document.SubtitleTracks.Count);
        document.StageAdd(track, NewSubtitle(), new WebVTT());
        Subscribe(document, events);

        Assert.True(await document.SaveAsAsync(destination));
        Assert.Equal(new[] { "about:99", "replaced:99", "saved" }, events);

        var failedEvents = new List<string>();
        using var failed = new MkvContainerDocument(source, new MissingFfmpegProvider());
        var failedTrack = NewTrack(failed.SubtitleTracks.Count);
        failed.StageAdd(failedTrack, NewSubtitle(), new WebVTT());
        Subscribe(failed, failedEvents);

        await Assert.ThrowsAnyAsync<Exception>(() => failed.SaveAsAsync(destination + ".failed"));
        Assert.Equal(new[] { "about:99" }, failedEvents);
        TryDelete(destination);
        TryDelete(source);
    }

    private static void Subscribe(IContainerDocument document, List<string> events)
    {
        document.TrackAboutToSave += (_, args) => events.Add($"about:{args.Track.TrackNumber}");
        document.TrackReplaced += (_, args) => events.Add($"replaced:{args.Track.TrackNumber}");
        document.DocumentSaved += (_, _) => events.Add("saved");
    }

    private static ContainerTrackInfo NewTrack(int subtitleIndex) =>
        new(99, subtitleIndex, "eng", "Added", "S_TEXT/WEBVTT");

    private static Nikse.SubtitleEdit.Core.Common.Subtitle NewSubtitle()
    {
        var subtitle = new Nikse.SubtitleEdit.Core.Common.Subtitle();
        subtitle.Paragraphs.Add(new Nikse.SubtitleEdit.Core.Common.Paragraph("Added", 1000, 2000));
        return subtitle;
    }

    private static string CopySample()
    {
        var path = Path.Combine(Path.GetTempPath(), $"se-fccd-source-{Guid.NewGuid():N}.mkv");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "sample_MKV_SRT.mkv"), path);
        return path;
    }

    private static void TryDelete(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }

    private sealed class MissingFfmpegProvider : IFfmpegPathProvider
    {
        public string? GetFfmpegPath() => "/path/that/does/not/exist/ffmpeg";
    }
}
