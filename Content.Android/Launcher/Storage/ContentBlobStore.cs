using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Content.Android.Launcher.Storage;

/// <summary>
///     Content addressed store for downloaded game content, in the spirit of the official launcher's
///     <c>content.db</c>: every file is stored once, named by its BLAKE2b hash, so two servers that
///     share files (which is almost everything - textures, fonts, maps) only download and keep the
///     difference.
/// </summary>
/// <remarks>
///     Layout under the content cache directory:
///     <code>
///     blobs/AB/ABCDEF...            file contents, named by hash
///     versions/ABCDEF....json       path -> hash list for one server build (manifest hash)
///     </code>
///     The engine still needs a zip to mount, so the launcher assembles
///     <c>&lt;manifest hash&gt;.zip</c> from the blobs (no network involved) and mounts that; assembled
///     zips are pruned to the newest few, the blobs are what gets reused.
/// </remarks>
public sealed class ContentBlobStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public const int DefaultKeepVersions = 3;

    private readonly string _cacheDir;
    private readonly string _blobRoot;
    private readonly string _versionRoot;
    private readonly Action<string>? _log;

    public ContentBlobStore(string cacheDir, Action<string>? log = null)
    {
        _cacheDir = cacheDir;
        _blobRoot = Path.Combine(cacheDir, "blobs");
        _versionRoot = Path.Combine(cacheDir, "versions");
        _log = log;
    }

    public static string ToKey(ReadOnlySpan<byte> hash) => Convert.ToHexString(hash);

    public static string ToKey(byte[] hash) => Convert.ToHexString(hash);

    public string BlobPath(string key)
    {
        var bucket = key.Length >= 2 ? key[..2] : "00";
        return Path.Combine(_blobRoot, bucket, key);
    }

    public bool HasBlob(string key)
    {
        var path = BlobPath(key);
        try
        {
            return File.Exists(path) && new FileInfo(path).Length > 0;
        }
        catch
        {
            return false;
        }
    }

    public Stream OpenBlob(string key) => File.OpenRead(BlobPath(key));

    /// <summary>
    ///     Stores <paramref name="data"/> under its hash. Already stored content is not rewritten.
    /// </summary>
    public void WriteBlob(string key, ReadOnlySpan<byte> data)
    {
        var path = BlobPath(key);
        if (HasBlob(key))
            return;

        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);

        // Write to a temporary file first so an interrupted write never leaves a half blob behind:
        // blobs are addressed by hash, a truncated one would be silently reused later.
        var temp = path + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
                stream.Write(data);

            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch { }
            throw;
        }
    }

    public void SaveVersion(string versionKey, IReadOnlyList<(string Path, string Hash)> entries)
    {
        Directory.CreateDirectory(_versionRoot);
        var document = new VersionDocument
        {
            Key = versionKey,
            Entries = entries.Select(e => new VersionEntry { Path = e.Path, Hash = e.Hash }).ToList(),
        };

        var path = Path.Combine(_versionRoot, $"{versionKey}.json");
        var temp = path + ".tmp";

        using (var stream = File.Create(temp))
            JsonSerializer.Serialize(stream, document, JsonOptions);

        File.Move(temp, path, overwrite: true);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
    }

    public IReadOnlyList<(string Path, string Hash)>? LoadVersion(string versionKey)
    {
        var path = Path.Combine(_versionRoot, $"{versionKey}.json");
        if (!File.Exists(path))
            return null;

        try
        {
            using var stream = File.OpenRead(path);
            var document = JsonSerializer.Deserialize<VersionDocument>(stream, JsonOptions);
            if (document?.Entries == null)
                return null;

            return document.Entries
                .Select(e => (e.Path, e.Hash))
                .Where(e => !string.IsNullOrEmpty(e.Path) && !string.IsNullOrEmpty(e.Hash))
                .ToList();
        }
        catch (Exception e)
        {
            _log?.Invoke($"[ContentStore] failed to read version {versionKey}: {e.Message}");
            return null;
        }
    }

    public IReadOnlyList<string> ListVersions()
    {
        if (!Directory.Exists(_versionRoot))
            return Array.Empty<string>();

        return Directory.EnumerateFiles(_versionRoot, "*.json")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(name => !string.IsNullOrEmpty(name))
            .OrderByDescending(name => File.GetLastWriteTimeUtc(Path.Combine(_versionRoot, $"{name}.json")))
            .ToList()!;
    }

    /// <summary>
    ///     Drops versions beyond <paramref name="keepVersions"/> (newest first) and every blob that is
    ///     no longer referenced by a kept version.
    /// </summary>
    public (int deletedVersions, int deletedBlobs, long freedBytes) CollectGarbage(int keepVersions = DefaultKeepVersions, int keepZips = 1)
    {
        var versions = ListVersions();
        var deletedVersions = 0;

        for (var i = keepVersions; i < versions.Count; i++)
        {
            try
            {
                File.Delete(Path.Combine(_versionRoot, $"{versions[i]}.json"));
                deletedVersions++;
            }
            catch (Exception e)
            {
                _log?.Invoke($"[ContentStore] failed to delete version {versions[i]}: {e.Message}");
            }
        }

        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var version in versions.Take(keepVersions))
        {
            var entries = LoadVersion(version);
            if (entries == null)
                continue;

            foreach (var (_, hash) in entries)
                referenced.Add(hash);
        }

        var deletedBlobs = 0;
        var freed = 0L;
        if (!Directory.Exists(_blobRoot))
            return (deletedVersions, deletedBlobs, freed);

        foreach (var bucket in Directory.EnumerateDirectories(_blobRoot))
        {
            foreach (var file in Directory.EnumerateFiles(bucket))
            {
                var key = Path.GetFileName(file);
                if (referenced.Contains(key))
                    continue;

                try
                {
                    var size = new FileInfo(file).Length;
                    File.Delete(file);
                    deletedBlobs++;
                    freed += size;
                }
                catch (Exception e)
                {
                    _log?.Invoke($"[ContentStore] failed to delete blob {key}: {e.Message}");
                }
            }

            try
            {
                if (!Directory.EnumerateFileSystemEntries(bucket).Any())
                    Directory.Delete(bucket);
            }
            catch
            {
                // ignored
            }
        }

        // Assembled zips are just a cache of the blobs: keep the newest one so relaunching the same
        // server is instant, and drop the rest (they are rebuilt locally in a couple of seconds).
        // Use the original list: version files beyond keepVersions are already gone at this point,
        // so their zips would otherwise be left behind forever.
        var keysToDrop = versions.Skip(keepZips).ToList();
        foreach (var key in keysToDrop)
        {
            var zip = Path.Combine(_cacheDir, $"{key}.zip");
            try
            {
                if (File.Exists(zip))
                {
                    var size = new FileInfo(zip).Length;
                    File.Delete(zip);
                    freed += size;
                    _log?.Invoke($"[ContentStore] dropped assembled zip {key}.zip ({size / (1024.0 * 1024.0):F1} MB)");
                }
            }
            catch (Exception e)
            {
                _log?.Invoke($"[ContentStore] failed to delete {key}.zip: {e.Message}");
            }
        }

        if (deletedBlobs > 0 || deletedVersions > 0)
            _log?.Invoke($"[ContentStore] gc: {deletedVersions} versions, {deletedBlobs} blobs, {freed / (1024.0 * 1024.0):F1} MB freed");

        return (deletedVersions, deletedBlobs, freed);
    }

    public (int blobs, long bytes) Statistics()
    {
        if (!Directory.Exists(_blobRoot))
            return (0, 0);

        var count = 0;
        var bytes = 0L;
        foreach (var file in Directory.EnumerateFiles(_blobRoot, "*", SearchOption.AllDirectories))
        {
            try
            {
                bytes += new FileInfo(file).Length;
                count++;
            }
            catch
            {
                // ignored
            }
        }

        return (count, bytes);
    }

    private sealed class VersionDocument
    {
        [JsonPropertyName("key")]
        public string Key { get; set; } = string.Empty;

        [JsonPropertyName("entries")]
        public List<VersionEntry> Entries { get; set; } = new();
    }

    private sealed class VersionEntry
    {
        [JsonPropertyName("p")]
        public string Path { get; set; } = string.Empty;

        [JsonPropertyName("h")]
        public string Hash { get; set; } = string.Empty;
    }
}
