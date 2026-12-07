using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Scout.Core;

// Schema ladder of index.sqlite (IndexStore.Schema.cs).
static class SchemaChecks
{
    // The first published layout: no derived columns, broad FTS update trigger.
    const string OriginalSchema = """
        PRAGMA journal_mode=WAL;
        CREATE TABLE files(id INTEGER PRIMARY KEY, path TEXT NOT NULL UNIQUE COLLATE NOCASE,
            name TEXT NOT NULL, root TEXT NOT NULL, stamp INTEGER NOT NULL, bytes INTEGER NOT NULL, body TEXT NOT NULL);
        CREATE VIRTUAL TABLE search USING fts5(name, path, body, content='files', content_rowid='id', tokenize='unicode61 remove_diacritics 2');
        CREATE TRIGGER files_ai AFTER INSERT ON files BEGIN INSERT INTO search(rowid,name,path,body) VALUES(new.id,new.name,new.path,new.body); END;
        CREATE TRIGGER files_ad AFTER DELETE ON files BEGIN INSERT INTO search(search,rowid,name,path,body) VALUES('delete',old.id,old.name,old.path,old.body); END;
        CREATE TRIGGER files_au AFTER UPDATE ON files BEGIN
            INSERT INTO search(search,rowid,name,path,body) VALUES('delete',old.id,old.name,old.path,old.body);
            INSERT INTO search(rowid,name,path,body) VALUES(new.id,new.name,new.path,new.body); END;
        """;

    public static Task RunAsync(Action<bool, string> check)
    {
        OriginalLayout(check);
        IntermediateLayout(check);
        FreshDatabase(check);
        AtomicLadder(check);
        return Task.CompletedTask;
    }

    static void Seed(Fixture fixture, string schema)
    {
        fixture.Execute(schema);
        string root = fixture.Root.Replace("'", "''");
        fixture.Execute($"""
            INSERT INTO files(path,name,root,stamp,bytes,body) VALUES('{root}\Report.PDF','Report.PDF','{root}',100,10,'alpha quarterly body');
            INSERT INTO files(path,name,root,stamp,bytes,body) VALUES('{root}\notes.txt','notes.txt','{root}',200,20,'  ');
            INSERT INTO files(path,name,root,stamp,bytes,body) VALUES('{root}\pending.md','pending.md','{root}',-1,0,'');
            """);
    }

    static void OriginalLayout(Action<bool, string> check)
    {
        using var fixture = new Fixture();
        Seed(fixture, OriginalSchema);
        _ = new IndexStore(fixture.Database);
        check(fixture.Scalar("SELECT count(*) FROM files") == 3
            && fixture.Scalar("SELECT count(*) FROM files WHERE body_stamp=stamp AND stamp>=0") == 2
            && fixture.Scalar("SELECT body_stamp FROM files WHERE name='pending.md'") == -1,
            "Schema: original layout keeps rows and backfills body_stamp from stamp");
        check(fixture.Scalar("SELECT count(*) FROM files WHERE name='Report.PDF' AND extension='.pdf'") == 1,
            "Schema: original layout backfills the lower-case extension");
        check(fixture.Scalar("SELECT body_chars FROM files WHERE name='Report.PDF'") == 20
            && fixture.Scalar("SELECT body_has_text FROM files WHERE name='Report.PDF'") == 1
            && fixture.Scalar("SELECT body_has_text FROM files WHERE name='notes.txt'") == 0,
            "Schema: original layout backfills body metadata");
        check(TriggerSql(fixture, "files_au").Contains("UPDATE OF name,path,body", StringComparison.OrdinalIgnoreCase),
            "Schema: original layout narrows the FTS update trigger");
        check(fixture.Scalar("SELECT count(*) FROM search WHERE search MATCH 'quarterly'") == 1,
            "Schema: original layout keeps FTS content searchable");
        IntegrityOk(fixture, check, "original layout");
        ReopenWritesNothing(fixture, check, "original layout");
    }

    // A layout from the middle of the history: some columns present, body
    // metadata triggers with an older whitespace set and a stale has_text flag.
    static void IntermediateLayout(Action<bool, string> check)
    {
        using var fixture = new Fixture();
        Seed(fixture, OriginalSchema);
        fixture.Execute("""
            ALTER TABLE files ADD COLUMN body_stamp INTEGER NOT NULL DEFAULT -1; UPDATE files SET body_stamp=stamp WHERE stamp>=0;
            ALTER TABLE files ADD COLUMN extension TEXT NOT NULL DEFAULT '' COLLATE NOCASE; UPDATE files SET extension='.pdf' WHERE name='Report.PDF';
            ALTER TABLE files ADD COLUMN body_chars INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE files ADD COLUMN body_has_text INTEGER NOT NULL DEFAULT 0;
            UPDATE files SET body_chars=length(body),body_has_text=1 WHERE length(body)>0;
            CREATE TRIGGER files_body_metadata_ai AFTER INSERT ON files BEGIN
                UPDATE files SET body_chars=length(new.body),body_has_text=CASE WHEN length(trim(new.body))>0 THEN 1 ELSE 0 END WHERE id=new.id;
            END;
            """);
        _ = new IndexStore(fixture.Database);
        check(fixture.Scalar("SELECT body_has_text FROM files WHERE name='notes.txt'") == 0
            && fixture.Scalar("SELECT body_has_text FROM files WHERE name='Report.PDF'") == 1,
            "Schema: intermediate layout recomputes stale body_has_text on trigger upgrade");
        check(TriggerSql(fixture, "files_body_metadata_ai").Contains("8232", StringComparison.Ordinal),
            "Schema: intermediate layout upgrades body metadata triggers");
        check(fixture.Scalar("SELECT count(*) FROM pragma_table_info('files') WHERE name IN ('body_version','content_epoch')") == 2
            && fixture.Scalar("SELECT count(*) FROM pragma_table_info('catalog_extraction') WHERE name='media_json'") == 1,
            "Schema: intermediate layout adds the remaining columns");
        IntegrityOk(fixture, check, "intermediate layout");
        ReopenWritesNothing(fixture, check, "intermediate layout");
    }

    static void FreshDatabase(Action<bool, string> check)
    {
        using var fixture = new Fixture();
        _ = new IndexStore(fixture.Database);
        check(fixture.Scalar("SELECT count(*) FROM sqlite_master WHERE name IN ('files','search','catalog_location','catalog_folders','catalog_metadata_changes','catalog_repair_attempt','catalog_integrity_recovery')") == 7,
            "Schema: a fresh database receives the complete schema");
        check(fixture.Scalar("SELECT (SELECT count(*) FROM catalog_metadata_generation)+(SELECT count(*) FROM catalog_schema)+(SELECT count(*) FROM catalog_move_generation)") == 3,
            "Schema: a fresh database seeds the singleton rows");
        ReopenWritesNothing(fixture, check, "fresh database");
        // Deleting an orphan content row re-checks that nothing references it; without
        // an index on content_id that probe read the whole link table once per row.
        using (var db = new SqliteConnection("Data Source=" + fixture.Database))
        {
            db.Open(); using var plan = db.CreateCommand();
            plan.CommandText = "EXPLAIN QUERY PLAN SELECT 1 FROM catalog_revision_content rc WHERE rc.content_id = 'x'";
            using (var rows = plan.ExecuteReader())
            {
                string detail = "";
                while (rows.Read()) detail += rows.GetString(3) + ";";
                check(detail.Contains("USING COVERING INDEX catalog_revision_content_by_content", StringComparison.Ordinal),
                    "Schema: references to a content row are found through an index (" + detail + ")");
            }

            plan.CommandText = "EXPLAIN QUERY PLAN SELECT path, root, stamp, bytes, content_epoch, body_stamp, body_version, body_has_text FROM files";
            using (var stateRows = plan.ExecuteReader())
            {
                string stateDetail = "";
                while (stateRows.Read()) stateDetail += stateRows.GetString(3) + ";";
                check(stateDetail.Contains("USING COVERING INDEX files_extraction_state", StringComparison.Ordinal),
                    "Schema: StateDetails extraction scan uses covering index files_extraction_state (" + stateDetail + ")");
            }

            string Explain(string sql)
            {
                plan.CommandText = "EXPLAIN QUERY PLAN " + sql;
                using var r = plan.ExecuteReader();
                string d = "";
                while (r.Read()) d += r.GetString(3) + ";";
                return d;
            }
            string textPlan = Explain("SELECT path,name,root,stamp,bytes,body_chars,body_version,content_epoch FROM files WHERE body_has_text=1 AND path COLLATE NOCASE>'' COLLATE NOCASE ORDER BY path COLLATE NOCASE LIMIT 128");
            check(textPlan.Contains("USING COVERING INDEX files_text_planning", StringComparison.Ordinal) && !textPlan.Contains("TEMP B-TREE", StringComparison.Ordinal),
                "Schema: TextPlanningPage uses covering index files_text_planning without temp sort (" + textPlan + ")");

            string mediaPlan = Explain("SELECT path,name,root,stamp,bytes,content_epoch FROM files WHERE path COLLATE NOCASE>'' COLLATE NOCASE ORDER BY path COLLATE NOCASE LIMIT 128");
            check(mediaPlan.Contains("USING COVERING INDEX files_metadata_cover", StringComparison.Ordinal) && !mediaPlan.Contains("TEMP B-TREE", StringComparison.Ordinal),
                "Schema: MediaPlanningPage uses covering index files_metadata_cover without temp sort (" + mediaPlan + ")");

            string pdfPlan = Explain("SELECT path,name,root,stamp,bytes,body_chars,body_version,content_epoch FROM files WHERE bytes>0 AND bytes<=2147483648 AND lower(substr(path,-4))='.pdf' AND path COLLATE NOCASE>'' COLLATE NOCASE ORDER BY path COLLATE NOCASE LIMIT 128");
            check(pdfPlan.Contains("USING COVERING INDEX files_pdf_text_meta", StringComparison.Ordinal) && !pdfPlan.Contains("TEMP B-TREE", StringComparison.Ordinal),
                "Schema: PdfTextCandidates uses covering index files_pdf_text_meta without temp sort (" + pdfPlan + ")");
        }
        var readOnly = new IndexStore(fixture.Database, readOnly: true);
        check(readOnly.Count() == 0, "Schema: a migrated database opens read-only");
    }

    // A failure in the middle of the ladder must not leave a column added
    // without its backfill (the historical body_stamp hazard).
    static void AtomicLadder(Action<bool, string> check)
    {
        using var fixture = new Fixture();
        Seed(fixture, OriginalSchema);
        fixture.Execute("CREATE TRIGGER test_boom BEFORE UPDATE ON files WHEN old.name='notes.txt' BEGIN SELECT RAISE(ABORT,'boom'); END;");
        bool failed = false;
        try { _ = new IndexStore(fixture.Database); }
        catch (SqliteException) { failed = true; }
        SqliteConnection.ClearAllPools();
        check(failed && fixture.Scalar("SELECT count(*) FROM pragma_table_info('files') WHERE name='body_stamp'") == 0,
            "Schema: a failing step rolls back the whole ladder");
        fixture.Execute("DROP TRIGGER test_boom");
        _ = new IndexStore(fixture.Database);
        check(fixture.Scalar("SELECT count(*) FROM files WHERE body_stamp=stamp AND stamp>=0") == 2,
            "Schema: the retried ladder still backfills body_stamp");
    }

    static string TriggerSql(Fixture fixture, string name)
    {
        using var db = fixture.Raw();
        using var c = db.CreateCommand();
        c.CommandText = "SELECT sql FROM sqlite_master WHERE type='trigger' AND name=$n";
        c.Parameters.AddWithValue("$n", name);
        return c.ExecuteScalar() as string ?? "";
    }

    static void IntegrityOk(Fixture fixture, Action<bool, string> check, string label)
    {
        using var db = fixture.Raw();
        using var c = db.CreateCommand();
        c.CommandText = "PRAGMA integrity_check";
        bool ok = (string?)c.ExecuteScalar() == "ok";
        c.CommandText = "INSERT INTO search(search) VALUES('integrity-check')";
        c.ExecuteNonQuery();
        c.CommandText = "PRAGMA foreign_key_check";
        using (var rows = c.ExecuteReader()) ok &= !rows.Read();
        check(ok, $"Schema: {label} passes integrity, FTS and foreign-key checks");
    }

    // Reopening a current database must neither write nor wait for the write
    // lock: another connection holds an IMMEDIATE transaction meanwhile.
    internal static void ReopenWritesNothing(Fixture fixture, Action<bool, string> check, string label)
    {
        SqliteConnection.ClearAllPools();
        using var observer = fixture.Raw();
        long Version()
        {
            using var c = observer.CreateCommand();
            c.CommandText = "PRAGMA data_version";
            return Convert.ToInt64(c.ExecuteScalar());
        }
        long before = Version();
        string wal = fixture.Database + "-wal";
        long walBefore = File.Exists(wal) ? new FileInfo(wal).Length : -1;
        using var blocker = fixture.Raw();
        using var hold = blocker.BeginTransaction();
        using (var c = blocker.CreateCommand())
        {
            c.Transaction = hold;
            c.CommandText = "CREATE TABLE test_lock_holder(x)";
            c.ExecuteNonQuery();
        }
        var watch = Stopwatch.StartNew();
        bool opened;
        try { _ = new IndexStore(fixture.Database); opened = true; }
        catch (SqliteException) { opened = false; }
        watch.Stop();
        hold.Rollback();
        long walAfter = File.Exists(wal) ? new FileInfo(wal).Length : -1;
        check(opened && watch.Elapsed < TimeSpan.FromSeconds(3) && Version() == before && walAfter == walBefore,
            $"Schema: reopening the {label} writes nothing and never waits for the write lock ({watch.Elapsed.TotalMilliseconds:F0} ms)");
    }
}
