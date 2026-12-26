using System.Text.Json;
using System.Threading.Channels;

namespace Scout.Core;

public sealed record PersistenceCoordinatorSnapshot(int Active, int Waiting, long BufferedBytes, long Completed,
    long Cancelled, long Failed, long Rejected, bool Closing, string? LastFailureClass);

/// <summary>Single mailbox for revision-fenced body/FTS/coverage commits. It does not
/// acquire a second background permit: the extraction owner retains its reservation
/// through this short store boundary. Other stores retain their own commit protocols.</summary>
public sealed class PersistenceCoordinator : IAsyncDisposable
{
    readonly object gate = new();
    readonly IndexStore store;
    readonly int capacity;
    readonly long byteLimit;
    readonly Channel<Request> requests;
    readonly CancellationTokenSource lifetime = new();
    readonly TaskCompletionSource cancellationSent = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly Task completion;
    int pending, active;
    long bytes, completed, cancelled, failed, rejected;
    bool closing;
    string? failureClass;

    public PersistenceCoordinator(IndexStore store, int capacity = 8, long byteLimit = 64L * 1024 * 1024)
    {
        ArgumentNullException.ThrowIfNull(store); ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(byteLimit, 1);
        this.store = store; this.capacity = capacity; this.byteLimit = byteLimit;
        requests = Channel.CreateBounded<Request>(new BoundedChannelOptions(capacity)
        { SingleReader = true, SingleWriter = false, AllowSynchronousContinuations = false, FullMode = BoundedChannelFullMode.Wait });
        completion = Task.Run(RunAsync);
    }

    public PersistenceCoordinatorSnapshot Snapshot
    { get { lock (gate) return new(active, pending - active, bytes, completed, cancelled, failed, rejected, closing, failureClass); } }

    internal Task<ExtractionCommitResult> CommitAsync(PreparedExtraction extraction, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closing, this);
            if (pending >= capacity || extraction.PayloadBytes > byteLimit - bytes)
            { rejected++; throw new BackendResourceBudgetException(); }
            var request = new Request(extraction, token);
            if (!requests.Writer.TryWrite(request)) throw new InvalidOperationException("La cola de confirmaciones no admite más trabajo.");
            pending++; bytes += extraction.PayloadBytes; return request.Result.Task;
        }
    }

    async Task RunAsync()
    {
        var batch = new List<Request>(8);
        await foreach (var first in requests.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            batch.Clear();
            batch.Add(first);
            while (batch.Count < 8 && requests.Reader.TryRead(out var extra))
            {
                batch.Add(extra);
            }

            if (batch.Count == 1)
            {
                await ProcessSingleAsync(first).ConfigureAwait(false);
                continue;
            }

            await ProcessBatchAsync(batch).ConfigureAwait(false);
        }
        await cancellationSent.Task.ConfigureAwait(false);
        lifetime.Dispose();
    }

    async Task ProcessSingleAsync(Request request)
    {
        ExtractionCommitResult? result = null; Exception? failure = null; bool wasCancelled = false;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(request.Token, lifetime.Token);
        lock (gate) active++;
        using var health = store.Health.Begin(ScoutComponent.PersistenceBody);
        try { linked.Token.ThrowIfCancellationRequested(); result = await store.PublishExtractionAsync(request.Extraction, linked.Token).ConfigureAwait(false); }
        catch (OperationCanceledException error) when (linked.IsCancellationRequested) { failure = error; wasCancelled = true; }
        catch (Exception error) { failure = error; }
        finally
        {
            lock (gate)
            {
                pending--; active--; bytes -= request.Extraction.PayloadBytes;
                if (wasCancelled) cancelled++;
                else if (failure is not null) { failed++; failureClass = failure.GetType().Name; }
                else completed++;
            }
            if (wasCancelled) health.Cancel();
            else if (failure is not null) health.Fail(failure);
            else if (result?.State == ExtractionCommitState.Published) health.Succeed();
            else health.Defer();
            if (wasCancelled) request.Result.TrySetCanceled(request.Token.IsCancellationRequested ? request.Token : new CancellationToken(true));
            else if (failure is not null) request.Result.TrySetException(failure);
            else request.Result.TrySetResult(result!);
        }
    }

    async Task ProcessBatchAsync(List<Request> batch)
    {
        var runnable = new List<Request>(batch.Count);
        foreach (var req in batch)
        {
            if (req.Token.IsCancellationRequested || lifetime.IsCancellationRequested)
            {
                lock (gate) active++;
                using var cancelledHealth = store.Health.Begin(ScoutComponent.PersistenceBody);
                lock (gate) { pending--; active--; bytes -= req.Extraction.PayloadBytes; cancelled++; }
                cancelledHealth.Cancel();
                req.Result.TrySetCanceled(req.Token.IsCancellationRequested ? req.Token : new CancellationToken(true));
            }
            else
            {
                runnable.Add(req);
            }
        }
        if (runnable.Count == 0) return;
        if (runnable.Count == 1)
        {
            await ProcessSingleAsync(runnable[0]).ConfigureAwait(false);
            return;
        }

        ExtractionCommitResult[]? results = null;
        Exception? failure = null;
        bool wasCancelled = false;
        lock (gate) active += runnable.Count;
        using var health = store.Health.Begin(ScoutComponent.PersistenceBody);
        try
        {
            lifetime.Token.ThrowIfCancellationRequested();
            var extractions = runnable.Select(r => r.Extraction).ToArray();
            results = await store.PublishExtractionBatchAsync(extractions, lifetime.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (lifetime.IsCancellationRequested) { failure = error; wasCancelled = true; }
        catch (Exception error) { failure = error; }
        finally
        {
            bool anyPublished = false;
            for (int i = 0; i < runnable.Count; i++)
            {
                var req = runnable[i];
                var res = results is not null ? results[i] : null;
                if (res?.State == ExtractionCommitState.Published) anyPublished = true;
                lock (gate)
                {
                    pending--; active--; bytes -= req.Extraction.PayloadBytes;
                    if (wasCancelled) cancelled++;
                    else if (failure is not null) { failed++; failureClass = failure.GetType().Name; }
                    else completed++;
                }
                if (wasCancelled) req.Result.TrySetCanceled(req.Token.IsCancellationRequested ? req.Token : new CancellationToken(true));
                else if (failure is not null) req.Result.TrySetException(failure);
                else req.Result.TrySetResult(res!);
            }
            if (wasCancelled) health.Cancel();
            else if (failure is not null) health.Fail(failure);
            else if (anyPublished) health.Succeed();
            else health.Defer();
        }
    }

    public ValueTask DisposeAsync()
    {
        bool stop;
        lock (gate) { stop = !closing; closing = true; if (stop) requests.Writer.TryComplete(); }
        if (stop)
        {
            try { lifetime.Cancel(); }
            catch (AggregateException error) { lock (gate) { failed++; failureClass = error.GetType().Name; } }
            finally { cancellationSent.TrySetResult(); }
        }
        return new(completion);
    }

    sealed record Request(PreparedExtraction Extraction, CancellationToken Token)
    {
        internal TaskCompletionSource<ExtractionCommitResult> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

internal sealed class PreparedExtraction : IDisposable
{
    internal ExtractionRevision Revision { get; }
    internal ContentExtraction Content { get; }
    internal FileStream? Source { get; }
    internal ContentIdentity.Verified? VerifiedContent { get; }
    internal string SecurityScope { get; }
    internal string UnitsJson { get; }
    internal string MediaJson { get; }
    internal long PayloadBytes { get; }
    PreparedExtraction(ExtractionRevision revision, ContentExtraction content, FileStream? source, ContentIdentity.Verified? verifiedContent, string securityScope, string units, string media)
    {
        Revision = revision; Content = content; Source = source; VerifiedContent = verifiedContent; SecurityScope = securityScope; UnitsJson = units; MediaJson = media;
        PayloadBytes = checked(2L * (content.Text.Length + units.Length + media.Length));
    }
    internal static PreparedExtraction Create(ExtractionRevision revision, ContentExtraction content, FileStream? source, ContentIdentity.Verified? verifiedContent = null, string securityScope = "local-user")
    {
        if (content is null || content.Text is null || content.Text.Length > ContentReader.MaxTextChars || content.BodyVersion < 0
            || string.IsNullOrWhiteSpace(content.ExtractorProfile) || content.ExtractorProfile.Length > 4096 || content.Reason is null
            || content.Reason.Length > 16384 || content.Units is null || content.Units.Count > 100_000 || (content.Media?.Count ?? 0) > 100_000
            || !Enum.IsDefined(content.Coverage)) throw new InvalidDataException("Contrato de extracción inválido.");
        var captured = content with { Units = content.Units.ToArray(), Media = content.Media?.ToArray() };
        foreach (var unit in captured.Units)
            if (unit is null || unit.StartUtf16 < 0 || unit.LengthUtf16 < 0 || unit.StartUtf16 > captured.Text.Length - unit.LengthUtf16)
                throw new InvalidDataException("Localizador de extracción inválido.");
        foreach (var evidence in captured.Media ?? [])
            if (evidence is null || evidence.StartUtf16 < 0 || evidence.LengthUtf16 < 0 || evidence.StartUtf16 > captured.Text.Length - evidence.LengthUtf16)
                throw new InvalidDataException("Evidencia de extracción inválida.");
        string units = JsonSerializer.Serialize(captured.Units), media = JsonSerializer.Serialize(captured.Media ?? []);
        if (units.Length + (long)media.Length > 16L * 1024 * 1024) throw new InvalidDataException("Manifiesto de extracción excesivo.");
        return new(revision, captured, source, verifiedContent, securityScope, units, media);
    }
    // The caller owns the source handle and retains it through the commit. Keeping
    // the result's lifetime explicit avoids making persistence own a producer file.
    public void Dispose() { }
}
