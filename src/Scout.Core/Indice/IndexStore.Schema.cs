using Microsoft.Data.Sqlite;

namespace Scout.Core;

// Schema ladder of index.sqlite.
//
// Existing databases carry no reliable user_version, so every step is detected
// from the schema itself (object names, columns, trigger text), exactly as the
// historical constructor did. The ladder adds two guarantees:
//  - A database that is already current is opened without taking the write
//    lock and without writing anything: the expected schema is compared first.
//  - Every pending step runs in one IMMEDIATE transaction, so a crash can no
//    longer leave an added column without its backfill (body_stamp used to be
//    added and backfilled by two autocommit statements).
// MetadataChangeLog keeps its own transactions (its owner opens them), and runs
// after the main transaction, as it did before, only when its triggers differ.
public sealed partial class IndexStore
{
    // The ladder, in the historical order. Each step is idempotent: IF NOT
    // EXISTS objects, column additions guarded by the column list, and trigger
    // upgrades guarded by their stored text.
    static void ApplySchemaLadder(SqliteConnection db,SqliteTransaction tx)
    {
        CreateBaseSchema(db,tx);
        UpgradeFtsUpdateTrigger(db,tx);
        var columns=TableColumns(db,tx,"files");
        // One-time migration preserves all content and semantic signatures from earlier releases.
        if(!columns.Contains("body_stamp"))
            Execute(db,tx,"ALTER TABLE files ADD COLUMN body_stamp INTEGER NOT NULL DEFAULT -1; UPDATE files SET body_stamp=stamp WHERE stamp>=0");
        if(!columns.Contains("extension"))
        {
            db.CreateFunction<string,string>("scout_extension",name=>System.IO.Path.GetExtension(name).ToLowerInvariant());
            Execute(db,tx,"ALTER TABLE files ADD COLUMN extension TEXT NOT NULL DEFAULT '' COLLATE NOCASE; UPDATE files SET extension=scout_extension(name)");
        }
        if(!columns.Contains("body_version"))
            Execute(db,tx,"ALTER TABLE files ADD COLUMN body_version INTEGER NOT NULL DEFAULT 0");
        if(!columns.Contains("content_epoch"))
            Execute(db,tx,"ALTER TABLE files ADD COLUMN content_epoch INTEGER NOT NULL DEFAULT 0");
        EnsureBodyMetadata(db,tx);
        Execute(db,tx,"CREATE TABLE IF NOT EXISTS catalog_body_history(revision_id TEXT NOT NULL,path TEXT NOT NULL,body TEXT NOT NULL,body_version INTEGER NOT NULL,content_epoch INTEGER NOT NULL,archived_at INTEGER NOT NULL,PRIMARY KEY(revision_id,path))");
        Execute(db,tx,"CREATE INDEX IF NOT EXISTS files_extension ON files(extension COLLATE NOCASE,name)");
        Execute(db,tx,"CREATE INDEX IF NOT EXISTS files_extraction_state ON files(path COLLATE NOCASE,stamp,bytes,content_epoch,body_stamp,body_version,body_has_text,root)");
        Execute(db,tx,"CREATE INDEX IF NOT EXISTS files_text_planning ON files(path COLLATE NOCASE,name,root,stamp,bytes,body_chars,body_version,content_epoch) WHERE body_has_text=1");
        Execute(db,tx,"CREATE INDEX IF NOT EXISTS files_metadata_cover ON files(path COLLATE NOCASE,name,root,stamp,bytes,content_epoch,body_chars,body_version,body_stamp,body_has_text)");
        Execute(db,tx,"CREATE INDEX IF NOT EXISTS files_pdf_text_meta ON files(path COLLATE NOCASE,name,root,stamp,bytes,body_chars,body_version,content_epoch) WHERE bytes>0 AND bytes<=2147483648 AND lower(substr(path,-4))='.pdf'");
        FileCatalog.CreateSchema(db,tx);
        InitializeIntegrityRecovery(db,tx);
        InitializeFolders(db,tx);
        InitializeRepairAttempts(db,tx);
        if(!TableColumns(db,tx,"catalog_extraction").Contains("media_json"))
            Execute(db,tx,"ALTER TABLE catalog_extraction ADD COLUMN media_json TEXT NOT NULL DEFAULT '[]'");
    }

    static void CreateBaseSchema(SqliteConnection db,SqliteTransaction tx)
        =>Execute(db,tx,"""
            CREATE TABLE IF NOT EXISTS files(id INTEGER PRIMARY KEY, path TEXT NOT NULL UNIQUE COLLATE NOCASE,
                name TEXT NOT NULL, root TEXT NOT NULL, stamp INTEGER NOT NULL, bytes INTEGER NOT NULL, body TEXT NOT NULL);
            CREATE VIRTUAL TABLE IF NOT EXISTS search USING fts5(name, path, body, content='files', content_rowid='id', tokenize='unicode61 remove_diacritics 2');
            CREATE INDEX IF NOT EXISTS files_pdf_text ON files(path COLLATE NOCASE) WHERE bytes>0 AND bytes<=2147483648 AND lower(substr(path,-4))='.pdf';
            CREATE TRIGGER IF NOT EXISTS files_ai AFTER INSERT ON files BEGIN INSERT INTO search(rowid,name,path,body) VALUES(new.id,new.name,new.path,new.body); END;
            CREATE TRIGGER IF NOT EXISTS files_ad AFTER DELETE ON files BEGIN INSERT INTO search(search,rowid,name,path,body) VALUES('delete',old.id,old.name,old.path,old.body); END;
            CREATE TRIGGER IF NOT EXISTS files_au AFTER UPDATE OF name,path,body ON files BEGIN
                INSERT INTO search(search,rowid,name,path,body) VALUES('delete',old.id,old.name,old.path,old.body);
                INSERT INTO search(rowid,name,path,body) VALUES(new.id,new.name,new.path,new.body); END;
            """);

    const string FtsUpdateScope="UPDATE OF name,path,body";

    // Metadata-only migrations must not rewrite the entire FTS corpus/WAL.
    // Upgrade the old broad UPDATE trigger before touching any legacy columns.
    static void UpgradeFtsUpdateTrigger(SqliteConnection db,SqliteTransaction tx)
    {
        if(TriggerSql(db,tx,"files_au").Contains(FtsUpdateScope,StringComparison.OrdinalIgnoreCase))return;
        Execute(db,tx,"""
            DROP TRIGGER IF EXISTS files_au;
            CREATE TRIGGER files_au AFTER UPDATE OF name,path,body ON files BEGIN
                INSERT INTO search(search,rowid,name,path,body) VALUES('delete',old.id,old.name,old.path,old.body);
                INSERT INTO search(rowid,name,path,body) VALUES(new.id,new.name,new.path,new.body);
            END;
            """);
    }

    const int CurrentSchemaVersion = 14002;

    void MigrateSchema(SqliteConnection db)
    {
        DerivedRetention.EnableIncrementalAutoVacuumOnFreshDatabase(db);
        // WAL cannot be enabled inside a transaction; it is a no-op once set.
        if(!string.Equals(Scalar(db,null,"PRAGMA journal_mode") as string,"wal",StringComparison.OrdinalIgnoreCase))
            Execute(db,null,"PRAGMA journal_mode=WAL");
        // Fast path: databases stamped at CurrentSchemaVersion already have every
        // table, column, index, and trigger from this ladder. Verify the core
        // schema markers in sqlite_master (<0.2 ms) so manual schema drift or
        // legacy test fixtures still fall through to the full migration ladder
        // without paying the ~100 ms cost of building ExpectedSchema on normal runs.
        long stored=Convert.ToInt64(Scalar(db,null,"PRAGMA user_version")??0L);
        if(stored==CurrentSchemaVersion
            && HasCurrentSchemaMarkers(db))
        {
            foldersAvailable=true;
            return;
        }
        var expected=ExpectedSchema.Value;
        if(!expected.IsSatisfiedBy(SchemaSnapshot.Read(db,null)))
        {
            using(var tx=db.BeginTransaction())
            {
                ApplySchemaLadder(db,tx);
                tx.Commit();
            }
            // These helpers open their own transactions; they compare trigger
            // text first and change nothing when it already matches.
            FileCatalog.MigrateChangeLog(db);
        }
        if(stored!=CurrentSchemaVersion)
        {
            ReadLargeOfficeOnce(db);
            Execute(db,null,$"PRAGMA user_version={CurrentSchemaVersion}");
        }
        foldersAvailable=HasFolderSchema(db);
    }

    // Until 14002 an Office file over 25 MB was left out for its size, and nothing would look at it again. Only those are
    // asked for: raising the version of the format would read every document of the computer again.
    static void ReadLargeOfficeOnce(SqliteConnection db)
        =>Execute(db,null,$"""
            UPDATE files SET body_stamp=-1
            WHERE extension IN ('.docx','.odt','.pptx','.xlsx') AND bytes>{ContentReader.MaxFileBytes} AND bytes<={DocumentKinds.MaxContainerBytes} AND body_stamp=stamp
              AND path IN (SELECT path FROM catalog_extraction WHERE reason='file_limit')
            """);

    static bool HasCurrentSchemaMarkers(SqliteConnection db)
    {
        string filesSql = Scalar(db, null, "SELECT sql FROM sqlite_master WHERE type='table' AND name='files'") as string ?? "";
        if (!filesSql.Contains("body_stamp", StringComparison.OrdinalIgnoreCase)
            || !filesSql.Contains("extension", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return HasCurrentTriggers(db) && HasFolderSchema(db);
    }

    // A trigger with the name of today and the body of an older version makes every
    // write wrong or impossible, so each one the ladder knows how to repair is
    // looked at by its marker text. It is a single read of sqlite_master.
    static bool HasCurrentTriggers(SqliteConnection db)
    {
        using var c = db.CreateCommand();
        c.CommandText = $"""
            SELECT count(*) FROM sqlite_master WHERE type='trigger' AND (
                name='files_au' AND instr(lower(sql),lower($scope))>0
                OR name='files_body_metadata_ai' AND instr(sql,$blank)>0
                OR name IN ({string.Join(',', ChangeLogTriggers.Select(name => $"'{name}'"))}) AND instr(sql,$ring)>0)
            """;
        c.Parameters.AddWithValue("$scope", FtsUpdateScope);
        c.Parameters.AddWithValue("$blank", BodyWhitespace);
        c.Parameters.AddWithValue("$ring", MetadataChangeLog.CatalogSlotReuse);
        return Convert.ToInt32(c.ExecuteScalar()) == ChangeLogTriggers.Count + 2;
    }

    // The schema a fresh database receives, obtained by running the same ladder
    // on a private in-memory database once per process. Comparing against it
    // reproduces every step's own detection rule without a version number.
    static readonly Lazy<SchemaSnapshot> ExpectedSchema=new(() =>
    {
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=":memory:",Pooling=false}.ToString());
        db.Open();
        using(var tx=db.BeginTransaction())
        {
            ApplySchemaLadder(db,tx);
            tx.Commit();
        }
        FileCatalog.MigrateChangeLog(db);
        return SchemaSnapshot.Read(db,null);
    });

    sealed class SchemaSnapshot
    {
        // (type,name) -> sql; sql is empty for automatic indexes.
        public required Dictionary<(string Type,string Name),string> Objects { get; init; }
        public required Dictionary<string,HashSet<string>> Columns { get; init; }
        public required bool SingletonRows { get; init; }

        public static SchemaSnapshot Read(SqliteConnection db,SqliteTransaction? tx)
        {
            var objects=new Dictionary<(string Type,string Name),string>();
            using(var c=db.CreateCommand())
            {
                c.Transaction=tx;
                c.CommandText="SELECT type,name,coalesce(sql,'') FROM sqlite_master WHERE type IN ('table','index','trigger','view')";
                using var rows=c.ExecuteReader();
                while(rows.Read())objects[(rows.GetString(0),rows.GetString(1))]=rows.GetString(2);
            }
            // Automatic indexes and FTS shadow tables are created by SQLite with
            // their owner, never by a ladder statement: they are not compared.
            var virtualTables=objects.Where(o=>o.Key.Type=="table"&&o.Value.StartsWith("CREATE VIRTUAL TABLE",StringComparison.OrdinalIgnoreCase)).Select(o=>o.Key.Name).ToArray();
            foreach(var key in objects.Keys.ToArray())
                if(key.Name.StartsWith("sqlite_",StringComparison.Ordinal)||key.Type=="table"&&virtualTables.Any(v=>key.Name.StartsWith(v+"_",StringComparison.Ordinal)))
                    objects.Remove(key);
            var columns=new Dictionary<string,HashSet<string>>(StringComparer.Ordinal);
            foreach(var (type,name) in objects.Keys)
                if(type=="table")columns[name]=TableColumns(db,tx,name);
            bool singletons=objects.ContainsKey(("table","catalog_metadata_generation"))&&objects.ContainsKey(("table","catalog_schema"))&&objects.ContainsKey(("table","catalog_move_generation"))
                &&Convert.ToInt64(Scalar(db,tx,"SELECT (SELECT count(*) FROM catalog_metadata_generation WHERE singleton=1)+(SELECT count(*) FROM catalog_schema WHERE version=1)+(SELECT count(*) FROM catalog_move_generation WHERE singleton=1)"))==3;
            return new(){Objects=objects,Columns=columns,SingletonRows=singletons};
        }

        // True when running the ladder on `actual` would change nothing:
        //  - every object exists by name (the ladder creates them IF NOT EXISTS);
        //  - every expected column exists (column steps are guarded by name);
        //  - the guarded trigger upgrades see their marker text, using the same
        //    test as the step itself;
        //  - MetadataChangeLog triggers have the exact text it compares against;
        //  - the singleton rows that the schema seeds with INSERT OR IGNORE exist.
        public bool IsSatisfiedBy(SchemaSnapshot actual)
        {
            foreach(var (key,sql) in Objects)
            {
                if(!actual.Objects.TryGetValue(key,out var present))return false;
                if(key.Type=="trigger"&&ChangeLogTriggers.Contains(key.Name)&&!string.Equals(present,sql,StringComparison.Ordinal))return false;
            }
            foreach(var (table,expected) in Columns)
                if(!actual.Columns.TryGetValue(table,out var present)||!present.IsSupersetOf(expected))return false;
            if(!actual.Objects[("trigger","files_au")].Contains(FtsUpdateScope,StringComparison.OrdinalIgnoreCase))return false;
            if(!actual.Objects[("trigger","files_body_metadata_ai")].Contains(BodyWhitespace,StringComparison.Ordinal))return false;
            return actual.SingletonRows;
        }
    }

    // Triggers that MetadataChangeLog replaces whenever their text differs.
    static readonly HashSet<string> ChangeLogTriggers=new(StringComparer.Ordinal)
    {
        "catalog_metadata_insert","catalog_metadata_update","catalog_metadata_delete",
        "catalog_metadata_location_INSERT","catalog_metadata_location_UPDATE","catalog_metadata_location_DELETE",
        "catalog_metadata_instance_update"
    };

    static HashSet<string> TableColumns(SqliteConnection db,SqliteTransaction? tx,string table)
    {
        var columns=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var c=db.CreateCommand();
        c.Transaction=tx;
        c.CommandText="SELECT name FROM pragma_table_info($table)";
        c.Parameters.AddWithValue("$table",table);
        using var rows=c.ExecuteReader();
        while(rows.Read())columns.Add(rows.GetString(0));
        return columns;
    }

    static string TriggerSql(SqliteConnection db,SqliteTransaction? tx,string name)
    {
        using var c=db.CreateCommand();
        c.Transaction=tx;
        c.CommandText="SELECT sql FROM sqlite_master WHERE type='trigger' AND name=$name";
        c.Parameters.AddWithValue("$name",name);
        return c.ExecuteScalar() as string??"";
    }

    static void Execute(SqliteConnection db,SqliteTransaction? tx,string sql)
    {
        using var c=db.CreateCommand();
        c.Transaction=tx;
        c.CommandText=sql;
        c.ExecuteNonQuery();
    }

    static object? Scalar(SqliteConnection db,SqliteTransaction? tx,string sql)
    {
        using var c=db.CreateCommand();
        c.Transaction=tx;
        c.CommandText=sql;
        return c.ExecuteScalar();
    }
}
