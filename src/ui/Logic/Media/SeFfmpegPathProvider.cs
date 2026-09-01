using Nikse.SubtitleEdit.Containers;

namespace Nikse.SubtitleEdit.Logic.Media;

/// <summary>
/// Default <see cref="IFfmpegPathProvider"/> for the FCCD container layer when hosted inside
/// SubtitleEdit. It resolves the SAME ffmpeg binary the rest of the app uses
/// (<see cref="FfmpegGenerator.GetFfmpegLocation"/> — i.e. the configured
/// <c>Settings.General.FFmpegLocation</c>, falling back to <c>"ffmpeg"</c> on PATH), so the
/// container save/remux and SE's other ffmpeg tooling (waveform, burn-in, …) share one binary.
///
/// This keeps the container/codec layer itself decoupled — that layer only depends on the
/// <see cref="IFfmpegPathProvider"/> interface; this SE-specific binding lives in the UI layer.
/// An integration (e.g. a bundled-binary distribution) can register its own provider to override
/// this default.
/// </summary>
public sealed class SeFfmpegPathProvider : IFfmpegPathProvider
{
    public string? GetFfmpegPath() => FfmpegGenerator.GetFfmpegLocation();
}
