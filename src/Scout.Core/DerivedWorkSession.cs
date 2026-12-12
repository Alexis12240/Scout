namespace Scout.Core;

/// <summary>Owns durable admission for a media document. Page/time checkpoints stay
/// in their native store; a receipt follows their idempotent publication.</summary>
public sealed class DerivedWorkSession : IAsyncDisposable
{
    const int MaxTransientBusyFailures = 10;
    readonly DurableWorkGraph graph;
    readonly Func<bool> current;
    readonly string publication;
    readonly object gate = new();
    readonly CancellationTokenSource cancellation;
    readonly ITimer heartbeat;
    WorkLease? active;
    Exception? failure;
    int transientBusyFailures;
    bool disposed;
    long renewed = System.Diagnostics.Stopwatch.GetTimestamp();
    DerivedWorkSession(DurableWorkGraph graph, Func<bool> current, string publication, WorkLease active,
        CancellationToken token, TimeProvider clock)
    {
        this.graph = graph; this.current = current; this.publication = publication; this.active = active;
        cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        heartbeat = clock.CreateTimer(Renew, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        heartbeat.Change(TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(20));
    }
    public CancellationToken Token => cancellation.Token;
    public string? FailureKind { get { lock (gate) return failure?.GetType().Name; } }
    void ThrowIfFailed()
    {
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
    void Renew(object? state)
    {
        bool cancel = false;
        lock (gate)
        {
            if (disposed || active is null || failure is not null) return;
            try
            {
                graph.Checkpoint(active, 0);
                renewed = System.Diagnostics.Stopwatch.GetTimestamp();
                transientBusyFailures = 0;
            }
            catch (Exception error) when (DurableWorkGraph.IsTransientBusy(error) && transientBusyFailures + 1 < MaxTransientBusyFailures)
            {
                transientBusyFailures++;
            }
            catch (Exception error) { failure = error; cancel = true; }
        }
        // Token callbacks may reenter the coordinator. Never run them under the
        // lease gate, and retain a failure instead of throwing on a timer thread.
        if (cancel)
            try { cancellation.Cancel(); }
            catch (AggregateException) { /* The lease failure is the authoritative cause. */ }
    }
    public static string Prepare(IndexStore source, IndexedDocument document, string profile, int priority = 10, DurableWorkGraph? graph = null)
    {
        graph ??= source.WorkGraph;
        string group = Prepare(graph, document, profile, priority);
        // Called only for absent/outdated materialization, including recovery after a
        // sidecar loss. Do not touch a live lease or change its source identity.
        graph.InvalidateMaterialization(group + "/media");
        return group;
    }
    static string Prepare(DurableWorkGraph graph, IndexedDocument document, string profile, int priority)
    {
        string group = DurableWorkGraph.Source(document, profile);
        graph.RegisterPlan(group, document, profile,
        [
            ("observe", [], new("media.observe", priority + 10, new(MemoryBytes: 4096))),
            ("verify", [group + "/observe"], new("media.verify", priority + 10, new(MemoryBytes: 128 * 1024, ReadBytes: Math.Min(document.Bytes, 65536)))),
            ("media", [group + "/verify"], new("media.unit", priority + 10, new(MemoryBytes: 32 * 1024 * 1024, ReadBytes: 65536))),
            ("publish", [group + "/media"], new("media.publish", priority + 100, new(MemoryBytes: 4096, WriteBytes: 65536)))
        ]);
        return group;
    }
    public static async Task<DerivedWorkSession?> BeginAsync(IndexStore source, IndexedDocument document, string profile, CancellationToken token, int priority = 10, DurableWorkGraph? graph = null, TimeProvider? clock = null)
    {
        token.ThrowIfCancellationRequested();
        graph ??= source.WorkGraph;
        string group = Prepare(graph, document, profile, priority);
        string observed = group + "/observe", verified = group + "/verify", derived = group + "/media", publication = group + "/publish";
        bool Current() => source.IsMediaCurrent(document);
        foreach (string stage in new[] { observed, verified })
        {
            if (graph.Completed(stage)) continue;
            token.ThrowIfCancellationRequested();
            var claim = graph.ClaimScheduled(stage, ResourceGovernor.Process.WorkBudget, token); if (claim is null) return null;
            try
            {
                if (stage == verified)
                {
                    var execution = System.Diagnostics.Stopwatch.StartNew();
                    var proof = await source.EnsureContentAsync(document, "local-user", token).ConfigureAwait(false);
                    if (proof.State == "revision_changed") graph.Complete(claim, "source-revision-changed", () => false);
                    if (proof.State is "access_denied" or "unavailable")
                    { graph.Yield(claim, "source-proof-" + proof.State); return null; }
                    // Large media can need more hash quanta. Preserve that explicit
                    // fallback receipt instead of pretending it is a strong content hash.
                    graph.Complete(claim, proof.ContentId ?? "content-proof-" + proof.State, Current);
                    graph.RecordCost("media.verify", new(execution.Elapsed.TotalMilliseconds));
                }
                else graph.Complete(claim, "metadata-current", Current);
            }
            catch { try { graph.Yield(claim, "source-verification-interrupted"); } catch (SemanticSourceChangedException) { } throw; }
        }
        // Caller has established that the sidecar is missing/outdated. A receipt
        // cannot substitute for materialized output after external data loss.
        graph.InvalidateMaterialization(derived);
        var lease = graph.ClaimScheduled(derived, ResourceGovernor.Process.WorkBudget, token); return lease is null ? null : new(graph, Current, publication, lease, token, clock ?? TimeProvider.System);
    }
    public void Checkpoint()
    {
        lock (gate)
        {
            ThrowIfFailed();
            if (active is not null && System.Diagnostics.Stopwatch.GetElapsedTime(renewed) > TimeSpan.FromSeconds(20))
            { graph.Checkpoint(active, 0); renewed = System.Diagnostics.Stopwatch.GetTimestamp(); }
        }
    }
    public void Complete()
    {
        lock (gate)
        {
            ThrowIfFailed();
            if (active is null) return;
            graph.Complete(active, "media-sidecar-committed", current); active = null;
            if (graph.ClaimScheduled(publication, ResourceGovernor.Process.WorkBudget) is { } lease)
                graph.Complete(lease, "media-publication-reconciled", current);
        }
    }
    public static void ReconcilePublished(IndexStore source, IndexedDocument document, string profile, DurableWorkGraph? graph = null)
    {
        graph ??= source.WorkGraph; string group = DurableWorkGraph.Source(document, profile);
        graph.Bind(group, document, profile);
        bool Current() => source.IsMediaCurrent(document);
        if (!Current()) return;
        var budget = ResourceGovernor.Process.WorkBudget;
        foreach (string stage in new[] { group + "/observe", group + "/verify" })
        {
            if (graph.Completed(stage)) continue;
            var claim = graph.ClaimScheduled(stage, budget);
            if (claim is null) return;
            try { graph.Complete(claim, "reconciled-published", Current); }
            catch { try { graph.Yield(claim, "recovery-interrupted", TimeSpan.Zero); } catch (SemanticSourceChangedException) { } throw; }
        }
        graph.RecoverMaterialization(group,"media",true,Current,budget);
    }
    public async ValueTask DisposeAsync()
    {
        lock (gate) { if (disposed) return; disposed = true; }
        // Drain callbacks before yielding the lease or disposing its linked token.
        // A slow source hash/native request can no longer outlive lease renewal.
        await heartbeat.DisposeAsync().ConfigureAwait(false);
        try
        {
            lock (gate)
            {
                if (active is not null)
                {
                    try { graph.Yield(active, "resume-page-or-time-checkpoint", TimeSpan.Zero); }
                    catch (SemanticSourceChangedException) { }
                    active = null;
                }
            }
        }
        finally { cancellation.Dispose(); }
    }
}
