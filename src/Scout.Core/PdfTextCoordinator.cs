using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Data.Sqlite;

namespace Scout.Core;

public interface IPdfTextBatchReader
{
    Task<PdfTextBatch> ReadAsync(PdfPageTextWorker.Request request, CancellationToken token);
}
public sealed record PdfTextCoordinatorSnapshot(int Active, int Waiting, long Completed, long Cancelled, long Failed, long Rejected, bool Closing, string? LastFailureClass);
public sealed record PdfTextBatchResult(string State, IndexedDocument? Document, PdfTextProgress Progress)
{
    public bool MoreCandidates { get; init; }
}

/// <summary>Serial, bounded owner of PDF text batches and their revision-fenced
/// page/FTS commits. Queue entries contain metadata only. Background callers join
/// ordering before submission; a foreground media caller already owns its turn.
/// Continuation prioritizes initial-page bursts (DigUp-style) across all PDFs before
/// spending minutes on long PDF tails, and wakes from quiet rest on catalog changes.
/// Never acquire another shared turn while this mailbox holds an admitted request.</summary>
public sealed class PdfTextCoordinator : IAsyncDisposable
{
    public const int InitialPageBurst = 30;
    public static readonly TimeSpan QuietSweep = TimeSpan.FromSeconds(60);

    readonly object gate = new();
    readonly IndexStore store;
    readonly Lazy<PdfPageTextStore> pageStore;
    PdfPageTextStore pages => pageStore.Value;
    readonly IPdfTextBatchReader reader;
    readonly Channel<Request> requests;
    readonly int capacity;
    readonly CancellationTokenSource lifetime = new();
    readonly TaskCompletionSource cancellationSent = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly Task loop;
    readonly string mediaDatabase;
    readonly TimeProvider clock;

    int pending, active;
    long completed, cancelled, failed, rejected;
    bool closing;
    string? lastFailure;

    // Only the serial RunAsync loop touches these continuation-state fields.
    bool sweepPublished;
    bool allowingTail;
    bool sawDeferredTail;
    DateTimeOffset quietUntil = DateTimeOffset.MinValue;
    (string Identity, long Revision)? quietMetaGen;
    (string Identity, long Revision)? quietMoveGen;
    string? quietAccessId;
    long earliestRetryMs = long.MaxValue;
    string? lastRelocatedCursor;
    int lastRelocatedCount = -1;
    (string Identity, long Revision)? lastRelocatedMoveGen;
    string? lastRelocatedAccessId;

    public PdfTextCoordinator(IndexStore store, IPdfTextBatchReader reader, int capacity = 16, string? mediaDatabase = null, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        this.store = store;
        this.reader = reader;
        this.capacity = capacity;
        this.clock = clock ?? TimeProvider.System;
        pageStore = new(() => new PdfPageTextStore(store.PdfTextPath), LazyThreadSafetyMode.PublicationOnly);
        this.mediaDatabase = mediaDatabase ?? Path.Combine(Path.GetDirectoryName(store.PdfTextPath)!, "semantic-multimodal.sqlite");
        requests = Channel.CreateBounded<Request>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false
        });
        loop = Task.Run(RunAsync);
    }

    public PdfTextCoordinatorSnapshot Snapshot
    {
        get
        {
            lock (gate)
            {
                return new(active, pending - active, completed, cancelled, failed, rejected, closing, lastFailure);
            }
        }
    }

    public (long Pages, long Total, long Pending, long Unknown) Coverage() => pages.State();

    public async Task<PdfTextProgress> ExtractAsync(IndexedDocument document, int count, CancellationToken token = default)
        => (await Submit(document, Math.Clamp(count, 1, 100), token).ConfigureAwait(false)).Progress;

    public Task<PdfTextBatchResult> ContinueAsync(CancellationToken token = default) => Submit(null, 20, token);

    /// <summary>Advances an initial text-only burst (up to <paramref name="pagesPerBurst"/> pages
    /// per PDF) directly into <c>pdf-text.sqlite</c> without waiting for visual rendering or OCR.</summary>
    public async Task<IReadOnlyList<PdfTextBatchResult>> ExtractInitialTextBurstAsync(
        int maxDocuments = 16,
        int pagesPerBurst = InitialPageBurst,
        CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxDocuments, 1);
        int burst = Math.Clamp(pagesPerBurst, 1, 100);
        var results = new List<PdfTextBatchResult>(Math.Min(maxDocuments, 32));
        int published = 0;
        int maxAttempts = Math.Max(maxDocuments * 8, 64);

        for (int attempt = 0; attempt < maxAttempts && published < maxDocuments; attempt++)
        {
            token.ThrowIfCancellationRequested();
            PdfTextBatchResult step;
            try
            {
                step = await Submit(null, burst, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (!token.IsCancellationRequested && ex is IOException or InvalidDataException or TimeoutException)
            {
                continue;
            }

            if (step.State == "published")
            {
                results.Add(step);
                published++;
                continue;
            }

            if (step.State == "current")
            {
                results.Add(step);
                continue;
            }

            if (!step.MoreCandidates)
            {
                break;
            }
        }

        return results;
    }

    /// <summary>Extracts up to <paramref name="pagesPerBurst"/> initial digital text pages
    /// for each eligible PDF in <paramref name="documents"/> ahead of visual/OCR processing.</summary>
    public async Task<IReadOnlyList<PdfTextBatchResult>> ExtractInitialTextBurstAsync(
        IReadOnlyList<IndexedDocument> documents,
        int pagesPerBurst = InitialPageBurst,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(documents);
        if (documents.Count == 0)
        {
            return Array.Empty<PdfTextBatchResult>();
        }

        int burst = Math.Clamp(pagesPerBurst, 1, 100);
        var states = ReadCandidateStates(documents);
        long nowMs = clock.GetUtcNow().ToUnixTimeMilliseconds();
        var results = new List<PdfTextBatchResult>(documents.Count);

        foreach (var doc in documents)
        {
            token.ThrowIfCancellationRequested();
            if (doc.Bytes <= 0 || doc.Bytes > 2L * 1024 * 1024 * 1024)
            {
                continue;
            }

            int effectiveDone = 0;
            if (states.TryGetValue(doc.Path, out var state)
                && state.Stamp == doc.Stamp
                && state.Bytes == doc.Bytes
                && state.Epoch == doc.RevisionEpoch)
            {
                if ((state.Total > 0 && state.Done >= state.Total) || state.Done >= burst || state.Retry > nowMs)
                {
                    continue;
                }
                effectiveDone = state.Done;
            }

            if (!store.IsMediaCurrent(doc))
            {
                continue;
            }

            int remaining = Math.Clamp(burst - effectiveDone, 1, 100);
            try
            {
                var step = await Submit(doc, remaining, token).ConfigureAwait(false);
                results.Add(step);
            }
            catch (Exception ex) when (!token.IsCancellationRequested && ex is IOException or InvalidDataException or TimeoutException)
            {
                // RunAsync already persisted the durable retry backoff in pdf-text.sqlite.
            }
        }

        return results;
    }

    Task<PdfTextBatchResult> Submit(IndexedDocument? doc, int count, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closing, this);
            if (pending >= capacity)
            {
                rejected++;
                throw new InvalidOperationException("La cola de texto PDF está llena; el checkpoint queda pendiente.");
            }
            var request = new Request(doc, count, token);
            if (!requests.Writer.TryWrite(request))
            {
                throw new InvalidOperationException("Texto PDF no admite más trabajo.");
            }
            pending++;
            return request.Result.Task;
        }
    }

    bool ShouldRunContinuationSweep()
    {
        var now = clock.GetUtcNow();
        if (now >= quietUntil)
        {
            return true;
        }
        if (quietMetaGen is not null && store.MetadataGeneration() != quietMetaGen)
        {
            return true;
        }
        if (quietMoveGen is not null && store.MoveGeneration() != quietMoveGen)
        {
            return true;
        }
        if (quietAccessId is not null && !string.Equals(store.MoveAccessIdentity, quietAccessId, StringComparison.Ordinal))
        {
            return true;
        }
        if (earliestRetryMs != long.MaxValue && now.ToUnixTimeMilliseconds() >= earliestRetryMs)
        {
            return true;
        }
        return false;
    }

    Dictionary<string, PdfSourceState> ReadCandidateStates(IReadOnlyList<IndexedDocument> candidates)
    {
        var states = new Dictionary<string, PdfSourceState>(StringComparer.OrdinalIgnoreCase);
        if (candidates.Count == 0 || !File.Exists(store.PdfTextPath))
        {
            return states;
        }
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = store.PdfTextPath,
            Pooling = false,
            Mode = SqliteOpenMode.ReadOnly,
            DefaultTimeout = 10
        }.ToString());
        db.Open();
        using var c = db.CreateCommand();
        c.CommandText = """
            SELECT s.path, s.stamp, s.bytes, s.total, s.completed, s.retry_ms, coalesce(d.epoch, 0)
            FROM pdf_sources s
            LEFT JOIN derived_revision d ON d.path = s.path
            WHERE s.path IN (SELECT value FROM json_each($paths))
            """;
        c.Parameters.AddWithValue("$paths", JsonSerializer.Serialize(candidates.Select(d => d.Path)));
        using var r = c.ExecuteReader();
        while (r.Read())
        {
            states[r.GetString(0)] = new(
                r.GetInt64(1),
                r.GetInt64(2),
                r.GetInt32(3),
                r.GetInt32(4),
                r.GetInt64(5),
                r.GetInt64(6));
        }
        return states;
    }

    (IndexedDocument? Selected, bool HasEarlierIncomplete, bool HasTailCandidates, long NextRetryMs) SelectContinuationCandidate(
        IReadOnlyList<IndexedDocument> candidates,
        Dictionary<string, PdfSourceState> states,
        bool moreCandidates)
    {
        long nowMs = clock.GetUtcNow().ToUnixTimeMilliseconds();
        long nextRetryMs = long.MaxValue;
        var burstCandidates = new List<IndexedDocument>();
        var tailCandidates = new List<IndexedDocument>();

        foreach (var d in candidates)
        {
            if (d.Bytes <= 0 || d.Bytes > 2L * 1024 * 1024 * 1024)
            {
                continue;
            }
            int effectiveDone = 0;
            if (states.TryGetValue(d.Path, out var s)
                && s.Stamp == d.Stamp
                && s.Bytes == d.Bytes
                && s.Epoch == d.RevisionEpoch)
            {
                if (s.Total > 0 && s.Done >= s.Total)
                {
                    continue;
                }
                if (s.Retry > nowMs)
                {
                    if (s.Retry < nextRetryMs)
                    {
                        nextRetryMs = s.Retry;
                    }
                    continue;
                }
                effectiveDone = s.Done;
            }
            if (effectiveDone < InitialPageBurst)
            {
                burstCandidates.Add(d);
            }
            else
            {
                tailCandidates.Add(d);
            }
        }

        // Only evaluate IsMediaCurrent on candidates that still have unfinished,
        // non-backed-off PDF text work; skip already-completed page entries.
        foreach (var candidate in burstCandidates)
        {
            if (store.IsMediaCurrent(candidate))
            {
                bool hasEarlierTail = tailCandidates.Count > 0
                    && string.Compare(tailCandidates[0].Path, candidate.Path, StringComparison.OrdinalIgnoreCase) < 0;
                return (candidate, hasEarlierTail, tailCandidates.Count > 0, nextRetryMs);
            }
        }

        if (tailCandidates.Count > 0 && (!moreCandidates || allowingTail))
        {
            foreach (var candidate in tailCandidates)
            {
                if (store.IsMediaCurrent(candidate))
                {
                    return (candidate, false, true, nextRetryMs);
                }
            }
        }

        bool hasDeferredTail = false;
        if (tailCandidates.Count > 0 && moreCandidates && !allowingTail)
        {
            foreach (var candidate in tailCandidates)
            {
                if (store.IsMediaCurrent(candidate))
                {
                    hasDeferredTail = true;
                    break;
                }
            }
        }

        return (null, false, hasDeferredTail, nextRetryMs);
    }

    async Task RunAsync()
    {
        await foreach (var request in requests.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            lock (gate)
            {
                active++;
            }
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(request.Token, lifetime.Token);
            bool moreCandidates = false;
            bool hasEarlierIncomplete = false;
            var token = linked.Token;
            IndexedDocument? doc = request.Document;
            bool continuation = doc is null;
            PdfTextBatchResult? result = null;
            Exception? error = null;
            bool stopped = false;
            try
            {
                token.ThrowIfCancellationRequested();
                if (doc is null && ShouldRunContinuationSweep())
                {
                    quietUntil = DateTimeOffset.MinValue;
                    quietMetaGen = null;
                    quietMoveGen = null;
                    quietAccessId = null;
                    earliestRetryMs = long.MaxValue;

                    string cursor = pages.ContinuationCursor();
                    var candidates = store.PdfTextCandidates(cursor, 128, token);
                    moreCandidates = candidates.Count == 128;

                    // Preserve proof-gated relocation once per page/move-generation,
                    // rather than re-running across batches of the same long PDF.
                    if (candidates.Count > 0)
                    {
                        var moveGen = store.MoveGeneration();
                        string accessId = store.MoveAccessIdentity;
                        if (lastRelocatedCursor != cursor
                            || lastRelocatedCount != candidates.Count
                            || lastRelocatedMoveGen != moveGen
                            || !string.Equals(lastRelocatedAccessId, accessId, StringComparison.Ordinal))
                        {
                            DerivedMediaRelocation.Relocate(store, mediaDatabase, candidates, token);
                            lastRelocatedCursor = cursor;
                            lastRelocatedCount = candidates.Count;
                            lastRelocatedMoveGen = moveGen;
                            lastRelocatedAccessId = accessId;
                        }
                    }

                    var states = ReadCandidateStates(candidates);
                    var selection = SelectContinuationCandidate(candidates, states, moreCandidates);
                    doc = selection.Selected;
                    hasEarlierIncomplete = selection.HasEarlierIncomplete;
                    if (selection.NextRetryMs < earliestRetryMs)
                    {
                        earliestRetryMs = selection.NextRetryMs;
                    }
                    if (doc is null && selection.HasTailCandidates && moreCandidates && !allowingTail)
                    {
                        sawDeferredTail = true;
                    }

                    if (doc is null)
                    {
                        if (moreCandidates)
                        {
                            pages.ContinuationCursor(candidates[^1].Path);
                        }
                        else
                        {
                            pages.ContinuationCursor("");
                            if (sawDeferredTail)
                            {
                                // Deferred >InitialPageBurst PDFs remain on earlier pages:
                                // wrap immediately into the tail pass without resting 60s.
                                allowingTail = true;
                                sawDeferredTail = false;
                                sweepPublished = false;
                                moreCandidates = true;
                            }
                            else
                            {
                                allowingTail = false;
                                if (!sweepPublished)
                                {
                                    quietUntil = clock.GetUtcNow() + QuietSweep;
                                    quietMetaGen = store.MetadataGeneration();
                                    quietMoveGen = store.MoveGeneration();
                                    quietAccessId = store.MoveAccessIdentity;
                                }
                                sweepPublished = false;
                            }
                        }
                    }
                }
                if (doc is null)
                {
                    result = new("idle", null, new(0, 0)) { MoreCandidates = moreCandidates };
                }
                else
                {
                    void Current()
                    {
                        token.ThrowIfCancellationRequested();
                        if (!store.IsMediaCurrent(doc))
                        {
                            throw new SemanticSourceChangedException("El PDF cambió o quedó fuera del alcance autorizado.");
                        }
                    }
                    Current();
                    var progress = pages.Progress(doc);
                    if (progress.Total > 0 && progress.Completed >= progress.Total)
                    {
                        if (continuation && !hasEarlierIncomplete)
                        {
                            pages.ContinuationCursor(doc.Path);
                        }
                        result = new("current", doc, progress);
                    }
                    else
                    {
                        // Cap background continuation batches at InitialPageBurst while
                        // the PDF is still in its initial burst so large PDFs yield early.
                        int batchCount = continuation && progress.Completed < InitialPageBurst
                            ? Math.Min(request.Count, InitialPageBurst - progress.Completed)
                            : request.Count;
                        var batch = await reader.ReadAsync(new(doc.Path, doc.Stamp, doc.Bytes, progress.Completed + 1, batchCount), token).ConfigureAwait(false);
                        Current();
                        if (batch.TotalPages < 1
                            || batch.Pages.Count is < 1 or > 100
                            || batch.Pages.Count > batchCount
                            || batch.Pages.Any(p => p.Text is null || p.Text.Length > 4_000_000)
                            || batch.Pages.Sum(p => (long)p.Text.Length) > 4_000_000)
                        {
                            throw new InvalidDataException("Lote de texto PDF fuera de presupuesto.");
                        }
                        var proof = pages.PrepareSourceProof(doc, token);
                        Current();
                        pages.Commit(doc, progress.Completed, batch, () => !token.IsCancellationRequested && store.IsMediaCurrent(doc), proof);
                        var nextProgress = new PdfTextProgress(progress.Completed + batch.Pages.Count, batch.TotalPages);
                        if (continuation && nextProgress.Completed >= nextProgress.Total && !hasEarlierIncomplete)
                        {
                            pages.ContinuationCursor(doc.Path);
                        }
                        result = new("published", doc, nextProgress);
                        sweepPublished = true;
                        quietUntil = DateTimeOffset.MinValue;
                        quietMetaGen = null;
                        quietMoveGen = null;
                        quietAccessId = null;
                    }
                }
            }
            catch (OperationCanceledException e) when (token.IsCancellationRequested)
            {
                error = e;
                stopped = true;
            }
            catch (Exception e) when (token.IsCancellationRequested && e is IOException or SemanticSourceChangedException)
            {
                error = e;
                stopped = true;
            }
            catch (Exception e)
            {
                error = e;
                // A superseded/offline source preserves existing pages. Only a
                // current failed batch receives the durable retry deadline.
                if (doc is not null
                    && e is not SemanticSourceChangedException
                    && (e is IOException or InvalidDataException or InvalidOperationException or TimeoutException or JsonException))
                {
                    try
                    {
                        if (store.IsMediaCurrent(doc))
                        {
                            pages.Fail(doc, e.GetType().Name);
                        }
                    }
                    catch (Exception save)
                    {
                        error = save;
                    }
                }
            }
            finally
            {
                lock (gate)
                {
                    active--;
                    pending--;
                    if (stopped)
                    {
                        cancelled++;
                    }
                    else if (error is not null)
                    {
                        failed++;
                        lastFailure = error.GetType().Name;
                    }
                    else
                    {
                        completed++;
                    }
                }
                if (stopped)
                {
                    request.Result.TrySetCanceled(request.Token.IsCancellationRequested ? request.Token : new CancellationToken(true));
                }
                else if (error is not null)
                {
                    request.Result.TrySetException(error);
                }
                else
                {
                    request.Result.TrySetResult(result!);
                }
            }
        }
        await cancellationSent.Task.ConfigureAwait(false);
        lifetime.Dispose();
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
            catch (AggregateException e)
            {
                lock (gate)
                {
                    failed++;
                    lastFailure = e.GetType().Name;
                }
            }
            finally
            {
                cancellationSent.TrySetResult();
            }
        }
        return new(loop);
    }

    readonly record struct PdfSourceState(long Stamp, long Bytes, int Total, int Done, long Retry, long Epoch);

    sealed record Request(IndexedDocument? Document, int Count, CancellationToken Token)
    {
        internal TaskCompletionSource<PdfTextBatchResult> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

