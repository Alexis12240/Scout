using Microsoft.Data.Sqlite;
using Scout.Core;

static class CompactionChecks
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        await MissingRevisionPruningPreservesActiveAndOfflineAsync(check);
        await MetadataChangeLogCompactionPreservesCursorsAsync(check);
    }

    static async Task MissingRevisionPruningPreservesActiveAndOfflineAsync(Action<bool, string> check)
    {
        using var fixture = new Fixture();
        string keep = fixture.Write("keep.txt", "active body");
        string offline = fixture.Write("offline.txt", "offline body");
        string recentMissing = fixture.Write("recent-missing.txt", "recent missing");
        string oldMissing = fixture.Write("old-missing.txt", "old missing");

        var store = new IndexStore(fixture.Database);
        store.ConfigureAccess([fixture.Root]);
        await store.IndexMetadataAsync([fixture.Root], null, CancellationToken.None);
        while (await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256, CancellationToken.None) > 0) { }

        long oldTicks = DateTime.UtcNow.AddDays(-60).Ticks;
        long recentTicks = DateTime.UtcNow.AddHours(-1).Ticks;

        using (var db = fixture.Raw())
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                INSERT INTO catalog_content VALUES('cnt-keep','local','SHA-256','h-keep',11);
                INSERT INTO catalog_content VALUES('cnt-offline','local','SHA-256','h-offline',12);
                INSERT INTO catalog_content VALUES('cnt-recent','local','SHA-256','h-recent',14);
                INSERT INTO catalog_content VALUES('cnt-old','local','SHA-256','h-old',11);

                INSERT OR IGNORE INTO catalog_revision_content SELECT revision_id,'cnt-keep' FROM catalog_location WHERE path=$keep;
                INSERT OR IGNORE INTO catalog_revision_content SELECT revision_id,'cnt-offline' FROM catalog_location WHERE path=$offline;
                INSERT OR IGNORE INTO catalog_revision_content SELECT revision_id,'cnt-recent' FROM catalog_location WHERE path=$recent;
                INSERT OR IGNORE INTO catalog_revision_content SELECT revision_id,'cnt-old' FROM catalog_location WHERE path=$old;

                UPDATE catalog_location SET availability='offline',observed_at=$oldTicks WHERE path=$offline;
                UPDATE catalog_revision SET observed_at=$oldTicks WHERE id IN (SELECT revision_id FROM catalog_location WHERE path=$offline);

                UPDATE catalog_location SET availability='missing',observed_at=$recentTicks WHERE path=$recent;
                UPDATE catalog_revision SET observed_at=$recentTicks WHERE id IN (SELECT revision_id FROM catalog_location WHERE path=$recent);
                DELETE FROM files WHERE path=$recent;

                UPDATE catalog_location SET availability='missing',observed_at=$oldTicks WHERE path=$old;
                UPDATE catalog_revision SET observed_at=$oldTicks WHERE id IN (SELECT revision_id FROM catalog_location WHERE path=$old);
                DELETE FROM files WHERE path=$old;
                """;
            cmd.Parameters.AddWithValue("$keep", keep);
            cmd.Parameters.AddWithValue("$offline", offline);
            cmd.Parameters.AddWithValue("$recent", recentMissing);
            cmd.Parameters.AddWithValue("$old", oldMissing);
            cmd.Parameters.AddWithValue("$oldTicks", oldTicks);
            cmd.Parameters.AddWithValue("$recentTicks", recentTicks);
            cmd.ExecuteNonQuery();
        }

        // Hold a concurrent read snapshot while compacting catalog + WAL.
        using (var reader = fixture.Raw())
        using (var readTx = reader.BeginTransaction(deferred: true))
        {
            using var readCmd = reader.CreateCommand();
            readCmd.Transaction = readTx;
            readCmd.CommandText = "SELECT count(*) FROM files";
            long beforeRead = Convert.ToInt64(readCmd.ExecuteScalar());

            var result = await store.CompactCatalogAsync(
                missingRevisionMaxAge: TimeSpan.FromDays(30),
                maxBatch: 512,
                walThresholdBytes: 0);

            long afterRead = Convert.ToInt64(readCmd.ExecuteScalar());
            check(result.PrunedRows > 0 && beforeRead == afterRead,
                "Compaction: CompactCatalogAsync prunes expired missing revisions without failing under concurrent reader");
            readTx.Commit();
        }

        check(fixture.Scalar($"SELECT count(*) FROM catalog_location WHERE path='{oldMissing.Replace("'", "''")}'") == 0
            && fixture.Scalar("SELECT count(*) FROM catalog_content WHERE id='cnt-old'") == 0
            && fixture.Scalar("SELECT count(*) FROM catalog_revision_content WHERE content_id='cnt-old'") == 0,
            "Compaction: old missing location, its revision, revision-content, and orphan content are pruned");

        check(fixture.Scalar($"SELECT count(*) FROM catalog_location WHERE path='{keep.Replace("'", "''")}' AND availability='available'") == 1
            && fixture.Scalar("SELECT count(*) FROM catalog_content WHERE id='cnt-keep'") == 1,
            "Compaction: available catalog location and content proof remain intact");

        check(fixture.Scalar($"SELECT count(*) FROM catalog_location WHERE path='{offline.Replace("'", "''")}' AND availability='offline'") == 1
            && fixture.Scalar("SELECT count(*) FROM catalog_content WHERE id='cnt-offline'") == 1,
            "Compaction: old offline location from disconnected volume and its revision/content remain intact");

        check(fixture.Scalar($"SELECT count(*) FROM catalog_location WHERE path='{recentMissing.Replace("'", "''")}' AND availability='missing'") == 1
            && fixture.Scalar("SELECT count(*) FROM catalog_content WHERE id='cnt-recent'") == 1,
            "Compaction: recent missing location within retention window remains intact for move detection");

        using (var db = fixture.Raw())
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = "PRAGMA integrity_check";
            bool ok = (string?)cmd.ExecuteScalar() == "ok";
            cmd.CommandText = "PRAGMA foreign_key_check";
            using (var fk = cmd.ExecuteReader())
            {
                ok &= !fk.Read();
            }
            cmd.CommandText = "INSERT INTO search(search) VALUES('integrity-check')";
            cmd.ExecuteNonQuery();
            check(ok, "Compaction: catalog passes integrity_check, foreign_key_check, and FTS integrity_check");
        }
    }

    static async Task MetadataChangeLogCompactionPreservesCursorsAsync(Action<bool, string> check)
    {
        using var fixture = new Fixture();
        string file = fixture.Write("tracked.txt", "v0");
        var store = new IndexStore(fixture.Database);
        store.ConfigureAccess([fixture.Root]);
        await store.UpdatePathsAsync([file], [fixture.Root]);

        using (var db = fixture.Raw())
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                WITH RECURSIVE n(v) AS (SELECT 1 UNION ALL SELECT v+1 FROM n WHERE v<300)
                INSERT OR REPLACE INTO catalog_metadata_changes SELECT v%8192, v, $p, NULL FROM n;
                UPDATE catalog_metadata_generation SET revision=300;
                """;
            cmd.Parameters.AddWithValue("$p", file);
            cmd.ExecuteNonQuery();
        }

        string identityBefore;
        long revBefore;
        using (var db = fixture.Raw())
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT identity, revision FROM catalog_metadata_generation WHERE singleton=1";
            using var r = cmd.ExecuteReader();
            r.Read();
            identityBefore = r.GetString(0);
            revBefore = r.GetInt64(1);
        }

        var compact = await store.CompactCatalogAsync(
            changeLogRetainRevisions: 100,
            walThresholdBytes: 0);

        check(compact.PrunedRows >= 200
            && fixture.Scalar("SELECT count(*) FROM catalog_metadata_changes") == 100
            && fixture.Scalar("SELECT revision FROM catalog_metadata_generation WHERE singleton=1") == revBefore,
            "Compaction: MetadataChangeLog.Compact bounds rows to retained window without resetting generation");

        // Consumer within retained window gets exact deltas; older cursor safely falls back (null).
        using (var db = fixture.Raw())
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT count(*) FROM catalog_metadata_changes WHERE revision > 250 AND revision <= 300";
            long inWindow = Convert.ToInt64(cmd.ExecuteScalar());
            cmd.CommandText = "SELECT count(*) FROM catalog_metadata_changes WHERE revision > 50 AND revision <= 300";
            long outOfWindow = Convert.ToInt64(cmd.ExecuteScalar());
            check(inWindow == 50 && outOfWindow < 250,
                "Compaction: MetadataChangeLog keeps contiguous recent cursor range intact while pruning older slots");

            // Verify EnsureCatalogRelations trigger still appends on catalog_location update.
            cmd.CommandText = "UPDATE catalog_location SET observed_at=observed_at+1, availability='offline' WHERE path=$p";
            cmd.Parameters.AddWithValue("$p", file);
            cmd.ExecuteNonQuery();
            cmd.CommandText = "SELECT identity, revision FROM catalog_metadata_generation WHERE singleton=1";
            using var r = cmd.ExecuteReader();
            r.Read();
            check(r.GetString(0) == identityBefore && r.GetInt64(1) == revBefore + 1,
                "Compaction: EnsureCatalogRelations triggers continue incrementing change-log after compaction");
        }
    }
}
