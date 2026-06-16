// ContainerFormatRegistry.cs — registry of container formats keyed by file extension.
//
// Pre-registered: .mkv → MkvContainerDocument.
// Adding WebM later: call Register(".webm", factory); no core edit.

using System;
using System.Collections.Generic;
using System.IO;

namespace Nikse.SubtitleEdit.Containers;

/// <summary>
/// Factory delegate that opens a container file and returns an
/// <see cref="IContainerDocument"/>. Receives the resolved file path and the
/// shared <see cref="IFfmpegPathProvider"/> to use.
/// </summary>
public delegate IContainerDocument ContainerDocumentFactory(
    string filePath, IFfmpegPathProvider ffmpegProvider, TrackCodecRegistry codecRegistry);

/// <summary>
/// Registry that maps file-name extensions to container-document factories.
/// Adding a new format (WebM, etc.) is a <see cref="Register"/> call; no core edit.
/// </summary>
public sealed class ContainerFormatRegistry
{
    // Key: lower-case extension including the leading dot (e.g. ".mkv").
    private readonly Dictionary<string, ContainerDocumentFactory> _factories = new();

    private static ContainerFormatRegistry? _default;

    /// <summary>
    /// A shared default registry with MKV pre-registered.
    /// </summary>
    public static ContainerFormatRegistry Default => _default ??= CreateDefault();

    /// <summary>
    /// Register a factory for the given file-name extension.
    /// <paramref name="extension"/> must include the leading dot (e.g. <c>".mkv"</c>).
    /// </summary>
    public void Register(string extension, ContainerDocumentFactory factory)
    {
        if (string.IsNullOrWhiteSpace(extension))
            throw new ArgumentException("extension must not be empty.", nameof(extension));
        if (factory == null) throw new ArgumentNullException(nameof(factory));

        var key = extension.ToLowerInvariant();
        if (!key.StartsWith('.')) key = "." + key;
        _factories[key] = factory;
    }

    /// <summary>
    /// Returns <c>true</c> when this registry can open <paramref name="filePath"/>.
    /// </summary>
    public bool CanOpen(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return false;
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        return _factories.ContainsKey(ext);
    }

    /// <summary>
    /// Opens <paramref name="filePath"/> as a container document.
    /// </summary>
    /// <param name="filePath">Absolute path to the container file.</param>
    /// <param name="ffmpegProvider">
    /// Resolves the ffmpeg binary. <c>null</c> uses <see cref="PathFfmpegProvider"/>.
    /// </param>
    /// <param name="codecRegistry">
    /// Track-codec registry. <c>null</c> uses <see cref="TrackCodecRegistry.Default"/>.
    /// </param>
    /// <returns>An open <see cref="IContainerDocument"/>, or <c>null</c> when the
    /// extension is not registered.</returns>
    public IContainerDocument? Open(
        string filePath,
        IFfmpegPathProvider? ffmpegProvider = null,
        TrackCodecRegistry? codecRegistry = null)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return null;
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (!_factories.TryGetValue(ext, out var factory)) return null;

        return factory(filePath, ffmpegProvider ?? new PathFfmpegProvider(),
                       codecRegistry ?? TrackCodecRegistry.Default);
    }

    /// <summary>Returns all registered extensions (lower-case, with dot).</summary>
    public IReadOnlyCollection<string> RegisteredExtensions => _factories.Keys;

    private static ContainerFormatRegistry CreateDefault()
    {
        var r = new ContainerFormatRegistry();
        r.Register(".mkv", static (path, ffmpeg, codecs) =>
            new MkvContainerDocument(path, ffmpeg, codecs));
        return r;
    }
}
