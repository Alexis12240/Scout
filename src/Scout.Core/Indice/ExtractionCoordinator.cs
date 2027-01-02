using System.Text;
using System.Threading.Channels;

namespace Scout.Core;

public sealed record ExtractionNativeIdentity(string Volume, string NativeId, long Created);
public sealed record ExtractionRevision(IndexedDocument Document, string FileId, string RevisionId,
    long BodyStamp, int RequestedVersion, bool Repair, ExtractionNativeIdentity? NativeIdentity);
public enum ExtractionCommitState { Published, AlreadyCurrent, RevisionChanged, AccessDenied, RetainedRepair, RepairFailed, Deferred }
public sealed record ExtractionCommitResult(ExtractionCommitState State, string Reason = "", ExtractionRevision? RebasedRevision = null);
public sealed record ExtractionCoordinatorSnapshot(int Active, int Waiting, long Completed, long Cancelled,
    long Failed, long Rejected, bool Closing, string? LastFailureClass);

/// <summary>Owns the bounded, safely concurrent extraction mailbox for one captured reader
/// contract. Only metadata is queued. Each physical parser result remains owned by its
/// worker, including its stable source handle and supervisor reservation, until persistence
/// finishes. Closing cancels queued work and drains all workers before returning.</summary>
public sealed class ExtractionCoordinator : IAsyncDisposable
{
    readonly object gate = new();
    readonly IndexStore store;
    readonly ContentReaderSnapshot reader;
    readonly BackendOrchestrator supervisor;
    readonly ResourceGovernor governor;
    readonly PersistenceCoordinator persistence;
    readonly DurableWorkGraph graph;
    readonly Channel<Request> requests;
    readonly CancellationTokenSource lifetime = new();
    readonly TaskCompletionSource cancellationSent = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly Task completion;
    readonly int capacity;
    readonly bool explicitMaxConcurrency;
    int pending, active;
    long completed, cancelled, failed, rejected;
    bool closing;
    string? failureClass;

    public ExtractionCoordinator(IndexStore store, ContentReaderSnapshot? reader = null,
        BackendOrchestrator? supervisor = null, ResourceGovernor? governor = null, int capacity = 32, int? maxConcurrency = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        this.store = store;
        this.reader = reader ?? ContentReader.Capture();
        this.supervisor = supervisor ?? BackendOrchestrator.Process;
        this.governor = governor ?? ResourceGovernor.Process;
        this.capacity = capacity;
        explicitMaxConcurrency = maxConcurrency.HasValue;
        MaxConcurrency = ResolveMaxConcurrency(this.governor, capacity, maxConcurrency);
        persistence = new(store);
        graph = store.WorkGraph;
        requests = Channel.CreateBounded<Request>(new BoundedChannelOptions(capacity)
        {
            SingleReader = MaxConcurrency == 1,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
            FullMode = BoundedChannelFullMode.Wait
        });
        var workers = new Task[MaxConcurrency];
        for (int i = 0; i < workers.Length; i++)
        {
            int workerIndex = i;
            workers[i] = Task.Run(() => RunWorkerAsync(workerIndex));
        }
        completion = DrainWorkersAsync(workers);
    }

    static int ResolveMaxConcurrency(ResourceGovernor governor, int capacity, int? maxConcurrency)
    {
        if (maxConcurrency.HasValue)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(maxConcurrency.Value, 1);
            return Math.Min(maxConcurrency.Value, capacity);
        }
        // A sampled governor may grant more later (user goes idle); allocate its ceiling
        // and let RunWorkerAsync gate the extra workers on the current policy.
        // Do not let WorkBudget.MaxConcurrent (which adds semantic GPU batch concurrency)
        // exceed MaxBackgroundParallelism when an idle machine hits its normal policy.
        int resolved = governor.MaxBackgroundParallelism > governor.Policy.BackgroundParallelism
            ? Math.Clamp(governor.MaxBackgroundParallelism, 1, 4)
            : governor.Policy.DelayMilliseconds > 0
                ? 1
                : Math.Clamp(Math.Min(governor.MaxBackgroundParallelism, governor.WorkBudget.MaxConcurrent), 1, 4);
        return Math.Min(resolved, capacity);
    }

    internal DurableWorkGraph WorkGraph => graph;
    public int MaxConcurrency { get; }
    public ContentReaderSnapshot Reader => reader;
    public WorkRecoveryResult RecoverCommitted(CancellationToken token = default)
        => new WorkRecoveryCoordinator(graph).RunFamily("extraction.body", new ExtractionRecoveryStore(store, reader), governor.WorkBudget, token: token);
    public ExtractionCoordinatorSnapshot Snapshot
    {
        get
        {
            lock (gate)
            {
                return new(active, pending - active, completed, cancelled, failed, rejected, closing, failureClass);
            }
        }
    }
    public PersistenceCoordinatorSnapshot Persistence => persistence.Snapshot;

    public Task<ExtractionCommitResult> ExtractAsync(ExtractionRevision revision, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(revision);
        token.ThrowIfCancellationRequested();
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closing, this);
            if (pending >= capacity)
            {
                rejected++;
                throw new InvalidOperationException("La cola de extracción está llena; el archivo conserva su trabajo pendiente.");
            }
            var request = new Request(revision, token);
            if (!requests.Writer.TryWrite(request))
            {
                throw new InvalidOperationException("La cola de extracción no admite más trabajo.");
            }
            pending++;
            return request.Result.Task;
        }
    }

    async Task DrainWorkersAsync(Task[] workers)
    {
        await Task.WhenAll(workers).ConfigureAwait(false);
        await cancellationSent.Task.ConfigureAwait(false);
        await persistence.DisposeAsync().ConfigureAwait(false);
        lifetime.Dispose();
    }

    async Task RunWorkerAsync(int workerIndex)
    {
        while (true)
        {
            if (workerIndex >= 1 && !explicitMaxConcurrency && !lifetime.IsCancellationRequested)
            {
                try
                {
                    if (!await requests.Reader.WaitToReadAsync(lifetime.Token).ConfigureAwait(false))
                    {
                        break;
                    }
                    if (governor.Policy.DelayMilliseconds > 0)
                    {
                        await governor.WaitAsync(lifetime.Token).ConfigureAwait(false);
                        continue;
                    }
                    if (workerIndex >= governor.Policy.BackgroundParallelism)
                    {
                        // Allocated for an idle machine; not admitted by the current policy.
                        await Task.Delay(250, lifetime.Token).ConfigureAwait(false);
                        continue;
                    }
                }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
                {
                    // Drain any remaining queued requests so their TaskCompletionSources settle as cancelled.
                }
            }
            if (!await requests.Reader.WaitToReadAsync().ConfigureAwait(false))
            {
                break;
            }
            // Only background indexing comes through here: with the window in use it lets the processor go.
            try { await ForegroundUse.WaitAsync(lifetime.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            if (!requests.Reader.TryRead(out var request))
            {
                continue;
            }
            ExtractionCommitResult? result = null;
            Exception? failure = null;
            bool wasCancelled = false;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(request.Token, lifetime.Token);
            WorkLease? claim = null;
            WorkLeaseHeartbeat? heartbeat = null;
            CrossDomainDispatcher.Turn? turn = null;
            lock (gate)
            {
                active++;
            }
            try
            {
                linked.Token.ThrowIfCancellationRequested();
                var doc = request.Revision.Document;
                if (!store.IsMediaCurrent(doc))
                {
                    result = new(ExtractionCommitState.RevisionChanged);
                    continue;
                }
                bool skipSourceOpen = reader.IsCapturedDefault && !reader.ShouldOpenSourceStream(doc);
                var plan = new ExtractionWorkPlan(graph, store, request.Revision);
                var candidate = graph.SourceCandidates(governor.WorkBudget, plan.Source, 1, linked.Token).FirstOrDefault();
                if (candidate is null && !plan.InitialMaterialized && skipSourceOpen && graph.RearmUnsupportedDeadLetter(plan.Source))
                {
                    candidate = graph.SourceCandidates(governor.WorkBudget, plan.Source, 1, linked.Token).FirstOrDefault();
                }
                if (candidate is null)
                {
                    result = new(plan.InitialMaterialized ? ExtractionCommitState.AlreadyCurrent : ExtractionCommitState.Deferred, "durable-work-not-admitted");
                    continue;
                }
                turn = await CrossDomainDispatcher.ForGraph(graph).EnterAsync(new(candidate, WorkDispatchRoute.Extraction), linked.Token).ConfigureAwait(false);
                claim = plan.Claim(linked.Token);
                if (claim is null)
                {
                    result = new(plan.InitialMaterialized ? ExtractionCommitState.AlreadyCurrent : ExtractionCommitState.Deferred, "durable-work-not-admitted");
                }
                else
                {
                    heartbeat = new(graph, claim, linked.Token);
                    var workToken = heartbeat.Token;
                    // Parser payload prediction, not a claim of observed physical RAM.
                    // Oversize sources only produce a bounded coverage record.
                    // Of a document larger than that only its words are read, never the whole file.
                    long payload = doc.Bytes > DocumentKinds.Limit(doc.Path) ? 1024 * 1024
                        : checked(Math.Clamp(doc.Bytes, 0, ContentReader.MaxFileBytes) * 4 + 4L * 1024 * 1024);
                    long readBytes = Math.Clamp(doc.Bytes, 0, ContentReader.MaxFileBytes);
                    long writeBytes = 0;
                    bool admitted = false;
                    var effectiveRevision = request.Revision;
                    try
                    {
                        using var admission = await supervisor.AcquireAsync(BackendWorkKind.Extraction,
                            new(MemoryBytes: payload, ReadBytes: 64 * 1024, WriteBytes: 64 * 1024), workToken).ConfigureAwait(false);
                        admitted = true;
                        try
                        {
                            bool denied = false;
                            using var source = skipSourceOpen ? null : store.OpenExtractionSource(request.Revision, out denied);
                            bool deniedOrMissing = skipSourceOpen
                                ? !store.VerifyUnsupportedExtractionSourceCurrent(request.Revision, out denied)
                                : source is null;
                            if (deniedOrMissing)
                            {
                                result = new(denied ? ExtractionCommitState.AccessDenied : ExtractionCommitState.RevisionChanged);
                            }
                            else
                            {
                                if (!skipSourceOpen)
                                {
                                    await governor.PaceIoAsync(readBytes, false, workToken).ConfigureAwait(false);
                                }
                                ContentExtraction content;
                                ContentIdentity.Verified? verifiedFromRead = null;
                                try
                                {
                                    content = reader.ReadWithContentProof(doc.Path, source, computeContentProof: source is not null, "local-user", out verifiedFromRead, workToken);
                                }
                                catch (InvalidDataException)
                                {
                                    // A malformed source (0-byte or corrupt PDF, broken DOCX/ODT)
                                    // is a stable fact about this revision: record it as skipped
                                    // so the batch continues and the file is not re-read until it
                                    // changes. The name stays searchable.
                                    content = new("", "unreadable-source-v1", request.Revision.RequestedVersion,
                                        ExtractionCoverage.Skipped, "source_malformed", []);
                                }
                                catch (Exception error) when (error is IOException or UnauthorizedAccessException
                                    && !workToken.IsCancellationRequested && store.ExtractionSourceLeft(request.Revision, source))
                                {
                                    content = new("", "source-left", request.Revision.RequestedVersion, ExtractionCoverage.Skipped, "source_left", []);
                                    result = new(ExtractionCommitState.RevisionChanged);
                                }
                                workToken.ThrowIfCancellationRequested();
                                // Strong hashing remains explicit and bounded. When single-pass Loop Fusion
                                // hashed the full open stream during extraction, fuse its catalog_content
                                // commit into the same SQLite transaction as body/FTS publication (avoiding
                                // a second fsync per file). Only when single-pass hash was unavailable do we
                                // fall back to VerifyContentForExtractionAsync.
                                ContentIdentity.Verified? fusedVerified = null;
                                if (!string.IsNullOrWhiteSpace(content.Text) && source is not null)
                                {
                                    if (verifiedFromRead is not null)
                                    {
                                        fusedVerified = verifiedFromRead;
                                    }
                                    else
                                    {
                                        var (hashResult, replacementRevisionId, updatedEpoch, updatedBodyStamp) =
                                            await store.VerifyContentForExtractionAsync(doc, source, "local-user", ContentReader.MaxFileBytes, request.Revision.BodyStamp, workToken).ConfigureAwait(false);
                                        if (hashResult.State == "access_denied")
                                        {
                                            result = new(ExtractionCommitState.AccessDenied);
                                        }
                                        else if (hashResult.State is "revision_changed" or "unavailable")
                                        {
                                            result = new(ExtractionCommitState.RevisionChanged);
                                        }
                                        else if (replacementRevisionId is not null)
                                        {
                                            effectiveRevision = effectiveRevision with
                                            {
                                                Document = doc with { RevisionEpoch = updatedEpoch },
                                                RevisionId = replacementRevisionId,
                                                BodyStamp = updatedBodyStamp
                                            };
                                        }
                                    }
                                }
                                if (result is null)
                                {
                                    using var prepared = PreparedExtraction.Create(effectiveRevision, content, source, fusedVerified, "local-user");
                                    writeBytes = Encoding.UTF8.GetByteCount(content.Text);
                                    if (writeBytes > 0)
                                    {
                                        await governor.PaceIoAsync(writeBytes, true, workToken).ConfigureAwait(false);
                                    }
                                    result = await persistence.CommitAsync(prepared, workToken).ConfigureAwait(false);
                                }
                            }
                        }
                        catch (Exception error)
                        {
                            admission.Fail(error);
                            throw;
                        }
                    }
                    catch (OperationCanceledException error) when (!admitted && !linked.IsCancellationRequested && supervisor.Snapshot.Closing)
                    {
                        failure = error;
                        wasCancelled = true;
                        continue;
                    }
                    heartbeat.Check();
                    if (result?.State == ExtractionCommitState.Published)
                    {
                        if (result.RebasedRevision is { } rebasedRevision) effectiveRevision = rebasedRevision;
                        if (ReferenceEquals(effectiveRevision, request.Revision))
                        {
                            await heartbeat.DisposeAsync().ConfigureAwait(false);
                            heartbeat = null;
                            graph.CompleteAndPublish(claim!, plan.Publish, "body-fts-manifest-committed", () => store.IsMediaCurrent(effectiveRevision.Document));
                            claim = null;
                        }
                        else
                        {
                            heartbeat.Complete("body-fts-manifest-committed", () => store.IsMediaCurrent(effectiveRevision.Document));
                            claim = null;
                            var rebasedPlan = new ExtractionWorkPlan(graph, store, effectiveRevision);
                            rebasedPlan.RefreshMaterialization();
                            rebasedPlan.Reconcile(workToken);
                        }
                    }
                    else if (result?.State == ExtractionCommitState.AlreadyCurrent)
                    {
                        heartbeat.Complete("body-already-current", () => store.IsMediaCurrent(doc));
                        claim = null;
                        plan.Reconcile(workToken);
                    }
                    else if (result?.State == ExtractionCommitState.RevisionChanged)
                    {
                        claim = null;
                        try
                        {
                            heartbeat.Complete("revision-changed", () => false);
                        }
                        catch (SemanticSourceChangedException)
                        {
                        }
                    }
                    else if (result?.State == ExtractionCommitState.RetainedRepair)
                    {
                        // A retained repair does not certify the new extractor output.
                        graph.Yield(claim!, "retained-repair", TimeSpan.FromMinutes(30));
                        claim = null;
                    }
                    else if (result?.State is ExtractionCommitState.AccessDenied or ExtractionCommitState.RepairFailed)
                    {
                        string reason = result.State == ExtractionCommitState.AccessDenied ? "access-denied" : "repair-failed";
                        graph.Yield(claim!, reason, TimeSpan.FromMinutes(30));
                        claim = null;
                    }
                    else if (result?.State == ExtractionCommitState.Deferred)
                    {
                        graph.Yield(claim!, "extraction-deferred", TimeSpan.FromSeconds(5));
                        claim = null;
                    }
                }
            }
            catch (SemanticSourceChangedException)
            {
                result = new(ExtractionCommitState.RevisionChanged);
            }
            catch (OperationCanceledException error) when (linked.IsCancellationRequested)
            {
                failure = error;
                wasCancelled = true;
            }
            catch (Exception error)
            {
                failure = error;
            }
            finally
            {
                try
                {
                    if (heartbeat is not null)
                    {
                        await heartbeat.DisposeAsync().ConfigureAwait(false);
                    }
                    if (claim is not null)
                    {
                        try
                        {
                            // A cooperative interruption is not a failed attempt; a real
                            // failure keeps its attempt so MaxFailedAttempts can dead-letter it.
                            if (failure is null || wasCancelled)
                            {
                                graph.Yield(claim, "extraction-interrupted", TimeSpan.Zero);
                            }
                            else
                            {
                                graph.Yield(claim, "extraction-failed:" + failure.GetType().Name, TimeSpan.FromMinutes(5));
                            }
                        }
                        catch (SemanticSourceChangedException)
                        {
                        }
                    }
                }
                catch (Exception cleanup)
                {
                    failure ??= cleanup;
                    wasCancelled = false;
                }
                finally
                {
                    turn?.Dispose();
                }
                lock (gate)
                {
                    active--;
                    pending--;
                    if (wasCancelled)
                    {
                        cancelled++;
                    }
                    else if (failure is not null)
                    {
                        failed++;
                        failureClass = failure.GetType().Name;
                    }
                    else
                    {
                        completed++;
                    }
                }
                if (wasCancelled)
                {
                    request.Result.TrySetCanceled(request.Token.IsCancellationRequested ? request.Token : new CancellationToken(true));
                }
                else if (failure is not null)
                {
                    request.Result.TrySetException(failure);
                }
                else
                {
                    request.Result.TrySetResult(result!);
                }
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        bool stop;
        lock (gate)
        {
            stop = !closing;
            closing = true;
            if (stop)
            {
                requests.Writer.TryComplete();
            }
        }
        if (stop)
        {
            try
            {
                lifetime.Cancel();
            }
            catch (AggregateException error)
            {
                lock (gate)
                {
                    failed++;
                    failureClass = error.GetType().Name;
                }
            }
            finally
            {
                cancellationSent.TrySetResult();
            }
        }
        return new(completion);
    }

    sealed record Request(ExtractionRevision Revision, CancellationToken Token)
    {
        internal TaskCompletionSource<ExtractionCommitResult> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

