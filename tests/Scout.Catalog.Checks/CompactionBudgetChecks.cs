using Microsoft.Data.Sqlite;
using Scout.Core;

/// <summary>Background compaction must keep up with what Scout frees. The sidecar pass
/// reclaimed at most 128 pages (512 KB) every 6 h, while retiring stale plans frees hundreds
/// of MB in the work graph; and the pass waited for semantic work, which runs almost
/// continuously while a profile is being built.</summary>
static class CompactionBudgetChecks
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        // The pass may run while semantic work is busy; user activity and pausing still stop it.
        var idle = new StorageCompactionConditions(Exiting: false, Paused: false, ConfigurationChanging: false, ManualInitialization: false,
            IndexReady: true, WindowVisible: false, ForegroundRecentlyActive: false, IndexingBusy: false, QueryBusy: false);
        check(StorageCompactionPolicy.CanRun(idle), "storage compaction may run while semantic work is busy");
        check(!StorageCompactionPolicy.CanRun(idle with { WindowVisible = true }) && !StorageCompactionPolicy.CanRun(idle with { ForegroundRecentlyActive = true })
              && !StorageCompactionPolicy.CanRun(idle with { Paused = true }) && !StorageCompactionPolicy.CanRun(idle with { QueryBusy = true }),
            "storage compaction still yields to the visible window, recent input, pause and queries");

        string temporary = Path.Combine(Path.GetTempPath(), "scout-compaction-budget-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            string root = Path.Combine(temporary, "corpus"); Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "keep.txt"), "keep");
            var store = new IndexStore(Path.Combine(temporary, "catalog.sqlite"));
            await store.IndexMetadataAsync([root], null, default);
            // Free ~8 MB of work-graph pages, as retiring stale plans does.
            using (var db = new SqliteConnection("Data Source=" + store.WorkGraphPath + ";Pooling=False"))
            {
                db.Open();
                using var c = db.CreateCommand();
                c.CommandText = """
                    CREATE TABLE retired_fixture(x BLOB);
                    WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<2048) INSERT INTO retired_fixture SELECT randomblob(4000) FROM n;
                    DROP TABLE retired_fixture;
                    """;
                c.ExecuteNonQuery();
            }
            long Free()
            {
                using var db = new SqliteConnection("Data Source=" + store.WorkGraphPath + ";Pooling=False"); db.Open();
                using var c = db.CreateCommand(); c.CommandText = "PRAGMA freelist_count";
                return Convert.ToInt64(c.ExecuteScalar());
            }
            long freed = Free();
            await using var catalog = new CatalogCoordinator(store);
            await catalog.ConfigureAccessAsync([root], []);
            bool compacted = await catalog.ContinueStorageCompactionAsync().WaitAsync(TimeSpan.FromSeconds(60));
            long left = Free();
            check(freed > 1024 && compacted && left == 0,
                $"one background pass returns the work graph's freed pages to the disk ({freed} free before, {left} after)");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(temporary, true); } catch (IOException) { }
        }
    }
}
