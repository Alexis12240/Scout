namespace Scout.Core;

public enum BackendWorkKind { Query, Text, Media, Catalog, Discovery, Extraction }
public sealed record BackendDomainSnapshot(BackendWorkKind Kind, int Active, int Waiting, long Completed,
    long Cancelled, long Failed, long Rejected, double LastQueueMilliseconds, double LastRunMilliseconds,
    string? LastFailureClass);
/// <summary>Completed preserves the legacy count of released scopes; Failed and active cancellations are subsets, not additional completions.</summary>
public sealed record BackendAdmissionSnapshot(int Active, int Waiting, long Completed, long Cancelled)
{
    public int BackgroundActive { get; init; }
    public long Failed { get; init; }
    public long Rejected { get; init; }
    public bool Closing { get; init; }
    public WorkCostEstimate Reservations { get; init; } = new();
    public IReadOnlyList<BackendDomainSnapshot> Domains { get; init; } = [];
}
public sealed class BackendResourceBudgetException : InvalidOperationException
{
    public BackendResourceBudgetException() : base("El trabajo excede el presupuesto incremental actual; permanece pendiente hasta que cambie la política o se reduzca el lote.") { }
}

/// <summary>Live process admission for inference and catalog domains. Durable ownership
/// remains in the work graph. Reservations represent additional task payloads, never
/// resident model allocations. Queries have a reserved admission lane and queue slot;
/// metadata observations keep a separate lane from a long scan; inference stays exclusive
/// and expensive background work ages across safe unit boundaries.</summary>
public sealed class BackendOrchestrator : IDisposable
{
    public static BackendOrchestrator Process { get; } = new();
    readonly object gate = new();
    readonly LinkedList<Pending> waiting = [];
    readonly Dictionary<BackendWorkKind, Domain> domains = Enum.GetValues<BackendWorkKind>().ToDictionary(kind => kind, _ => new Domain());
    readonly int capacity;
    readonly ResourceGovernor governor;
    readonly TimeProvider clock;
    readonly TimeSpan aging, refresh;
    readonly ITimer timer;
    readonly TaskCompletionSource drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    int active, background, workSlots, inference, catalog, discovery, extraction, interactiveBurst;
    long completed, cancelled, failed, rejected;
    bool closing;
    WorkCostEstimate reservations = new();

    sealed class Domain
    {
        internal int Active, Waiting;
        internal long Completed, Cancelled, Failed, Rejected;
        internal double QueueMilliseconds, RunMilliseconds;
        internal string? FailureClass;
    }
    internal sealed class Pending(BackendWorkKind kind, WorkCostEstimate estimate, CancellationToken token, long queued, int delay)
    {
        internal readonly BackendWorkKind Kind = kind;
        internal readonly WorkCostEstimate Estimate = estimate;
        internal readonly CancellationToken Token = token;
        internal readonly long Queued = queued;
        internal readonly int DelayMilliseconds = delay;
        internal readonly TaskCompletionSource<Admission> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal LinkedListNode<Pending>? Node;
    }

    public BackendOrchestrator(int capacity = 256, ResourceGovernor? governor = null, TimeProvider? clock = null,
        TimeSpan? aging = null, TimeSpan? refresh = null)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        this.capacity = capacity; this.governor = governor ?? ResourceGovernor.Process; this.clock = clock ?? TimeProvider.System;
        this.aging = aging ?? TimeSpan.FromSeconds(5); this.refresh = refresh ?? TimeSpan.FromMilliseconds(250);
        if (this.aging <= TimeSpan.Zero || this.refresh < TimeSpan.FromMilliseconds(10)) throw new ArgumentOutOfRangeException(nameof(aging));
        timer = this.clock.CreateTimer(_ => Refresh(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public BackendAdmissionSnapshot Snapshot
    {
        get
        {
            lock (gate) return new(active, waiting.Count, completed, cancelled)
            {
                BackgroundActive = background, Failed = failed, Rejected = rejected, Closing = closing,
                Reservations = reservations,
                Domains = domains.Select(pair => new BackendDomainSnapshot(pair.Key, pair.Value.Active, pair.Value.Waiting,
                    pair.Value.Completed, pair.Value.Cancelled, pair.Value.Failed, pair.Value.Rejected,
                    pair.Value.QueueMilliseconds, pair.Value.RunMilliseconds, pair.Value.FailureClass)).ToArray()
            };
        }
    }

    public Task<Admission> AcquireAsync(BackendWorkKind kind, CancellationToken token = default) => AcquireAsync(kind, new WorkCostEstimate(), token);
    public async Task<Admission> AcquireAsync(BackendWorkKind kind, WorkCostEstimate estimate, CancellationToken token = default)
    {
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        ArgumentNullException.ThrowIfNull(estimate); Validate(estimate);
        token.ThrowIfCancellationRequested();
        lock (gate) ObjectDisposedException.ThrowIf(closing, this);
        if (kind == BackendWorkKind.Query) governor.NotifyInput();
        // Text admission is GPU embedding work: it follows the inference policy, which
        // keyboard input does not slow. Other background kinds are CPU and disk work.
        int delay = kind == BackendWorkKind.Query ? 0 : kind == BackendWorkKind.Text ? governor.InferencePolicy.DelayMilliseconds : governor.Policy.DelayMilliseconds;
        if (delay < 0) throw new InvalidOperationException("Demora de admisión inválida.");
        // Delay is part of the bounded queue, not an uncounted Task.Delay per caller.
        var request = new Pending(kind, estimate, token, clock.GetTimestamp(), delay);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closing, this);
            WorkBudget budget = Budget();
            if (!Fits(estimate, new WorkCostEstimate(), budget))
            { Reject(kind); throw new BackendResourceBudgetException(); }
            // One extra slot belongs to a query so a full background queue cannot
            // reject the interaction which is supposed to take priority.
            if (waiting.Count >= capacity + (kind == BackendWorkKind.Query ? 1L : 0L))
            { Reject(kind); throw new InvalidOperationException("Backend admission queue is full; durable work remains pending."); }
            request.Node = waiting.AddLast(request); domains[kind].Waiting++;
            Dispatch(budget); UpdateTimer();
        }
        using var registration = token.Register(() => Cancel(request));
        var admission = await request.Result.Task.ConfigureAwait(false);
        if (token.IsCancellationRequested)
        {
            admission.Fail(new OperationCanceledException(token)); admission.Dispose(); token.ThrowIfCancellationRequested();
        }
        return admission;
    }

    public async Task<T> ExecuteAsync<T>(BackendWorkKind kind, WorkCostEstimate estimate,
        Func<CancellationToken, Task<T>> operation, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        using var admission = await AcquireAsync(kind, estimate, token).ConfigureAwait(false);
        try { return await operation(token).ConfigureAwait(false); }
        catch (Exception error) { admission.Fail(error); throw; }
    }

    static bool Background(BackendWorkKind kind) => kind is BackendWorkKind.Text or BackendWorkKind.Media or BackendWorkKind.Discovery or BackendWorkKind.Extraction;
    /// <summary>Background work bounded by the CPU/disk policy's parallelism. Text is GPU
    /// embedding with its own serialized inference lane: a discovery sweep re-taking the
    /// only slot while the user is active must not hold the GPU idle.</summary>
    static bool UsesWorkSlot(BackendWorkKind kind) => kind is BackendWorkKind.Media or BackendWorkKind.Discovery or BackendWorkKind.Extraction;
    void Reject(BackendWorkKind kind) { rejected++; domains[kind].Rejected++; }
    void Cancel(Pending request)
    {
        lock (gate)
        {
            if (request.Node?.List is null) return;
            Remove(request); cancelled++; domains[request.Kind].Cancelled++;
            request.Result.TrySetCanceled(request.Token); DispatchSafely(); UpdateTimer();
        }
    }
    void Remove(Pending request) { waiting.Remove(request.Node!); domains[request.Kind].Waiting--; }
    WorkBudget Budget()
    {
        var budget = governor.WorkBudget;
        if (budget.MaxConcurrent < 0 || budget.MemoryBytes < 0 || budget.VramBytes < 0 || budget.ReadBytes < 0 || budget.WriteBytes < 0
            || !double.IsFinite(budget.EstimatedMilliseconds) || budget.EstimatedMilliseconds < 0)
            throw new InvalidOperationException("Presupuesto de admisión inválido.");
        return budget;
    }
    static void Validate(WorkCostEstimate cost)
    {
        if (!double.IsFinite(cost.Milliseconds) || cost.Milliseconds < 0 || cost.MemoryBytes < 0 || cost.VramBytes < 0 || cost.ReadBytes < 0 || cost.WriteBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(cost));
    }
    static bool Fits(WorkCostEstimate next, WorkCostEstimate used, WorkBudget budget) =>
        next.MemoryBytes <= budget.MemoryBytes - used.MemoryBytes && next.VramBytes <= budget.VramBytes - used.VramBytes
        && next.ReadBytes <= budget.ReadBytes - used.ReadBytes && next.WriteBytes <= budget.WriteBytes - used.WriteBytes
        && next.Milliseconds <= budget.EstimatedMilliseconds - used.Milliseconds;
    static WorkCostEstimate Add(WorkCostEstimate a, WorkCostEstimate b) => new(a.Milliseconds + b.Milliseconds,
        checked(a.MemoryBytes + b.MemoryBytes), checked(a.VramBytes + b.VramBytes), checked(a.ReadBytes + b.ReadBytes), checked(a.WriteBytes + b.WriteBytes));
    static WorkCostEstimate Subtract(WorkCostEstimate a, WorkCostEstimate b) => new(Math.Max(0, a.Milliseconds - b.Milliseconds),
        a.MemoryBytes - b.MemoryBytes, a.VramBytes - b.VramBytes, a.ReadBytes - b.ReadBytes, a.WriteBytes - b.WriteBytes);

    bool IsEligible(Pending request, long now, WorkBudget budget)
    {
        bool query = request.Kind == BackendWorkKind.Query;
        if (clock.GetElapsedTime(request.Queued, now).TotalMilliseconds < request.DelayMilliseconds)
            return false;
        // Interactive queries retain a reserved admission lane even when
        // catalog, discovery and extraction are concurrently active (active == 3).
        if ((!query && budget.MaxConcurrent == 0)
            || (UsesWorkSlot(request.Kind) && workSlots >= budget.MaxConcurrent)
            || (!query && active >= 3)
            || !Fits(request.Estimate, reservations, budget))
            return false;
        return request.Kind switch
        {
            BackendWorkKind.Catalog => catalog == 0,
            BackendWorkKind.Discovery => discovery == 0,
            BackendWorkKind.Extraction => extraction == 0,
            _ => inference == 0
        };
    }

    void Dispatch(WorkBudget? available = null)
    {
        if (closing)
            return;
        WorkBudget budget = available ?? Budget();
        while (true)
        {
            long now = clock.GetTimestamp();
            Pending? firstEligible = null;
            Pending? firstAged = null;
            Pending? firstQuery = null;
            Pending? firstBackground = null;

            var node = waiting.First;
            while (node is not null)
            {
                var nextNode = node.Next;
                var request = node.Value;
                // Cancellation can race registration. Never grant an already obsolete
                // query just because its callback has not acquired the lock yet.
                if (request.Token.IsCancellationRequested)
                {
                    Remove(request);
                    cancelled++;
                    domains[request.Kind].Cancelled++;
                    request.Result.TrySetCanceled(request.Token);
                    node = nextNode;
                    continue;
                }
                if (IsEligible(request, now, budget))
                {
                    firstEligible ??= request;
                    if (firstAged is null && request.Kind != BackendWorkKind.Query && clock.GetElapsedTime(request.Queued, now) >= aging)
                        firstAged = request;
                    if (firstQuery is null && request.Kind == BackendWorkKind.Query)
                        firstQuery = request;
                    if (firstBackground is null && Background(request.Kind))
                        firstBackground = request;
                }
                node = nextNode;
            }

            if (firstEligible is null)
                return;
            var next = firstAged ?? (interactiveBurst < 3
                ? firstQuery ?? firstEligible
                : firstBackground ?? firstEligible);
            Remove(next);
            active++;
            if (Background(next.Kind))
                background++;
            if (UsesWorkSlot(next.Kind))
                workSlots++;
            if (next.Kind == BackendWorkKind.Catalog)
                catalog++;
            else if (next.Kind == BackendWorkKind.Discovery)
                discovery++;
            else if (next.Kind == BackendWorkKind.Extraction)
            {
                extraction++;
                interactiveBurst = 0;
            }
            else
            {
                inference++;
                interactiveBurst = next.Kind == BackendWorkKind.Query ? Math.Min(3, interactiveBurst + 1) : 0;
            }
            reservations = Add(reservations, next.Estimate);
            var domain = domains[next.Kind];
            domain.Active++;
            domain.QueueMilliseconds = clock.GetElapsedTime(next.Queued, now).TotalMilliseconds;
            next.Result.SetResult(new Admission(this, next, now));
        }
    }
    void UpdateTimer()
    {
        if(closing||waiting.Count==0){timer.Change(Timeout.InfiniteTimeSpan,Timeout.InfiniteTimeSpan);return;}
        // Wake at the next admission deadline, rather than rounding every small
        // background quantum up to the policy-refresh interval. Already eligible
        // but resource-blocked work still uses the slower refresh (no busy loop).
        var due=refresh;
        foreach(var request in waiting)
        {
            double remaining=request.DelayMilliseconds-clock.GetElapsedTime(request.Queued).TotalMilliseconds;
            if(remaining>0&&remaining<due.TotalMilliseconds)due=TimeSpan.FromMilliseconds(Math.Max(1,remaining));
        }
        timer.Change(due,Timeout.InfiniteTimeSpan);
    }
    void Refresh()
    {
        lock (gate)
        {
            if (closing) return;
            DispatchSafely(); UpdateTimer();
        }
    }

    void DispatchSafely()
    {
        try { Dispatch(); }
        catch (Exception error)
        {
            // An unavailable policy is observable without crashing a timer or
            // masking a worker's original failure while its scope is disposing.
            foreach (var request in waiting.ToArray())
            {
                Remove(request); Reject(request.Kind); domains[request.Kind].FailureClass = error.GetType().Name;
                request.Result.TrySetException(new InvalidOperationException("No se pudo obtener el presupuesto de admisión.", error));
            }
        }
    }

    public Task DrainAsync()
    {
        lock (gate)
        {
            if (!closing)
            {
                closing = true; timer.Dispose();
                foreach (var request in waiting.ToArray())
                {
                    Remove(request); cancelled++; domains[request.Kind].Cancelled++;
                    request.Result.TrySetCanceled(new CancellationToken(true));
                }
            }
            if (active == 0) drained.TrySetResult();
            return drained.Task;
        }
    }
    public void Dispose() => _ = DrainAsync();

    public sealed class Admission : IDisposable
    {
        BackendOrchestrator? owner;
        readonly Pending request;
        readonly long started;
        string? failureClass;
        bool reported, wasCancelled;
        public BackendWorkKind Kind => request.Kind;
        public WorkCostEstimate Estimate => request.Estimate;
        public string Domain => Kind switch { BackendWorkKind.Catalog => "backend/catalog/changes", BackendWorkKind.Discovery => "backend/catalog/discovery",
            BackendWorkKind.Extraction => "backend/extraction", _ => "backend/inference/" + Kind.ToString().ToLowerInvariant() };
        internal Admission(BackendOrchestrator owner, Pending request, long started) { this.owner = owner; this.request = request; this.started = started; }
        /// <summary>Report the first terminal failure before releasing the reservation.
        /// Matching cancellation is counted separately; messages/content are never retained.</summary>
        public void Fail(Exception error)
        {
            ArgumentNullException.ThrowIfNull(error);
            var root = Volatile.Read(ref owner); if (root is null) return;
            lock (root.gate)
            {
                if (owner is null || reported) return;
                reported = true; wasCancelled = error is OperationCanceledException && request.Token.IsCancellationRequested;
                if (!wasCancelled) failureClass = error.GetType().Name;
            }
        }
        public void Dispose()
        {
            var root = Interlocked.Exchange(ref owner, null); if (root is null) return;
            lock (root.gate)
            {
                root.active--; if (Background(Kind)) root.background--; if (UsesWorkSlot(Kind)) root.workSlots--;
                if (Kind == BackendWorkKind.Catalog) root.catalog--; else if (Kind == BackendWorkKind.Discovery) root.discovery--;
                else if (Kind == BackendWorkKind.Extraction) root.extraction--; else root.inference--;
                root.reservations = Subtract(root.reservations, request.Estimate);
                var domain = root.domains[Kind]; domain.Active--; domain.Completed++; root.completed++;
                domain.RunMilliseconds = root.clock.GetElapsedTime(started).TotalMilliseconds;
                if (wasCancelled) { domain.Cancelled++; root.cancelled++; }
                else if (failureClass is not null) { domain.Failed++; root.failed++; domain.FailureClass = failureClass; }
                root.DispatchSafely(); if (!root.closing) root.UpdateTimer();
                if (root.closing && root.active == 0) root.drained.TrySetResult();
            }
        }
    }
}
