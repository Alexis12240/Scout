using Scout.Core;

int checks = 0;
void Check(bool value, string name) { if (!value) throw new Exception(name); checks++; Console.WriteLine("PASS " + name); }
async Task Reject<T>(Task task, string name) where T : Exception
{ try { await task.WaitAsync(TimeSpan.FromSeconds(10)); throw new Exception("Expected " + typeof(T).Name + ": " + name); } catch (T) { Check(true, name); } }
string rootA = Path.GetFullPath("catalog-A"), rootB = Path.GetFullPath("catalog-B");
TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

await CatalogProgressChecks.RunAsync(Check);
if(args.Contains("--progress-only")){Console.WriteLine($"Catalog progress checks passed: {checks}");return;}

// Metadata must publish while discovery is blocked in extraction; bounded queue
// rejection must preserve an explicit retry signal rather than silently dropping.
{
    var entered = Signal(); var release = Signal();
    var backend = new Fake { Scan = async (_, _, _) => { entered.TrySetResult(); await release.Task; } };
    await using var catalog = new CatalogCoordinator(backend, capacity: 1);
    var scan = catalog.ScanAsync([rootA], null);
    await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
    var queued = catalog.ScanAsync([rootA], null);
    await Reject<CatalogQueueFullException>(catalog.ScanAsync([rootA], null), "discovery queue rejects overflow explicitly");
    await catalog.UpdatePathsAsync([Path.Combine(rootA, "a.txt")], [rootA]).WaitAsync(TimeSpan.FromSeconds(10));
    Check(backend.Updates == 1 && !scan.IsCompleted, "metadata lane progresses during long scan");
    Check(catalog.Snapshot.Active == 1 && catalog.Snapshot.Queued == 1 && catalog.Snapshot.Rejected == 1, "snapshot accounts active queued rejected work");
    release.SetResult(); await Task.WhenAll(scan, queued);
    Check(catalog.Snapshot.Completed == 3, "completion counts actual successful operations");
}

// A root change invalidates old work, and does not reuse the mutable store before
// a cancellation-insensitive read physically returns.
{
    var entered = Signal(); var release = Signal(); var metadataEntered = Signal();
    var backend = new Fake
    {
        Scan = async (_, _, _) => { entered.TrySetResult(); await release.Task; },
        Update = (_, _, _) => { metadataEntered.TrySetResult(); return Task.CompletedTask; }
    };
    await using var catalog = new CatalogCoordinator(backend);
    long first = catalog.ConfigureRoots([rootA]);
    var scan = catalog.ScanAsync([rootA], null);
    await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
    var update = catalog.UpdatePathsAsync([Path.Combine(rootB, "b.txt")], [rootB]);
    Check(!catalog.IsScopeCurrent(first), "root change invalidates old generation");
    Check(!metadataEntered.Task.IsCompleted, "new root waits for old physical drain across lanes");
    release.SetResult();
    await Reject<OperationCanceledException>(scan, "superseded scan cannot publish success");
    await update.WaitAsync(TimeSpan.FromSeconds(10));
    Check(metadataEntered.Task.IsCompleted, "new root starts after predecessor drain");
    long second = catalog.Snapshot.Generation;
    catalog.ConfigureRoots([rootA]);
    Check(!catalog.IsScopeCurrent(first) && !catalog.IsScopeCurrent(second), "A B A never revives a retired generation");
}

// Captured caller inputs cannot be altered after admission.
{
    var entered = Signal(); var release = Signal();
    var backend = new Fake { Scan = async (_, _, _) => { entered.TrySetResult(); await release.Task; } };
    await using var catalog = new CatalogCoordinator(backend);
    var paths = new[] { Path.Combine(rootA, "original.txt") }; var roots = new[] { rootA };
    var scan = catalog.ScanAsync(roots, null); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
    roots[0] = rootB;
    Check(backend.LastScanRoots!.SequenceEqual([rootA]), "scan roots are captured before asynchronous execution");
    await catalog.UpdatePathsAsync(paths, [rootA]);
    paths[0] = Path.Combine(rootB, "changed.txt");
    Check(backend.LastPaths!.Single().EndsWith("original.txt"), "metadata paths are captured");
    release.SetResult(); await scan;
}

// Cancellation is scoped; internal timeouts do not masquerade as user cancellation.
{
    var entered = Signal();
    var backend = new Fake { Scan = async (_, _, token) => { entered.TrySetResult(); await Task.Delay(Timeout.Infinite, token); } };
    await using var catalog = new CatalogCoordinator(backend);
    using var cancel = new CancellationTokenSource();
    var scan = catalog.ScanAsync([rootA], null, cancel.Token); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
    cancel.Cancel(); await Reject<OperationCanceledException>(scan, "caller cancellation releases only its operation");
    backend.Scan = (_, _, _) => throw new OperationCanceledException("private path and timeout message");
    await Reject<OperationCanceledException>(catalog.ScanAsync([rootA], null), "backend timeout propagates");
    Check(catalog.Snapshot.Cancelled == 1 && catalog.Snapshot.Failed == 1, "unrelated OCE is tracked as failure");
    Check(catalog.Snapshot.LastFailure == nameof(OperationCanceledException), "health stores failure class without message content");
    await catalog.UpdatePathsAsync([], [rootA]);
    Check(catalog.Snapshot.Completed == 1, "domain survives failed scan");
}

// Closure waits for non-cooperative work; queued work is cancelled and admission closes.
{
    var entered = Signal(); var release = Signal();
    var backend = new Fake { Scan = async (_, _, _) => { entered.TrySetResult(); await release.Task; } };
    var catalog = new CatalogCoordinator(backend);
    var scan = catalog.ScanAsync([rootA], null); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
    var queued = catalog.ScanAsync([rootA], null);
    var drain = catalog.DrainAsync();
    Check(!drain.IsCompleted && catalog.Snapshot.Closing, "drain retains active owner until physical return");
    try { _ = catalog.ScanAsync([rootA], null); throw new Exception("Expected disposed"); } catch (ObjectDisposedException) { Check(true, "closing rejects new work"); }
    release.SetResult();
    await Reject<OperationCanceledException>(scan, "drain cancels active response");
    await Reject<OperationCanceledException>(queued, "drain cancels queued work without execution");
    await drain.WaitAsync(TimeSpan.FromSeconds(10));
    Check(backend.Scans == 1 && catalog.Snapshot.Active == 0 && catalog.Snapshot.Queued == 0, "drain empties both lanes and does not invoke cancelled request");
    await catalog.DisposeAsync();
}

// MFT selection is owned by the domain, and seed-root subset cannot replace access scope.
{
    var clock = new Clock(); var backend = new Fake();
    await using var catalog = new CatalogCoordinator(backend, clock: clock, discoveryDelay: () => 0);
    Check(await catalog.ContinueMftAsync([rootA, rootB]), "continuation admits eligible root");
    Check(backend.LastSeedRoots!.Count == 1 && backend.LastSelectedRoots!.Count == 2, "MFT subset preserves all selected access roots");
    string first = backend.LastSeedRoots[0];
    Check(!await catalog.ContinueMftAsync([rootA, rootB]) && backend.Seeds == 1, "continuation throttles redundant polling");
    clock.Advance(TimeSpan.FromSeconds(4));
    Check(await catalog.ContinueMftAsync([rootA, rootB]) && backend.LastSeedRoots![0] != first, "continuation rotates fairly across pending roots");
    backend.Pending = (_, _) => Task.FromResult<IReadOnlyList<string>>([Path.GetFullPath("outside")]);
    clock.Advance(TimeSpan.FromSeconds(4));
    Check(!await catalog.ContinueMftAsync([rootA, rootB]) && backend.Seeds == 2, "provider cannot seed outside captured roots");
}
{
    var backend = new Fake();
    await using var catalog = new CatalogCoordinator(backend, discoveryDelay: () => 150);
    Check(!await catalog.ContinueMftAsync([rootA]) && backend.Seeds == 0, "resource pressure defers native continuation");
    try { _ = catalog.UpdatePathsAsync(Enumerable.Range(0, 4097).Select(i => Path.Combine(rootA, i.ToString())), [rootA]); throw new Exception("Expected bounded payload"); }
    catch (ArgumentOutOfRangeException) { Check(true, "mailbox payload has a finite path limit"); }
}

// Exclusion-only edits retire the old generation and apply policy before any new
// metadata operation can run; old scans cannot restore the prior mutable policy.
{
    var entered = Signal(); var release = Signal();
    var backend = new Fake { Scan = async (_, _, _) => { entered.TrySetResult(); await release.Task; } };
    await using var catalog = new CatalogCoordinator(backend);
    var scan = catalog.ScanAsync([rootA], null); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
    long previous = catalog.Snapshot.Generation;
    var configuration = catalog.ConfigureAccessAsync([rootA], [Path.Combine(rootA, "excluded")]);
    var update = catalog.UpdatePathsAsync([Path.Combine(rootA, "allowed")], [rootA]);
    Check(!catalog.IsScopeCurrent(previous), "exclusion-only edit invalidates previous scope");
    Check(!configuration.IsCompleted && backend.Updates == 0, "policy changes and new metadata wait for old scope");
    release.SetResult(); await Reject<OperationCanceledException>(scan, "old extraction retires before changed policy");
    await Task.WhenAll(configuration, update).WaitAsync(TimeSpan.FromSeconds(10));
    Check(backend.LastExclusions!.Single().EndsWith("excluded"), "new exclusion policy reaches backend");
}

// Explicit configuration owns root authority; stale timers cannot revert it while
// or after a preference operation is awaiting its predecessor's physical drain.
{
    var entered = Signal(); var release = Signal();
    var backend = new Fake { Scan = async (_, _, _) => { entered.TrySetResult(); await release.Task; } };
    await using var catalog = new CatalogCoordinator(backend);
    var scan = catalog.ScanAsync([rootA], null); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
    var configuration = catalog.ConfigureAccessAsync([rootB], []);
    long selected = catalog.Snapshot.Generation;
    try { _ = catalog.UpdatePathsAsync([], [rootA]); throw new Exception("Expected stale scope"); }
    catch (CatalogScopeChangedException) { Check(true, "stale timer cannot revert explicit policy during drain"); }
    Check(catalog.IsScopeCurrent(selected), "stale rejected timer leaves generation intact");
    release.SetResult(); await Reject<OperationCanceledException>(scan, "explicit policy supersedes preceding scan");
    await configuration;
    try { _ = catalog.ScanAsync([rootA], null); throw new Exception("Expected stale scope"); }
    catch (CatalogScopeChangedException) { Check(true, "stale scan cannot revert committed explicit policy"); }
    await catalog.UpdatePathsAsync([], [rootB]);
    Check(backend.LastConfiguredRoots!.SequenceEqual([rootB]), "new-scope request observes configured roots");
    await catalog.ConfigureAccessAsync([rootA], []);
    await catalog.UpdatePathsAsync([], [rootA]);
    Check(backend.LastConfiguredRoots!.SequenceEqual([rootA]), "explicit rollback restores prior root authority");
}

// Real SQLite/Win32-fallback metadata integration; this does not certify NTFS on Linux.
{
    string temporary = Path.Combine(Path.GetTempPath(), "scout-catalog-check-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(temporary);
    try
    {
        string firstRoot = Path.Combine(temporary, "first"), secondRoot = Path.Combine(temporary, "second");
        Directory.CreateDirectory(firstRoot); Directory.CreateDirectory(secondRoot);
        string firstFile = Path.Combine(firstRoot, "first.txt"), secondFile = Path.Combine(secondRoot, "second.txt");
        File.WriteAllText(firstFile, "alpha"); File.WriteAllText(secondFile, "beta");
        var store = new IndexStore(Path.Combine(temporary, "catalog.sqlite"));
        await using var catalog = new CatalogCoordinator(store);
        await catalog.ConfigureAccessAsync([firstRoot, secondRoot], []);
        await catalog.UpdatePathsAsync([firstFile, secondFile], [firstRoot, secondRoot]);
        Check(store.Count() == 2, "production adapter publishes metadata in real SQLite catalog");
        Check(store.CanAccessPath(firstFile) && store.CanAccessPath(secondFile), "production adapter retains both root access policies");
        await catalog.ConfigureAccessAsync([firstRoot, secondRoot], [secondRoot]);
        Check(store.CanAccessPath(firstFile) && !store.CanAccessPath(secondFile), "coordinated explicit exclusions govern catalog retrieval");
        Check(store.Count() == 2, "configuration does not delete saved catalog records");
    }
    finally
    {
        await CrossDomainDispatcher.ForGraph(new DurableWorkGraph(Path.Combine(temporary, "catalog.sqlite"))).DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(temporary, true);
    }
}

// Native-provider retry/poll ownership shares the bounded metadata lane and
// keeps fallback alive without requiring a real NTFS volume in this fixture.
{
    string temporary = Path.Combine(Path.GetTempPath(), "scout-catalog-native-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(temporary);
    try
    {
        int opens = 0;
        var pump = new NtfsChangePump(_ => { Interlocked.Increment(ref opens); return (null, "fixture fallback"); });
        var entered = Signal(); var release = Signal();
        var backend = new Fake { Scan = async (_, _, _) => { entered.TrySetResult(); await release.Task; } };
        await using var journal = new ChangeJournal(Path.Combine(temporary, "journal.sqlite"));
        await using var catalog = new CatalogCoordinator(backend, nativeChanges: pump);
        var scan = catalog.ScanAsync([rootA], null); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await catalog.PollChangesAsync([rootA], journal).WaitAsync(TimeSpan.FromSeconds(10));
        Check(opens == 1 && !scan.IsCompleted, "native polling does not wait for long discovery extraction");
        Check(catalog.NativeReport.Contains("fallback"), "native provider failure retains observable fallback");
        await catalog.PollChangesAsync([rootA], journal);
        Check(opens == 1, "native unavailable provider retains bounded retry schedule");
        await catalog.RetryNativeAsync([rootA]);
        await catalog.PollChangesAsync([rootA], journal);
        Check(opens == 2, "explicit authorization retry goes through catalog owner");
        release.SetResult(); await scan;
    }
    finally
    {
        await CrossDomainDispatcher.ForGraph(new DurableWorkGraph(Path.Combine(temporary, "catalog.sqlite"))).DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(temporary, true);
    }
}

// Hash continuation belongs to the catalog generation, including its physical
// drain; a settings change cannot leave an old-scope reader behind.
{
    var entered=Signal();var release=Signal();
    var backend=new Fake{Hash=async _=>{entered.TrySetResult();await release.Task;return true;}};
    await using var catalog=new CatalogCoordinator(backend);
    await catalog.ConfigureAccessAsync([rootA],[]);
    var hash=catalog.ContinueContentHashAsync([rootA]);
    await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
    await catalog.UpdatePathsAsync([], [rootA]);
    Check(!hash.IsCompleted&&backend.Updates==1,"hash continuation preserves independent catalog metadata lane");
    var configure=catalog.ConfigureAccessAsync([rootB],[]);
    Check(!configure.IsCompleted&&backend.LastConfiguredRoots!.SequenceEqual([rootA]),"folder changes wait for physical hash reader drain");
    release.SetResult();await Reject<OperationCanceledException>(hash,"retired hash scope cannot publish success");
    await configure.WaitAsync(TimeSpan.FromSeconds(10));
    Check(backend.LastConfiguredRoots!.SequenceEqual([rootB]),"new hash access policy applies only after old reader exits");
}

await CatalogImprovementsChecks.RunAsync(Check);
await StorageCompactionChecks.RunAsync(Check);
await CompactionBudgetChecks.RunAsync(Check);
await AccessPublicationChecks.RunAsync(Check);
await SubtreeEntriesChecks.RunAsync(Check);
await DomainMigrationChecks.RunAsync(Check);

Console.WriteLine($"Catalog checks passed: {checks}");

sealed class Clock : TimeProvider
{
    DateTimeOffset current = DateTimeOffset.Parse("2026-10-23T00:00:00Z");
    public override DateTimeOffset GetUtcNow() => current;
    public void Advance(TimeSpan value) => current += value;
}
sealed class Fake : ICatalogBackend
{
    public Func<CancellationToken,Task<bool>> Extraction = _=>Task.FromResult(false);
    public Task<bool> ContinueExtractionAsync(CancellationToken token)=>Extraction(token);
    public Func<IReadOnlyList<string>,CancellationToken,Task<IReadOnlyList<CatalogPathReceipt>>> Verified = (_,_)=>Task.FromResult<IReadOnlyList<CatalogPathReceipt>>([]);
    public Task<IReadOnlyList<CatalogPathReceipt>> UpdateVerifiedPathsAsync(IReadOnlyList<string> paths,IReadOnlyList<string> roots,CancellationToken token,IReadOnlySet<string>? contentChanges=null)=>Verified(paths,token);
    public Func<CancellationToken,Task<bool>> Hash = _=>Task.FromResult(false);
    public Task<bool> ContinueContentHashAsync(CancellationToken token)=>Hash(token);
    public Func<IReadOnlyList<string>, IProgress<IndexProgress>?, CancellationToken, Task> Scan = (_, _, _) => Task.CompletedTask;
    public Func<IReadOnlyList<string>, IReadOnlyList<string>, CancellationToken, Task> Update = (_, _, _) => Task.CompletedTask;
    public Func<IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<string>>> Pending = (roots, _) => Task.FromResult(roots);
    public int Scans, Updates, Seeds;
    public void ConfigureAccess(IReadOnlyList<string> roots, IReadOnlyList<string> exclusions) { LastConfiguredRoots = roots; LastExclusions = exclusions; }
    public IReadOnlyList<string>? LastConfiguredRoots, LastExclusions;
    public IReadOnlyList<string>? LastScanRoots, LastPaths, LastSeedRoots, LastSelectedRoots;
    public Task ScanAsync(IReadOnlyList<string> roots, IProgress<IndexProgress>? progress, CancellationToken token)
    { Scans++; LastScanRoots = roots; return Scan(roots, progress, token); }
    public Task UpdatePathsAsync(IReadOnlyList<string> paths, IReadOnlyList<string> roots, CancellationToken token)
    { Updates++; LastPaths = paths; return Update(paths, roots, token); }
    public Task SeedAsync(IReadOnlyList<string> seedRoots, IReadOnlyList<string> selectedRoots, CancellationToken token)
    { Seeds++; LastSeedRoots = seedRoots; LastSelectedRoots = selectedRoots; return Task.CompletedTask; }
    public Task<IReadOnlyList<string>> PendingMftRootsAsync(IReadOnlyList<string> roots, CancellationToken token) => Pending(roots, token);
}
