using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Content.Android.Launcher.Api;
using Content.Android.Launcher.Storage;

namespace ContentStore.Tests;

/// <summary>
///     Console test suite for the launcher's content addressed store. Runs on a desktop (no device
///     needed) and exercises the same source files the Android build uses.
/// </summary>
internal static class Program
{
    private static int _failures;

    private static void Check(bool condition, string what)
    {
        Console.WriteLine($"{(condition ? "ok  " : "FAIL")} {what}");
        if (!condition)
            _failures++;
    }

    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    private static byte[] RandomBytes(Random rng, int size)
    {
        var data = new byte[size];
        rng.NextBytes(data);
        return data;
    }

    private static int Main()
    {
        var root = Path.Combine(Path.GetTempPath(), "opencode", "contentstore-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Console.WriteLine($"store: {root}");

        BlobsAndAssembly(root);
        VersionRoundTrip(root);
        SecondBuildReuse(root);
        GarbageCollection(root);
        EdgeCases(root);
        CompressionChoice(root);
        Scale(root);

        Console.WriteLine(_failures == 0 ? "ALL TESTS PASSED" : $"{_failures} FAILURES");
        return _failures == 0 ? 0 : 1;
    }

    private static void BlobsAndAssembly(string root)
    {
        var store = new ContentBlobStore(root);
        var rng = new Random(1234);
        var files = new List<(string Path, string Hash, byte[] Data)>();

        for (var i = 0; i < 300; i++)
        {
            var data = RandomBytes(rng, rng.Next(0, 65536));
            var path = (i % 3) switch
            {
                0 => $"Textures/obj{i}.png",
                1 => $"Prototypes/{i}.yml",
                _ => $"Assemblies/bin{i}.dll",
            };

            var hash = Hash(data);
            files.Add((path, hash, data));
            store.WriteBlob(hash, data);
        }

        Check(files.All(f => store.HasBlob(f.Hash)), "all blobs written");

        var (blobCount, blobBytes) = store.Statistics();
        Check(blobCount == files.Count, $"blob count {blobCount} == {files.Count}");
        Check(blobBytes == files.Sum(f => (long) f.Data.Length), "blob byte accounting");

        store.WriteBlob(files[0].Hash, files[0].Data);
        Check(store.Statistics().blobs == blobCount, "duplicate content is stored once");

        var zipPath = Path.Combine(root, "v1.zip");
        using (var fs = File.Create(zipPath))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            ContentZipAssembler.WriteFromBlobs(store, zip, files.Select(f => (f.Path, f.Hash)).ToList());

        using (var zip = ZipFile.OpenRead(zipPath))
        {
            Check(zip.Entries.Count == files.Count, "zip has every entry");

            var mismatches = 0;
            foreach (var file in files)
            {
                var entry = zip.GetEntry(file.Path);
                if (entry == null)
                {
                    mismatches++;
                    continue;
                }

                using var stream = entry.Open();
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                if (!ms.ToArray().AsSpan().SequenceEqual(file.Data))
                    mismatches++;
            }

            Check(mismatches == 0, $"zip contents match ({mismatches} mismatches)");
        }

        store.SaveVersion("V1", files.Select(f => (f.Path, f.Hash)).ToList());
    }

    private static void VersionRoundTrip(string root)
    {
        var store = new ContentBlobStore(root);
        var entries = store.LoadVersion("V1");

        Check(entries != null, "version metadata can be read back");
        Check(entries?.Count == 300, $"version holds all entries ({entries?.Count})");
        Check(entries != null && entries.All(e => store.HasBlob(e.Hash)), "every entry of the version has a blob");
    }

    private static void SecondBuildReuse(string root)
    {
        var store = new ContentBlobStore(root);
        var rng = new Random(99);
        var first = store.LoadVersion("V1")!;

        var second = new List<(string Path, string Hash, byte[] Data)>();
        foreach (var (path, hash) in first)
        {
            if (rng.NextDouble() < 0.8)
            {
                second.Add((path, hash, Array.Empty<byte>()));
                continue;
            }

            var data = RandomBytes(rng, rng.Next(64, 4096));
            second.Add((path, Hash(data), data));
        }

        var missing = second.Where(e => !store.HasBlob(e.Hash)).ToList();
        Check(second.Count - missing.Count >= first.Count * 0.7,
            $"second build reuses {second.Count - missing.Count}/{second.Count} files without download");

        foreach (var entry in missing)
            store.WriteBlob(entry.Hash, entry.Data);

        var zipPath = Path.Combine(root, "v2.zip");
        using (var fs = File.Create(zipPath))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            ContentZipAssembler.WriteFromBlobs(store, zip, second.Select(e => (e.Path, e.Hash)).ToList());

        using (var zip = ZipFile.OpenRead(zipPath))
            Check(zip.Entries.Count == second.Count, "second zip is complete");

        store.SaveVersion("V2", second.Select(e => (e.Path, e.Hash)).ToList());

        var (count, bytes) = store.Statistics();
        var unique = first.Select(e => e.Hash).Concat(second.Select(e => e.Hash)).Distinct().Count();
        Check(count == unique, $"shared files stored once ({count} blobs for {unique} unique hashes)");
        Check(bytes > 0, "byte accounting is not zero");
    }

    private static void GarbageCollection(string root)
    {
        var store = new ContentBlobStore(root);
        var rng = new Random(7);

        for (var v = 3; v <= 5; v++)
        {
            var data = RandomBytes(rng, 2048);
            var hash = Hash(data);
            store.WriteBlob(hash, data);
            store.SaveVersion($"V{v}", new List<(string, string)> { ($"extra/only-in-v{v}.txt", hash) });
            File.WriteAllText(Path.Combine(root, $"V{v}.zip"), "stale zip");
            Thread.Sleep(15);
        }

        var before = store.ListVersions();
        Console.WriteLine($"versions before gc: {string.Join(',', before)}");
        Check(before.Count == 5, "five versions tracked");
        Check(before[0] == "V5", "versions are ordered newest first");

        var (deletedVersions, deletedBlobs, freed) = store.CollectGarbage(keepVersions: 2, keepZips: 1);
        Console.WriteLine($"gc: versions={deletedVersions} blobs={deletedBlobs} freed={freed} bytes");

        var after = store.ListVersions();
        Check(after.Count == 2 && after[0] == "V5" && after[1] == "V4", "gc keeps the two newest versions");
        Check(deletedVersions == 3, "gc deleted three version files");
        Check(!File.Exists(Path.Combine(root, "V3.zip")), "gc dropped assembled zips of dropped versions");
        Check(!File.Exists(Path.Combine(root, "V4.zip")), "gc keeps only one assembled zip");

        var referenced = after
            .SelectMany(v => store.LoadVersion(v) ?? new List<(string, string)>())
            .Select(e => e.Item2)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var orphans = Directory.EnumerateFiles(Path.Combine(root, "blobs"), "*", SearchOption.AllDirectories)
            .Select(Path.GetFileName)
            .Where(name => name != null && !referenced.Contains(name))
            .ToList();

        Check(orphans.Count == 0, $"no orphan blobs after gc ({orphans.Count})");
        Check(deletedBlobs > 0, "gc removed unreferenced blobs");
    }

    private static void EdgeCases(string root)
    {
        var store = new ContentBlobStore(root);

        // A blob that was left empty (interrupted write) must not be treated as present.
        var emptyPath = store.BlobPath("FF00");
        Directory.CreateDirectory(Path.GetDirectoryName(emptyPath)!);
        File.WriteAllBytes(emptyPath, Array.Empty<byte>());
        Check(!store.HasBlob("FF00"), "empty blob counts as missing");

        // Leftover temporary files must be ignored and not reused.
        var hash = Hash(Encoding.UTF8.GetBytes("tmp-test"));
        var tmp = store.BlobPath(hash) + ".tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(tmp)!);
        File.WriteAllText(tmp, "half written");
        Check(!store.HasBlob(hash), "leftover .tmp file is not a blob");
        File.Delete(tmp);

        // Zero byte files are legitimate content and must round trip.
        var zeroData = Array.Empty<byte>();
        var zeroHash = Hash(zeroData);
        store.WriteBlob(zeroHash, zeroData);
        var zipPath = Path.Combine(root, "zero.zip");
        using (var fs = File.Create(zipPath))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            ContentZipAssembler.WriteFromBlobs(store, zip, new List<(string, string)> { ("empty.txt", zeroHash) });

        using (var zip = ZipFile.OpenRead(zipPath))
            Check(zip.GetEntry("empty.txt")?.Length == 0, "zero byte file round trips");

        // Paths with spaces/unicode survive.
        var data = RandomBytes(new Random(5), 128);
        var dataHash = Hash(data);
        store.WriteBlob(dataHash, data);
        var unicodePath = Path.Combine(root, "unicode.zip");
        const string name = "Textures/Метка/объект 1.png";
        using (var fs = File.Create(unicodePath))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            ContentZipAssembler.WriteFromBlobs(store, zip, new List<(string, string)> { (name, dataHash) });

        using (var zip = ZipFile.OpenRead(unicodePath))
            Check(zip.GetEntry(name) != null, "unicode/space paths survive assembly");

        // Missing blob must throw instead of writing a broken entry.
        var threw = false;
        try
        {
            using var fs = File.Create(Path.Combine(root, "missing.zip"));
            using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
            ContentZipAssembler.WriteFromBlobs(store, zip, new List<(string, string)> { ("nope.bin", "0123") });
        }
        catch
        {
            threw = true;
        }

        Check(threw, "assembling from a missing blob throws");
    }

    private static void CompressionChoice(string root)
    {
        var store = new ContentBlobStore(root);
        var compressible = Enumerable.Repeat((byte) 0x41, 65536).ToArray();
        var random = RandomBytes(new Random(11), 65536);

        var ymlHash = Hash(compressible);
        var pngHash = Hash(random);
        store.WriteBlob(ymlHash, compressible);
        store.WriteBlob(pngHash, random);

        var zipPath = Path.Combine(root, "compression.zip");
        using (var fs = File.Create(zipPath))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            ContentZipAssembler.WriteFromBlobs(store, zip, new List<(string, string)>
            {
                ("Prototypes/test.yml", ymlHash),
                ("Textures/test.png", pngHash),
            });
        }

        using var read = ZipFile.OpenRead(zipPath);
        var yml = read.GetEntry("Prototypes/test.yml")!;
        var png = read.GetEntry("Textures/test.png")!;

        Check(yml.CompressedLength < yml.Length, "text files are compressed in the zip");
        Check(png.CompressedLength >= png.Length, "already compressed files are stored as-is");
    }

    private static void Scale(string root)
    {
        // Optional: run against a real manifest if one was dumped next to the tests.
        var manifest = Environment.GetEnvironmentVariable("CONTENT_MANIFEST")
                       ?? Path.Combine(AppContext.BaseDirectory, "manifest-real.txt");

        if (!File.Exists(manifest))
        {
            Console.WriteLine("skip scale test (set CONTENT_MANIFEST to a 'Robust Content Manifest 1' dump)");
            return;
        }

        var entries = File.ReadAllLines(manifest)
            .Skip(1)
            .Where(line => line.Contains(' '))
            .Select(line =>
            {
                var sep = line.IndexOf(' ');
                return (Path: line[(sep + 1)..].Trim(), Hash: line[..sep]);
            })
            .ToList();

        Console.WriteLine($"manifest: {entries.Count} entries");
        var store = new ContentBlobStore(Path.Combine(root, "scale"));
        var sample = entries.Take(2000).ToList();

        foreach (var (path, hash) in sample)
            store.WriteBlob(hash, Encoding.UTF8.GetBytes(path));

        var zipPath = Path.Combine(root, "scale.zip");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        using (var fs = File.Create(zipPath))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            ContentZipAssembler.WriteFromBlobs(store, zip, sample);
        sw.Stop();

        Console.WriteLine($"assembled {sample.Count} files in {sw.ElapsedMilliseconds} ms ({new FileInfo(zipPath).Length / 1024} KiB)");
        Check(File.Exists(zipPath) && new FileInfo(zipPath).Length > 0, "scale assembly produced a zip");

        var missing = entries.Count(e => !store.HasBlob(e.Hash));
        Check(missing == entries.Count - sample.Count, "blob lookup scales to the whole manifest");
    }
}
