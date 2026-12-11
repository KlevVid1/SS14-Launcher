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

    public static ScanResult Scan(Context context, global::Android.Net.Uri treeUri)
    {
        var rootDocId = DocumentsContract.GetTreeDocumentId(treeUri);
        if (string.IsNullOrEmpty(rootDocId))
            return ScanResult.Empty;

        // 1) resources.zip directly in the picked folder.
        if (FindChild(context, treeUri, rootDocId, ZipFileName, out _) is { } zipId)
            return new ScanResult(ContentKind.Zip, zipId, ZipFileName);

        // 2) Resources/ with manifest.yml directly in the picked folder.
        if (FindChild(context, treeUri, rootDocId, ResourcesDirName, out var resMime) is { } resId &&
            string.Equals(resMime, DocumentsContract.Document.MimeTypeDir, StringComparison.Ordinal) &&
            HasChild(context, treeUri, resId, ManifestFileName))
        {
            return new ScanResult(ContentKind.Directory, resId, ResourcesDirName);
        }

        // 3) One level down (e.g. the game subfolder inside a Steam install).
        foreach (var (name, docId) in ListDirectories(context, treeUri, rootDocId))
        {
            if (FindChild(context, treeUri, docId, ZipFileName, out _) is { } nestedZip)
                return new ScanResult(ContentKind.Zip, nestedZip, $"{name}/{ZipFileName}");

            if (FindChild(context, treeUri, docId, ResourcesDirName, out var nestedMime) is { } nestedRes &&
                string.Equals(nestedMime, DocumentsContract.Document.MimeTypeDir, StringComparison.Ordinal) &&
                HasChild(context, treeUri, nestedRes, ManifestFileName))
            {
                return new ScanResult(ContentKind.Directory, nestedRes, $"{name}/{ResourcesDirName}");
            }
        }

        return ScanResult.Empty;
    }

    public static void SaveSelection(Context context, global::Android.Net.Uri treeUri, string displayName, ScanResult scan, string importedPath)
    {
        context.GetSharedPreferences(PrefsName, FileCreationMode.Private)?.Edit()?
            .PutString(KeyUri, treeUri.ToString())?
            .PutString(KeyName, displayName)?
            .PutString(KeyKind, scan.Kind == ContentKind.Zip ? "zip" : "dir")?
            .PutString(KeyPath, importedPath)?
            .PutBoolean(KeyPrompted, true)?
            .Apply();
    }

    public static string Import(Context context, global::Android.Net.Uri treeUri, ScanResult scan, string filesDir)
    {
        var root = GetContentRoot(filesDir);
        if (Directory.Exists(root))
            Directory.Delete(root, true);
        Directory.CreateDirectory(root);

        if (scan.Kind == ContentKind.Zip)
        {
            var target = GetZipPath(filesDir);
            using var input = OpenDocument(context, treeUri, scan.SourceDocId) ??
                              throw new IOException("Cannot open resources.zip");
            using var output = File.Create(target);
            input.CopyTo(output);
            if (output.Length == 0)
                throw new IOException("resources.zip is empty");
            return target;
        }

        var dirTarget = GetDirPath(filesDir);
        Directory.CreateDirectory(dirTarget);
        var copied = 0;
        CopyDirectory(context, treeUri, scan.SourceDocId, dirTarget, ref copied);
        if (copied == 0)
            throw new IOException("Resources folder is empty");
        return dirTarget;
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
