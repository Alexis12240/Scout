using Microsoft.Data.Sqlite;
using Scout.Core;

static class StorageCompactionChecks
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        // 1. Default interface method on ICatalogBackend compiles and returns false when not overridden.
        {
            await using var catalog = new CatalogCoordinator(new DefaultCompactionBackend());
            bool compacted = await catalog.ContinueStorageCompactionAsync().WaitAsync(TimeSpan.FromSeconds(10));
            check(!compacted, "ICatalogBackend default ContinueStorageCompactionAsync compiles and returns false");
        }

        // 2. Derived storage compaction lane runs without blocking behind discovery or losing explicit root authority.
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var backend = new LaneIsolationBackend
            {
                Scan = async (_, _, _) =>
                {
                    entered.TrySetResult();
                    await release.Task;
                }
            };
            string rootA = Path.GetFullPath("compact-root-A");
            await using var catalog = new CatalogCoordinator(backend);
            await catalog.ConfigureAccessAsync([rootA], []);
            var scan = catalog.ScanAsync([rootA], null);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            bool compacted = await catalog.ContinueStorageCompactionAsync().WaitAsync(TimeSpan.FromSeconds(10));
            check(compacted && backend.Compactions == 1 && !scan.IsCompleted,
                "storage compaction runs in derived lane under explicit configuration without waiting for discovery");
            release.SetResult();
            await scan.WaitAsync(TimeSpan.FromSeconds(10));
        }

        // 3. Real IndexStore + store.WorkGraphPath + semantic-jobs.sqlite compaction in temp directory.
        string temporary = Path.Combine(Path.GetTempPath(), "scout-storage-compaction-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            string root = Path.Combine(temporary, "corpus");
            Directory.CreateDirectory(root);
            string activeFile = Path.Combine(root, "keep.txt");
            File.WriteAllText(activeFile, "active catalog file");

            string indexPath = Path.Combine(temporary, "catalog.sqlite");
            var store = new IndexStore(indexPath);
            await store.IndexMetadataAsync([root], null, default);
            while (await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256) > 0) { }

            string workGraphPath = store.WorkGraphPath;
            var oldTime = new OffsetClock(DateTimeOffset.UtcNow - TimeSpan.FromDays(10));
            var graph = new DurableWorkGraph(workGraphPath, oldTime);
            var budget = new WorkBudget(10, 100000, 100000, 100000, 100000);
            var oldDoc = new IndexedDocument(Path.Combine(root, "old.txt"), "old", root, 1, 64);
            graph.Bind("old-src", oldDoc, "profile");
            string oldNode = graph.Enqueue("old-src", "publish");
            graph.Complete(graph.ClaimScheduled(oldNode, budget)!, "done-old", () => true);

            graph.Bind("unconfirmed-src", oldDoc with { Path = Path.Combine(root, "unconfirmed.txt") }, "profile");
            string unconfirmedNode = graph.Enqueue("unconfirmed-src", "publish");
            graph.Complete(graph.ClaimScheduled(unconfirmedNode, budget)!, "pending-receipt", () => true);
            using (var db = new SqliteConnection("Data Source=" + workGraphPath))
            {
                db.Open();
                using var cmd = db.CreateCommand();
                cmd.CommandText = """
                    UPDATE work_outbox SET confirmed=0 WHERE node=$id;
                    CREATE TABLE IF NOT EXISTS legacy_work_archive(id TEXT PRIMARY KEY, note TEXT);
                    INSERT INTO legacy_work_archive VALUES('legacy-1', 'keep');
                    """;
                cmd.Parameters.AddWithValue("$id", unconfirmedNode);
                cmd.ExecuteNonQuery();
            }

            oldTime.Advance(TimeSpan.FromDays(10));
            graph.Bind("recent-src", oldDoc with { Path = Path.Combine(root, "recent.txt") }, "profile");
            string recentNode = graph.Enqueue("recent-src", "publish");
            graph.Complete(graph.ClaimScheduled(recentNode, budget)!, "done-recent", () => true);

            string jobsPath = Path.Combine(temporary, "semantic-jobs.sqlite");
            DateTimeOffset jobNow = DateTimeOffset.UtcNow - TimeSpan.FromDays(10);
            using (var jobs = new SemanticJobStore(jobsPath, () => jobNow))
            {
                var committedDoc = new IndexedDocument(Path.Combine(root, "old-job.txt"), "old-job", root, 1, 64);
                string oldKey = jobs.Enqueue(committedDoc, "profile");
                var lease = jobs.Claim(oldKey)!;
                jobs.Checkpoint(lease, 1, () => true, () => { }, commit: true);

                jobNow = DateTimeOffset.UtcNow;
                var pendingDoc = new IndexedDocument(Path.Combine(root, "pending-job.txt"), "pending-job", root, 1, 64);
                jobs.Enqueue(pendingDoc, "profile");
            }

            // Active semantic store in the same directory must never be pruned or altered.
            string semanticPath = Path.Combine(temporary, "semantic.sqlite");
            var semanticStore = new SemanticStore(semanticPath);
            semanticStore.Put(new IndexedDocument(activeFile, "keep", root, 1, 19), "profile", ["active chunk"], [[1f, 0f]], 2);

            await using var catalog = new CatalogCoordinator(store);
            await catalog.ConfigureAccessAsync([root], []);
            // A reader holds a snapshot of the work graph, as the semantic pass does. The
            // background pass checkpoints PASSIVE, so it must not wait on that reader (a
            // TRUNCATE checkpoint held the writer lock for the full 10 s busy timeout).
            bool compacted;
            var dispatcher = CrossDomainDispatcher.ForGraph(graph);
            long grantedBefore = dispatcher.Snapshot.Granted;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            using (var reader = new SqliteConnection("Data Source=" + workGraphPath + ";Mode=ReadOnly"))
            {
                reader.Open();
                using var readTx = reader.BeginTransaction(deferred: true);
                using var readCmd = reader.CreateCommand();
                readCmd.Transaction = readTx;
                readCmd.CommandText = "SELECT count(*) FROM work_node";
                readCmd.ExecuteScalar();
                compacted = await catalog.ContinueStorageCompactionAsync().WaitAsync(TimeSpan.FromSeconds(30));
                readTx.Commit();
            }
            watch.Stop();
            check(compacted, "CatalogCoordinator.ContinueStorageCompactionAsync compacts stale sidecar rows");
            check(dispatcher.Snapshot is { Active: 0, Waiting: 0 } && dispatcher.Snapshot.Granted > grantedBefore,
                "storage compaction acquires and drains a CrossDomainDispatcher maintenance turn");
            check(watch.Elapsed < TimeSpan.FromSeconds(5),
                $"background compaction checkpoints passively and never waits on an open reader ({watch.ElapsedMilliseconds} ms)");

            using (var db = new SqliteConnection("Data Source=" + workGraphPath))
            {
                db.Open();
                using var cmd = db.CreateCommand();
                cmd.CommandText = "SELECT count(*) FROM work_node WHERE id=$old";
                cmd.Parameters.AddWithValue("$old", oldNode);
                long oldNodesLeft = Convert.ToInt64(cmd.ExecuteScalar());
                cmd.CommandText = "SELECT count(*) FROM work_node WHERE id IN ($rec,$unc)";
                cmd.Parameters.AddWithValue("$rec", recentNode);
                cmd.Parameters.AddWithValue("$unc", unconfirmedNode);
                long liveNodesLeft = Convert.ToInt64(cmd.ExecuteScalar());
                cmd.CommandText = "SELECT count(*) FROM work_outbox WHERE node=$unc AND confirmed=0";
                long unconfirmedReceipts = Convert.ToInt64(cmd.ExecuteScalar());
                cmd.CommandText = "SELECT count(*) FROM legacy_work_archive WHERE note='keep'";
                long legacyRows = Convert.ToInt64(cmd.ExecuteScalar());
                check(oldNodesLeft == 0 && liveNodesLeft == 2 && unconfirmedReceipts == 1 && legacyRows == 1,
                    "ContinueStorageCompactionAsync prunes old terminal work nodes while preserving recent nodes, unconfirmed outbox, and legacy tables");
            }

            using (var db = new SqliteConnection("Data Source=" + jobsPath))
            {
                db.Open();
                using var cmd = db.CreateCommand();
                cmd.CommandText = "SELECT count(*) FROM semantic_job WHERE state='committed'";
                long committedLeft = Convert.ToInt64(cmd.ExecuteScalar());
                cmd.CommandText = "SELECT count(*) FROM semantic_job WHERE state='pending'";
                long pendingLeft = Convert.ToInt64(cmd.ExecuteScalar());
                check(committedLeft == 0 && pendingLeft == 1,
                    "ContinueStorageCompactionAsync prunes old committed semantic jobs while preserving pending jobs");
            }

            check(store.Count() == 1 && semanticStore.Search([1f, 0f], "profile", 2, null, default).Count == 1,
                "ContinueStorageCompactionAsync preserves catalog files and active semantic documents/chunks");

            bool secondRun = await catalog.ContinueStorageCompactionAsync().WaitAsync(TimeSpan.FromSeconds(10));
            check(!secondRun, "ContinueStorageCompactionAsync returns false when no rows remain to prune");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(temporary))
            {
                Directory.Delete(temporary, true);
            }
        }
    }

    sealed class OffsetClock(DateTimeOffset start) : TimeProvider
    {
        DateTimeOffset current = start;
        public override DateTimeOffset GetUtcNow() => current;
        public void Advance(TimeSpan delta) => current += delta;
    }

    sealed class DefaultCompactionBackend : ICatalogBackend
    {
        public void ConfigureAccess(IReadOnlyList<string> roots, IReadOnlyList<string> exclusions) { }
        public Task ScanAsync(IReadOnlyList<string> roots, IProgress<IndexProgress>? progress, CancellationToken token) => Task.CompletedTask;
        public Task UpdatePathsAsync(IReadOnlyList<string> paths, IReadOnlyList<string> roots, CancellationToken token) => Task.CompletedTask;
        public Task SeedAsync(IReadOnlyList<string> seedRoots, IReadOnlyList<string> selectedRoots, CancellationToken token) => Task.CompletedTask;
        public Task<IReadOnlyList<string>> PendingMftRootsAsync(IReadOnlyList<string> roots, CancellationToken token) => Task.FromResult<IReadOnlyList<string>>([]);
    }

    sealed class LaneIsolationBackend : ICatalogBackend
    {
        public Func<IReadOnlyList<string>, IProgress<IndexProgress>?, CancellationToken, Task> Scan { get; init; } = (_, _, _) => Task.CompletedTask;
        public int Compactions { get; private set; }
        public void ConfigureAccess(IReadOnlyList<string> roots, IReadOnlyList<string> exclusions) { }
        public Task ScanAsync(IReadOnlyList<string> roots, IProgress<IndexProgress>? progress, CancellationToken token) => Scan(roots, progress, token);
        public Task UpdatePathsAsync(IReadOnlyList<string> paths, IReadOnlyList<string> roots, CancellationToken token) => Task.CompletedTask;
        public Task SeedAsync(IReadOnlyList<string> seedRoots, IReadOnlyList<string> selectedRoots, CancellationToken token) => Task.CompletedTask;
        public Task<IReadOnlyList<string>> PendingMftRootsAsync(IReadOnlyList<string> roots, CancellationToken token) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<bool> ContinueStorageCompactionAsync(CancellationToken token)
        {
            Compactions++;
            return Task.FromResult(true);
        }
    }
}
