using Microsoft.Data.Sqlite;
namespace Scout.Core;
public sealed class IndexStore
{
    readonly string connectionString;
    readonly SemaphoreSlim writer = new(1);
    public IndexStore(string database)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(database))!);
        connectionString = new SqliteConnectionStringBuilder { DataSource = database, DefaultTimeout = 10 }.ToString();
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS files(id INTEGER PRIMARY KEY, path TEXT NOT NULL UNIQUE COLLATE NOCASE,
                name TEXT NOT NULL, root TEXT NOT NULL, stamp INTEGER NOT NULL, bytes INTEGER NOT NULL, body TEXT NOT NULL);
            CREATE VIRTUAL TABLE IF NOT EXISTS search USING fts5(name, path, body, content='files', content_rowid='id', tokenize='unicode61 remove_diacritics 2');
            CREATE TRIGGER IF NOT EXISTS files_ai AFTER INSERT ON files BEGIN INSERT INTO search(rowid,name,path,body) VALUES(new.id,new.name,new.path,new.body); END;
            CREATE TRIGGER IF NOT EXISTS files_ad AFTER DELETE ON files BEGIN INSERT INTO search(search,rowid,name,path,body) VALUES('delete',old.id,old.name,old.path,old.body); END;
            CREATE TRIGGER IF NOT EXISTS files_au AFTER UPDATE ON files BEGIN
                INSERT INTO search(search,rowid,name,path,body) VALUES('delete',old.id,old.name,old.path,old.body);
                INSERT INTO search(rowid,name,path,body) VALUES(new.id,new.name,new.path,new.body); END;
            """;
        command.ExecuteNonQuery();
    }
    SqliteConnection Open() { var db = new SqliteConnection(connectionString); db.Open(); return db; }
    public int Count() { using var db = Open(); using var c = db.CreateCommand(); c.CommandText = "SELECT count(*) FROM files"; return Convert.ToInt32(c.ExecuteScalar()); }
    public List<Hit> Search(string text, string? root = null)
    {
        if(System.Text.RegularExpressions.Regex.IsMatch(text.Trim(),@"^\.[\p{L}\p{N}]{1,12}$"))return SearchExtension(text.Trim(),root);
        var query = Queries.ToFts(text);
        if (query is null) return [];
        using var db = Open(); using var c = db.CreateCommand();
        c.CommandText = """
            SELECT f.name,f.path,f.root,snippet(search,2,'[',']',' … ',32)
            FROM search JOIN files f ON f.id=search.rowid
            WHERE search MATCH $q AND ($root IS NULL OR f.root=$root)
            ORDER BY bm25(search,8.0,2.0,1.0) LIMIT 80
            """;
        c.Parameters.AddWithValue("$q", query); c.Parameters.AddWithValue("$root", (object?)root ?? DBNull.Value);
        using var r = c.ExecuteReader(); var result = new List<Hit>();
        while (r.Read()) result.Add(new(r.GetString(0), r.GetString(1), System.IO.Path.GetFileName(r.GetString(2)), r.GetString(3), "Archivo"));
        return result;
    }
    List<Hit> SearchExtension(string extension,string? root)
    {
        using var db=Open();using var command=db.CreateCommand();
        command.CommandText="SELECT name,path,root FROM files WHERE substr(name,-length($ext))=$ext COLLATE NOCASE AND ($root IS NULL OR root=$root) ORDER BY name LIMIT 80";
        command.Parameters.AddWithValue("$ext",extension);command.Parameters.AddWithValue("$root",(object?)root??DBNull.Value);
        var hits=new List<Hit>();using var reader=command.ExecuteReader();
        while(reader.Read())hits.Add(new(reader.GetString(0),reader.GetString(1),System.IO.Path.GetFileName(reader.GetString(2)),"","Archivo"));return hits;
    }
    public List<IndexedDocument> Documents()
    {
        using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT path,name,root,stamp,bytes,length(body) FROM files WHERE length(trim(body))>0 ORDER BY root,name";
        var result=new List<IndexedDocument>();using var r=c.ExecuteReader();while(r.Read())result.Add(new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetInt64(3),r.GetInt64(4),r.GetInt32(5)));return result;
    }
    public string DocumentBody(string path)
    {using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT body FROM files WHERE path=$p";c.Parameters.AddWithValue("$p",path);return c.ExecuteScalar() as string??"";}
    static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    { ".git", ".vs", ".venv", "venv", "node_modules", "bin", "obj", "build", "dist", "__pycache__", "target", ".pio", ".next", "vendor", "Debug", "Release", "CMakeFiles", "packages", "site-packages", "__pypackages__" };
    static bool Sensitive(string name) => name.StartsWith('.') || name.EndsWith(".pem", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".key", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase)
        || name.Equals("credentials.json", StringComparison.OrdinalIgnoreCase);
    public IReadOnlyList<string> ExcludedFolders { get; set; } = Array.Empty<string>();
    public async Task IndexAsync(IEnumerable<string> selectedRoots, IProgress<IndexProgress>? progress, CancellationToken token)
    {
        await writer.WaitAsync(token);
        try { await Task.Run(() => Index(selectedRoots.ToArray(), progress, token), token); }
        finally { writer.Release(); }
    }
    void Index(string[] selectedRoots, IProgress<IndexProgress>? progress, CancellationToken token)
    {
        using var db = Open(); int scanned = 0, updated = 0, errors = 0;
        var roots = selectedRoots.Select(System.IO.Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var root in roots)
        {
            token.ThrowIfCancellationRequested();
            if (!Directory.Exists(root)) { errors++; continue; } // Offline roots retain their index.
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var failed = new List<string>(); var pending = new Stack<string>(); pending.Push(root);
            while (pending.TryPop(out var directory))
            {
                if(ExcludedFolders.Any(folder=>directory.Equals(folder,StringComparison.OrdinalIgnoreCase)||directory.StartsWith(folder.TrimEnd(System.IO.Path.DirectorySeparatorChar)+System.IO.Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)))continue;
                token.ThrowIfCancellationRequested();
                string[] entries;
                try { entries = Directory.GetFileSystemEntries(directory); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed.Add(directory); errors++; continue; }
                foreach (var path in entries)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var attributes = File.GetAttributes(path);
                        if ((attributes & FileAttributes.Directory) != 0)
                        {
                            var name = System.IO.Path.GetFileName(path);
                            if (!ExcludedFolders.Any(folder=>path.Equals(folder,StringComparison.OrdinalIgnoreCase)||path.StartsWith(folder.TrimEnd(System.IO.Path.DirectorySeparatorChar)+System.IO.Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) && !SkippedDirectories.Contains(name) && !name.StartsWith('.') && (attributes & (FileAttributes.ReparsePoint | FileAttributes.Hidden)) == 0) pending.Push(path);
                            continue;
                        }
                        if (Sensitive(System.IO.Path.GetFileName(path)) || (attributes & (FileAttributes.ReparsePoint | FileAttributes.Hidden)) != 0) continue;
                        seen.Add(path); scanned++;
                        var info = new FileInfo(path); long stamp = info.LastWriteTimeUtc.Ticks, bytes = info.Length;
                        using var check = db.CreateCommand();
                        check.CommandText = "SELECT stamp,bytes,root FROM files WHERE path=$path";
                        check.Parameters.AddWithValue("$path", path);
                        bool unchanged;
                        using (var r = check.ExecuteReader()) unchanged = r.Read() && r.GetInt64(0) == stamp && r.GetInt64(1) == bytes && r.GetString(2) == root;
                        if (!unchanged)
                        {
                            var body = "";
                            try { body = ContentReader.Read(path); }
                            catch (Exception) { errors++; stamp = -1; } // Keep filename searchable; retry extraction next scan.
                            using var insert = db.CreateCommand();
                            insert.CommandText = """
                                INSERT INTO files(path,name,root,stamp,bytes,body) VALUES($path,$name,$root,$stamp,$bytes,$body)
                                ON CONFLICT(path) DO UPDATE SET name=excluded.name,root=excluded.root,stamp=excluded.stamp,bytes=excluded.bytes,body=excluded.body
                                """;
                            insert.Parameters.AddWithValue("$path", path); insert.Parameters.AddWithValue("$name", info.Name);
                            insert.Parameters.AddWithValue("$root", root); insert.Parameters.AddWithValue("$stamp", stamp);
                            insert.Parameters.AddWithValue("$bytes", bytes); insert.Parameters.AddWithValue("$body", body); insert.ExecuteNonQuery(); updated++;
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    { seen.Add(path); errors++; }
                    if (scanned % 25 == 0) progress?.Report(new(scanned, updated, errors, path));
                }
            }
            // Only reconcile fully visited areas; preserve inaccessible subtrees.
            var stale = new List<string>();
            using (var c = db.CreateCommand())
            {
                c.CommandText = "SELECT path FROM files WHERE root=$root"; c.Parameters.AddWithValue("$root", root);
                using var r = c.ExecuteReader(); while (r.Read())
                {
                    var path = r.GetString(0);
                    if (!seen.Contains(path) && !failed.Any(d => path.StartsWith(d + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))) stale.Add(path);
                }
            }
            using var transaction = db.BeginTransaction();
            foreach (var path in stale) { token.ThrowIfCancellationRequested(); using var c = db.CreateCommand(); c.Transaction = transaction; c.CommandText = "DELETE FROM files WHERE path=$p"; c.Parameters.AddWithValue("$p", path); c.ExecuteNonQuery(); }
            transaction.Commit();
        }
        token.ThrowIfCancellationRequested();
        // Removing a configured root removes its records, not the user's files.
        using (var c = db.CreateCommand())
        {
            c.CommandText = "SELECT DISTINCT root FROM files";
            var removed = new List<string>(); using (var r = c.ExecuteReader()) while (r.Read()) if (!roots.Contains(r.GetString(0), StringComparer.OrdinalIgnoreCase)) removed.Add(r.GetString(0));
            foreach (var root in removed) { using var delete = db.CreateCommand(); delete.CommandText = "DELETE FROM files WHERE root=$r"; delete.Parameters.AddWithValue("$r", root); delete.ExecuteNonQuery(); }
        }
        progress?.Report(new(scanned, updated, errors, "Listo"));
    }
}
