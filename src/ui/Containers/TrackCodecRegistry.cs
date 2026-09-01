// TrackCodecRegistry.cs — registry of ITrackCodec implementations keyed by CodecId.
//
// Pre-registered: WebVttTrackCodec (S_TEXT/WEBVTT, D_WEBVTT/SUBTITLES).
// Adding TTML, SRT, or ASS later: call Register() with the new codec; no core edit.

using System;
using System.Collections.Generic;

namespace Nikse.SubtitleEdit.Containers;

/// <summary>
/// Registry that maps Matroska CodecIds to <see cref="ITrackCodec"/> implementations.
/// Thread-safe for concurrent reads; registration is expected at startup only.
/// </summary>
public sealed class TrackCodecRegistry
{
    private readonly List<ITrackCodec> _codecs = new();
    private static TrackCodecRegistry? _default;

    /// <summary>
    /// A shared default registry with WebVTT pre-registered.
    /// </summary>
    public static TrackCodecRegistry Default => _default ??= CreateDefault();

    /// <summary>
    /// Register an <see cref="ITrackCodec"/>. Later registrations take precedence
    /// when multiple codecs claim the same CodecId.
    /// </summary>
    public void Register(ITrackCodec codec)
    {
        if (codec == null) throw new ArgumentNullException(nameof(codec));
        lock (_codecs) { _codecs.Add(codec); }
    }

    /// <summary>
    /// Returns the <see cref="ITrackCodec"/> that handles <paramref name="codecId"/>,
    /// or <c>null</c> if none is registered.
    /// </summary>
    public ITrackCodec? Find(string? codecId)
    {
        if (string.IsNullOrEmpty(codecId)) return null;

        lock (_codecs)
        {
            // Iterate in reverse so last-registered wins.
            for (int i = _codecs.Count - 1; i >= 0; i--)
            {
                if (_codecs[i].CanHandle(codecId))
                {
                    return _codecs[i];
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Returns all registered codecs (snapshot, newest first).
    /// </summary>
    public IReadOnlyList<ITrackCodec> All()
    {
        lock (_codecs)
        {
            var snapshot = new List<ITrackCodec>(_codecs);
            snapshot.Reverse();
            return snapshot;
        }
    }

    private static TrackCodecRegistry CreateDefault()
    {
        var r = new TrackCodecRegistry();
        r.Register(new WebVttTrackCodec());
        return r;
    }
}
