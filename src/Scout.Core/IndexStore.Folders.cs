using Microsoft.Data.Sqlite;
namespace Scout.Core;

public sealed partial class IndexStore
{
    bool foldersAvailable;
    static bool HasFolderSchema(SqliteConnection db)
    {using var c=db.CreateCommand();c.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND name IN ('catalog_folders','folder_search','catalog_folder_coverage')";return Convert.ToInt64(c.ExecuteScalar())==3;}
    // Runs inside the schema ladder's transaction (IndexStore.Schema.cs).
    static void InitializeFolders(SqliteConnection db,SqliteTransaction tx)
    {
        using var c=db.CreateCommand();c.Transaction=tx;c.CommandText="""
            CREATE TABLE IF NOT EXISTS catalog_folders(id INTEGER PRIMARY KEY,path TEXT NOT NULL UNIQUE COLLATE NOCASE,name TEXT NOT NULL,root TEXT NOT NULL,stamp INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS catalog_folders_root ON catalog_folders(root,path);
            CREATE TABLE IF NOT EXISTS catalog_folder_coverage(root TEXT PRIMARY KEY COLLATE NOCASE,complete INTEGER NOT NULL);
            CREATE VIRTUAL TABLE IF NOT EXISTS folder_search USING fts5(name,path,content='catalog_folders',content_rowid='id',tokenize='unicode61 remove_diacritics 2');
            CREATE TRIGGER IF NOT EXISTS folders_ai AFTER INSERT ON catalog_folders BEGIN INSERT INTO folder_search(rowid,name,path) VALUES(new.id,new.name,new.path); END;
            CREATE TRIGGER IF NOT EXISTS folders_ad AFTER DELETE ON catalog_folders BEGIN INSERT INTO folder_search(folder_search,rowid,name,path) VALUES('delete',old.id,old.name,old.path); END;
            CREATE TRIGGER IF NOT EXISTS folders_au AFTER UPDATE OF name,path ON catalog_folders BEGIN
                INSERT INTO folder_search(folder_search,rowid,name,path) VALUES('delete',old.id,old.name,old.path);
                INSERT INTO folder_search(rowid,name,path) VALUES(new.id,new.name,new.path); END;
            """;c.ExecuteNonQuery();
    }
    public bool CanAccessDirectory(string path)
    {
        if(!foldersAvailable)return false;
        using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT root FROM catalog_folders WHERE path=$p";c.Parameters.AddWithValue("$p",path);
        return c.ExecuteScalar() is string root&&CanAccessDirectory(path,root);
    }
    bool CanAccessDirectory(string path,string root)
    {
        try{return !Excluded(path,root)&&(File.GetAttributes(path)&FileAttributes.Hidden)==0&&AccessPolicy(root).CheckDirectory(path).Allowed;}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or ArgumentException){return false;}
    }
    bool IsObservedFolderCurrent(string path)
    {
        if(!foldersAvailable)return false;
        using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT root,stamp FROM catalog_folders WHERE path=$p";c.Parameters.AddWithValue("$p",path);
        using var row=c.ExecuteReader();
        return row.Read()&&CanAccessDirectory(path,row.GetString(0))&&Directory.GetLastWriteTimeUtc(path).Ticks==row.GetInt64(1);
    }
    /// <summary>
    /// Cataloged file and folder paths strictly below <paramref name="folder"/>, or null
    /// when there are more than <paramref name="limit"/>. Uses the NOCASE path indexes as a
    /// prefix range: every descendant sorts between "folder\" and "folder]".
    /// </summary>
    public IReadOnlyList<string>? CatalogEntriesUnder(string folder,int limit)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        string prefix=Path.TrimEndingDirectorySeparator(NormalizePath(folder));
        if(prefix.Length==0)return null;
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText=(foldersAvailable
            ?"SELECT path FROM files WHERE path>=$lo AND path<$hi UNION ALL SELECT path FROM catalog_folders WHERE path>=$lo AND path<$hi"
            :"SELECT path FROM files WHERE path>=$lo AND path<$hi")+" LIMIT $take";
        c.Parameters.AddWithValue("$lo",prefix+"\\");c.Parameters.AddWithValue("$hi",prefix+"]");c.Parameters.AddWithValue("$take",(long)limit+1);
        var paths=new List<string>();
        using var r=c.ExecuteReader();
        while(r.Read()){paths.Add(r.GetString(0));if(paths.Count>limit)return null;}
        return paths;
    }
    /// <summary>Reads every cataloged name once to tell the folders of programs from the person's.</summary>
    public ProgramFolderMap ReadProgramFolders(IReadOnlyCollection<string> roots,CancellationToken token=default)
    {
        using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT path FROM files";
        IEnumerable<string> Paths()
        {
            using var rows=c.ExecuteReader();
            for(int read=0;rows.Read();read++)
            {
                if((read&1023)==0)token.ThrowIfCancellationRequested();
                yield return rows.GetString(0);
            }
        }
        return ProgramFolderMap.From(Paths(),roots);
    }
    /// <summary>The last cataloged path of a file by its NTFS id. The catalog stores the
    /// 128-bit FILE_ID_INFO id as Low:X16 High:X16; NTFS ids have a zero high half.</summary>
    public string? CatalogPathOf(string volumeSerial,ulong file)
    {
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText="""
            SELECT l.path FROM catalog_volume v JOIN catalog_instance i ON i.volume_id=v.id JOIN catalog_location l ON l.file_id=i.id
            WHERE v.native_serial=$serial AND i.native_id=$id ORDER BY l.availability='available' DESC LIMIT 1
            """;
        c.Parameters.AddWithValue("$serial",volumeSerial);c.Parameters.AddWithValue("$id",file.ToString("X16")+"0000000000000000");
        return c.ExecuteScalar() as string;
    }
    /// <summary>Cataloged folders directly inside <paramref name="parent"/>, at most <paramref name="limit"/>.</summary>
    public IReadOnlyList<string> CatalogFoldersIn(string parent,int limit)
    {
        if(!foldersAvailable)return [];
        string prefix=Path.TrimEndingDirectorySeparator(NormalizePath(parent));
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText="SELECT path FROM catalog_folders WHERE path>=$lo AND path<$hi";
        c.Parameters.AddWithValue("$lo",prefix+"\\");c.Parameters.AddWithValue("$hi",prefix+"]");
        var folders=new List<string>();using var r=c.ExecuteReader();
        while(r.Read()&&folders.Count<limit){string path=r.GetString(0);if(path.IndexOf('\\',prefix.Length+1)<0)folders.Add(path);}
        return folders;
    }
    bool FolderCatalogPathExists(string path)
    {if(!foldersAvailable)return false;using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT 1 FROM catalog_folders WHERE path=$p";c.Parameters.AddWithValue("$p",path);return c.ExecuteScalar() is not null;}
    bool WriteFolderMetadata(SqliteConnection db,string path,string root,CancellationToken token)
    {
        var observation=ObserveFolderMetadata(db,null,path,root);
        if(observation is null)return false;
        writer.Wait(token);
        try
        {
            using var tx=db.BeginTransaction();
            bool changed=ApplyFolderMetadata(db,tx,observation);
            tx.Commit();
            return changed;
        }
        finally{writer.Release();}
    }

    sealed record FolderObservation(string Path,string Name,string Root,long Stamp);

    // Read-only half of a folder write; null when the folder is not admissible or
    // when ApplyFolderMetadata would change nothing. The unchanged test mirrors
    // the three statements exactly: no live location and no file row under the
    // path (NOCASE, as the statements match), and a folder row that the upsert's
    // WHERE clause would leave as it is. Skipping lets an unchanged sweep publish
    // folders without taking the writer.
    FolderObservation? ObserveFolderMetadata(SqliteConnection db,SqliteTransaction? tx,string path,string root)
    {
        if(!CanAccessDirectory(path,root))return null;
        var info=new DirectoryInfo(path);
        if((info.Attributes&(FileAttributes.Hidden|FileAttributes.ReparsePoint))!=0)return null;
        var folder=new FolderObservation(path,info.Name,root,info.LastWriteTimeUtc.Ticks);
        using var c=db.CreateCommand();
        c.Transaction=tx;
        c.CommandText="""
            SELECT NOT EXISTS(SELECT 1 FROM catalog_location WHERE path=$p AND availability!='missing')
               AND NOT EXISTS(SELECT 1 FROM files WHERE path=$p)
               AND EXISTS(SELECT 1 FROM catalog_folders WHERE path=$p AND path=$p COLLATE BINARY AND name=$n AND root=$r AND stamp=$s)
            """;
        c.Parameters.AddWithValue("$p",folder.Path);
        c.Parameters.AddWithValue("$n",folder.Name);
        c.Parameters.AddWithValue("$r",folder.Root);
        c.Parameters.AddWithValue("$s",folder.Stamp);
        return Convert.ToInt64(c.ExecuteScalar())==1?null:folder;
    }

    // The caller holds the writer and owns the transaction.
    static bool ApplyFolderMetadata(SqliteConnection db,SqliteTransaction tx,FolderObservation folder)
    {
        using var c=db.CreateCommand();
        c.Transaction=tx;
        // A folder replacing a file must not leave that path in extraction.
        c.CommandText="UPDATE catalog_location SET availability='missing' WHERE path=$p AND availability!='missing'; DELETE FROM files WHERE path=$p; INSERT INTO catalog_folders(path,name,root,stamp) VALUES($p,$n,$r,$s) ON CONFLICT(path) DO UPDATE SET path=excluded.path,name=excluded.name,root=excluded.root,stamp=excluded.stamp WHERE catalog_folders.path!=excluded.path COLLATE BINARY OR catalog_folders.name!=excluded.name OR catalog_folders.root!=excluded.root OR catalog_folders.stamp!=excluded.stamp";
        c.Parameters.AddWithValue("$p",folder.Path);
        c.Parameters.AddWithValue("$n",folder.Name);
        c.Parameters.AddWithValue("$r",folder.Root);
        c.Parameters.AddWithValue("$s",folder.Stamp);
        return c.ExecuteNonQuery()>0;
    }
    List<Hit> SearchFolderNames(SqliteConnection db, string text, string? root, CancellationToken token, SearchQuery? filter, int limit = 100)
        => SearchFolderNamesWithFts(db, Queries.ToFts(text), root, token, filter, limit);

    List<Hit> SearchFolderNamesWithFts(SqliteConnection db, string? query, string? root, CancellationToken token, SearchQuery? filter, int limit)
    {
        if (!foldersAvailable || query is null || filter?.Filters.Any(f => f.Kind is "type" or "ext" || f.Kind.StartsWith("size-", StringComparison.Ordinal)) == true)
        {
            return [];
        }
        using var c = db.CreateCommand();
        c.CommandText = "SELECT f.name,f.path,f.root FROM folder_search JOIN catalog_folders f ON f.id=folder_search.rowid WHERE folder_search MATCH $q AND ($root IS NULL OR f.root=$root) AND scout_filter(f.path,f.stamp,0)=1 ORDER BY CASE WHEN f.id IN (SELECT rowid FROM folder_search WHERE folder_search MATCH $name) THEN 0 ELSE 1 END,scout_name_score(f.name) DESC,f.name COLLATE NOCASE,f.path";
        c.Parameters.AddWithValue("$q", "{name path} : (" + query + ")");
        c.Parameters.AddWithValue("$name", "name : (" + query + ")");
        c.Parameters.AddWithValue("$root", (object?)root ?? DBNull.Value);
        using var cancel = token.Register(c.Cancel);
        using var rows = c.ExecuteReader();
        var hits = new List<Hit>();
        while (hits.Count < limit && rows.Read())
        {
            token.ThrowIfCancellationRequested();
            string path = rows.GetString(1);
            string selected = rows.GetString(2);
            if (filter?.Matches(path) == false || !CanAccessDirectory(path, selected))
            {
                continue;
            }
            hits.Add(new(rows.GetString(0), path, Path.GetFileName(selected), "", HitKinds.Folder));
        }
        return hits;
    }

    List<Hit> MergeFolderNames(SqliteConnection db, List<Hit> files, string text, string? root, CancellationToken token, SearchQuery? filter, int limit = 100, string? normalizedQuery = null, string? ftsQuery = null)
    {
        var folders = ftsQuery is null
            ? SearchFolderNames(db, text, root, token, filter, limit)
            : SearchFolderNamesWithFts(db, ftsQuery, root, token, filter, limit);
        if (files.Count == 0 && folders.Count == 0)
        {
            return [];
        }
        string queryNormalized = normalizedQuery ?? Ranking.Normalize(text.Trim());
        var ranked = new List<(Hit Hit, bool ExactTitle, bool ExactName, bool GoesLast, int Score, int Index)>(files.Count + folders.Count);
        int index = 0;
        bool askedFor = FileUse.AskedFor(text);
        void AddCandidates(List<Hit> candidates)
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                var hit = candidates[i];
                bool exactTitle = Ranking.Normalize(hit.Title) == queryNormalized;
                bool exactName = exactTitle || DocumentNameRanking.Exact(hit.Title, queryNormalized);
                int score = DocumentNameRanking.Score(hit.Title, queryNormalized);
                bool goesLast = hit.Kind == HitKinds.File && FileUse.GoesLast(hit.Title, hit.Path, hit.Project, text, askedFor);
                ranked.Add((hit, exactTitle && !goesLast, exactName && !goesLast, goesLast, score, index++));
            }
        }
        AddCandidates(files);
        AddCandidates(folders);
        ranked.Sort(static (a, b) =>
        {
            int compare = b.ExactTitle.CompareTo(a.ExactTitle);
            if (compare != 0)
            {
                return compare;
            }
            compare = b.ExactName.CompareTo(a.ExactName);
            if (compare != 0)
            {
                return compare;
            }
            compare = a.GoesLast.CompareTo(b.GoesLast);
            if (compare != 0)
            {
                return compare;
            }
            compare = b.Score.CompareTo(a.Score);
            if (compare != 0)
            {
                return compare;
            }
            return a.Index.CompareTo(b.Index);
        });
        int count = Math.Min(Math.Max(limit, 0), ranked.Count);
        var result = new List<Hit>(count);
        for (int i = 0; i < count; i++)
        {
            result.Add(ranked[i].Hit);
        }
        return result;
    }
    void CompleteFolderScan(SqliteConnection db,string root,bool complete)
    {
        using var c=db.CreateCommand();c.CommandText="INSERT INTO catalog_folder_coverage VALUES($r,$c) ON CONFLICT(root) DO UPDATE SET complete=excluded.complete";
        c.Parameters.AddWithValue("$r",root);c.Parameters.AddWithValue("$c",complete?1:0);c.ExecuteNonQuery();
    }
    void PruneFolders(SqliteConnection db,string root,SweepSeenSet seen,CancellationToken token)
    {
        string after="";
        while(true)
        {
            token.ThrowIfCancellationRequested();var page=new List<string>();using(var c=db.CreateCommand())
            {c.CommandText="SELECT path FROM catalog_folders WHERE root=$r AND path>$after COLLATE NOCASE ORDER BY path COLLATE NOCASE LIMIT 128";c.Parameters.AddWithValue("$r",root);c.Parameters.AddWithValue("$after",after);using var rows=c.ExecuteReader();while(rows.Read())page.Add(rows.GetString(0));}
            if(page.Count==0)return;after=page[^1];
            writer.Wait(token);try
            {
                using var tx=db.BeginTransaction();
                foreach(var path in page)
                {
                    token.ThrowIfCancellationRequested();if(seen.Contains(path)||Directory.Exists(path)&&!Excluded(path,root))continue;
                    using var c=db.CreateCommand();c.Transaction=tx;c.CommandText="DELETE FROM catalog_folders WHERE path=$p";c.Parameters.AddWithValue("$p",path);c.ExecuteNonQuery();
                }
                if(!Directory.Exists(root))return;tx.Commit();
            }finally{writer.Release();}
            if(page.Count<128)return;
        }
    }
}
