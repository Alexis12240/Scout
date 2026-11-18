using Microsoft.Data.Sqlite;

namespace Scout.Core;

public sealed record CatalogEntry(string Path, string FileId, string RevisionId, string Provider, string Availability);

// Additive sidecar in the existing database. Legacy search remains the published view.
internal static class FileCatalog
{
    // Runs inside the schema ladder's transaction (IndexStore.Schema.cs).
    public static void CreateSchema(SqliteConnection db, SqliteTransaction tx)
    {
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS catalog_metadata_generation(singleton INTEGER PRIMARY KEY CHECK(singleton=1),identity TEXT NOT NULL,revision INTEGER NOT NULL);
            INSERT OR IGNORE INTO catalog_metadata_generation VALUES(1,lower(hex(randomblob(16))),0);
            CREATE TABLE IF NOT EXISTS catalog_schema(version INTEGER PRIMARY KEY);
            INSERT OR IGNORE INTO catalog_schema VALUES(1);
            CREATE TABLE IF NOT EXISTS catalog_volume(id TEXT PRIMARY KEY, native_serial TEXT NOT NULL UNIQUE, nonce TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS catalog_instance(id TEXT PRIMARY KEY, volume_id TEXT REFERENCES catalog_volume(id), native_id TEXT,
                created INTEGER NOT NULL, provider TEXT NOT NULL, UNIQUE(volume_id,native_id,created));
            CREATE TABLE IF NOT EXISTS catalog_revision(id TEXT PRIMARY KEY, file_id TEXT NOT NULL REFERENCES catalog_instance(id),
                stamp INTEGER NOT NULL, bytes INTEGER NOT NULL, observed_at INTEGER NOT NULL, state TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS catalog_location(path TEXT PRIMARY KEY COLLATE NOCASE, root TEXT NOT NULL,
                file_id TEXT NOT NULL REFERENCES catalog_instance(id), revision_id TEXT NOT NULL REFERENCES catalog_revision(id),
                availability TEXT NOT NULL, observed_at INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS catalog_move_page ON catalog_location(availability,path COLLATE NOCASE,file_id,revision_id);
            CREATE INDEX IF NOT EXISTS catalog_location_file ON catalog_location(file_id);
            CREATE INDEX IF NOT EXISTS catalog_location_moves ON catalog_location(availability,file_id,revision_id);
            CREATE INDEX IF NOT EXISTS catalog_location_root ON catalog_location(root,availability);
            CREATE INDEX IF NOT EXISTS catalog_location_revision ON catalog_location(revision_id);
            CREATE INDEX IF NOT EXISTS catalog_revision_observed ON catalog_revision(observed_at);
            CREATE TABLE IF NOT EXISTS catalog_move_generation(singleton INTEGER PRIMARY KEY CHECK(singleton=1),identity TEXT NOT NULL,revision INTEGER NOT NULL);
            INSERT OR IGNORE INTO catalog_move_generation VALUES(1,hex(randomblob(16)),0);
            CREATE TRIGGER IF NOT EXISTS catalog_move_insert AFTER INSERT ON catalog_location BEGIN
                UPDATE catalog_move_generation SET revision=revision+1 WHERE singleton=1;
            END;
            CREATE TRIGGER IF NOT EXISTS catalog_move_update AFTER UPDATE ON catalog_location
              WHEN old.path<>new.path OR old.root<>new.root OR old.file_id<>new.file_id OR old.revision_id<>new.revision_id OR old.availability<>new.availability BEGIN
                UPDATE catalog_move_generation SET revision=revision+1 WHERE singleton=1;
            END;
            CREATE TRIGGER IF NOT EXISTS catalog_move_delete AFTER DELETE ON catalog_location BEGIN
                UPDATE catalog_move_generation SET revision=revision+1 WHERE singleton=1;
            END;
            CREATE TRIGGER IF NOT EXISTS catalog_move_body AFTER UPDATE OF body,body_stamp,body_version,content_epoch ON files
              WHEN old.body IS NOT new.body OR old.body_stamp IS NOT new.body_stamp OR old.body_version<>new.body_version OR old.content_epoch<>new.content_epoch BEGIN
                UPDATE catalog_move_generation SET revision=revision+1 WHERE singleton=1;
            END;
            CREATE INDEX IF NOT EXISTS catalog_revision_file ON catalog_revision(file_id,observed_at);
            CREATE TABLE IF NOT EXISTS catalog_scan(root TEXT PRIMARY KEY COLLATE NOCASE, state TEXT NOT NULL, errors INTEGER NOT NULL, observed_at INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS catalog_scan_run(root TEXT PRIMARY KEY COLLATE NOCASE, run_id TEXT NOT NULL);
            CREATE TRIGGER IF NOT EXISTS catalog_scan_run_insert AFTER INSERT ON catalog_scan WHEN new.state='running' BEGIN
                INSERT INTO catalog_scan_run(root,run_id) VALUES(new.root,lower(hex(randomblob(16))))
                  ON CONFLICT(root) DO UPDATE SET run_id=excluded.run_id;
            END;
            CREATE TRIGGER IF NOT EXISTS catalog_scan_run_update AFTER UPDATE ON catalog_scan WHEN new.state='running' BEGIN
                INSERT INTO catalog_scan_run(root,run_id) VALUES(new.root,lower(hex(randomblob(16))))
                  ON CONFLICT(root) DO UPDATE SET run_id=excluded.run_id;
            END;
            CREATE TRIGGER IF NOT EXISTS catalog_scan_run_delete AFTER DELETE ON catalog_scan BEGIN
                DELETE FROM catalog_scan_run WHERE root=old.root;
            END;
            CREATE TABLE IF NOT EXISTS catalog_content(id TEXT PRIMARY KEY, security_scope TEXT NOT NULL, algorithm TEXT NOT NULL, full_hash TEXT NOT NULL, bytes INTEGER NOT NULL, UNIQUE(security_scope,algorithm,full_hash,bytes));
            CREATE TABLE IF NOT EXISTS catalog_revision_content(revision_id TEXT NOT NULL REFERENCES catalog_revision(id), content_id TEXT NOT NULL REFERENCES catalog_content(id), PRIMARY KEY(revision_id,content_id));
            CREATE TABLE IF NOT EXISTS catalog_extraction(path TEXT PRIMARY KEY COLLATE NOCASE, stamp INTEGER NOT NULL, bytes INTEGER NOT NULL, body_version INTEGER NOT NULL,
                profile TEXT NOT NULL, coverage TEXT NOT NULL, reason TEXT NOT NULL, units_json TEXT NOT NULL);
            """;
        command.ExecuteNonQuery();
    }

    // MetadataChangeLog opens its own transactions, so it runs after the ladder.
    public static void MigrateChangeLog(SqliteConnection db)
    {
        MetadataChangeLog.Initialize(db, true);
        MetadataChangeLog.EnsureCatalogRelations(db);
    }

    static SqliteCommand Command(SqliteConnection db, SqliteTransaction tx, string sql, params (string, object?)[] args)
    {
        var c = db.CreateCommand(); c.Transaction = tx; c.CommandText = sql;
        foreach (var (key,value) in args) c.Parameters.AddWithValue(key,value ?? DBNull.Value);
        return c;
    }

    // Returns true only when an already catalogued path now names a different instance.
    public static bool Observe(SqliteConnection db, SqliteTransaction tx, string path, string root, long stamp, long bytes, FileIdentity? native)
    {
        var now = DateTime.UtcNow.Ticks;
        string? previous = null, revision = null; long oldStamp = -1, oldBytes = -1;
        using (var c = Command(db,tx,"SELECT l.file_id,l.revision_id,r.stamp,r.bytes FROM catalog_location l JOIN catalog_revision r ON r.id=l.revision_id WHERE l.path=$p",("$p",path)))
        using (var r = c.ExecuteReader()) if (r.Read()) { previous = r.GetString(0); revision = r.GetString(1); oldStamp=r.GetInt64(2);oldBytes=r.GetInt64(3); }
        string file;
        if (native is null)
        {
            // A path fallback never merges two paths. No claim of rename or byte identity.
            file = previous ?? Guid.NewGuid().ToString("N");
            using var c = Command(db,tx,"INSERT OR IGNORE INTO catalog_instance VALUES($f,NULL,NULL,0,'path_fallback')",("$f",file)); c.ExecuteNonQuery();
        }
        else
        {
            using (var c = Command(db,tx,"INSERT OR IGNORE INTO catalog_volume VALUES($v,$s,$n)",("$v",Guid.NewGuid().ToString("N")),("$s",native.Volume),("$n",Guid.NewGuid().ToString("N")))) c.ExecuteNonQuery();
            using (var c = Command(db,tx,"INSERT OR IGNORE INTO catalog_instance SELECT $f,id,$native,$created,'win32_file_id' FROM catalog_volume WHERE native_serial=$serial",
                ("$f",Guid.NewGuid().ToString("N")),("$native",native.NativeId),("$created",native.Created),("$serial",native.Volume))) c.ExecuteNonQuery();
            using var find = Command(db,tx,"SELECT i.id FROM catalog_instance i JOIN catalog_volume v ON v.id=i.volume_id WHERE v.native_serial=$s AND i.native_id=$n AND i.created=$c",("$s",native.Volume),("$n",native.NativeId),("$c",native.Created));
            file = (string)find.ExecuteScalar()!;
        }
        var replaced = previous is not null && previous != file;
        if (revision is null || replaced || oldStamp != stamp || oldBytes != bytes)
        {
            // Reuse only a metadata revision of this physical instance, never inferred content.
            using var find = Command(db,tx,"SELECT id FROM (SELECT id,stamp,bytes FROM catalog_revision WHERE file_id=$f ORDER BY observed_at DESC LIMIT 1) WHERE stamp=$s AND bytes=$b",("$f",file),("$s",stamp),("$b",bytes));
            revision = find.ExecuteScalar() as string ?? Guid.NewGuid().ToString("N");
            using var add = Command(db,tx,"INSERT OR IGNORE INTO catalog_revision VALUES($r,$f,$s,$b,$now,'metadata_only')",("$r",revision),("$f",file),("$s",stamp),("$b",bytes),("$now",now));add.ExecuteNonQuery();
        }
        using var update = Command(db,tx,"INSERT INTO catalog_location VALUES($p,$root,$f,$r,'available',$now) ON CONFLICT(path) DO UPDATE SET root=excluded.root,file_id=excluded.file_id,revision_id=excluded.revision_id,availability='available',observed_at=excluded.observed_at",
            ("$p",path),("$root",root),("$f",file),("$r",revision),("$now",now)); update.ExecuteNonQuery();
        return replaced;
    }

    public static void MarkMissing(SqliteConnection db, SqliteTransaction tx, string path)
    {
        // Index range over the NOCASE primary key; see CatalogPathRange.
        using var c=Command(db,tx,$"UPDATE catalog_location SET availability='missing',observed_at=$now WHERE {CatalogPathRange.Predicate("path")}",("$now",DateTime.UtcNow.Ticks));
        CatalogPathRange.Bind(c,path);
        c.ExecuteNonQuery();
    }

    public static void ScanState(SqliteConnection db, string root, string state, int errors)
    {
        using var tx=db.BeginTransaction();
        using (var c=Command(db,tx,"INSERT INTO catalog_scan VALUES($r,$s,$e,$now) ON CONFLICT(root) DO UPDATE SET state=excluded.state,errors=excluded.errors,observed_at=excluded.observed_at",("$r",root),("$s",state),("$e",errors),("$now",DateTime.UtcNow.Ticks)))c.ExecuteNonQuery();
        if(state=="offline") { using var c=Command(db,tx,"UPDATE catalog_location SET availability='offline' WHERE root=$r AND availability!='missing'",("$r",root));c.ExecuteNonQuery(); }
        tx.Commit();
    }

    internal readonly record struct CatalogPruneResult(
        int DeletedLocations,
        int DeletedRevisionContent,
        int DeletedRevisions,
        int DeletedContents,
        int DeletedInstances)
    {
        public int TotalDeleted => DeletedLocations + DeletedRevisionContent + DeletedRevisions + DeletedContents + DeletedInstances;
    }

    /// <summary>Boundedly prunes expired 'missing'/'excluded' locations and unreferenced revisions/content
    /// in strict foreign-key order, preserving all 'available' and 'offline' catalog locations.</summary>
    internal static CatalogPruneResult PruneMissingRevisions(
        SqliteConnection db,
        SqliteTransaction tx,
        long cutoffTicks,
        int maxBatch = 512,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(tx);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBatch, 1);
        token.ThrowIfCancellationRequested();
        var tables = ReadTableNames(db, tx);
        if (!tables.Contains("catalog_location") || !tables.Contains("catalog_revision"))
        {
            return default;
        }
        int deletedLocations = DeleteStaleMissingLocations(db, tx, tables.Contains("files"), cutoffTicks, maxBatch, token);
        int deletedRevContent = 0;
        int deletedRevisions = 0;
        var staleRevisions = SelectIds(
            db,
            tx,
            """
            SELECT r.id FROM catalog_revision r
            WHERE r.observed_at <= $cutoff
              AND NOT EXISTS(SELECT 1 FROM catalog_location l WHERE l.revision_id = r.id)
            ORDER BY r.observed_at ASC, r.id ASC
            LIMIT $limit
            """,
            [("$cutoff", cutoffTicks), ("$limit", maxBatch)],
            token);
        if (staleRevisions.Count > 0)
        {
            if (tables.Contains("catalog_revision_content"))
            {
                deletedRevContent += DeleteByIdList(db, tx, "DELETE FROM catalog_revision_content WHERE revision_id = $id", staleRevisions, token);
            }
            if (tables.Contains("catalog_body_history"))
            {
                DeleteByIdList(db, tx, "DELETE FROM catalog_body_history WHERE revision_id = $id", staleRevisions, token);
            }
            deletedRevisions = DeleteByIdList(db, tx, "DELETE FROM catalog_revision WHERE id = $id", staleRevisions, token);
        }
        int deletedContents = 0;
        if (tables.Contains("catalog_content") && tables.Contains("catalog_revision_content"))
        {
            using var contentCmd = Command(
                db,
                tx,
                """
                DELETE FROM catalog_content
                WHERE id IN (
                    SELECT c.id FROM catalog_content c
                    WHERE NOT EXISTS(SELECT 1 FROM catalog_revision_content rc WHERE rc.content_id = c.id)
                    LIMIT $limit
                )
                """,
                ("$limit", maxBatch));
            deletedContents = contentCmd.ExecuteNonQuery();
        }
        int deletedInstances = 0;
        if (tables.Contains("catalog_instance"))
        {
            using var instanceCmd = Command(
                db,
                tx,
                """
                DELETE FROM catalog_instance
                WHERE id IN (
                    SELECT i.id FROM catalog_instance i
                    WHERE NOT EXISTS(SELECT 1 FROM catalog_location l WHERE l.file_id = i.id)
                      AND NOT EXISTS(SELECT 1 FROM catalog_revision r WHERE r.file_id = i.id)
                    LIMIT $limit
                )
                """,
                ("$limit", maxBatch));
            deletedInstances = instanceCmd.ExecuteNonQuery();
        }
        return new(deletedLocations, deletedRevContent, deletedRevisions, deletedContents, deletedInstances);
    }

    static int DeleteStaleMissingLocations(
        SqliteConnection db,
        SqliteTransaction tx,
        bool hasFilesTable,
        long cutoffTicks,
        int maxBatch,
        CancellationToken token)
    {
        string filesGuard = hasFilesTable
            ? "AND NOT EXISTS(SELECT 1 FROM files f WHERE f.path = catalog_location.path)"
            : "";
        var paths = SelectIds(
            db,
            tx,
            $"""
            SELECT path FROM catalog_location
            WHERE availability IN ('missing', 'excluded')
              AND observed_at <= $cutoff
              {filesGuard}
            ORDER BY observed_at ASC, path ASC
            LIMIT $limit
            """,
            [("$cutoff", cutoffTicks), ("$limit", maxBatch)],
            token);
        return DeleteByIdList(db, tx, "DELETE FROM catalog_location WHERE path = $id", paths, token);
    }

    static HashSet<string> ReadTableNames(SqliteConnection db, SqliteTransaction tx)
    {
        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var command = Command(db, tx, "SELECT name FROM sqlite_master WHERE type='table'");
        using var rows = command.ExecuteReader();
        while (rows.Read())
        {
            tables.Add(rows.GetString(0));
        }
        return tables;
    }

    static List<string> SelectIds(
        SqliteConnection db,
        SqliteTransaction tx,
        string sql,
        (string Name, object? Value)[] args,
        CancellationToken token)
    {
        var ids = new List<string>();
        using var command = Command(db, tx, sql, args);
        using var rows = command.ExecuteReader();
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            ids.Add(rows.GetString(0));
        }
        return ids;
    }

    static int DeleteByIdList(
        SqliteConnection db,
        SqliteTransaction tx,
        string sql,
        List<string> ids,
        CancellationToken token)
    {
        if (ids.Count == 0)
        {
            return 0;
        }
        int deleted = 0;
        using var command = Command(db, tx, sql);
        var idParam = command.Parameters.Add("$id", SqliteType.Text);
        command.Prepare();
        foreach (string id in ids)
        {
            token.ThrowIfCancellationRequested();
            idParam.Value = id;
            deleted += command.ExecuteNonQuery();
        }
        return deleted;
    }
}
