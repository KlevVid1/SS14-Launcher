using System.IO.Compression;
using System;
using System.IO;
using Android.Content;
using Android.Provider;
using Path = System.IO.Path;

namespace Content.Android.Launcher.Storage;

// Lets the user point the launcher at a folder with the game files (Steam
// install / copied client) and imports the resource pack into app storage,
// because Android cannot mount content:// URIs on the native side.
public static class GameFolderStorage
{
    public const string PrefsName = "ss14_game_folder";
    public const string KeyUri = "folder_uri";
    public const string KeyName = "folder_name";
    public const string KeyKind = "content_kind"; // "zip" | "dir"
    public const string KeyPath = "content_path";
    public const string KeyUseLocal = "use_local_content";
    public const string KeyPrompted = "prompted";

    public const string ZipFileName = "resources.zip";
    public const string ResourcesDirName = "Resources";
    public const string ManifestFileName = "manifest.yml";

    public enum ContentKind
    {
        None,
        Zip,
        Directory
    }

    public sealed record ScanResult(ContentKind Kind, string SourceDocId, string SourceName)
    {
        public static readonly ScanResult Empty = new(ContentKind.None, string.Empty, string.Empty);
        public bool Found => Kind != ContentKind.None;
    }

    public static string GetContentRoot(string filesDir) => Path.Combine(filesDir, "game_content");

    public static string GetZipPath(string filesDir) => Path.Combine(GetContentRoot(filesDir), ZipFileName);

    public static string GetDirPath(string filesDir) => Path.Combine(GetContentRoot(filesDir), ResourcesDirName);

    public static (ContentKind Kind, string Path)? GetLocalContent(Context context)
    {
        var filesDir = context.FilesDir?.AbsolutePath;
        if (string.IsNullOrEmpty(filesDir))
            return null;

        var prefs = context.GetSharedPreferences(PrefsName, FileCreationMode.Private);
        var kind = prefs?.GetString(KeyKind, null);
        var path = prefs?.GetString(KeyPath, null);
        if (string.IsNullOrEmpty(kind) || string.IsNullOrEmpty(path))
            return null;

        if (kind == "zip" && File.Exists(path) && new FileInfo(path).Length > 0)
            return (ContentKind.Zip, path);
        if (kind == "dir" && File.Exists(Path.Combine(path, ManifestFileName)))
            return (ContentKind.Directory, path);

        return null;
    }

    public static bool UseLocalContent(Context context)
    {
        var prefs = context.GetSharedPreferences(PrefsName, FileCreationMode.Private);
        return prefs?.GetBoolean(KeyUseLocal, true) ?? true;
    }

    public static void SetUseLocalContent(Context context, bool value)
    {
        context.GetSharedPreferences(PrefsName, FileCreationMode.Private)
            ?.Edit()?.PutBoolean(KeyUseLocal, value)?.Apply();
    }

    public static string? GetFolderLabel(Context context)
    {
        var prefs = context.GetSharedPreferences(PrefsName, FileCreationMode.Private);
        return prefs?.GetString(KeyName, null);
    }

    public static void Clear(Context context)
    {
        var filesDir = context.FilesDir?.AbsolutePath;
        var prefs = context.GetSharedPreferences(PrefsName, FileCreationMode.Private);
        prefs?.Edit()?
            .Remove(KeyUri)?
            .Remove(KeyName)?
            .Remove(KeyKind)?
            .Remove(KeyPath)?
            .Apply();

        if (string.IsNullOrEmpty(filesDir))
            return;

        try
        {
            var root = GetContentRoot(filesDir);
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
        catch
        {
        }
    }

    public static bool WasPrompted(Context context) =>
        context.GetSharedPreferences(PrefsName, FileCreationMode.Private)?.GetBoolean(KeyPrompted, false) ?? false;

    public static void MarkPrompted(Context context) =>
        context.GetSharedPreferences(PrefsName, FileCreationMode.Private)?.Edit()?.PutBoolean(KeyPrompted, true)?.Apply();

    // ---- SAF scanning ----

    private static string? FindChild(Context context, global::Android.Net.Uri treeUri, string parentDocId, string name, out string? mime)
    {
        mime = null;
        var childrenUri = DocumentsContract.BuildChildDocumentsUriUsingTree(treeUri, parentDocId);
        if (childrenUri == null || context.ContentResolver == null)
            return null;

        string[] projection =
        [
            DocumentsContract.Document.ColumnDocumentId,
            DocumentsContract.Document.ColumnDisplayName,
            DocumentsContract.Document.ColumnMimeType
        ];

        using var cursor = context.ContentResolver.Query(childrenUri, projection, null, null, null);
        if (cursor == null)
            return null;

        var idCol = cursor.GetColumnIndex(DocumentsContract.Document.ColumnDocumentId);
        var nameCol = cursor.GetColumnIndex(DocumentsContract.Document.ColumnDisplayName);
        var mimeCol = cursor.GetColumnIndex(DocumentsContract.Document.ColumnMimeType);

        while (cursor.MoveToNext())
        {
            var childName = nameCol >= 0 ? cursor.GetString(nameCol) : null;
            if (!string.Equals(childName, name, StringComparison.OrdinalIgnoreCase))
                continue;

            mime = mimeCol >= 0 ? cursor.GetString(mimeCol) : null;
            return idCol >= 0 ? cursor.GetString(idCol) : null;
        }

        return null;
    }

    private static bool HasChild(Context context, global::Android.Net.Uri treeUri, string parentDocId, string name) =>
        FindChild(context, treeUri, parentDocId, name, out _) != null;

    private static List<(string Name, string DocId)> ListFiles(
        Context context, global::Android.Net.Uri treeUri, string parentDocId)
    {
        var result = new List<(string, string)>();
        var childrenUri = DocumentsContract.BuildChildDocumentsUriUsingTree(treeUri, parentDocId);
        if (childrenUri == null || context.ContentResolver == null)
            return result;

        string[] projection =
        [
            DocumentsContract.Document.ColumnDocumentId,
            DocumentsContract.Document.ColumnDisplayName,
            DocumentsContract.Document.ColumnMimeType
        ];

        using var cursor = context.ContentResolver.Query(childrenUri, projection, null, null, null);
        if (cursor == null)
            return result;

        var idCol = cursor.GetColumnIndex(DocumentsContract.Document.ColumnDocumentId);
        var nameCol = cursor.GetColumnIndex(DocumentsContract.Document.ColumnDisplayName);
        var mimeCol = cursor.GetColumnIndex(DocumentsContract.Document.ColumnMimeType);

        while (cursor.MoveToNext())
        {
            var mime = mimeCol >= 0 ? cursor.GetString(mimeCol) : null;
            if (string.Equals(mime, DocumentsContract.Document.MimeTypeDir, StringComparison.Ordinal))
                continue;

            var id = idCol >= 0 ? cursor.GetString(idCol) : null;
            var name = nameCol >= 0 ? cursor.GetString(nameCol) : null;
            if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(name))
                result.Add((name, id));
        }

        return result;
    }

    private static List<(string Name, string DocId)> ListDirectories(
        Context context, global::Android.Net.Uri treeUri, string parentDocId)
    {
        var result = new List<(string, string)>();
        var childrenUri = DocumentsContract.BuildChildDocumentsUriUsingTree(treeUri, parentDocId);
        if (childrenUri == null || context.ContentResolver == null)
            return result;

        string[] projection =
        [
            DocumentsContract.Document.ColumnDocumentId,
            DocumentsContract.Document.ColumnDisplayName,
            DocumentsContract.Document.ColumnMimeType
        ];

        using var cursor = context.ContentResolver.Query(childrenUri, projection, null, null, null);
        if (cursor == null)
            return result;

        var idCol = cursor.GetColumnIndex(DocumentsContract.Document.ColumnDocumentId);
        var nameCol = cursor.GetColumnIndex(DocumentsContract.Document.ColumnDisplayName);
        var mimeCol = cursor.GetColumnIndex(DocumentsContract.Document.ColumnMimeType);

        while (cursor.MoveToNext())
        {
            var mime = mimeCol >= 0 ? cursor.GetString(mimeCol) : null;
            if (!string.Equals(mime, DocumentsContract.Document.MimeTypeDir, StringComparison.Ordinal))
                continue;

            var id = idCol >= 0 ? cursor.GetString(idCol) : null;
            var name = nameCol >= 0 ? cursor.GetString(nameCol) : null;
            if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(name))
                result.Add((name, id));
        }

        return result;
    }

    private static readonly string[] ArchiveNames = ["resources.zip", "client.zip", "content.zip"];

    // Scans the picked tree (and nested folders, e.g. a whole Steam install) for
    // usable content: Resources/manifest.yml, resources.zip or a client/content zip.
    public static ScanResult Scan(Context context, global::Android.Net.Uri treeUri, int maxDepth = 4)
    {
        var rootDocId = DocumentsContract.GetTreeDocumentId(treeUri);
        if (string.IsNullOrEmpty(rootDocId))
            return ScanResult.Empty;

        var queue = new Queue<(string DocId, string Path, int Depth)>();
        queue.Enqueue((rootDocId, string.Empty, 0));

        while (queue.Count > 0)
        {
            var (docId, path, depth) = queue.Dequeue();

            // 1) Resources/ with manifest.yml
            if (FindChild(context, treeUri, docId, ResourcesDirName, out var resMime) is { } resId &&
                string.Equals(resMime, DocumentsContract.Document.MimeTypeDir, StringComparison.Ordinal) &&
                HasChild(context, treeUri, resId, ManifestFileName))
            {
                return new ScanResult(ContentKind.Directory, resId, Join(path, ResourcesDirName));
            }

            // 2) Known archive names (resources.zip / client.zip / content.zip)
            foreach (var archive in ArchiveNames)
            {
                if (FindChild(context, treeUri, docId, archive, out var archiveMime) is { } archiveId &&
                    !string.Equals(archiveMime, DocumentsContract.Document.MimeTypeDir, StringComparison.Ordinal))
                {
                    return new ScanResult(ContentKind.Zip, archiveId, Join(path, archive));
                }
            }

            // 3) Any .zip at shallow depth whose name hints at game content
            if (depth <= 2)
            {
                foreach (var (name, childId) in ListFiles(context, treeUri, docId))
                {
                    if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var lower = name.ToLowerInvariant();
                    if (lower.Contains("resource") || lower.Contains("client") || lower.Contains("content") || lower.Contains("ss14"))
                        return new ScanResult(ContentKind.Zip, childId, Join(path, name));
                }
            }

            if (depth >= maxDepth)
                continue;

            foreach (var (name, childId) in ListDirectories(context, treeUri, docId))
            {
                if (name.Equals("Android", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("DCIM", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Music", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Movies", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Pictures", StringComparison.OrdinalIgnoreCase))
                    continue;

                queue.Enqueue((childId, Join(path, name), depth + 1));
            }
        }

        return ScanResult.Empty;
    }

    private static string Join(string a, string b) => string.IsNullOrEmpty(a) ? b : $"{a}/{b}";

    public static void SaveSelection(Context context, global::Android.Net.Uri treeUri, string displayName, ContentKind kind, string importedPath)
    {
        context.GetSharedPreferences(PrefsName, FileCreationMode.Private)?.Edit()?
            .PutString(KeyUri, treeUri.ToString())?
            .PutString(KeyName, displayName)?
            .PutString(KeyKind, kind == ContentKind.Zip ? "zip" : "dir")?
            .PutString(KeyPath, importedPath)?
            .PutBoolean(KeyPrompted, true)?
            .Apply();
    }

    // Imports the scanned source. A zip is inspected: archives that contain
    // Resources/manifest.yml (client.zip) are extracted, plain resource packs
    // (resources.zip with manifest.yml at the root) are mounted as a zip.
    public static (ContentKind Kind, string Path) Import(
        Context context, global::Android.Net.Uri treeUri, ScanResult scan, string filesDir)
    {
        var root = GetContentRoot(filesDir);
        if (Directory.Exists(root))
            Directory.Delete(root, true);
        Directory.CreateDirectory(root);

        if (scan.Kind == ContentKind.Zip)
        {
            using var input = OpenDocument(context, treeUri, scan.SourceDocId) ??
                              throw new IOException("Cannot open archive");
            return ImportArchive(input, filesDir);
        }

        var dirTarget = GetDirPath(filesDir);
        Directory.CreateDirectory(dirTarget);
        var copied = 0;
        CopyDirectory(context, treeUri, scan.SourceDocId, dirTarget, ref copied);
        if (copied == 0)
            throw new IOException("Resources folder is empty");
        return (ContentKind.Directory, dirTarget);
    }

    // Imports a zip the user picked directly from a file manager.
    public static (ContentKind Kind, string Path) ImportArchive(Stream input, string filesDir)
    {
        var root = GetContentRoot(filesDir);
        Directory.CreateDirectory(root);

        var tempZip = Path.Combine(root, ".import.zip");
        using (var output = File.Create(tempZip))
            input.CopyTo(output);

        try
        {
            using var archive = System.IO.Compression.ZipFile.OpenRead(tempZip);
            var entries = archive.Entries
                .Where(e => !string.IsNullOrEmpty(e.Name))
                .ToList();

            // client.zip style: .../Resources/manifest.yml
            var resourcesManifest = entries.FirstOrDefault(e =>
                e.FullName.Replace('\\', '/').EndsWith($"{ResourcesDirName}/{ManifestFileName}", StringComparison.OrdinalIgnoreCase));
            var rootManifest = entries.FirstOrDefault(e =>
                e.FullName.Replace('\\', '/').Equals(ManifestFileName, StringComparison.OrdinalIgnoreCase));

            if (resourcesManifest != null)
            {
                var normalized = resourcesManifest.FullName.Replace('\\', '/');
                var prefix = normalized[..(normalized.Length - ManifestFileName.Length)];
                var dirTarget = GetDirPath(filesDir);
                if (Directory.Exists(dirTarget))
                    Directory.Delete(dirTarget, true);
                Directory.CreateDirectory(dirTarget);

                var extracted = 0;
                foreach (var entry in entries)
                {
                    var name = entry.FullName.Replace('\\', '/');
                    if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        continue;

                    var relative = name[prefix.Length..].TrimStart('/');
                    if (relative.Length == 0)
                        continue;

                    var target = Path.GetFullPath(Path.Combine(dirTarget, relative));
                    if (!target.StartsWith(Path.GetFullPath(dirTarget), StringComparison.Ordinal))
                        continue; // zip slip guard

                    var targetDir = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(targetDir))
                        Directory.CreateDirectory(targetDir);

                    entry.ExtractToFile(target, overwrite: true);
                    extracted++;
                }

                if (extracted == 0 || !File.Exists(Path.Combine(dirTarget, ManifestFileName)))
                    throw new InvalidDataException("Archive has no Resources/manifest.yml");

                File.Delete(tempZip);
                return (ContentKind.Directory, dirTarget);
            }

            if (rootManifest != null)
            {
                var target = GetZipPath(filesDir);
                if (File.Exists(target))
                    File.Delete(target);
                File.Move(tempZip, target, overwrite: true);
                return (ContentKind.Zip, target);
            }

            throw new InvalidDataException("Archive does not contain manifest.yml");
        }
        finally
        {
            try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
        }
    }

    private static Stream? OpenDocument(Context context, global::Android.Net.Uri treeUri, string docId)
    {
        var uri = DocumentsContract.BuildDocumentUriUsingTree(treeUri, docId);
        return uri == null ? null : context.ContentResolver?.OpenInputStream(uri);
    }

    private static void CopyDirectory(
        Context context,
        global::Android.Net.Uri treeUri,
        string docId,
        string localDir,
        ref int copied)
    {
        var childrenUri = DocumentsContract.BuildChildDocumentsUriUsingTree(treeUri, docId);
        if (childrenUri == null || context.ContentResolver == null)
            return;

        string[] projection =
        [
            DocumentsContract.Document.ColumnDocumentId,
            DocumentsContract.Document.ColumnDisplayName,
            DocumentsContract.Document.ColumnMimeType
        ];

        using var cursor = context.ContentResolver.Query(childrenUri, projection, null, null, null);
        if (cursor == null)
            return;

        var idCol = cursor.GetColumnIndex(DocumentsContract.Document.ColumnDocumentId);
        var nameCol = cursor.GetColumnIndex(DocumentsContract.Document.ColumnDisplayName);
        var mimeCol = cursor.GetColumnIndex(DocumentsContract.Document.ColumnMimeType);

        while (cursor.MoveToNext())
        {
            var childId = idCol >= 0 ? cursor.GetString(idCol) : null;
            var name = nameCol >= 0 ? cursor.GetString(nameCol) : null;
            var mime = mimeCol >= 0 ? cursor.GetString(mimeCol) : null;
            if (string.IsNullOrEmpty(childId) || string.IsNullOrEmpty(name))
                continue;

            if (string.Equals(mime, DocumentsContract.Document.MimeTypeDir, StringComparison.Ordinal))
            {
                var subDir = Path.Combine(localDir, name);
                Directory.CreateDirectory(subDir);
                CopyDirectory(context, treeUri, childId, subDir, ref copied);
                continue;
            }

            try
            {
                using var input = OpenDocument(context, treeUri, childId);
                if (input == null)
                    continue;
                using var output = File.Create(Path.Combine(localDir, name));
                input.CopyTo(output);
                copied++;
            }
            catch
            {
                // Skip unreadable entries instead of failing the whole import.
            }
        }
    }
}
