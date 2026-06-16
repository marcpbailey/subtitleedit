// ITrackCodec.cs — codec seam for subtitle tracks inside a container.
//
// Each codec implementation handles one family of subtitle streams (e.g. WebVTT).
// Codecs are registered in TrackCodecRegistry keyed by Matroska CodecId; adding
// TTML, ASS, or SRT later is a registration, not a core edit.

using System.Collections.Generic;
using Nikse.SubtitleEdit.Core.Common;
using Nikse.SubtitleEdit.Core.SubtitleFormats;

namespace Nikse.SubtitleEdit.Containers;

/// <summary>
/// Identifies a subtitle codec inside a media container, parses track bytes into
/// a <see cref="Subtitle"/>, serialises a <see cref="Subtitle"/> back to bytes,
/// and supplies the ffmpeg codec identifier used when muxing.
/// </summary>
public interface ITrackCodec
{
    /// <summary>
    /// The Matroska CodecId(s) this implementation handles
    /// (e.g. <c>"S_TEXT/WEBVTT"</c>, <c>"D_WEBVTT/SUBTITLES"</c>).
    /// </summary>
    IReadOnlyList<string> CodecIds { get; }

    /// <summary>
    /// Returns <c>true</c> when this codec can handle the given <paramref name="codecId"/>.
    /// Comparison is case-insensitive.
    /// </summary>
    bool CanHandle(string codecId);

    /// <summary>
    /// Parses raw track bytes (as they appear in the container) into a
    /// <see cref="Subtitle"/> and returns the <see cref="SubtitleFormat"/> that was used.
    /// </summary>
    SubtitleFormat Parse(byte[] bytes, Subtitle target);

    /// <summary>
    /// Serialises <paramref name="subtitle"/> to the byte representation expected
    /// inside this codec's container stream.
    /// </summary>
    byte[] Serialize(Subtitle subtitle);

    /// <summary>
    /// The ffmpeg codec name passed with <c>-c:s</c> when muxing this track
    /// (e.g. <c>"webvtt"</c>).
    /// </summary>
    string FfmpegCodecName { get; }

    /// <summary>
    /// The file extension (including dot) used when writing this codec's content to
    /// a temporary file for ffmpeg input (e.g. <c>".vtt"</c>).
    /// </summary>
    string TempFileExtension { get; }
}
