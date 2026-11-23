using Scout.Core;

int checks = 0;
void Check(bool ok, string label) { if (!ok) throw new Exception(label); checks++; Console.WriteLine("PASS " + label); }
async Task Reject<T>(Func<Task> operation, string label) where T : Exception
{
    try { await operation().WaitAsync(TimeSpan.FromSeconds(3)); }
    catch (T) { Check(true, label); return; }
    throw new Exception(label);
}
ResourcePolicy Policy() => new(2, 8, 1024 * 1024, 1024 * 1024, 0, "deterministic fixture");
ResourceGovernor Governor(Func<WorkBudget>? budget = null) => new(Policy, budget ?? (() => new(2, 100, 100, 100, 100, 100)));
async Task<BackendOrchestrator.Admission> Admit(Task<BackendOrchestrator.Admission> task) => await task.WaitAsync(TimeSpan.FromSeconds(3));

using (var root = new BackendOrchestrator(governor: Governor()))
{
    var text = await root.AcquireAsync(BackendWorkKind.Text, new WorkCostEstimate(MemoryBytes: 60));
    var catalog = await root.AcquireAsync(BackendWorkKind.Catalog, new WorkCostEstimate(MemoryBytes: 30));
    var discovery = root.AcquireAsync(BackendWorkKind.Discovery, new WorkCostEstimate(MemoryBytes: 30));
    var query = root.AcquireAsync(BackendWorkKind.Query, new WorkCostEstimate(MemoryBytes: 20));
    Check(!discovery.IsCompleted && !query.IsCompleted && root.Snapshot is { Active: 2, BackgroundActive: 1, Waiting: 2 }, "background concurrency and inference exclusion hold before query admission");
    text.Dispose();
    using var interactive = await Admit(query); using var discovered = await Admit(discovery);
    Check(root.Snapshot is { Active: 3, BackgroundActive: 1 } && root.Snapshot.Reservations.MemoryBytes == 80,
        "query and catalog metadata retain reserved lanes while discovery uses background quota");
    catalog.Dispose(); interactive.Dispose(); discovered.Dispose(); text.Dispose();
    Check(root.Snapshot is { Active: 0, Waiting: 0, Completed: 4 } && root.Snapshot.Reservations.MemoryBytes == 0, "idempotent scopes return every reservation once");
}
// While the user is active the work policy grants one CPU/disk slot. A catalog sweep keeps
// re-taking it; GPU text inference has its own lane and must not wait for that slot.
using (var root = new BackendOrchestrator(governor: Governor(() => new(1, 100, 100, 100, 100, 100))))
{
    using var sweep = await Admit(root.AcquireAsync(BackendWorkKind.Discovery));
    var extraction = root.AcquireAsync(BackendWorkKind.Extraction);
    var text = root.AcquireAsync(BackendWorkKind.Text);
    await Task.Delay(100);
    Check(text.IsCompleted && !extraction.IsCompleted,
        "text inference is admitted while a discovery sweep holds the only CPU/disk slot; extraction still waits for it");
    (await text).Dispose(); sweep.Dispose(); (await Admit(extraction)).Dispose();
}
using (var root = new BackendOrchestrator(governor: Governor()))
{
    var catalog = await root.AcquireAsync(BackendWorkKind.Catalog, new WorkCostEstimate(MemoryBytes: 70, ReadBytes: 70));
    var discovery = root.AcquireAsync(BackendWorkKind.Discovery, new WorkCostEstimate(MemoryBytes: 40, ReadBytes: 40));
    using var query = await root.AcquireAsync(BackendWorkKind.Query, new WorkCostEstimate(MemoryBytes: 20));
    Check(!discovery.IsCompleted && root.Snapshot.Reservations.MemoryBytes == 90,
        "different domains cannot overbook aggregate payload or read reservations");
    catalog.Dispose(); using var resumed = await Admit(discovery);
    Check(root.Snapshot.Reservations.MemoryBytes == 60, "blocked resource candidate resumes after safe release");
    await Reject<BackendResourceBudgetException>(async () => await root.AcquireAsync(BackendWorkKind.Media, new WorkCostEstimate(VramBytes: 101)), "oversized incremental task is rejected for durable retry rather than admitted");
    await Reject<ArgumentOutOfRangeException>(async () => await root.AcquireAsync(BackendWorkKind.Media, new WorkCostEstimate(MemoryBytes: -1)), "negative payload estimate rejected");
    await Reject<ArgumentOutOfRangeException>(async () => await root.AcquireAsync(BackendWorkKind.Media, new WorkCostEstimate(Milliseconds: double.NaN)), "nonfinite cost estimate rejected");
}
using (var root = new BackendOrchestrator(capacity: 1, governor: Governor()))
{
    var blocker = await root.AcquireAsync(BackendWorkKind.Text);
    var background = root.AcquireAsync(BackendWorkKind.Media);
    var interactive = root.AcquireAsync(BackendWorkKind.Query);
    await Reject<InvalidOperationException>(async () => await root.AcquireAsync(BackendWorkKind.Discovery), "full background queue remains bounded");
    await Reject<InvalidOperationException>(async () => await root.AcquireAsync(BackendWorkKind.Query), "only one reserved query queue slot is allowed");
    blocker.Dispose(); using (await Admit(interactive)) { Check(!background.IsCompleted, "reserved query overtakes background queue"); }
    using (await Admit(background)) { }
    Check(root.Snapshot.Rejected == 2, "bounded rejection accounting visible");
}
using (var root = new BackendOrchestrator(governor: Governor()))
{
    var held = await root.AcquireAsync(BackendWorkKind.Text);
    var maintained = root.AcquireAsync(BackendWorkKind.Media);
    var queries = Enumerable.Range(0, 5).Select(_ => root.AcquireAsync(BackendWorkKind.Query)).ToArray();
    held.Dispose();
    for (int i = 0; i < 3; i++) using (await Admit(queries[i])) { }
    using (await Admit(maintained)) Check(!queries[3].IsCompleted, "three-query burst cannot starve queued media work");
    for (int i = 3; i < queries.Length; i++) using (await Admit(queries[i])) { }
}
var time = new FixtureTime();
using (var root = new BackendOrchestrator(governor: Governor(), clock: time, aging: TimeSpan.FromSeconds(5)))
{
    var held = await root.AcquireAsync(BackendWorkKind.Text);
    var aged = root.AcquireAsync(BackendWorkKind.Media); time.Advance(6000);
    var query = root.AcquireAsync(BackendWorkKind.Query); held.Dispose();
    using (await Admit(aged)) Check(!query.IsCompleted, "aged background work receives a safe turn before a fresh interactive burst");
    using (await Admit(query)) { }
    Check(root.Snapshot.Domains.Single(d => d.Kind == BackendWorkKind.Media).LastQueueMilliseconds >= 6000, "domain health reports monotonic queue time");
}
using (var root = new BackendOrchestrator(governor: Governor(() => new(1, 100, 100, 100, 100))))
{
    var scan = await root.AcquireAsync(BackendWorkKind.Discovery);
    var extraction = root.AcquireAsync(BackendWorkKind.Extraction);
    using var metadata = await root.AcquireAsync(BackendWorkKind.Catalog);
    using var query = await root.AcquireAsync(BackendWorkKind.Query);
    Check(root.Snapshot is { Active: 3, BackgroundActive: 1 } && !extraction.IsCompleted,
        "long background scan cannot block metadata observations or lexical interaction lanes");
    query.Dispose(); scan.Dispose(); using (await Admit(extraction)) { }
}
WorkBudget dynamicBudget = new(0, 100, 100, 100, 100, 100);
using (var root = new BackendOrchestrator(governor: Governor(() => dynamicBudget), refresh: TimeSpan.FromMilliseconds(10)))
{
    var background = root.AcquireAsync(BackendWorkKind.Catalog);
    using (await root.AcquireAsync(BackendWorkKind.Query)) Check(!background.IsCompleted, "paused background admission preserves query lane");
    dynamicBudget = dynamicBudget with { MaxConcurrent = 1 };
    using (await Admit(background)) { }
    Check(root.Snapshot.Completed == 2, "policy refresh resumes queued work without needing an unrelated completion");
}
using (var root = new BackendOrchestrator(governor: Governor()))
{
    var active = await root.AcquireAsync(BackendWorkKind.Text);
    using var cancellation = new CancellationTokenSource();
    var abandoned = root.AcquireAsync(BackendWorkKind.Query, cancellation.Token); cancellation.Cancel();
    await Reject<OperationCanceledException>(async () => await abandoned, "queued cancellation removes only its request");
    Check(root.Snapshot is { Active: 1, Waiting: 0, Cancelled: 1 }, "cancelled queue entry holds no active reservation");
    active.Dispose();
    using var runningCancellation = new CancellationTokenSource();
    var running = await root.AcquireAsync(BackendWorkKind.Query, runningCancellation.Token);
    runningCancellation.Cancel(); running.Fail(new OperationCanceledException(runningCancellation.Token)); running.Dispose();
    Check(root.Snapshot is { Cancelled: 2, Failed: 0 }, "matching running cancellation is not a domain failure");
    await Reject<IOException>(() => root.ExecuteAsync<int>(BackendWorkKind.Text, new(), _ => throw new IOException("private query content")), "worker failure propagates through supervised execution");
    var failedDomain = root.Snapshot.Domains.Single(d => d.Kind == BackendWorkKind.Text);
    Check(root.Snapshot.Failed == 1 && failedDomain.Failed == 1 && failedDomain.LastFailureClass == nameof(IOException), "health retains exception class without private exception message");
    await Reject<OperationCanceledException>(() => root.ExecuteAsync<int>(BackendWorkKind.Text, new(), _ => throw new OperationCanceledException("unrelated deadline")), "unrelated cancellation-like error remains observable");
    Check(root.Snapshot.Failed == 2 && root.Snapshot.Cancelled == 2, "unrelated OCE cannot disguise a worker failure as user cancellation");
    Check(await root.ExecuteAsync(BackendWorkKind.Text, new(), _ => Task.FromResult(42)) == 42 && root.Snapshot.Active == 0, "domain recovers after failure without leaking ownership");
}
using (var root = new BackendOrchestrator(governor: Governor()))
{
    var active = await root.AcquireAsync(BackendWorkKind.Text);
    var queued = root.AcquireAsync(BackendWorkKind.Media);
    var drain = root.DrainAsync();
    Check(!drain.IsCompleted && root.Snapshot.Closing && root.Snapshot.Active == 1, "drain retains active ownership until safe completion");
    await Reject<OperationCanceledException>(async () => await queued, "drain cancels queued scopes without granting stale work");
    await Reject<ObjectDisposedException>(async () => await root.AcquireAsync(BackendWorkKind.Query), "closing supervisor refuses new admission");
    active.Dispose(); await drain.WaitAsync(TimeSpan.FromSeconds(3));
    Check(root.Snapshot.Active == 0 && ReferenceEquals(drain, root.DrainAsync()), "drain is asynchronous and idempotent");
}
WorkBudget? available = new(1, 100, 100, 100, 100);
using (var root = new BackendOrchestrator(governor: Governor(() => available ?? throw new IOException("budget sampler failed"))))
{
    var active = await root.AcquireAsync(BackendWorkKind.Text);
    var queued = root.AcquireAsync(BackendWorkKind.Media); available = null;
    active.Dispose();
    await Reject<InvalidOperationException>(async () => await queued, "policy failure rejects pending scopes without masking release");
    available = new(1, 100, 100, 100, 100);
    using (await root.AcquireAsync(BackendWorkKind.Query)) { }
    Check(root.Snapshot.Active == 0, "supervisor remains usable after policy source recovers");
}
var delayedGovernor = new ResourceGovernor(() => new ResourcePolicy(1, 1, 1024, 1024, 1000, "delayed fixture"), () => new(1, 100, 100, 100, 100));
using (var root = new BackendOrchestrator(capacity: 1, governor: delayedGovernor))
{
    using var cancellation = new CancellationTokenSource();
    var delayed = root.AcquireAsync(BackendWorkKind.Text, cancellation.Token);
    Check(root.Snapshot is { Active: 0, Waiting: 1 }, "resource delay is visible inside the bounded queue");
    await Reject<InvalidOperationException>(async () => await root.AcquireAsync(BackendWorkKind.Media), "delayed requests cannot bypass the queue bound");
    using (await root.AcquireAsync(BackendWorkKind.Query)) Check(!delayed.IsCompleted, "background resource delay never delays interactive admission");
    cancellation.Cancel(); await Reject<OperationCanceledException>(async () => await delayed, "resource-delayed background work remains cancellable");
}
var portableBudget = new ResourceGovernor().WorkBudget;
Check(portableBudget.MemoryBytes > 0 && portableBudget.MaxConcurrent >= 1 && portableBudget.VramBytes == long.MaxValue,
    "unknown platform uses nonzero conservative payload quota without inventing observed VRAM");
using (var root = new BackendOrchestrator(governor: Governor(() => new(2, 1000, 1000, 1000, 1000))))
{
    using var catalog = await root.AcquireAsync(BackendWorkKind.Catalog);
    using var discovery = await root.AcquireAsync(BackendWorkKind.Discovery);
    using var extraction = await root.AcquireAsync(BackendWorkKind.Extraction);
    var backgroundText = root.AcquireAsync(BackendWorkKind.Text);
    using var query = await root.AcquireAsync(BackendWorkKind.Query).WaitAsync(TimeSpan.FromSeconds(2));
    Check(root.Snapshot.Active == 4 && !backgroundText.IsCompleted,
        "interactive query is admitted even when catalog, discovery and extraction occupy three active lanes");
    query.Dispose();
    extraction.Dispose();
    using (await Admit(backgroundText)) { }
}
using (var root = new BackendOrchestrator(governor: Governor(() => new(1, 1000, 1000, 1000, 1000))))
{
    var health = new CoordinatorHealthSupervisor();
    var runtime = new SyntheticDrainRuntime();
    using var active = await root.AcquireAsync(BackendWorkKind.Text);
    await using var inference = new InferenceCoordinator(runtime, 2, supervisor: root, health: health);
    var queued = inference.TextAsync(["queued during orchestrator drain"], InferenceTextKind.Query);
    while (root.Snapshot.Waiting == 0)
        await Task.Delay(5);
    var drain = root.DrainAsync();
    await Reject<OperationCanceledException>(async () => await queued, "orchestrator drain cancels waiting inference request");
    var snap = inference.Snapshot;
    Check(snap.Cancelled == 1 && snap.Failed == 0 && snap.LastFailureClass is null,
        "orchestrator shutdown cancellation is counted as cancelled, not degraded failure");
    Check(health.Snapshot.Components.All(c => c.State == ComponentHealthState.Unobserved),
        "orchestrator drain before runtime entry does not mark inference health degraded");
    active.Dispose();
    await drain.WaitAsync(TimeSpan.FromSeconds(3));
}
await DeadlineChecks.Run(Check);
await DispatcherLifecycleChecks.Run(Check);
Console.WriteLine($"{checks} orchestration checks passed");

sealed class SyntheticDrainRuntime : IInferenceRuntime
{
    public Task<InferenceProfile> ProfileAsync(CancellationToken token) => Task.FromResult(new InferenceProfile("synthetic", 2));
    public Task<float[][]> TextAsync(string[] texts, InferenceTextKind kind, CancellationToken token) => Task.FromResult(texts.Select(_ => new float[] { 1, 0 }).ToArray());
    public Task<InferenceMediaBatch> MediaAsync(byte[] bytes, InferenceMediaKind kind, CancellationToken token) => throw new NotSupportedException();
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

sealed class FixtureTime : TimeProvider
{
    long stamp;
    public override long TimestampFrequency => 1000;
    public override long GetTimestamp() => Interlocked.Read(ref stamp);
    public void Advance(long milliseconds) => Interlocked.Add(ref stamp, milliseconds);
}
