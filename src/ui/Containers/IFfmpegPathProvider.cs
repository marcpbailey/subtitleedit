// IFfmpegPathProvider.cs — seam for resolving the ffmpeg binary path.
//
// MkvContainerDocument takes an IFfmpegPathProvider so its muxing primitive is
// decoupled from any specific binary distribution. Stock SE ships PathFfmpegProvider
// (looks on PATH). A bundled-binary provider is NOT part of Milestone 1.

namespace Nikse.SubtitleEdit.Containers;

/// <summary>
/// Resolves the path to the ffmpeg executable used for MKV remux operations.
/// Implement this interface to supply a custom binary (e.g. a bundled one);
/// the default implementation (<see cref="PathFfmpegProvider"/>) searches PATH.
/// </summary>
public interface IFfmpegPathProvider
{
    /// <summary>
    /// Returns the full path (or bare command name) of the ffmpeg executable,
    /// or <c>null</c> if ffmpeg cannot be located.
    /// </summary>
    string? GetFfmpegPath();
}

/// <summary>
/// Default <see cref="IFfmpegPathProvider"/>: returns a settable path, falling
/// back to the bare command <c>"ffmpeg"</c> so the OS PATH is used.
/// </summary>
public sealed class PathFfmpegProvider : IFfmpegPathProvider
{
    private string? _overridePath;

    /// <summary>
    /// Optionally set an explicit path to the ffmpeg binary.
    /// When <c>null</c> or empty the provider falls back to searching PATH.
    /// </summary>
    public void SetPath(string? path) => _overridePath = path;

    /// <inheritdoc/>
    public string? GetFfmpegPath()
    {
        if (!string.IsNullOrWhiteSpace(_overridePath))
        {
            return _overridePath;
        }

        return "ffmpeg"; // resolved by the OS at process start
    }
}
