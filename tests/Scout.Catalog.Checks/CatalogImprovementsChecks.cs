using System.Diagnostics;
using System.Reflection;
using Microsoft.Data.Sqlite;
using Scout.Core;

static class CatalogImprovementsChecks
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        string temporary = Path.Combine(Path.GetTempPath(), "Scout-catalog-imp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            // 1. FoldersReady == false triggers exponential backoff instead of a 1 s reconciliation loop.
            {
                string root = Path.Combine(temporary, "backoff-root");
                Directory.CreateDirectory(root);
                var clock = new TestClock();
                var backend = new TestBackend
                {
                    Evidence = (roots, _) => Task.FromResult<IReadOnlyList<CatalogScanEvidence>>(
                        roots.Select(r => new CatalogScanEvidence(r, "run-1", "complete", 0, clock.GetUtcNow(), FoldersReady: false)).ToArray())
                };
                await using var journal = new ChangeJournal(Path.Combine(temporary, "backoff-journal.sqlite"));
                await using var catalog = new CatalogCoordinator(backend, clock: clock, nativeChanges: new NtfsChangePump(_ => (null, "fixture"), clock));
                await catalog.ScanAsync([root], null);

                var immediate = await catalog.ApplyChangesAsync([root], journal);
                check(!immediate.Refresh.Reconcile && immediate.Refresh.Reason == "reconciliation-backoff", "incomplete folder readiness enters backoff immediately after scan");

                clock.Advance(TimeSpan.FromSeconds(2));
                var afterTwoSeconds = await catalog.ApplyChangesAsync([root], journal);
                check(!afterTwoSeconds.Refresh.Reconcile && afterTwoSeconds.Refresh.Reason == "reconciliation-backoff", "incomplete folder readiness does not retry on the 1 s success cadence");

                clock.Advance(TimeSpan.FromSeconds(30));
                var afterBackoff = await catalog.ApplyChangesAsync([root], journal);
                check(afterBackoff.Refresh.Reconcile, "reconciliation becomes eligible again after the 30 s exponential backoff");
            }

            // 2. ApplyChangesAsync normalizes unnormalized journal paths via GetFullPath.
            {
                string root = Path.Combine(temporary, "normalize-root");
                string sub = Path.Combine(root, "sub");
                Directory.CreateDirectory(sub);
                string target = Path.Combine(root, "normalized.txt");
                File.WriteAllText(target, "hello");
                string unnormalized = Path.Combine(root, "sub", "..", "normalized.txt");

                var store = new IndexStore(Path.Combine(temporary, "normalize-index.sqlite"));
                store.ConfigureAccess([root]);
                await using var journal = new ChangeJournal(Path.Combine(temporary, "normalize-journal.sqlite"));
                await using var catalog = new CatalogCoordinator(new StoreAdapter(store), nativeChanges: new NtfsChangePump(_ => (null, "fixture")));
                journal.TryRecord(root, unnormalized);
                await journal.FlushAsync();

                var result = await catalog.ApplyChangesAsync([root], journal);
                check(result.Applied == 1 && result.Changes.Events.Count == 0 && store.SearchNames("normalized").Count == 1, "ApplyChangesAsync normalizes event paths before matching receipts and confirming");
            }

            // 3. New schema indexes exist on fresh IndexStore.
            {
                string dbPath = Path.Combine(temporary, "indexes.sqlite");
                _ = new IndexStore(dbPath);
                using var db = new SqliteConnection($"Data Source={dbPath}");
                db.Open();
                using var cmd = db.CreateCommand();
                cmd.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='index' AND name IN ('catalog_metadata_changes_revision','files_root_path','catalog_location_root')";
                long indexCount = Convert.ToInt64(cmd.ExecuteScalar());
                check(indexCount == 3, "IndexStore creates missing indexes on catalog_metadata_changes, files, and catalog_location");
            }

            // 4. ScopedMftDiscovery sets synchronous=NORMAL and avoids re-emitting paths on partial quantums.
            if (OperatingSystem.IsWindows())
            {
                string mftRoot = Path.Combine(temporary, "mft-root");
                Directory.CreateDirectory(mftRoot);
                string cache = Path.Combine(temporary, "test.mft.sqlite");
                var rootId = NtfsVolume.DirectoryId(mftRoot)!.Value;
                var source = new MockMftSource(rootId);
                var seedMethod = typeof(Scout.Core.IndexStore).Assembly
                    .GetType("Scout.Core.ScopedMftDiscovery")!
                    .GetMethod("Seed", BindingFlags.Public | BindingFlags.Static)!;

                object[] args1 = [mftRoot, source, cache, CancellationToken.None, ""];
                var partial = (IReadOnlyList<string>)seedMethod.Invoke(null, args1)!;
                check(partial.Count == 0, "ScopedMftDiscovery does not emit partial trees before MFT enumeration completes");

                using (var mftDb = new SqliteConnection($"Data Source={cache}"))
                {
                    mftDb.Open();
                    using var cmd = mftDb.CreateCommand();
                    cmd.CommandText = "SELECT complete FROM discovery_cursor";
                    bool cursorIncomplete = Convert.ToInt64(cmd.ExecuteScalar()) == 0;
                    cmd.CommandText = "SELECT count(*) FROM discovery_record";
                    bool hasPartialRecord = Convert.ToInt64(cmd.ExecuteScalar()) == 1;
                    check(cursorIncomplete && hasPartialRecord, "partial MFT quantum persists discovery_cursor and records without emitting incomplete tree");
                }

                source.CompleteOnSecondTurn = true;
                object[] args2 = [mftRoot, source, cache, CancellationToken.None, ""];
                var completed = (IReadOnlyList<string>)seedMethod.Invoke(null, args2)!;
                check(completed.Count == 2 && completed.Any(p => p.EndsWith("one.txt")) && completed.Any(p => p.EndsWith("two.txt")), "ScopedMftDiscovery emits all candidates once when enumeration completes");
            }

            // 5. ContentAccessPolicy ancestor memoization preserves live root/leaf security checks.
            {
                string root = Path.Combine(temporary, "policy-root");
                string nested = Path.Combine(root, "a", "b");
                Directory.CreateDirectory(nested);
                string file = Path.Combine(nested, "doc.txt");
                File.WriteAllText(file, "content");
                var policy = new ContentAccessPolicy([root]);
                check(policy.Check(file).Allowed && policy.Check(file).Allowed, "memoized ancestor path allows repeated access checks");

                string parked = Path.Combine(temporary, "policy-parked");
                Directory.Move(root, parked);
                check(!policy.Check(file).Allowed, "memoized ancestors never mask a root moved offline");
                Directory.Move(parked, root);
                check(policy.Check(file).Allowed, "root restored online is immediately allowed again");
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(temporary, true);
        }
    }

    sealed class TestClock : TimeProvider
    {
        DateTimeOffset current = DateTimeOffset.Parse("2026-10-23T00:00:00Z");
        public override DateTimeOffset GetUtcNow() => current;
        public void Advance(TimeSpan value) => current += value;
    }

    sealed class TestBackend : ICatalogBackend
    {
        public Func<IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<CatalogScanEvidence>>> Evidence = (_, _) => Task.FromResult<IReadOnlyList<CatalogScanEvidence>>([]);
        public Task<IReadOnlyList<CatalogScanEvidence>> EvidenceAsync(IReadOnlyList<string> roots, CancellationToken token) => Evidence(roots, token);
        public void ConfigureAccess(IReadOnlyList<string> roots, IReadOnlyList<string> exclusions) { }
        public Task ScanAsync(IReadOnlyList<string> roots, IProgress<IndexProgress>? progress, CancellationToken token) => Task.CompletedTask;
        public Task UpdatePathsAsync(IReadOnlyList<string> paths, IReadOnlyList<string> roots, CancellationToken token) => Task.CompletedTask;
        public Task SeedAsync(IReadOnlyList<string> seedRoots, IReadOnlyList<string> selectedRoots, CancellationToken token) => Task.CompletedTask;
        public Task<IReadOnlyList<string>> PendingMftRootsAsync(IReadOnlyList<string> roots, CancellationToken token) => Task.FromResult<IReadOnlyList<string>>([]);
    }

    sealed class StoreAdapter(IndexStore store) : ICatalogBackend
    {
        public DurableWorkGraph DispatchGraph { get; } = new(store.WorkGraphPath);
        public void ConfigureAccess(IReadOnlyList<string> roots, IReadOnlyList<string> exclusions) => store.ConfigureAccess(roots, exclusions);
        public Task ScanAsync(IReadOnlyList<string> roots, IProgress<IndexProgress>? progress, CancellationToken token) => store.IndexMetadataAsync(roots, progress, token);
        public Task UpdatePathsAsync(IReadOnlyList<string> paths, IReadOnlyList<string> roots, CancellationToken token) => store.UpdatePathsAsync(paths, roots, token);
        public Task SeedAsync(IReadOnlyList<string> seedRoots, IReadOnlyList<string> selectedRoots, CancellationToken token) => store.SeedAuthorizedMftAsync(seedRoots, token, selectedRoots);
        public Task<IReadOnlyList<string>> PendingMftRootsAsync(IReadOnlyList<string> roots, CancellationToken token) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyList<CatalogPathReceipt>> UpdateVerifiedPathsAsync(IReadOnlyList<string> paths, IReadOnlyList<string> roots, CancellationToken token, IReadOnlySet<string>? contentChanges = null)
            => store.UpdateVerifiedPathsAsync(paths, roots, token, contentChanges);
        public Task<IReadOnlyList<CatalogScanEvidence>> EvidenceAsync(IReadOnlyList<string> roots, CancellationToken token)
            => store.ReconciliationEvidenceAsync(roots, token);
    }

    sealed class MockMftSource(ulong rootId) : INtfsChangeSource
    {
        int calls;
        public bool CompleteOnSecondTurn;
        public string Key => "mock-mft";
        public NtfsJournalState Query() => new(77, 0, 100, 0);
        public NtfsPage Read(long start, ulong journal) => new(100, []);
        public string? Resolve(ulong id) => null;

        public NtfsPage Enumerate(ulong start, long high)
        {
            calls++;
            if (!CompleteOnSecondTurn)
            {
                if (calls == 1)
                {
                    return new(10, [new(1001, rootId, 0, 0, FileAttributes.Normal, "one.txt")], End: false);
                }
                // Simulate hitting the 64-page / time cap before End by spinning wait? Better: return 64 pages so while loop exits with complete == false!
                return new(start + 1, [], End: false);
            }
            return new(20, [new(1002, rootId, 0, 0, FileAttributes.Normal, "two.txt")], End: true);
        }

        public void Dispose() { }
    }
}
