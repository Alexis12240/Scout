using System.Threading.Channels;

namespace Scout.Core;

public interface IReconciliationPersistence
{
    DurableWorkGraph? DispatchGraph=>null;
    Task<ChangeSnapshot> CaptureChangesAsync(CancellationToken token);
    Task<ChangeSnapshot> CaptureChangesAsync(IReadOnlyList<string> roots,CancellationToken token)=>CaptureChangesAsync(token);
    Task PrepareIntegrityAsync(ChangeSnapshot snapshot,IReadOnlyList<string> roots,CancellationToken token)=>Task.CompletedTask;
    Task<IReadOnlyList<CatalogScanEvidence>> ScanEvidenceAsync(IReadOnlyList<string> roots, CancellationToken token);
    Task ConfirmChangesAsync(ChangeSnapshot snapshot, IReadOnlyList<string> completeRoots, CancellationToken token);
}

public sealed record MaintenanceResult(long Generation, IReadOnlyList<string> ConfirmedRoots,
    IReadOnlyList<string> RetainedRoots, ChangeSnapshot Remaining);
public sealed record MaintenanceCoordinatorSnapshot(int Queued, bool Active, long Completed,
    long Cancelled, long Failed, long Rejected, long ConfirmedRoots, bool Closing, string? LastFailureClass);
public sealed class MaintenanceQueueFullException() : InvalidOperationException("La cola de reconciliación está llena; los cambios permanecen en el diario.");

/// <summary>
/// Owns the journal-to-catalog reconciliation boundary. A request captures durable
/// changes before its scan, then acknowledges only fresh complete scan receipts.
/// Catalog and journal remain separate stores: a crash between their commits replays
/// the outbox, never assumes an atomic cross-store transaction. The catalog owner must
/// invoke this operation inside its serialized scan lane and scope cancellation.
/// </summary>
public sealed class MaintenanceCoordinator : IAsyncDisposable
{
    readonly object gate = new();
    readonly IReconciliationPersistence persistence;
    readonly Channel<Request> requests;
    readonly CancellationTokenSource lifetime = new();
    readonly Task worker;
    bool active, closing;
    int queued;
    long completed, cancelled, failed, rejected, confirmedRoots;
    string? lastFailure;
    Task? drain;

    public MaintenanceCoordinator(IndexStore catalog, ChangeJournal journal, int capacity = 8)
        : this(new StorePersistence(catalog, journal), capacity) { }

    public MaintenanceCoordinator(IReconciliationPersistence persistence, int capacity = 8)
    {
        ArgumentNullException.ThrowIfNull(persistence);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        this.persistence = persistence;
        requests = Channel.CreateBounded<Request>(new BoundedChannelOptions(capacity)
        { SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait, AllowSynchronousContinuations = false });
        worker = Task.Run(ConsumeAsync);
    }

    public MaintenanceCoordinatorSnapshot Snapshot
    {
        get { lock (gate) return new(queued, active, completed, cancelled, failed, rejected, confirmedRoots, closing, lastFailure); }
    }

    public Task<MaintenanceResult> ReconcileAsync(IEnumerable<string> roots,
        Func<CancellationToken, Task> scan, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(roots); ArgumentNullException.ThrowIfNull(scan);
        token.ThrowIfCancellationRequested();
        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(root);
            selected.Add(Path.GetFullPath(root));
            if (selected.Count > 256) throw new ArgumentOutOfRangeException(nameof(roots), "Demasiadas raíces en una reconciliación.");
        }
        var request = new Request(selected.ToArray(), scan, token);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closing, this);
            if (!requests.Writer.TryWrite(request))
            { rejected++; throw new MaintenanceQueueFullException(); }
            queued++;
        }
        return request.Completion.Task;
    }

    async Task ConsumeAsync()
    {
        await foreach (var request in requests.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            lock (gate) { queued--; active = true; }
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(request.Token, lifetime.Token);
            var token = linked.Token;
            try
            {
                token.ThrowIfCancellationRequested();
                string dispatchSource="journal-maintenance/"+Guid.NewGuid().ToString("N");
                ChangeSnapshot changes;IReadOnlyList<CatalogScanEvidence> before;
                using(var capture=await EnterStageAsync(dispatchSource,"maintenance.capture",token).ConfigureAwait(false))
                {
                    changes=await persistence.CaptureChangesAsync(request.Roots,token).ConfigureAwait(false);
                    before=await persistence.ScanEvidenceAsync(request.Roots,token).ConfigureAwait(false);
                }
                token.ThrowIfCancellationRequested();
                await persistence.PrepareIntegrityAsync(changes,request.Roots,token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                await request.Scan(token).ConfigureAwait(false);
                // A scan that swallowed cancellation cannot authorize confirmation.
                token.ThrowIfCancellationRequested();
                using var confirmation=await EnterStageAsync(dispatchSource,"maintenance.confirm",token).ConfigureAwait(false);
                var after = await persistence.ScanEvidenceAsync(request.Roots, token).ConfigureAwait(false);
                var previous = before.ToDictionary(e => e.Root, e => e.RunId, StringComparer.OrdinalIgnoreCase);
                var selected = new HashSet<string>(request.Roots, StringComparer.OrdinalIgnoreCase);
                var confirmed = after.Where(e => selected.Contains(e.Root) && e.State == "complete" && e.Errors == 0
                    && e.RunId.Length > 0 && (!previous.TryGetValue(e.Root, out var earlier) || earlier != e.RunId))
                    .Select(e => e.Root).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                var retained = request.Roots.Except(confirmed, StringComparer.OrdinalIgnoreCase).ToArray();
                token.ThrowIfCancellationRequested();
                if (confirmed.Length > 0)
                {
                    await persistence.ConfirmChangesAsync(changes, confirmed, token).ConfigureAwait(false);
                    lock (gate) confirmedRoots += confirmed.Length;
                }
                // Confirmation may already be committed at this point. A crash or a
                // cancellation during this final read is harmless: the next attempt
                // observes the committed journal cursor and remaining newer events.
                var remaining = await persistence.CaptureChangesAsync(token).ConfigureAwait(false);
                var result = new MaintenanceResult(changes.Generation,
                    Array.AsReadOnly(confirmed), Array.AsReadOnly(retained), remaining);
                lock (gate) completed++;
                request.Completion.TrySetResult(result);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                lock (gate) cancelled++;
                request.Completion.TrySetCanceled(token);
            }
            catch (Exception error)
            {
                lock (gate) { failed++; lastFailure = error.GetType().Name; }
                request.Completion.TrySetException(error);
            }
            finally { lock (gate) active = false; }
        }
    }

    async Task<DomainWorkTurn?> EnterStageAsync(string source,string stage,CancellationToken token)
    {
        var graph=persistence.DispatchGraph;
        return graph is null?null:await DomainWorkTurn.EnterAsync(graph,WorkDispatchRoute.Maintenance,source,stage,token).ConfigureAwait(false);
    }

    public Task DrainAsync()
    {
        Task result;
        lock (gate)
        {
            if (drain is not null) return drain;
            closing = true; requests.Writer.TryComplete(); result = drain = worker;
        }
        // Backend registrations may reenter this owner; cancellation is outside gate.
        try { lifetime.Cancel(); }
        catch (AggregateException error) { lock (gate) { failed++; lastFailure = error.GetType().Name; } }
        return result;
    }

    public async ValueTask DisposeAsync() => await DrainAsync().ConfigureAwait(false);

    sealed record Request(string[] Roots, Func<CancellationToken, Task> Scan, CancellationToken Token)
    {
        public TaskCompletionSource<MaintenanceResult> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    sealed class StorePersistence(IndexStore catalog, ChangeJournal journal) : IReconciliationPersistence
    {
        public DurableWorkGraph DispatchGraph {get;}=new(catalog.WorkGraphPath);
        public Task PrepareIntegrityAsync(ChangeSnapshot snapshot,IReadOnlyList<string> roots,CancellationToken token)=>catalog.PrepareGapRecoveryAsync(snapshot,roots,token);
        public Task<ChangeSnapshot> CaptureChangesAsync(CancellationToken token)=>CaptureAsync(null,token);
        public Task<ChangeSnapshot> CaptureChangesAsync(IReadOnlyList<string> roots,CancellationToken token)=>CaptureAsync(roots,token);
        async Task<ChangeSnapshot> CaptureAsync(IReadOnlyList<string>? roots,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            // Snapshot flush is physical journal ownership, so do not detach it with
            // WaitAsync on cancellation; drain awaits the real operation's completion.
            var result = await journal.SnapshotAsync(512,roots).ConfigureAwait(false);
            token.ThrowIfCancellationRequested(); return result;
        }
        public Task<IReadOnlyList<CatalogScanEvidence>> ScanEvidenceAsync(IReadOnlyList<string> roots, CancellationToken token)
            => catalog.ReconciliationEvidenceAsync(roots, token);
        public Task ConfirmChangesAsync(ChangeSnapshot snapshot, IReadOnlyList<string> completeRoots, CancellationToken token)
            => journal.ConfirmAsync(snapshot, completeRoots, token);
    }
}
