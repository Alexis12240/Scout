using Microsoft.Data.Sqlite;
using Scout.Core;

int checks = 0;
void Check(bool success, string label) { if (!success) throw new Exception(label); checks++; Console.WriteLine("PASS " + label); }
async Task Reject<T>(Func<Task> operation, string label) where T : Exception
{
    try { await operation().WaitAsync(TimeSpan.FromSeconds(8)); }
    catch (T) { Check(true, label); return; }
    throw new Exception(label);
}
TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
string folder = Path.Combine(Path.GetTempPath(), "scout-maintenance-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(folder);
string rootA = Path.Combine(folder, "a"), rootB = Path.Combine(folder, "b");
Directory.CreateDirectory(rootA); Directory.CreateDirectory(rootB);
string catalogPath = Path.Combine(folder, "index.sqlite"), journalPath = Path.Combine(folder, "changes.sqlite");
var store = new IndexStore(catalogPath);
store.ConfigureAccess([rootA, rootB]);
void ScanState(string root, string state, int errors = 0)
{
    using var db = new SqliteConnection($"Data Source={catalogPath}"); db.Open();
    using var command = db.CreateCommand();
    // Deliberately use the same wall-clock value for every update. Confirmation
    // must follow the persisted attempt identity, not timestamp precision.
    command.CommandText = "INSERT INTO catalog_scan(root,state,errors,observed_at) VALUES($r,$s,$e,1) ON CONFLICT(root) DO UPDATE SET state=excluded.state,errors=excluded.errors,observed_at=excluded.observed_at";
    command.Parameters.AddWithValue("$r", root); command.Parameters.AddWithValue("$s", state);
    command.Parameters.AddWithValue("$e", errors); command.ExecuteNonQuery();
}
void Complete(string root) { ScanState(root, "running"); ScanState(root, "complete"); }

try
{
    if(args.Contains("--read-snapshots")){await ReadSnapshotChecks.Run(folder,Check);Console.WriteLine($"{checks} read snapshot checks passed");return;}
    if(args.Contains("--media-relocation")){await MediaRelocationChecks.Run(folder,Check);Console.WriteLine($"{checks} media relocation checks passed");return;}
    await using (var journal = new ChangeJournal(journalPath))
    await using (var maintenance = new MaintenanceCoordinator(store, journal))
    {
        journal.TryRecord(rootA, Path.Combine(rootA, "old.txt")); journal.TryGap(rootA, "startup"); journal.TryGap(rootB, "offline");
        var result = await maintenance.ReconcileAsync([rootA], _ => { Complete(rootA); return Task.CompletedTask; });
        Check(result.ConfirmedRoots.SequenceEqual([rootA]) && result.RetainedRoots.Count == 0, "fresh completed scan confirms selected root despite identical timestamps");
        Check(result.Remaining.Events.Count == 0 && result.Remaining.Gaps.Single().Root == rootB, "confirmation never consumes an unselected root gap");
        var evidence = await store.ReconciliationEvidenceAsync([rootA]);
        Check(evidence.Single() is { State: "complete", Errors: 0, RunId.Length: 32 }, "catalog persists a scan attempt receipt independently of wall clock");

        journal.TryGap(rootA, "new-gap");
        result = await maintenance.ReconcileAsync([rootA], _ => Task.CompletedTask);
        Check(result.ConfirmedRoots.Count == 0 && result.RetainedRoots.Single() == rootA && result.Remaining.Gaps.Any(g => g.Root == rootA), "old complete receipt cannot acknowledge a new journal snapshot");

        using (var db = new SqliteConnection($"Data Source={catalogPath}"))
        {
            db.Open(); using var command = db.CreateCommand();
            command.CommandText = "DELETE FROM catalog_scan WHERE root=$root";
            command.Parameters.AddWithValue("$root", rootA); command.ExecuteNonQuery();
        }
        result = await maintenance.ReconcileAsync([rootA], _ => { ScanState(rootA, "complete"); return Task.CompletedTask; });
        Check(result.ConfirmedRoots.Count == 0 && (await store.ReconciliationEvidenceAsync([rootA])).Single().RunId.Length == 0,
            "recreated complete row cannot inherit a deleted scan attempt receipt");

        foreach (var state in new[] { "running", "incomplete", "offline" })
        {
            result = await maintenance.ReconcileAsync([rootA], _ => { ScanState(rootA, "running"); ScanState(rootA, state, 1); return Task.CompletedTask; });
            Check(result.ConfirmedRoots.Count == 0 && result.Remaining.Gaps.Any(g => g.Root == rootA), state + " receipt retains durable changes");
        }
        result = await maintenance.ReconcileAsync([rootA], _ => { ScanState(rootA, "running"); ScanState(rootA, "complete", 1); return Task.CompletedTask; });
        Check(result.ConfirmedRoots.Count == 0, "complete label with metadata errors cannot confirm");

        string path = Path.Combine(rootA, "same.txt");
        journal.TryRecord(rootA, path); journal.TryGap(rootA, "before-scan");
        result = await maintenance.ReconcileAsync([rootA], async _ =>
        {
            Complete(rootA);
            journal.TryRecord(rootA, path); journal.TryGap(rootA, "after-scan"); await journal.FlushAsync();
        });
        Check(result.Remaining.Events.Single(e => e.Path == path).Generation > result.Generation,
            "same-path update after snapshot survives confirmation of older generation");
        Check(result.Remaining.Gaps.Single(g => g.Root == rootA).Reason == "after-scan", "newer reconciliation gap survives acknowledgment");

        using var cancellation = new CancellationTokenSource();
        await Reject<OperationCanceledException>(() => maintenance.ReconcileAsync([rootA], _ =>
        { Complete(rootA); cancellation.Cancel(); return Task.CompletedTask; }, cancellation.Token), "scan swallowing caller cancellation still cannot confirm");
        Check((await journal.SnapshotAsync()).Events.Any(e => e.Path == path), "cancelled confirmation retains already committed catalog event for replay");

        await Reject<IOException>(() => maintenance.ReconcileAsync([rootA], _ =>
        { Complete(rootA); throw new IOException("private source path must not be stored as health"); }), "failure after catalog commit propagates before journal acknowledgment");
        Check((await journal.SnapshotAsync()).Events.Any(e => e.Path == path), "crash window after catalog commit keeps durable outbox event");
        Check(maintenance.Snapshot.LastFailureClass == nameof(IOException) && maintenance.Snapshot.Failed == 1,
            "maintenance health exposes exception class without source content");
        await Reject<OperationCanceledException>(() => maintenance.ReconcileAsync([rootA], _ => throw new OperationCanceledException("model-local deadline")),
            "unrelated cancellation-like error remains a failure");
        Check(maintenance.Snapshot.Failed == 2 && maintenance.Snapshot.Cancelled == 1, "health distinguishes caller cancellation from worker failure");
    }

    // A process-style reopen has no in-memory acknowledgment authority. It must
    // observe durable outbox state and execute a fresh complete scan to clear it.
    await using (var journal = new ChangeJournal(journalPath))
    await using (var maintenance = new MaintenanceCoordinator(store, journal))
    {
        Check((await journal.SnapshotAsync()).Events.Count == 1, "unconfirmed catalog commit survives journal process-style reopen");
        var result = await maintenance.ReconcileAsync([rootA], _ => { Complete(rootA); return Task.CompletedTask; });
        Check(result.Remaining.Events.Count == 0, "replayed reconciliation idempotently acknowledges committed source changes");
        journal.TryGap(rootA, "real-scan");
        await using var catalog = new CatalogCoordinator(store);
        await catalog.ReconcileAsync([rootA], null, maintenance).WaitAsync(TimeSpan.FromSeconds(15));
        Check(!(await journal.SnapshotAsync()).Gaps.Any(g => g.Root == rootA), "production catalog-to-maintenance route confirms a real Win32 directory sweep");
    }

    await using (var journal = new ChangeJournal(journalPath))
    await using (var maintenance = new MaintenanceCoordinator(store, journal, capacity: 1))
    {
        var entered = Signal(); var release = Signal();
        journal.TryGap(rootA, "drain-replay");
        var active = maintenance.ReconcileAsync([rootA], async _ => { entered.SetResult(); await release.Task; Complete(rootA); });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        int queuedCalls = 0;
        var queued = maintenance.ReconcileAsync([rootA], _ => { queuedCalls++; return Task.CompletedTask; });
        await Reject<MaintenanceQueueFullException>(() => maintenance.ReconcileAsync([rootA], _ => Task.CompletedTask), "maintenance mailbox bounds queued operations");
        var drain = maintenance.DrainAsync();
        Check(!drain.IsCompleted && maintenance.Snapshot is { Active: true, Queued: 1, Closing: true }, "drain waits for physical active scan ownership");
        await Reject<ObjectDisposedException>(() => maintenance.ReconcileAsync([rootA], _ => Task.CompletedTask), "closing owner rejects new reconciliation");
        release.SetResult();
        await Reject<OperationCanceledException>(() => active, "drain cancels active reconciliation before confirmation");
        await Reject<OperationCanceledException>(() => queued, "drain cancels queued work without invoking its scan");
        await drain.WaitAsync(TimeSpan.FromSeconds(5));
        Check(queuedCalls == 0 && !maintenance.Snapshot.Active && maintenance.Snapshot.Queued == 0,
            "drain releases all tracked work and never runs cancelled queued callback");
        Check((await journal.SnapshotAsync()).Gaps.Any(g => g.Root == rootA), "shutdown retains replay gap when physical scan returns after cancellation");
    }

    await using (var journal = new ChangeJournal(journalPath))
    await using (var maintenance = new MaintenanceCoordinator(store, journal))
    {
        var entered = Signal(); var release = Signal();
        var backend = new FixtureCatalog(async (roots, _) => { entered.TrySetResult(); await release.Task; foreach (var root in roots) Complete(root); });
        await using var catalog = new CatalogCoordinator(backend);
        var first = catalog.ReconcileAsync([rootA], null, maintenance);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        long firstGeneration = catalog.Snapshot.Generation;
        catalog.ConfigureRoots([rootB]); catalog.ConfigureRoots([rootA]);
        Check(!catalog.IsScopeCurrent(firstGeneration), "A-to-B-to-A root scope never revives old reconciliation authority");
        release.SetResult();
        await Reject<OperationCanceledException>(() => first, "retired catalog scope cancels maintenance even when backend ignores cancellation");
        Check((await journal.SnapshotAsync()).Gaps.Any(g => g.Root == rootA), "scope change preserves outbox gap until a current scan succeeds");
        await catalog.ReconcileAsync([rootA], null, maintenance).WaitAsync(TimeSpan.FromSeconds(5));
        Check(!(await journal.SnapshotAsync()).Gaps.Any(g => g.Root == rootA), "current scope resumes after retired physical scan drains");
    }

    await using(var bounded=new ChangeJournal(Path.Combine(folder,"bounded-journal.sqlite")))
    {
        for(int i=0;i<5;i++){bounded.TryRecord(rootA,Path.Combine(rootA,"bounded-"+i));await bounded.FlushAsync();}
        var snapshot=await bounded.SnapshotAsync(2);
        Check(snapshot.Truncated&&snapshot.Events.Count==2,"bounded journal snapshot explicitly marks unlisted events");
        Check((await bounded.SnapshotAsync()).Events.Count==5,"bounded snapshot preserves the full durable outbox");
        bounded.TryRecord(rootA,Path.Combine(rootA,"newer-bounded"));await bounded.FlushAsync();
        await bounded.ConfirmAsync(snapshot,[rootA]);
        var remaining=await bounded.SnapshotAsync();
        Check(remaining.Events.Single().Generation>snapshot.Generation,"confirmation uses the captured generation while retaining newer events beyond a bounded view");
        await Reject<ArgumentOutOfRangeException>(async()=>await bounded.SnapshotAsync(0),"journal snapshot rejects an unbounded zero page size");
    }
    await SharedDispatchChecks.Run(folder,Check);
    await PollChecks.Run(Check);
    await SupervisorChecks.Run(folder,Check);
    await IntegrityChecks.Run(folder,Check);
    await ReadSnapshotChecks.Run(folder,Check);
    await MediaRelocationChecks.Run(folder,Check);
    Console.WriteLine($"{checks} maintenance checks passed");
}
finally { SqliteConnection.ClearAllPools(); Directory.Delete(folder, true); }

sealed class FixtureCatalog(Func<IReadOnlyList<string>, CancellationToken, Task> scan) : ICatalogBackend
{
    public void ConfigureAccess(IReadOnlyList<string> roots, IReadOnlyList<string> exclusions) { }
    public Task ScanAsync(IReadOnlyList<string> roots, IProgress<IndexProgress>? progress, CancellationToken token) => scan(roots, token);
    public Task UpdatePathsAsync(IReadOnlyList<string> paths, IReadOnlyList<string> roots, CancellationToken token) => Task.CompletedTask;
    public Task SeedAsync(IReadOnlyList<string> seedRoots, IReadOnlyList<string> selectedRoots, CancellationToken token) => Task.CompletedTask;
    public Task<IReadOnlyList<string>> PendingMftRootsAsync(IReadOnlyList<string> roots, CancellationToken token) => Task.FromResult<IReadOnlyList<string>>([]);
}
