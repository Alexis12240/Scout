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
            CREATE TRIGGER IF NOT EXISTS files_au AFTER UPDATE OF name,path,body ON files BEGIN
                INSERT INTO search(search,rowid,name,path,body) VALUES('delete',old.id,old.name,old.path,old.body);
                INSERT INTO search(rowid,name,path,body) VALUES(new.id,new.name,new.path,new.body); END;
            """;
        command.ExecuteNonQuery();
        // Metadata-only migrations must not rewrite the entire FTS corpus/WAL.
        // Upgrade the old broad UPDATE trigger before touching any legacy columns.
        using(var trigger=db.CreateCommand())
        {
            trigger.CommandText="SELECT sql FROM sqlite_master WHERE type='trigger' AND name='files_au'";
            var definition=trigger.ExecuteScalar() as string??"";
            if(!definition.Contains("UPDATE OF name,path,body",StringComparison.OrdinalIgnoreCase))
            {
                using var transaction=db.BeginTransaction();using var upgrade=db.CreateCommand();upgrade.Transaction=transaction;
                upgrade.CommandText="""
                    DROP TRIGGER IF EXISTS files_au;
                    CREATE TRIGGER files_au AFTER UPDATE OF name,path,body ON files BEGIN
                        INSERT INTO search(search,rowid,name,path,body) VALUES('delete',old.id,old.name,old.path,old.body);
                        INSERT INTO search(rowid,name,path,body) VALUES(new.id,new.name,new.path,new.body);
                    END;
                    """;
                upgrade.ExecuteNonQuery();transaction.Commit();
            }
        }
        // One-time migration preserves all content and semantic signatures from earlier releases.
        bool hasBodyStamp=false;
        using(var columns=db.CreateCommand()){columns.CommandText="PRAGMA table_info(files)";using var rows=columns.ExecuteReader();while(rows.Read())if(rows.GetString(1)=="body_stamp")hasBodyStamp=true;}
        if(!hasBodyStamp){using var migration=db.CreateCommand();migration.CommandText="ALTER TABLE files ADD COLUMN body_stamp INTEGER NOT NULL DEFAULT -1; UPDATE files SET body_stamp=stamp WHERE stamp>=0";migration.ExecuteNonQuery();}
        bool hasExtension=false;
        using(var columns=db.CreateCommand()){columns.CommandText="PRAGMA table_info(files)";using var rows=columns.ExecuteReader();while(rows.Read())if(rows.GetString(1)=="extension")hasExtension=true;}
        if(!hasExtension)
        {
            db.CreateFunction<string,string>("scout_extension",name=>System.IO.Path.GetExtension(name).ToLowerInvariant());
            using var transaction=db.BeginTransaction();using var migration=db.CreateCommand();migration.Transaction=transaction;
            migration.CommandText="ALTER TABLE files ADD COLUMN extension TEXT NOT NULL DEFAULT '' COLLATE NOCASE; UPDATE files SET extension=scout_extension(name)";migration.ExecuteNonQuery();transaction.Commit();
        }
        using(var index=db.CreateCommand()){index.CommandText="CREATE INDEX IF NOT EXISTS files_extension ON files(extension COLLATE NOCASE,name)";index.ExecuteNonQuery();}

    }
    SqliteConnection Open() { var db = new SqliteConnection(connectionString); db.Open(); return db; }
    public int Count() { using var db = Open(); using var c = db.CreateCommand(); c.CommandText = "SELECT count(*) FROM files"; return Convert.ToInt32(c.ExecuteScalar()); }
    public List<Hit> Search(string text, string? root = null, CancellationToken token = default)
    {
        if(System.Text.RegularExpressions.Regex.IsMatch(text.Trim(),@"^\.[\p{L}\p{N}]{1,12}$"))return SearchExtension(text.Trim(),root,token);
        var query = Queries.ToFts(text);
        if (query is null) return [];
        using var db = Open(); using var c = db.CreateCommand();
        db.CreateFunction<string,int>("scout_library",path=>FileResultRules.IsLibrary(path)?1:0);
        c.CommandText = """
            SELECT f.name,f.path,f.root,snippet(search,2,'[',']',' … ',32)
            FROM search JOIN files f ON f.id=search.rowid
            WHERE search MATCH $q AND ($root IS NULL OR f.root=$root)
            ORDER BY scout_library(f.path),bm25(search,8.0,2.0,1.0) LIMIT 80
            """;
        // Preserve name/path prefix discovery, while very short content terms must
        // match a complete token instead of flooding results with library symbols.
        c.Parameters.AddWithValue("$q", Queries.ToHybridFts(text)); c.Parameters.AddWithValue("$root", (object?)root ?? DBNull.Value);
        token.ThrowIfCancellationRequested(); using var registration=token.Register(c.Cancel);
        using var r = c.ExecuteReader(); var result = new List<Hit>();
        while (r.Read()) {token.ThrowIfCancellationRequested(); result.Add(new(r.GetString(0), r.GetString(1), System.IO.Path.GetFileName(r.GetString(2)), r.GetString(3), "Archivo"));}
        return result;
    }
    public List<Hit> SearchNames(string text,string? root=null,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        if(System.Text.RegularExpressions.Regex.IsMatch(text.Trim(),@"^\.[\p{L}\p{N}]{1,12}$"))return SearchExtension(text.Trim(),root,token);
        var query=Queries.ToFts(text);if(query is null)return [];
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText="SELECT f.name,f.path,f.root FROM search JOIN files f ON f.id=search.rowid WHERE search MATCH $q AND ($root IS NULL OR f.root=$root) ORDER BY CASE WHEN f.id IN (SELECT rowid FROM search WHERE search MATCH $name) THEN 0 ELSE 1 END,bm25(search,8.0,2.0,0.0) LIMIT 80";
        c.Parameters.AddWithValue("$q","{name path} : ("+query+")");c.Parameters.AddWithValue("$name","name : ("+query+")");c.Parameters.AddWithValue("$root",(object?)root??DBNull.Value);
        using var registration=token.Register(c.Cancel);var hits=new List<Hit>();using var rows=c.ExecuteReader();
        while(rows.Read()){token.ThrowIfCancellationRequested();hits.Add(new(rows.GetString(0),rows.GetString(1),System.IO.Path.GetFileName(rows.GetString(2)),"","Archivo"));}return hits;
    }
    List<Hit> SearchExtension(string extension,string? root,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var db=Open();using var command=db.CreateCommand();
        // Prefix matching uses the extension index, and only the final extension:
        // report.pdf.backup must not appear for .pd. Old databases are migrated once.
        command.CommandText="SELECT name,path,root FROM files WHERE extension LIKE $ext AND ($root IS NULL OR root=$root) ORDER BY CASE WHEN extension=$exact THEN 0 ELSE 1 END,name LIMIT 80";
        command.Parameters.AddWithValue("$ext",extension.ToLowerInvariant()+"%");command.Parameters.AddWithValue("$exact",extension.ToLowerInvariant());command.Parameters.AddWithValue("$root",(object?)root??DBNull.Value);
        using var registration=token.Register(command.Cancel);
        var hits=new List<Hit>();using var reader=command.ExecuteReader();
        while(reader.Read()){token.ThrowIfCancellationRequested();hits.Add(new(reader.GetString(0),reader.GetString(1),System.IO.Path.GetFileName(reader.GetString(2)),"","Archivo"));}return hits;
    }
    public List<IndexedDocument> Documents()
    {
        using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT path,name,root,stamp,bytes,length(body) FROM files WHERE length(trim(body))>0 ORDER BY root,name";
        var result=new List<IndexedDocument>();using var r=c.ExecuteReader();while(r.Read())result.Add(new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetInt64(3),r.GetInt64(4),r.GetInt32(5)));return result;
    }
    public string DocumentBody(string path)
    {using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT body FROM files WHERE path=$p";c.Parameters.AddWithValue("$p",path);return c.ExecuteScalar() as string??"";}
    public string? DocumentBodySnapshot(IndexedDocument document)
    {
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText="SELECT body FROM files WHERE path=$p AND stamp=$s AND bytes=$b AND body_stamp=stamp";
        c.Parameters.AddWithValue("$p",document.Path);c.Parameters.AddWithValue("$s",document.Stamp);c.Parameters.AddWithValue("$b",document.Bytes);return c.ExecuteScalar() as string;
    }
    public bool IsCurrent(IndexedDocument document)
    {
        using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT 1 FROM files WHERE path=$p AND stamp=$s AND bytes=$b AND body_stamp=stamp";
        c.Parameters.AddWithValue("$p",document.Path);c.Parameters.AddWithValue("$s",document.Stamp);c.Parameters.AddWithValue("$b",document.Bytes);return c.ExecuteScalar() is not null;
    }
    public (int Names,int ContentReady,int Pending) State()
    {
        using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT count(*),coalesce(sum(CASE WHEN body_stamp=stamp THEN 1 ELSE 0 END),0),coalesce(sum(CASE WHEN body_stamp!=stamp THEN 1 ELSE 0 END),0) FROM files";
        using var r=c.ExecuteReader();r.Read();return(r.GetInt32(0),r.GetInt32(1),r.GetInt32(2));
    }
    static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    { ".git", ".vs", ".venv", "venv", "node_modules", "bin", "obj", "build", "dist", "__pycache__", "target", ".pio", ".next", "vendor", "Debug", "Release", "CMakeFiles", "packages", "site-packages", "__pypackages__" };
    static bool Sensitive(string name) => name.StartsWith('.') || name.EndsWith(".pem", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".key", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase)
        || name.Equals("credentials.json", StringComparison.OrdinalIgnoreCase);
    public IReadOnlyList<string> ExcludedFolders { get; set; } = Array.Empty<string>();
    bool Excluded(string path,string root)
    {
        if(ExcludedFolders.Any(folder=>Inside(path,System.IO.Path.GetFullPath(folder))))return true;
        var relative=System.IO.Path.GetRelativePath(root,path);
        if(relative==".")return false;
        return relative.Split(System.IO.Path.DirectorySeparatorChar,System.IO.Path.AltDirectorySeparatorChar)
            .Any(name=>SkippedDirectories.Contains(name)||Sensitive(name));
    }
    static bool Inside(string path,string directory)=>path.Equals(directory,StringComparison.OrdinalIgnoreCase)||path.StartsWith(directory.TrimEnd(System.IO.Path.DirectorySeparatorChar,System.IO.Path.AltDirectorySeparatorChar)+System.IO.Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    // Used by filesystem events. It never opens document content and never waits for the
    // extraction/model queues: a just-saved video, binary or PDF is searchable by name first.
    public Task UpdatePathsAsync(IEnumerable<string> paths,IEnumerable<string> selectedRoots,CancellationToken token=default)
        =>Task.Run(()=>
        {
            var roots=selectedRoots.Select(System.IO.Path.GetFullPath).OrderByDescending(r=>r.Length).ToArray();
            using var db=Open();
            var queue=new Queue<string>(paths.Distinct(StringComparer.OrdinalIgnoreCase));
            var visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while(queue.TryDequeue(out var value))
            {
                token.ThrowIfCancellationRequested();var path=System.IO.Path.GetFullPath(value);if(!visited.Add(path))continue;
                var root=roots.FirstOrDefault(r=>Inside(path,r));
                if(root is null||Excluded(path,root))continue;
                try
                {
                    if(File.Exists(path))
                    {
                        var info=new FileInfo(path);if((info.Attributes&(FileAttributes.Hidden|FileAttributes.ReparsePoint))!=0)continue;
                        WriteMetadata(db,path,root,info.LastWriteTimeUtc.Ticks,info.Length,token);
                    }
                    else if(Directory.Exists(path))
                    {
                        // A folder moved into a watched tree emits a directory event,
                        // not necessarily a Created event for each contained file.
                        if((File.GetAttributes(path)&(FileAttributes.Hidden|FileAttributes.ReparsePoint))!=0)continue;
                        foreach(var entry in Directory.EnumerateFileSystemEntries(path))queue.Enqueue(entry);
                    }
                    else
                    {
                        // Do not erase an offline root on an ambiguous watcher notification.
                        if(!Directory.Exists(root))continue;
                        writer.Wait(token);try{using var c=db.CreateCommand();c.CommandText="DELETE FROM files WHERE path=$p OR substr(path,1,length($prefix))=$prefix COLLATE NOCASE";c.Parameters.AddWithValue("$p",path);c.Parameters.AddWithValue("$prefix",path+System.IO.Path.DirectorySeparatorChar);c.ExecuteNonQuery();}finally{writer.Release();}
                    }
                }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){ /* Settling writes are retried by reconciliation. */ }
            }
        },token);
    bool WriteMetadata(SqliteConnection db,string path,string root,long stamp,long bytes,CancellationToken token)
    {
        writer.Wait(token);
        try
        {
            using var c=db.CreateCommand();
            c.CommandText="""
                INSERT INTO files(path,name,root,stamp,bytes,body,body_stamp,extension) VALUES($p,$n,$r,$s,$b,'',-1,$e)
                ON CONFLICT(path) DO UPDATE SET name=excluded.name,root=excluded.root,
                    stamp=excluded.stamp,bytes=excluded.bytes,body='',body_stamp=-1,extension=excluded.extension
                WHERE files.stamp!=excluded.stamp OR files.bytes!=excluded.bytes OR files.root!=excluded.root
                """;
            c.Parameters.AddWithValue("$p",path);c.Parameters.AddWithValue("$n",System.IO.Path.GetFileName(path));c.Parameters.AddWithValue("$r",root);c.Parameters.AddWithValue("$s",stamp);c.Parameters.AddWithValue("$b",bytes);c.Parameters.AddWithValue("$e",System.IO.Path.GetExtension(path).ToLowerInvariant());
            return c.ExecuteNonQuery()>0;
        }
        finally{writer.Release();}
    }
    public Task IndexAsync(IEnumerable<string> selectedRoots,IProgress<IndexProgress>? progress,CancellationToken token)
        =>Task.Run(()=>Index(selectedRoots.Select(System.IO.Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),progress,token),token);
    void Index(string[] roots,IProgress<IndexProgress>? progress,CancellationToken token)
    {
        using var db=Open();int scanned=0,updated=0,errors=0;
        progress?.Report(new(0,0,0,"Comprobando cambios"));
        foreach(var root in roots)
        {
            token.ThrowIfCancellationRequested();
            if(!Directory.Exists(root)){errors++;continue;}
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var failed=new List<string>();var directories=new Stack<string>();directories.Push(root);
            while(directories.TryPop(out var directory))
            {
                token.ThrowIfCancellationRequested();if(Excluded(directory,root)||(!directory.Equals(root,StringComparison.OrdinalIgnoreCase)&&roots.Contains(directory,StringComparer.OrdinalIgnoreCase)))continue;
                string[] entries;
                try{entries=Directory.GetFileSystemEntries(directory);}catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){failed.Add(directory);errors++;continue;}
                foreach(var path in entries)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if(Excluded(path,root))continue;var info=new FileInfo(path);var attributes=File.GetAttributes(path);
                        if((attributes&(FileAttributes.Hidden|FileAttributes.ReparsePoint))!=0)continue;
                        if((attributes&FileAttributes.Directory)!=0){directories.Push(path);continue;}
                        seen.Add(path);scanned++;
                        if(WriteMetadata(db,path,root,info.LastWriteTimeUtc.Ticks,info.Length,token))updated++;
                    }
                    catch(Exception ex) when(ex is not OperationCanceledException){seen.Add(path);errors++;}
                    if(scanned%100==0)progress?.Report(new(scanned,updated,errors,"Comprobando cambios"));
                }
            }
            var stale=new List<string>();
            using(var c=db.CreateCommand())
            {
                c.CommandText="SELECT path FROM files WHERE root=$r";c.Parameters.AddWithValue("$r",root);using var rows=c.ExecuteReader();
                while(rows.Read()){var path=rows.GetString(0);if(!seen.Contains(path)&&!failed.Any(d=>Inside(path,d)))stale.Add(path);}
            }
            writer.Wait(token);
            try
            {
                using var tx=db.BeginTransaction();
                foreach(var path in stale)
                {
                    token.ThrowIfCancellationRequested();
                    // A newly-created file may have arrived through the fast watcher lane
                    // after this directory was enumerated; keep it for the next sweep.
                    if(File.Exists(path)&&!Excluded(path,root))continue;
                    using var c=db.CreateCommand();c.Transaction=tx;c.CommandText="DELETE FROM files WHERE path=$p";c.Parameters.AddWithValue("$p",path);c.ExecuteNonQuery();
                }
                tx.Commit();
            }
            finally{writer.Release();}
        }
        // Names for the whole tree are committed before any expensive extraction starts.
        progress?.Report(new(scanned,updated,errors,"Nombres disponibles"));
        var pending=new List<(string Path,long Stamp,long Bytes)>();
        using(var c=db.CreateCommand())
        {
            c.CommandText="SELECT path,stamp,bytes,root FROM files WHERE body_stamp!=stamp";using var rows=c.ExecuteReader();
            while(rows.Read())if(roots.Contains(rows.GetString(3),StringComparer.OrdinalIgnoreCase))pending.Add((rows.GetString(0),rows.GetInt64(1),rows.GetInt64(2)));
        }
        int extracted=0;
        foreach(var item in pending)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var body=ContentReader.Read(item.Path);token.ThrowIfCancellationRequested();
                var info=new FileInfo(item.Path);
                if(!info.Exists||info.LastWriteTimeUtc.Ticks!=item.Stamp||info.Length!=item.Bytes)continue;
                writer.Wait(token);
                try
                {
                    using var c=db.CreateCommand();c.CommandText="UPDATE files SET body=$body,body_stamp=stamp WHERE path=$p AND stamp=$s AND bytes=$b AND body_stamp!=stamp";
                    c.Parameters.AddWithValue("$p",item.Path);c.Parameters.AddWithValue("$s",item.Stamp);c.Parameters.AddWithValue("$b",item.Bytes);c.Parameters.AddWithValue("$body",body);c.ExecuteNonQuery();
                }
                finally{writer.Release();}
            }
            catch(Exception ex) when(ex is not OperationCanceledException){errors++;}
            if(++extracted%25==0)progress?.Report(new(scanned,updated,errors,$"Actualizando contenido · {extracted:N0}/{pending.Count:N0}"));
        }
        token.ThrowIfCancellationRequested();
        writer.Wait(token);
        try
        {
            using var c=db.CreateCommand();c.CommandText="SELECT DISTINCT root FROM files";
            var removed=new List<string>();using(var rows=c.ExecuteReader())while(rows.Read())if(!roots.Contains(rows.GetString(0),StringComparer.OrdinalIgnoreCase))removed.Add(rows.GetString(0));
            foreach(var root in removed){using var delete=db.CreateCommand();delete.CommandText="DELETE FROM files WHERE root=$r";delete.Parameters.AddWithValue("$r",root);delete.ExecuteNonQuery();}
        }
        finally{writer.Release();}
        progress?.Report(new(scanned,updated,errors,"Listo"));
    }
}
