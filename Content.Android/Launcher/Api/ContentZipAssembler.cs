using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading;
using Content.Android.Launcher.Storage;

namespace Content.Android.Launcher.Api;

/// <summary>
///     Builds the zip the engine mounts out of the content addressed blob store.
/// </summary>
/// <remarks>
///     Keeping the store and the assembly in separate, Android-free code makes the whole content
///     pipeline testable without a device: blobs are content addressed, so assembling a server's
///     first zip from blobs that another server already downloaded costs local I/O only.
/// </remarks>
public static class ContentZipAssembler
{
    /// <summary>
    ///     Compression for a file stored in a content zip. Media and assemblies are already
    ///     compressed, so deflating them again only burns CPU.
    /// </summary>
    public static CompressionLevel CompressionFor(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".png" or ".jpg" or ".jpeg" or ".webp" or ".ogg" or ".wav" or ".mp3" or ".opus"
                or ".zip" or ".dll" or ".pdb" or ".ttf" or ".otf" => CompressionLevel.NoCompression,
            _ => CompressionLevel.Fastest,
        };
    }

    /// <summary>
    ///     Writes <paramref name="entries"/> (path + blob hash) into <paramref name="zip"/>.
    /// </summary>
    public static void WriteFromBlobs(
        ContentBlobStore store,
        ZipArchive zip,
        IReadOnlyList<(string Path, string Hash)> entries,
        Action<int, int>? progress = null,
        CancellationToken cancel = default)
    {
        for (var i = 0; i < entries.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();

            var (path, hash) = entries[i];
            using var input = store.OpenBlob(hash);
            using var output = zip.CreateEntry(path, CompressionFor(path)).Open();
            input.CopyTo(output, 65536);

            if (progress != null && (i % 250 == 0 || i == entries.Count - 1))
                progress(i + 1, entries.Count);
        }
    }
}
