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

        // A pass returns at most 64 MB per database. The next one comes soon while a database
        // still has a backlog, not 6 h later; a finished or unshrinkable database rests.
        const long MB = 1024 * 1024;
        StorageCompactionPass Pass(params StorageCompactionDatabase[] databases) => new(DateTimeOffset.Now, databases);
        var backlog = Pass(new StorageCompactionDatabase("graph", 0, 64 * MB, 469 * MB, false), new StorageCompactionDatabase("index", 0, 0, 0, false));
        check(StorageCompactionPolicy.NextDelay(backlog) <= TimeSpan.FromMinutes(5),
            $"a pass that leaves a free-page backlog is followed soon ({StorageCompactionPolicy.NextDelay(backlog)})");
        check(StorageCompactionPolicy.NextDelay(Pass(new StorageCompactionDatabase("graph", 12, 0, 300 * MB, true))) <= TimeSpan.FromMinutes(5),
            "a pass a busy writer cut short is retried soon");
        check(StorageCompactionPolicy.NextDelay(Pass(new StorageCompactionDatabase("graph", 0, 3 * MB, 1 * MB, false))) == StorageCompactionPolicy.RestInterval
              && StorageCompactionPolicy.NextDelay(Pass(new StorageCompactionDatabase("legacy", 0, 0, 900 * MB, false))) == StorageCompactionPolicy.RestInterval
              && StorageCompactionPolicy.NextDelay(null) == StorageCompactionPolicy.RestInterval,
            "a finished database, one that cannot return pages, or no pass at all waits the rest interval");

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
            // The change journal sits next to the catalog and frees its pages as events are
            // confirmed (the real one was 136 MB with 39 events); it was not in the pass.
            string changesPath = Path.Combine(temporary, "changes.sqlite");
            await using (new ChangeJournal(changesPath)) { }
            using (var db = new SqliteConnection("Data Source=" + changesPath + ";Pooling=False"))
            {
                db.Open();
                using var c = db.CreateCommand();
                c.CommandText = """
                    CREATE TABLE confirmed_fixture(x BLOB);
                    WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<512) INSERT INTO confirmed_fixture SELECT randomblob(4000) FROM n;
                    DROP TABLE confirmed_fixture;
                    """;
                c.ExecuteNonQuery();
            }
            long ChangesFree()
            {
                using var db = new SqliteConnection("Data Source=" + changesPath + ";Pooling=False"); db.Open();
                using var c = db.CreateCommand(); c.CommandText = "PRAGMA freelist_count";
                return Convert.ToInt64(c.ExecuteScalar());
            }
            long changesFreed = ChangesFree();
            long freed = Free();
            await using var catalog = new CatalogCoordinator(store);
            await catalog.ConfigureAccessAsync([root], []);
            bool compacted = await catalog.ContinueStorageCompactionAsync().WaitAsync(TimeSpan.FromSeconds(60));
            long left = Free();
            check(freed > 1024 && compacted && left == 0,
                $"one background pass returns the work graph's freed pages to the disk ({freed} free before, {left} after)");
            long changesLeft = ChangesFree();
            check(changesFreed > 256 && changesLeft == 0,
                $"the background pass also compacts the change journal ({changesFreed} free before, {changesLeft} after)");
            // Diagnostics read the last pass: whether it ran and what each database returned.
            var pass = catalog.LastStorageCompaction;
            var graphEntry = pass?.Databases.SingleOrDefault(d => d.Name == Path.GetFileName(store.WorkGraphPath));
            check(graphEntry is { Yielded: false, FreeBytesAfter: 0 } && graphEntry.ReclaimedBytes >= freed * 4096 / 2
                  && pass!.Databases.Any(d => d.Name == "changes.sqlite" && d.ReclaimedBytes > 0),
                $"the last pass records what each database returned and what is left ({graphEntry})");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(temporary, true); } catch (IOException) { }
        }
    }
}
