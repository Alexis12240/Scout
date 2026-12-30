using Microsoft.Data.Sqlite;

namespace Scout.Core;

public sealed partial class IndexStore
{
    /// <summary>Entries of one folder compared for its receipt; a larger one keeps the sweep.</summary>
    internal const int FolderReceiptLimit = 8192;

    enum FolderReceipt { Settled, Pending, MissingFile, Unlisted }

    /// <summary>
    /// Whether the catalog already describes what is directly inside a folder. Windows reports a
    /// folder as changed every time something is created, deleted or renamed in it, and those
    /// entries have events of their own: once they are cataloged the folder's event has nothing
    /// left to say, and it does not need every selected folder swept. A subfolder nobody has
    /// cataloged (a tree moved in whole) leaves it unlisted.
    /// </summary>
    FolderReceipt CompareFolder(SqliteConnection db, string folder, string root, CancellationToken token)
    {
        if (!foldersAvailable) return FolderReceipt.Pending;
        var known = ImmediateEntries(db, folder, token);
        if (known is null) return FolderReceipt.Pending;
        int seen = 0;
        bool pending = false, missingFile = false, unlisted = false;
        // Hidden entries are listed too, so that they can be told apart; any unreadable one throws.
        var options = new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0, ReturnSpecialDirectories = false };
        foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", options))
        {
            token.ThrowIfCancellationRequested();
            if (++seen > FolderReceiptLimit) return FolderReceipt.Pending;
            string path = NormalizePath(entry.FullName);
            if ((entry.Attributes & (FileAttributes.Hidden | FileAttributes.ReparsePoint)) != 0 || Excluded(path, root)) continue;
            bool directory = (entry.Attributes & FileAttributes.Directory) != 0;
            if (!known.Remove(path, out var row) || row.Folder != directory)
            {
                if (directory) unlisted = true;
                else missingFile = true;
                continue;
            }
            if (Same(entry, directory, row)) continue;
            // The listing may lag behind a file that is still open: ask the entry itself.
            entry.Refresh();
            if (!entry.Exists || !Same(entry, directory, row)) pending = true;
        }
        if (unlisted) return FolderReceipt.Unlisted;
        if (missingFile) return FolderReceipt.MissingFile;
        return pending || known.Count > 0 ? FolderReceipt.Pending : FolderReceipt.Settled;

        static bool Same(FileSystemInfo entry, bool directory, (bool Folder, long Stamp, long Bytes) row)
            => entry.LastWriteTimeUtc.Ticks == row.Stamp && (directory || ((FileInfo)entry).Length == row.Bytes);
    }

    /// <summary>What the catalog holds directly under a folder, skipping over whole subtrees by
    /// the path index; null above the limit.</summary>
    Dictionary<string, (bool Folder, long Stamp, long Bytes)>? ImmediateEntries(SqliteConnection db, string folder, CancellationToken token)
    {
        var (start, end) = CatalogPathRange.Bounds(folder);
        char separator = Path.DirectorySeparatorChar;
        var found = new Dictionary<string, (bool, long, long)>(StringComparer.OrdinalIgnoreCase);
        foreach (bool folders in new[] { false, true })
        {
            using var c = db.CreateCommand();
            c.CommandText = folders
                ? "SELECT path,stamp,0 FROM catalog_folders WHERE path>=$from AND path<$to ORDER BY path LIMIT 1"
                : "SELECT path,stamp,bytes FROM files WHERE path>=$from AND path<$to ORDER BY path LIMIT 1";
            var from = c.Parameters.Add("$from", SqliteType.Text);
            c.Parameters.AddWithValue("$to", end);
            string at = start;
            for (int steps = 0; ; steps++)
            {
                token.ThrowIfCancellationRequested();
                if (steps > 2 * FolderReceiptLimit) return null;
                from.Value = at;
                using var row = c.ExecuteReader();
                if (!row.Read()) break;
                string path = row.GetString(0);
                int deeper = path.IndexOf(separator, start.Length);
                if (deeper >= 0)
                {
                    at = path[..deeper] + (char)(separator + 1);
                    continue;
                }
                found[path] = (folders, row.GetInt64(1), row.GetInt64(2));
                // No name holds U+0001: this is the first position after the path itself.
                at = path + '\u0001';
            }
        }
        return found;
    }
}
