using System.Threading.Channels;

namespace Scout.Core;

public interface ICatalogBackend
{
    DurableWorkGraph? DispatchGraph=>null;
    void ConfigureAccess(IReadOnlyList<string> roots, IReadOnlyList<string> exclusions);
    Task ScanAsync(IReadOnlyList<string> roots, IProgress<IndexProgress>? progress, CancellationToken token);
    Task UpdatePathsAsync(IReadOnlyList<string> paths, IReadOnlyList<string> roots, CancellationToken token);
    Task SeedAsync(IReadOnlyList<string> seedRoots, IReadOnlyList<string> selectedRoots, CancellationToken token);
    Task<IReadOnlyList<string>> PendingMftRootsAsync(IReadOnlyList<string> roots, CancellationToken token);
    Task<IReadOnlyList<CatalogPathReceipt>> UpdateVerifiedPathsAsync(IReadOnlyList<string> paths,IReadOnlyList<string> roots,CancellationToken token,IReadOnlySet<string>? contentChanges=null)=>Task.FromResult<IReadOnlyList<CatalogPathReceipt>>([]);
    Task<IReadOnlyList<CatalogScanEvidence>> EvidenceAsync(IReadOnlyList<string> roots,CancellationToken token)=>Task.FromResult<IReadOnlyList<CatalogScanEvidence>>([]);
    Task<bool> ContinueExtractionAsync(CancellationToken token)=>Task.FromResult(false);
    /// <summary>Cataloged file and folder paths under a folder, or null above <paramref name="limit"/>
    /// or when unknown; null keeps the whole-root reconciliation for a folder change.</summary>
    IReadOnlyList<string>? CatalogEntriesUnder(string folder,int limit)=>null;
    /// <summary>Names the NTFS journal withholds from a standard user, from the catalog.</summary>
    INtfsCatalogNames? CatalogNames=>null;
    /// <summary>True when the catalog never indexes <paramref name="path"/> under <paramref name="root"/>
    /// (built-in build/VCS folders, sensitive names and user exclusions).</summary>
    bool IsExcludedPath(string path,string root)=>false;
    Task<bool> ContinueContentHashAsync(CancellationToken token) => Task.FromResult(false);
    Task<bool> ContinuePdfTextAsync(CancellationToken token) => Task.FromResult(false);
    Task<bool> ContinueStorageCompactionAsync(CancellationToken token) => Task.FromResult(false);
    /// <summary>The last background compaction pass, or null before the first one.</summary>
    StorageCompactionPass? LastStorageCompaction => null;
}

public sealed record CatalogCoordinatorSnapshot(long Generation, int Queued, int Active, long Completed,
    long Cancelled, long Failed, long Rejected, bool Closing, string? LastFailure);

public sealed class CatalogScopeChangedException() : OperationCanceledException("El alcance del catálogo cambió; vuelve a capturar las carpetas seleccionadas.");

public sealed class CatalogQueueFullException() : InvalidOperationException("La cola del catálogo está llena; conserva el cambio para reconciliarlo.");

/// <summary>
/// Owns bounded discovery, metadata and derived-work mailboxes. Discovery and
/// metadata do not queue behind a slow parser/hash. A root change cancels the old
/// scope and waits for every lane's physical drain before changing access policy.
/// The existing backend owns identities, transactions, native cursors and fallback.
/// </summary>
public sealed class CatalogCoordinator : IAsyncDisposable
{
    readonly object gate = new();
    readonly ICatalogBackend backend;
    readonly NtfsChangePump nativeChanges;
    readonly bool ownsNativeChanges;
    readonly Channel<Request> discovery, metadata, derived;
    readonly Task discoveryLoop, metadataLoop, derivedLoop;
    readonly TimeProvider clock;
    readonly Func<int> discoveryDelay;
    readonly CancellationTokenSource lifetime = new();
    Scope? scope;
    bool closing, explicitConfiguration;
    long generation, completed, cancelled, failed, rejected;
    int queued, active;
    string? lastFailure;
    Task? drain;

    public CatalogCoordinator(ICatalogBackend backend, int capacity = 64, TimeProvider? clock = null,
        Func<int>? discoveryDelay = null, NtfsChangePump? nativeChanges = null)
    {
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        this.backend = backend;
        ownsNativeChanges = nativeChanges is null;
        this.nativeChanges = nativeChanges ?? new NtfsChangePump();
        this.clock = clock ?? TimeProvider.System;
        this.discoveryDelay = discoveryDelay ?? (() => ResourceGovernor.Process.Policy.DelayMilliseconds);
        Channel<Request> Mailbox() => Channel.CreateBounded<Request>(new BoundedChannelOptions(capacity)
        { SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait, AllowSynchronousContinuations = false });
        discovery = Mailbox(); metadata = Mailbox(); derived=Mailbox();
        discoveryLoop = Task.Run(() => RunAsync(discovery.Reader));
        metadataLoop = Task.Run(() => RunAsync(metadata.Reader));
        derivedLoop = Task.Run(() => RunAsync(derived.Reader));
    }

    public CatalogCoordinator(IndexStore store, int capacity = 64, PdfTextCoordinator? pdfText=null) : this(new StoreBackend(store,pdfText), capacity) { }

    public string NativeReport => nativeChanges.Report;
    public StorageCompactionPass? LastStorageCompaction => backend.LastStorageCompaction;

    public CatalogCoordinatorSnapshot Snapshot
    {
        get { lock (gate) return new(generation, queued, active, completed, cancelled, failed, rejected, closing, lastFailure); }
    }

    /// <summary>Explicit preference changes always create a generation, even when only
    /// exclusions change. New requests wait until old operations physically stop and
    /// the backend accepts the new access policy.</summary>
    public Task ConfigureAccessAsync(IEnumerable<string> roots, IEnumerable<string> exclusions)
    {
        var captured = Capture(roots, 256).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
        var excluded = Capture(exclusions, 4096);
        var configured = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Scope? retired;
        Scope next;
        Task predecessor;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closing, this);
            explicitConfiguration = true;
            retired = scope;
            retired?.Retire();
            predecessor = retired?.Drain ?? Task.CompletedTask;
            next = scope = new Scope(++generation, captured, Task.WhenAll(predecessor, configured.Task),clock);
            next.Pending++; active++;
        }
        if (retired is not null) RetireScope(retired);
        _ = ConfigureAsync();
        return result.Task;

        async Task ConfigureAsync()
        {
            try
            {
                // ConfigureAccess performs no file IO. Wait outside the dispatcher and
                // gate; the new scope cannot enter either backend lane before this ends.
                await predecessor.ConfigureAwait(false);
                next.Stop.Token.ThrowIfCancellationRequested();
                backend.ConfigureAccess(captured, excluded);
                lock (gate) completed++;
                result.TrySetResult();
            }
            catch (OperationCanceledException) when (next.Stop.IsCancellationRequested)
            { lock (gate) cancelled++; result.TrySetCanceled(next.Stop.Token); }
            catch (Exception error)
            {
                lock (gate) { failed++; lastFailure = error.GetType().Name; }
                Cancel(next.Stop);
                result.TrySetException(error);
            }
            finally
            {
                // A failed policy cannot poison the dependency chain forever. This
                // scope is cancelled on failure; a later explicit configuration may retry.
                configured.TrySetResult();
                lock (gate) { active--; next.Finished(); }
            }
        }
    }

    public long ConfigureRoots(IEnumerable<string> roots)
    {
        var captured = Capture(roots, 256).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
        Scope? retired;
        long result;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closing, this);
            retired = SelectScope(captured);
            result = scope!.Generation;
        }
        if (retired is not null) RetireScope(retired);
        return result;
    }

    public bool IsScopeCurrent(long selectedGeneration)
    { lock (gate) return !closing && scope?.Generation == selectedGeneration; }

    // Called only under gate. Retiring a scope does not invoke cancellation callbacks.
    Scope? SelectScope(string[] roots)
    {
        if (scope is not null && scope.Roots.SequenceEqual(roots, StringComparer.OrdinalIgnoreCase)) return null;
        var retired = scope;
        retired?.Retire();
        scope = new Scope(++generation, roots, retired?.Drain ?? Task.CompletedTask,clock);
        return retired;
    }

    public Task ReconcileAsync(IEnumerable<string> roots, IProgress<IndexProgress>? progress,
        MaintenanceCoordinator maintenance, CancellationToken token = default,ChangeJournal? nativeJournal=null)
    {
        ArgumentNullException.ThrowIfNull(maintenance);
        return Submit(Operation.Reconcile, roots, [], progress, token, maintenance,journal:nativeJournal);
    }

    public Task ScanAsync(IEnumerable<string> roots, IProgress<IndexProgress>? progress, CancellationToken token = default)
        => Submit(Operation.Scan, roots, [], progress, token);

    public Task UpdatePathsAsync(IEnumerable<string> paths, IEnumerable<string> roots, CancellationToken token = default)
        => Submit(Operation.Update, roots, Capture(paths, 4096), null, token);

    public Task PollChangesAsync(IEnumerable<string> roots, ChangeJournal journal, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(journal);
        return Submit(Operation.PollChanges, roots, [], null, token, journal: journal);
    }

    public Task InitializeSessionAsync(IEnumerable<string> roots,ChangeJournal journal,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(journal);
        return Submit(Operation.InitializeSession,roots,[],null,token,journal:journal);
    }

    public Task RetryNativeAsync(IEnumerable<string> roots, CancellationToken token = default)
        => Submit(Operation.RetryNative, roots, [], null, token);

    public Task SeedAuthorizedMftAsync(IEnumerable<string> roots, CancellationToken token = default)
        => Submit(Operation.Seed, roots, [], null, token);

    public Task<bool> ContinueMftAsync(IEnumerable<string> roots, CancellationToken token = default)
        => Submit(Operation.ContinueMft, roots, [], null, token);

    public Task<bool> ContinueContentHashAsync(IEnumerable<string> roots, CancellationToken token = default)
        => Submit(Operation.ContinueContentHash, roots, [], null, token);

    public Task<bool> ContinuePdfTextAsync(IEnumerable<string> roots, CancellationToken token = default)
        => Submit(Operation.ContinuePdfText, roots, [], null, token);

    public async Task<CatalogChangeResult> ApplyChangesAsync(IEnumerable<string> roots,ChangeJournal journal,bool force=false,CancellationToken token=default)
    {
        CatalogChangeResult? result=null;
        await Submit(Operation.ApplyChanges,roots,[],null,token,journal:journal,changeResult:r=>result=r,force:force).ConfigureAwait(false);
        return result??throw new InvalidOperationException("Falta resultado incremental.");
    }
    public Task<bool> ContinueExtractionAsync(IEnumerable<string> roots,CancellationToken token=default)=>Submit(Operation.ContinueExtraction,roots,[],null,token);
    public Task<bool> ContinueStorageCompactionAsync(CancellationToken token = default) => Submit(Operation.ContinueStorageCompaction, [], [], null, token, preserveCurrentScope: true);

    Task<bool> Submit(Operation operation, IEnumerable<string> selectedRoots, string[] paths,
        IProgress<IndexProgress>? progress, CancellationToken token, MaintenanceCoordinator? maintenance = null, ChangeJournal? journal = null,Action<CatalogChangeResult>? changeResult=null,bool force=false, bool preserveCurrentScope = false)
    {
        token.ThrowIfCancellationRequested();
        string[]? roots = preserveCurrentScope ? null : Capture(selectedRoots, 256).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
        Scope? retired = null;
        Request request;
        bool accepted;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closing, this);
            if (roots is null)
            {
                if (scope is null)
                {
                    retired = SelectScope([]);
                }
            }
            else
            {
                // Once preferences explicitly establish authority, an old timer/request
                // cannot silently replace that policy by carrying an earlier root list.
                if (explicitConfiguration && scope is not null && !scope.Roots.SequenceEqual(roots, StringComparer.OrdinalIgnoreCase))
                { rejected++; throw new CatalogScopeChangedException(); }
                retired = SelectScope(roots);
            }
            request = new(operation, scope!, paths, progress, token, maintenance, journal,changeResult,force);
            scope!.Pending++;
            var lane=operation is Operation.Update or Operation.ApplyChanges or Operation.PollChanges or Operation.RetryNative or Operation.InitializeSession ? metadata
                :operation is Operation.ContinueExtraction or Operation.ContinueContentHash or Operation.ContinuePdfText or Operation.ContinueStorageCompaction?derived:discovery;
            accepted = lane.Writer.TryWrite(request);
            if (accepted) queued++;
            else { rejected++; scope.Finished(); }
        }
        // Cancellation may invoke arbitrary backend registrations; never call under gate.
        if (retired is not null) RetireScope(retired);
        if (!accepted) request.Completion.SetException(new CatalogQueueFullException());
        return request.Completion.Task;
    }

    static string[] Capture(IEnumerable<string> values, int limit)
    {
        ArgumentNullException.ThrowIfNull(values);
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in values)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            result.Add(Path.GetFullPath(value));
            if (result.Count > limit) throw new ArgumentOutOfRangeException(nameof(values), "El mensaje excede el límite de rutas.");
        }
        return result.ToArray();
    }

    async Task RunAsync(ChannelReader<Request> reader)
    {
        await foreach (var request in reader.ReadAllAsync().ConfigureAwait(false))
        {
            lock (gate) { queued--; active++; }
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(request.Token, request.Scope.Stop.Token, lifetime.Token);
            var token = linked.Token;
            try
            {
                // A cancelled backend that does not immediately stop still owns its root
                // snapshot until it physically returns. Never change store scope early.
                await request.Scope.Predecessor.WaitAsync(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                bool result = true;
                if(request.Operation is Operation.Scan or Operation.Reconcile)request.Scope.Refresh.Started();
                switch (request.Operation)
                {
                    case Operation.InitializeSession:
                        await nativeChanges.PollAsync(request.Scope.Roots,request.Journal!,token,backend.DispatchGraph,backend.CatalogEntriesUnder,backend.IsExcludedPath,backend.CatalogNames).ConfigureAwait(false);
                        // With a saved USN cursor the pump replays the offline window when the
                        // service answers; the conservative gap waits for the startup grace.
                        foreach(var root in request.Scope.Refresh.PendingStartupRecovery(request.Scope.Roots,nativeChanges.Health,request.Journal!.HasNtfsCursor()))
                            request.Journal!.TryGap(root,"startup-recovery");
                        await request.Journal!.FlushAsync().ConfigureAwait(false);
                        break;
                    case Operation.ApplyChanges:
                        await nativeChanges.PollAsync(request.Scope.Roots, request.Journal!, token, backend.DispatchGraph, backend.CatalogEntriesUnder, backend.IsExcludedPath, backend.CatalogNames).ConfigureAwait(false);
                        var before = await request.Journal!.IncrementalSnapshotAsync(512, request.Scope.Roots, token).ConfigureAwait(false);
                        var unverified = request.Scope.Unverified;
                        var due = before.Events.Where(e => unverified.Due(NormalizePath(e.Path))).ToArray();
                        var paths = due.Select(e => NormalizePath(e.Path)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                        var contentPaths = due.Where(e => e.ContentChanged).Select(e => NormalizePath(e.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                        var receipts = paths.Length == 0
                            ? Array.Empty<CatalogPathReceipt>()
                            : await backend.UpdateVerifiedPathsAsync(paths, request.Scope.Roots, token, contentPaths).ConfigureAwait(false);
                        var verified = receipts.Where(r => r.Confirmed).Select(r => NormalizePath(r.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                        var changed = receipts.Where(r => r.Changed).Select(r => NormalizePath(r.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                        var confirmed = due.Where(e => verified.Contains(NormalizePath(e.Path))).ToArray();
                        await request.Journal.ConfirmEventsAsync(confirmed, token).ConfigureAwait(false);
                        foreach (string path in verified) unverified.Confirmed(path);
                        var unlisted = receipts.Where(r => r.Unlisted).Select(r => NormalizePath(r.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                        var health = nativeChanges.Health;
                        var observedAt = clock.GetUtcNow();
                        var sweep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var change in due)
                        {
                            string path = NormalizePath(change.Path);
                            if (verified.Contains(path)) continue;
                            // Without the NTFS journal nothing else tells what a renamed folder held.
                            bool atOnce = unlisted.Contains(path) || !CatalogRefreshPolicy.Continuous(change.Root, health, observedAt);
                            if (unverified.Failed(path, atOnce)) sweep.Add(change.Root);
                        }
                        foreach (var root in sweep) request.Journal.TryGap(root, "incremental-update-unverified");
                        bool resumable = request.Journal.HasNtfsCursor();
                        foreach (var root in request.Scope.Refresh.PendingStartupRecovery(request.Scope.Roots, nativeChanges.Health, resumable))
                            request.Journal.TryGap(root, "startup-recovery");
                        await request.Journal.FlushAsync().ConfigureAwait(false);
                        var after = await request.Journal.SnapshotAsync(512, request.Scope.Roots).ConfigureAwait(false);
                        var evidence = request.Scope.Evidence.For(after);
                        if (evidence is null)
                        {
                            long scans = request.Scope.Evidence.Scans;
                            evidence = await backend.EvidenceAsync(request.Scope.Roots, token).ConfigureAwait(false);
                            request.Scope.Evidence.Keep(after, evidence, scans);
                        }
                        var refresh = request.Scope.Refresh.Decide(request.Scope.Roots, nativeChanges.Health, after, evidence, request.Force, resumable);
                        int applied = due.Count(e => changed.Contains(NormalizePath(e.Path)));
                        request.ChangeResult?.Invoke(new(applied, after, refresh));
                        break;
                    case Operation.ContinueExtraction:
                        result=await backend.ContinueExtractionAsync(token).ConfigureAwait(false);break;
                    case Operation.PollChanges:
                        await nativeChanges.PollAsync(request.Scope.Roots, request.Journal!, token, backend.DispatchGraph, backend.CatalogEntriesUnder, backend.IsExcludedPath, backend.CatalogNames).ConfigureAwait(false);
                        break;
                    case Operation.RetryNative:
                        await nativeChanges.RetryUnavailableAsync(token).ConfigureAwait(false);
                        break;
                    case Operation.Reconcile:
                        if(request.Journal is not null)await nativeChanges.PollAsync(request.Scope.Roots,request.Journal,token,backend.DispatchGraph,backend.CatalogEntriesUnder,backend.IsExcludedPath,backend.CatalogNames).ConfigureAwait(false);
                        await request.Maintenance!.ReconcileAsync(request.Scope.Roots,
                            ct => backend.ScanAsync(request.Scope.Roots, request.Progress, ct), token).ConfigureAwait(false);
                        break;
                    case Operation.Scan:
                        await backend.ScanAsync(request.Scope.Roots, request.Progress, token).ConfigureAwait(false);
                        break;
                    case Operation.Update:
                        await backend.UpdatePathsAsync(request.Paths, request.Scope.Roots, token).ConfigureAwait(false);
                        break;
                    case Operation.Seed:
                        await backend.SeedAsync(request.Scope.Roots, request.Scope.Roots, token).ConfigureAwait(false);
                        break;
                    case Operation.ContinueMft:
                        result = await ContinueAsync(request.Scope, token).ConfigureAwait(false);
                        break;
                    case Operation.ContinueContentHash:
                        result = await backend.ContinueContentHashAsync(token).ConfigureAwait(false);
                        break;
                    case Operation.ContinuePdfText:
                        result = await backend.ContinuePdfTextAsync(token).ConfigureAwait(false);
                        break;
                    case Operation.ContinueStorageCompaction:
                        result = await backend.ContinueStorageCompactionAsync(token).ConfigureAwait(false);
                        break;
                }
                token.ThrowIfCancellationRequested();
                if (request.Operation is Operation.Scan or Operation.Reconcile)
                {
                    var scan = await backend.EvidenceAsync(request.Scope.Roots, token).ConfigureAwait(false);
                    // Match CatalogRefreshPolicy.Decide's baseline predicate so incomplete folder
                    // readiness enters exponential backoff instead of retrying every second.
                    bool complete = request.Scope.Roots.All(root => scan.Any(e =>
                        e.Root.Equals(root, StringComparison.OrdinalIgnoreCase)
                        && e.State == "complete"
                        && e.Errors == 0
                        && e.FoldersReady
                        && !string.IsNullOrEmpty(e.RunId)));
                    request.Scope.Refresh.Finished(complete);
                    if (complete) request.Scope.Unverified.Swept();
                }
                lock (gate) completed++;
                request.Completion.TrySetResult(result);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                if(request.Operation is Operation.Scan or Operation.Reconcile)request.Scope.Refresh.Finished(false);
                lock (gate) cancelled++;
                request.Completion.TrySetCanceled(token);
            }
            catch (Exception error)
            {
                if(request.Operation is Operation.Scan or Operation.Reconcile)request.Scope.Refresh.Finished(false);
                lock (gate) { failed++; lastFailure = error.GetType().Name; }
                request.Completion.TrySetException(error);
            }
            finally
            {
                // Anything that is not the periodic pass itself may have changed the catalog's
                // scan receipts, whether it finished or not.
                if (request.Operation is not (Operation.ApplyChanges or Operation.PollChanges)) request.Scope.Evidence.Forget();
                lock (gate) { active--; request.Scope.Finished(); }
            }
        }
    }

    async Task<bool> ContinueAsync(Scope selected, CancellationToken token)
    {
        var now = clock.GetUtcNow();
        if (now < selected.NextMft) return false;
        int delay = discoveryDelay();
        selected.NextMft = now.AddSeconds(delay == 0 ? 3 : 15);
        if (delay >= 150) return false;
        try
        {
            var pending = await backend.PendingMftRootsAsync(selected.Roots, token).ConfigureAwait(false);
            // Providers cannot introduce a root outside this request's captured scope.
            var eligible = pending.Where(p => selected.Roots.Contains(p, StringComparer.OrdinalIgnoreCase)).ToArray();
            if (eligible.Length == 0) { selected.NextMft = now.AddMinutes(1); return false; }
            string root = eligible[(selected.MftTurn++ & int.MaxValue) % eligible.Length];
            await backend.SeedAsync([root], selected.Roots, token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch { selected.NextMft = now.AddMinutes(1); throw; }
    }

    public Task DrainAsync()
    {
        Scope? retired;
        Task result;
        lock (gate)
        {
            if (drain is not null) return drain;
            closing = true;
            retired = scope;
            retired?.Retire();
            discovery.Writer.TryComplete(); metadata.Writer.TryComplete(); derived.Writer.TryComplete();
            result = drain = Task.WhenAll(discoveryLoop, metadataLoop, derivedLoop, retired?.Drain ?? Task.CompletedTask);
        }
        Cancel(lifetime);
        if (retired is not null) RetireScope(retired);
        return result;
    }

    void Cancel(CancellationTokenSource source)
    {
        try { source.Cancel(); }
        catch (AggregateException error)
        { lock (gate) { failed++; lastFailure = error.GetType().Name; } }
    }

    void RetireScope(Scope retired)
    {
        Cancel(retired.Stop);
        _ = DisposeRetiredAsync(retired);
    }

    static async Task DisposeRetiredAsync(Scope retired)
    { await retired.Drain.ConfigureAwait(false); retired.Stop.Dispose(); }

    public async ValueTask DisposeAsync()
    {
        await DrainAsync().ConfigureAwait(false);
        // A session kept open for a held USN record belongs to this coordinator's pump.
        if (ownsNativeChanges) nativeChanges.Dispose();
    }

    static string NormalizePath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    enum Operation { Scan, Update, Seed, ContinueMft, Reconcile, PollChanges, RetryNative, ContinueContentHash, ContinuePdfText, ApplyChanges, ContinueExtraction, InitializeSession, ContinueStorageCompaction }
    sealed class Request(Operation operation, Scope scope, string[] paths, IProgress<IndexProgress>? progress, CancellationToken token, MaintenanceCoordinator? maintenance, ChangeJournal? journal,Action<CatalogChangeResult>? changeResult,bool force)
    {
        public Action<CatalogChangeResult>? ChangeResult {get;}=changeResult;
        public bool Force {get;}=force;
        public ChangeJournal? Journal { get; } = journal;
        public MaintenanceCoordinator? Maintenance { get; } = maintenance;
        public Operation Operation { get; } = operation;
        public Scope Scope { get; } = scope;
        public string[] Paths { get; } = paths;
        public IProgress<IndexProgress>? Progress { get; } = progress;
        public CancellationToken Token { get; } = token;
        public TaskCompletionSource<bool> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>The catalog's scan receipts as the last periodic pass read them. That pass runs
    /// every two seconds with Scout hidden; while the journal keeps giving the very same quiet
    /// answer and no scan ran, the receipts are the same and the catalog stays closed.</summary>
    sealed class QuietEvidence(TimeProvider clock)
    {
        static readonly TimeSpan Longest = TimeSpan.FromSeconds(30);
        readonly object gate = new();
        ChangeSnapshot? answer;
        IReadOnlyList<CatalogScanEvidence>? kept;
        long scans, readAt;
        public long Scans { get { lock (gate) return scans; } }
        public void Forget() { lock (gate) { scans++; answer = null; kept = null; } }
        public IReadOnlyList<CatalogScanEvidence>? For(ChangeSnapshot current)
        { lock (gate) return ReferenceEquals(answer, current) && clock.GetElapsedTime(readAt) < Longest ? kept : null; }
        /// <summary>A scan that ended while the receipts were being read makes them old.</summary>
        public void Keep(ChangeSnapshot current, IReadOnlyList<CatalogScanEvidence> evidence, long scansBefore)
        { lock (gate) if (scans == scansBefore) { answer = current; kept = evidence; readAt = clock.GetTimestamp(); } }
    }

    sealed class Scope(long generation, string[] roots, Task predecessor,TimeProvider clock)
    {
        readonly TaskCompletionSource idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool retired;
        public long Generation { get; } = generation;
        public string[] Roots { get; } = roots;
        public Task Predecessor { get; } = predecessor;
        public CancellationTokenSource Stop { get; } = new();
        public CatalogRefreshPolicy Refresh {get;}=new(clock);
        public QuietEvidence Evidence { get; } = new(clock);
        /// <summary>Used only by the metadata lane and by a finished scan.</summary>
        public UnverifiedChanges Unverified { get; } = new(clock);
        public int Pending;
        public DateTimeOffset NextMft;
        public int MftTurn;
        public Task Drain => Task.WhenAll(Predecessor, idle.Task);
        public void Retire() { retired = true; if (Pending == 0) idle.TrySetResult(); }
        public void Finished() { Pending--; if (retired && Pending == 0) idle.TrySetResult(); }
    }

    sealed class StoreBackend(IndexStore store,PdfTextCoordinator? pdfText=null) : ICatalogBackend
    {
        public DurableWorkGraph DispatchGraph {get;}=store.WorkGraph;
        public Task<IReadOnlyList<CatalogPathReceipt>> UpdateVerifiedPathsAsync(IReadOnlyList<string> paths,IReadOnlyList<string> roots,CancellationToken token,IReadOnlySet<string>? contentChanges=null)=>store.UpdateVerifiedPathsAsync(paths,roots,token,contentChanges);
        public Task<IReadOnlyList<CatalogScanEvidence>> EvidenceAsync(IReadOnlyList<string> roots,CancellationToken token)=>store.ReconciliationEvidenceAsync(roots,token);
        public Task<bool> ContinueExtractionAsync(CancellationToken token)=>store.ContinueExtractionAsync(token);
        public IReadOnlyList<string>? CatalogEntriesUnder(string folder,int limit)=>store.CatalogEntriesUnder(folder,limit);
        public INtfsCatalogNames CatalogNames {get;}=new StoreNames(store);
        sealed class StoreNames(IndexStore store) : INtfsCatalogNames
        {
            public string? PathOf(string volumeSerial,ulong file)=>store.CatalogPathOf(volumeSerial,file);
            public IReadOnlyList<string> Folders(string parent,int limit)=>store.CatalogFoldersIn(parent,limit);
        }
        public bool IsExcludedPath(string path,string root)=>store.IsExcludedPath(path,root);
        public async Task<bool> ContinuePdfTextAsync(CancellationToken token)
        {
            if (pdfText is null)
            {
                return false;
            }
            // Join BEFORE enqueueing. A background request waiting for the media
            // turn must not head-block a foreground request that already owns it.
            using var turn = await DomainWorkTurn.EnterAsync(DispatchGraph, WorkDispatchRoute.Maintenance,
                "pdf-text/" + store.WorkGraphPath, "pdf.text", token, BackendWorkKind.Extraction).ConfigureAwait(false);
            var result = await pdfText.ContinueAsync(token).ConfigureAwait(false);
            return result.State == "published" || result.MoreCandidates;
        }
        public async Task<bool> ContinueContentHashAsync(CancellationToken token)
            => await store.ContinueContentHashAsync(token).ConfigureAwait(false) is {BytesRead:>0};
        internal static readonly TimeSpan BackgroundMissingRevisionAge = TimeSpan.FromDays(30);
        /// <summary>Free pages returned per database per background pass: 64 MB in 2 MB steps
        /// (~3 s on a real graph). The former 128-512 pages (0.5-2 MB every 6 h) could not keep
        /// up with retiring stale plans, which frees hundreds of MB.</summary>
        internal const int BackgroundVacuumPages = 16384;
        public async Task<bool> ContinueStorageCompactionAsync(CancellationToken token)
        {
            using var turn = await DomainWorkTurn.EnterAsync(DispatchGraph, WorkDispatchRoute.Maintenance,
                "storage-compaction/" + store.WorkGraphPath, "storage.compact", token).ConfigureAwait(false);
            // Background pass: a missing file keeps its identity trail for 30 days so a
            // later move is still recognized without re-processing, and checkpoints are
            // PASSIVE so readers and writers (semantic, extraction) are never stalled.
            var catalogResult = await store.CompactCatalogAsync(
                BackgroundMissingRevisionAge,
                256,
                4096,
                128L * 1024 * 1024,
                maxVacuumPages: BackgroundVacuumPages,
                token: token,
                truncateWal: false).ConfigureAwait(false);
            string sidecarDirectory = Path.GetDirectoryName(store.DatabasePath)!;
            var workPrune = DerivedRetention.PruneWorkAndJobTables(
                store.WorkGraphPath,
                TimeSpan.FromDays(7),
                256,
                8L * 1024 * 1024,
                BackgroundVacuumPages,
                token: token,
                truncateWal: false);
            string[] candidates =
            [
                store.PdfTextPath,
                store.MediaDatabasePath,
                ScoutStoragePaths.Preferences(sidecarDirectory),
                // Legacy paths if still present alongside consolidated stores:
                Path.Combine(sidecarDirectory, ScoutStoragePaths.LegacySemanticJobsFileName),
                Path.Combine(sidecarDirectory, ScoutStoragePaths.LegacySemanticMultimodalFileName),
                Path.Combine(sidecarDirectory, ScoutStoragePaths.LegacyTranscriptsFileName),
                Path.Combine(sidecarDirectory, ScoutStoragePaths.LegacyChangesFileName),
                Path.Combine(sidecarDirectory, ScoutStoragePaths.LegacyContentHashesFileName),
                Path.Combine(sidecarDirectory, ScoutStoragePaths.LegacyQueryPreferencesFileName),
                store.WorkGraphPath + ScoutStoragePaths.LegacyWorkGraphSuffix,
                store.WorkGraphPath + ScoutStoragePaths.LegacyWorkGraphSuffix + ScoutStoragePaths.LegacyMftSuffix
            ];
            var existingPaths = candidates
                .Where(p => !string.Equals(Path.GetFullPath(p), Path.GetFullPath(store.DatabasePath), StringComparison.OrdinalIgnoreCase) && File.Exists(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var sidecarResults = existingPaths.Length == 0
                ? null
                : DerivedRetention.CompactDatabases(
                    existingPaths,
                    TimeSpan.FromDays(7),
                    256,
                    8L * 1024 * 1024,
                    BackgroundVacuumPages,
                    token: token,
                    truncateWal: false);
            var mergedCatalogResult = catalogResult with
            {
                PrunedRows = catalogResult.PrunedRows + workPrune.PrunedRows,
                ReclaimedPages = Math.Max(catalogResult.ReclaimedPages, workPrune.ReclaimedPages),
                ReclaimedBytes = catalogResult.ReclaimedBytes + workPrune.ReclaimedBytes,
                FreeBytesAfter = workPrune.FreeBytesAfter,
                VacuumYielded = catalogResult.VacuumYielded || workPrune.VacuumYielded,
                DatabaseBytesAfter = workPrune.DatabaseBytesAfter > 0 ? workPrune.DatabaseBytesAfter : catalogResult.DatabaseBytesAfter
            };
            var databases = new List<StorageCompactionDatabase> { StorageCompactionDatabase.From(store.DatabasePath, mergedCatalogResult) };
            if (sidecarResults is not null)
            {
                databases.AddRange(sidecarResults.Select(r => StorageCompactionDatabase.From(r.Key, r.Value)));
            }
            LastStorageCompaction = new StorageCompactionPass(DateTimeOffset.Now, databases);
            return DidCompact(mergedCatalogResult) || (sidecarResults is not null && sidecarResults.Values.Any(DidCompact));
        }
        volatile StorageCompactionPass? lastStorageCompaction;
        public StorageCompactionPass? LastStorageCompaction { get => lastStorageCompaction; private set => lastStorageCompaction = value; }

        static bool DidCompact(DatabaseCompactionResult result) =>
            result.PrunedRows > 0
            || result.WalTruncated
            || result.ReclaimedPages > 0;
        public void ConfigureAccess(IReadOnlyList<string> roots, IReadOnlyList<string> exclusions)
            => store.ConfigureAccess(roots, exclusions);
        public Task ScanAsync(IReadOnlyList<string> roots, IProgress<IndexProgress>? progress, CancellationToken token)
            => store.IndexMetadataAsync(roots, progress, token);
        public Task UpdatePathsAsync(IReadOnlyList<string> paths, IReadOnlyList<string> roots, CancellationToken token)
            => store.UpdatePathsAsync(paths, roots, token);
        public Task SeedAsync(IReadOnlyList<string> seedRoots, IReadOnlyList<string> selectedRoots, CancellationToken token)
            => store.SeedAuthorizedMftAsync(seedRoots, token, selectedRoots);
        public Task<IReadOnlyList<string>> PendingMftRootsAsync(IReadOnlyList<string> roots, CancellationToken token)
            => Task.Run<IReadOnlyList<string>>(() =>
            {
                var pending = new List<string>();
                foreach (var root in roots)
                { token.ThrowIfCancellationRequested(); if (MftDiscovery.NeedsContinuation(root, store.MftCachePath)) pending.Add(root); }
                return pending;
            }, token);
    }
}
