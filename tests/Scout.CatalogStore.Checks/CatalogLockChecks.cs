using Microsoft.Data.Sqlite;
using Scout.Core;

/// <summary>Catalog compaction searched for expired locations, revisions and orphan
/// content inside its write transaction. On a 63,000-location catalog that held the
/// catalog writer ~27 s (19.8 s in an orphan-content scan that probed the unindexed
/// content column once per content row) while reconciliation and metadata writers
/// waited. Compaction may search as long as it needs; the writer lock may only be held
/// for its short, re-validated deletions.</summary>
static class CatalogLockChecks
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        using var fixture = new Fixture();
        string old = fixture.Write("old-missing.txt", "old missing");
        fixture.Write("keep.txt", "keep");
        var store = new IndexStore(fixture.Database);
        store.ConfigureAccess([fixture.Root]);
        await store.IndexMetadataAsync([fixture.Root], null, CancellationToken.None);
        long oldTicks = DateTime.UtcNow.AddDays(-60).Ticks;
        using (var db = fixture.Raw())
        {
            // Bulk links to synthetic revisions: only the search volume matters here.
            using (var off = db.CreateCommand()) { off.CommandText = "PRAGMA foreign_keys=OFF"; off.ExecuteNonQuery(); }
            using var tx = db.BeginTransaction();
            using var content = db.CreateCommand(); content.Transaction = tx;
            content.CommandText = "INSERT INTO catalog_content VALUES($id,'local','SHA-256',$id,1)";
            var contentId = content.Parameters.Add("$id", SqliteType.Text);
            using var link = db.CreateCommand(); link.Transaction = tx;
            link.CommandText = "INSERT INTO catalog_revision_content VALUES($revision,$content)";
            var revision = link.Parameters.Add("$revision", SqliteType.Text);
            var linked = link.Parameters.Add("$content", SqliteType.Text);
            // Every content row stays referenced: nothing is an orphan, but the search must
            // still prove it for all of them.
            for (int i = 0; i < 6000; i++)
            {
                contentId.Value = $"content-{i:D5}"; content.ExecuteNonQuery();
                for (int j = 0; j < 2; j++) { revision.Value = $"revision-{i:D5}-{j}"; linked.Value = $"content-{i:D5}"; link.ExecuteNonQuery(); }
            }
            using var expire = db.CreateCommand(); expire.Transaction = tx;
            expire.CommandText = """
                UPDATE catalog_location SET availability='missing',observed_at=$old WHERE path=$path;
                UPDATE catalog_revision SET observed_at=$old WHERE id IN (SELECT revision_id FROM catalog_location WHERE path=$path);
                DELETE FROM files WHERE path=$path;
                """;
            expire.Parameters.AddWithValue("$old", oldTicks);
            expire.Parameters.AddWithValue("$path", old);
            expire.ExecuteNonQuery();
            tx.Commit();
        }

        using var probe = new SqliteConnection("Data Source=" + fixture.Database + ";Default Timeout=60;Pooling=False");
        probe.Open();
        using var begin = probe.CreateCommand();
        // The library retries a busy database every 150 ms, so two short holds in a row read as 300.
        // SQLite's own wait asks again within a few milliseconds and shows how long the writer was really held.
        begin.CommandText = "PRAGMA busy_timeout=60000"; begin.ExecuteNonQuery();
        long longest = 0;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        // CompactCatalogAsync runs synchronously until its first real wait; start it on the pool.
        var compaction = Task.Run(() => store.CompactCatalogAsync(missingRevisionMaxAge: TimeSpan.FromDays(30), maxBatch: 512,
            walThresholdBytes: long.MaxValue, truncateWal: false));
        while (!compaction.IsCompleted)
        {
            var wait = System.Diagnostics.Stopwatch.StartNew();
            begin.CommandText = "BEGIN IMMEDIATE"; begin.ExecuteNonQuery();
            longest = Math.Max(longest, wait.ElapsedMilliseconds);
            begin.CommandText = "ROLLBACK"; begin.ExecuteNonQuery();
            await Task.Delay(5);
        }
        var result = await compaction;
        check(result.PrunedRows > 0 && fixture.Scalar($"SELECT count(*) FROM catalog_location WHERE path='{old.Replace("'", "''")}'") == 0
            && longest < 250,
            $"Compaction: catalog upkeep holds the writer only for its deletions (longest wait {longest} ms of a {watch.ElapsedMilliseconds} ms pass)");
    }
}
