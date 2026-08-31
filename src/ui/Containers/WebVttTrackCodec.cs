// WebVttTrackCodec.cs — ITrackCodec implementation for WebVTT subtitle tracks.
//
// Handles Matroska CodecIds S_TEXT/WEBVTT and D_WEBVTT/SUBTITLES.
// Parse: raw UTF-8 bytes → Subtitle via WebVTT.LoadSubtitle (with leading-blank-line trim).
// Serialize: Subtitle → UTF-8 bytes via WebVTT.ToText.
// FfmpegCodecName: "webvtt" (used as -c:s argument).

using System;
using System.Collections.Generic;
using System.Text;
using Nikse.SubtitleEdit.Core.Common;
using Nikse.SubtitleEdit.Core.SubtitleFormats;
using Nikse.SubtitleEdit.Logic.Config;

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

        if (Se.Settings.Containers.TrimLeadingWebVttBlankLines)
        {
            // Matroska WebVTT data can arrive without a header block. Preserve it verbatim when
            // the Containers preference is disabled so the original behavior can be inspected.
            lines = TrimLeadingBlankLinesFromCues(lines);
        }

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

    internal static bool IsWebVttCodec(string? codecId) =>
        !string.IsNullOrEmpty(codecId) &&
        codecId.Contains("WEBVTT", StringComparison.OrdinalIgnoreCase);

    internal static string ApplyLeadingBlankLinePreference(string? text, string? codecId)
    {
        var value = text ?? string.Empty;
        return Se.Settings.Containers.TrimLeadingWebVttBlankLines && IsWebVttCodec(codecId)
            ? value.TrimStart()
            : value;
    }

    // Remove leading blank lines that appear before the first non-blank line in
    // each cue block. This mirrors the fix applied in MainViewModel.LoadMatroskaSubtitle
    // and ef825fd preview blank-line trim.
    private static List<string> TrimLeadingBlankLinesFromCues(List<string> lines)
    {
        // If the file starts with "WEBVTT" header already present, keep as-is.
        // When bytes come straight from a Matroska block there is no header line.
        bool hasHeader = lines.Count > 0 &&
                         lines[0].StartsWith("WEBVTT", StringComparison.OrdinalIgnoreCase);
        if (hasHeader)
        {
            return lines;
        }

        // Strip leading blank lines before any content.
        int start = 0;
        while (start < lines.Count && string.IsNullOrWhiteSpace(lines[start]))
        {
            start++;
        }

        return start == 0 ? lines : lines.GetRange(start, lines.Count - start);
    }
}
