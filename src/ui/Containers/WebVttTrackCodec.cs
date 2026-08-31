// WebVttTrackCodec.cs — ITrackCodec implementation for WebVTT subtitle tracks.
//
// Handles Matroska CodecIds S_TEXT/WEBVTT and D_WEBVTT/SUBTITLES.
// Parse: raw UTF-8 bytes → Subtitle via WebVTT.LoadSubtitle.
// Serialize: Subtitle → UTF-8 bytes via WebVTT.ToText.
// FfmpegCodecName: "webvtt" (used as -c:s argument).

using System;
using System.Collections.Generic;
using System.Text;
using Nikse.SubtitleEdit.Core.Common;
using Nikse.SubtitleEdit.Core.SubtitleFormats;

namespace Nikse.SubtitleEdit.Containers;

/// <summary>
/// <see cref="ITrackCodec"/> for WebVTT subtitle tracks
/// (<c>S_TEXT/WEBVTT</c> / <c>D_WEBVTT/SUBTITLES</c> Matroska CodecIds).
/// </summary>
public sealed class WebVttTrackCodec : ITrackCodec
{
    /// <inheritdoc/>
    public IReadOnlyList<string> CodecIds { get; } = new[]
    {
        "S_TEXT/WEBVTT",
        "D_WEBVTT/SUBTITLES",
    };

    /// <inheritdoc/>
    public bool CanHandle(string codecId) =>
        !string.IsNullOrEmpty(codecId) &&
        codecId.Contains("WEBVTT", StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc/>
    public SubtitleFormat Parse(byte[] bytes, Subtitle target)
    {
        if (target == null) throw new ArgumentNullException(nameof(target));

        target.Paragraphs.Clear();

        var text = bytes == null || bytes.Length == 0
            ? string.Empty
            : Encoding.UTF8.GetString(bytes).TrimEnd('\0');

        var lines = new List<string>(text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'));

        var format = new WebVTT();
        format.LoadSubtitle(target, lines, string.Empty);
        return format;
    }

    /// <inheritdoc/>
    public byte[] Serialize(Subtitle subtitle)
    {
        if (subtitle == null) throw new ArgumentNullException(nameof(subtitle));
        var format = new WebVTT();
        var text = format.ToText(subtitle, string.Empty);
        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text);
    }

    /// <inheritdoc/>
    public string FfmpegCodecName => "webvtt";

    /// <inheritdoc/>
    public string TempFileExtension => ".vtt";

}
