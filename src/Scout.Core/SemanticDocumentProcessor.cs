using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Scout.Core;

public enum SemanticDocumentState { Deferred, Changed, Partial, Committed }
public sealed record SemanticDocumentResult(SemanticDocumentState State, int Completed, int Total);
public sealed record SemanticDocumentEncoding(SemanticBatchEncoding Batch, double LoadMs = 0, double EncodeMs = 0, int Microbatch = 0, bool Calibration = false);
public sealed record SemanticDocumentOptions(bool Continuing = false, bool Automatic = false, bool Economic = false, int InitialBudget = 30, bool BoundedQuantum = false, SemanticEpochCommitter? EpochCommitter = null);
public sealed record SemanticDocumentProgress(string Phase, int Completed, int Total, int Advanced, int Reused, int Encoded, int CacheHits, int DuplicateHits,
    double LoadMs, double EncodeMs, double SaveMs, int Microbatch, double BatchSeconds, bool Calibration);

// No WPF dependency: the host supplies admission/power/resource policy and observes
// progress. The processor owns leases, exact-input resumption and publication.
public sealed class SemanticDocumentHost
{
    public required Func<CancellationToken, Action, Task> Wait { get; init; }
    public required Func<CancellationToken, Task> CheckBudget { get; init; }
    public required SemanticResourceBudget Budget { get; init; }
    public required Action<string[]> ObserveBatch { get; init; }
    public required Func<string[], CancellationToken, Task<SemanticDocumentEncoding>> Encode { get; init; }
    public Action<string>? ObserveBody {get;init;}
    public Func<bool> ShouldYield { get; init; }=()=>false;
    public Action<SemanticDocumentProgress>? Progress { get; init; }
}

public sealed class SemanticDocumentProcessor(IndexStore source, SemanticStore vectors, SemanticJobStore? jobs, SemanticEmbeddingCache cache, string profile, int dimension)
{
    public SemanticDocumentProcessor(IndexStore source, SemanticStore vectors, SemanticEmbeddingCache cache, string profile, int dimension)
        : this(source, vectors, null, cache, profile, dimension) { }

    readonly DurableWorkGraph workGraph = source.WorkGraph;

    internal sealed record PreparedTextPlan(
        string Group,
        string Encoded,
        string Published,
        long PayloadBytes,
        (string Id, string Family, int Priority, WorkCostEstimate Cost)[] Stages,
        DurableWorkGraph Graph,
        IReadOnlyList<string>? PrecomputedChunks = null);

    internal IReadOnlyList<string> PrepareChunks(IndexedDocument doc, string body) => Chunks(doc, body);

    // Planning persists identities and resource estimates without claiming a lease or
    // retaining document text. The global dispatcher can compare text and media before
    // either domain starts work. The body digest preserves the existing source IDs.
    public string PreparePlan(IndexedDocument doc, string? body, SemanticDocumentOptions options, SemanticResourceBudget budget, DurableWorkGraph? graph = null)
        => PreparePlanDetails(doc, body, options, budget, graph).Group;

    internal string ComputeSourceGroup(IndexedDocument doc, string? body) =>
        DurableWorkGraph.Source(doc, profile + "|" + (body is null ? "missing" : NativeHashing.BodyDigest128(body)));

    string ComputeLegacySourceGroup(IndexedDocument doc, string? body) =>
        DurableWorkGraph.Source(doc, profile + "|" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(body ?? ""))));

    internal PreparedTextPlan PreparePlanDetails(IndexedDocument doc, string? body, SemanticDocumentOptions options, SemanticResourceBudget budget, DurableWorkGraph? graph = null)
    {
        graph ??= workGraph;
        var plan = BuildPlan(graph, doc, body, options, budget);
        if (!vectors.Current(doc, profile)) graph.InvalidateMaterialization(plan.Encoded);
        return plan;
    }

    internal PreparedTextPlan BuildUnregisteredBulkPlan(IndexedDocument doc, string? body, SemanticResourceBudget budget, IReadOnlyList<string> precomputedChunks)
    {
        string group = ComputeSourceGroup(doc, body);
        long bodyBytes = body is null ? 0 : SemanticResourceBudget.TextBytes(body);
        long vectorBytes = checked((1 + bodyBytes / 2688) * dimension * sizeof(float));
        long payloadBytes = checked(bodyBytes * 2 + vectorBytes + budget.BatchBytes);
        return new(group, group + "/embedding", group + "/publish", payloadBytes, Array.Empty<(string, string, int, WorkCostEstimate)>(), workGraph, precomputedChunks);
    }

    PreparedTextPlan BuildPlan(DurableWorkGraph graph, IndexedDocument doc, string? body, SemanticDocumentOptions options, SemanticResourceBudget budget)
    {
        string group = ComputeSourceGroup(doc, body);
        // Admission budgets describe bounded payloads, not resident model memory or
        // total file I/O. Physical reads remain paced in the content reader.
        long bodyBytes = body is null ? 0 : SemanticResourceBudget.TextBytes(body);
        long vectorBytes = checked((1 + bodyBytes / 2688) * dimension * sizeof(float));
        long payloadBytes = checked(bodyBytes * 2 + vectorBytes + budget.BatchBytes);
        // The dispatcher routes an execution quantum, not an isolated metadata
        // receipt. Uniform entry priorities keep a continuation comparable to a new
        // document; only cheap final reconciliation has a higher priority.
        int priority = options.Automatic ? 0 : 10;
        string encoded = group + "/embedding";
        string published = group + "/publish";
        var stages = new[]
        {
            (Id: encoded, Family: "text/embedding", Priority: 10, Cost: new WorkCostEstimate(MemoryBytes: payloadBytes)),
            (Id: published, Family: "text/publication", Priority: 100, Cost: new WorkCostEstimate())
        };
        graph.RegisterPlan(group, doc, profile,
        [
            ("embedding", [], new("text/embedding", priority + 10, new(MemoryBytes: payloadBytes))),
            ("publish", [encoded], new("text/publication", priority + 100, new()))
        ]);
        return new(group, encoded, published, payloadBytes, stages, graph);
    }

    public Task<SemanticDocumentResult> ProcessAsync(IndexedDocument doc, string? body, SemanticDocumentOptions options, SemanticDocumentHost host, CancellationToken token)
        => ProcessAsync(doc, body, options, host, preparedPlan: null, token);

    internal async Task<SemanticDocumentResult> ProcessAsync(IndexedDocument doc, string? body, SemanticDocumentOptions options, SemanticDocumentHost host, PreparedTextPlan? preparedPlan, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!source.IsCurrent(doc)) return new(SemanticDocumentState.Changed, 0, 0);
        var graph = preparedPlan?.Graph ?? workGraph;
        var plan = preparedPlan ?? BuildPlan(graph, doc, body, options, host.Budget);
        string encoded = plan.Encoded, published = plan.Published;
        long payloadBytes = plan.PayloadBytes;
        // Another dispatcher may have finished after our advisory selection. Its
        // publication is authoritative; do not reopen an already current job.
        if (!vectors.Current(doc, profile) && body is not null)
        {
            vectors.TryPromoteMatchingEpochBatch(source, [doc], profile, dimension, token,
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [doc.Path] = body });
        }
        if (vectors.Current(doc, profile))
        {
            bool Current() => source.IsCurrent(doc);
            jobs?.ReconcilePublished(doc, profile, () => Current() && vectors.Current(doc, profile), token);
            if (graph.ClaimScheduled(encoded, ResourceGovernor.Process.WorkBudget, token) is { } recovered)
                graph.Complete(recovered, "recovered-vector-publication", Current);
            if (graph.ClaimScheduled(published, ResourceGovernor.Process.WorkBudget, token) is { } receipt)
                graph.Complete(receipt, "reconciled-vector-receipt", Current);
            int count = (preparedPlan?.PrecomputedChunks ?? Chunks(doc, body ?? "")).Count;
            return new(SemanticDocumentState.Committed, count, count);
        }
        if (options.EpochCommitter is { } epochCommitter && !options.Continuing && !string.IsNullOrWhiteSpace(body))
        {
            var bulkChunks = preparedPlan?.PrecomputedChunks ?? Chunks(doc, body);
            if (bulkChunks.Count is > 0 and <= SemanticEpochCommitter.BulkMaxChunksPerDocument)
            {
                return await ProcessBulkEpochAsync(doc, body, bulkChunks, plan.Group, options, host, epochCommitter, token).ConfigureAwait(false);
            }
        }
        var contentProof = await source.EnsureContentAsync(doc, "local-user", token).ConfigureAwait(false);
        if (contentProof.State == "revision_changed") return new(SemanticDocumentState.Changed, 0, 0);
        if (contentProof.State is "access_denied" or "unavailable") return new(SemanticDocumentState.Deferred, 0, 0);

        WorkLease? active = null;
        bool immediateRetry = false;
        string? yieldReason = "resume-at-checkpoint";
        TimeSpan? yieldDelay = null;
        WorkLeaseHeartbeat? heartbeat = null;
        try
        {
            token.ThrowIfCancellationRequested();
            bool Current() => source.IsCurrent(doc);
            // A durable receipt cannot stand in for vectors lost from the sidecar.
            // Reopen the materialization boundary before recomputing its output.
            if (!vectors.Current(doc, profile)) graph.InvalidateMaterialization(encoded);
            if (!graph.Completed(encoded))
            {
                if (jobs is null && graph.Paused) return new(SemanticDocumentState.Deferred, 0, 0);
                active = graph.ClaimScheduled(encoded, ResourceGovernor.Process.WorkBudget, token);
                if (active is null) return new(SemanticDocumentState.Deferred, 0, 0);
            }
            var originalProgress = host.Progress;
            if (active is not null) heartbeat = new WorkLeaseHeartbeat(graph, active, token);
            double encodeMilliseconds = 0;
            bool encodedUnit = false;
            void Renew() => heartbeat?.Check();
            var wrapped = new SemanticDocumentHost
            {
                Wait = async (ct, check) => { await host.Wait(ct, () => { check(); Renew(); }); Renew(); },
                CheckBudget = host.CheckBudget, Budget = host.Budget, ObserveBatch = host.ObserveBatch,
                Encode = async (texts, ct) =>
                {
                    var batch = await host.Encode(texts, ct);
                    // Backend metrics exclude live admission and user-pause waits.
                    // A cache-only batch is not a zero-cost inference sample.
                    double measured = batch.EncodeMs + batch.LoadMs;
                    if (batch.Batch.EncodedInputs > 0 && double.IsFinite(measured) && measured >= 0)
                    { encodeMilliseconds += measured; encodedUnit = true; }
                    return batch;
                },
                ShouldYield = host.ShouldYield, Progress = originalProgress
            };
            var result = await ProcessCoreAsync(doc, body, options, wrapped, preparedPlan?.PrecomputedChunks, graph, active, heartbeat?.Token ?? token);
            heartbeat?.Check();
            if (result.State == SemanticDocumentState.Partial)
            {
                immediateRetry = true;
                yieldReason = null;
            }
            else if (result.State == SemanticDocumentState.Deferred)
            {
                immediateRetry = true;
                yieldReason = null;
            }
            if (encodedUnit && result.State is SemanticDocumentState.Committed or SemanticDocumentState.Partial)
                graph.RecordCost("text/embedding", new(encodeMilliseconds, MemoryBytes: payloadBytes));
            if (result.State == SemanticDocumentState.Committed)
            {
                if (active is not null) { heartbeat!.Complete("vectors-committed", Current); active = null; }
                if (!graph.Completed(published) && graph.ClaimScheduled(published, ResourceGovernor.Process.WorkBudget, token) is { } publication)
                    graph.Complete(publication, "publication-reconciled", Current);
            }
            return result;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { immediateRetry = true; throw; }
        catch (SemanticSourceChangedException) { return new(SemanticDocumentState.Changed, 0, 0); }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            yieldReason = doc.Title + " · " + error.Message;
            yieldDelay = TimeSpan.FromMinutes(30);
            throw;
        }
        finally
        {
            if (heartbeat is not null) await heartbeat.DisposeAsync();
            if (active is not null)
                try { graph.Yield(active, yieldReason, immediateRetry ? TimeSpan.Zero : yieldDelay); }
                catch (SemanticSourceChangedException) { }
        }
    }
    async Task<SemanticDocumentResult> ProcessBulkEpochAsync(
        IndexedDocument doc,
        string body,
        IReadOnlyList<string> chunks,
        string sourceGroup,
        SemanticDocumentOptions options,
        SemanticDocumentHost host,
        SemanticEpochCommitter committer,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var proof = await source.EnsureContentAsync(doc, "local-user", token).ConfigureAwait(false);
        if (proof.State == "revision_changed") return new(SemanticDocumentState.Changed, 0, 0);
        if (proof.State is "access_denied" or "unavailable") return new(SemanticDocumentState.Deferred, 0, 0);
        SemanticResourceBudget.ValidateBody(body);

        string inputTitle = profile.Contains("|ipc-b11671-v1", StringComparison.Ordinal) ? "document" : doc.Title;
        var texts = new string[chunks.Count];
        for (int i = 0; i < chunks.Count; i++)
        {
            texts[i] = "title: " + inputTitle + " | text: " + chunks[i];
        }

        await host.Wait(token, static () => { }).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (host.ShouldYield()) return new(SemanticDocumentState.Deferred, 0, chunks.Count);
        await host.CheckBudget(token).ConfigureAwait(false);
        if (!await Task.Run(() => source.IsCurrent(doc), token).ConfigureAwait(false))
            return new(SemanticDocumentState.Changed, 0, chunks.Count);

        host.ObserveBody?.Invoke(body);
        host.Progress?.Invoke(new("prepared", 0, chunks.Count, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, false));
        host.Progress?.Invoke(new("encoding", 0, chunks.Count, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, false));

        var watch = Stopwatch.StartNew();
        var allVectors = new float[chunks.Count][];
        int encodedInputs = 0;
        int cacheHits = 0;
        int duplicateHits = 0;
        double loadMs = 0;
        double encodeMs = 0;
        int microbatch = 0;
        bool calibration = false;

        var reusable = vectors.Reusable(doc, profile, dimension, inputTitle);
        var missingIndices = new List<int>(chunks.Count);
        for (int i = 0; i < chunks.Count; i++)
        {
            if (reusable.TryGetValue(chunks[i], out var existingVector))
            {
                allVectors[i] = existingVector;
                cacheHits++;
            }
            else
            {
                missingIndices.Add(i);
            }
        }

        string[] missingTexts = Array.Empty<string>();
        float[][] missingVectors = Array.Empty<float[]>();
        if (missingIndices.Count > 0)
        {
            var missingChunks = new string[missingIndices.Count];
            missingTexts = new string[missingIndices.Count];
            missingVectors = new float[missingIndices.Count][];
            for (int i = 0; i < missingIndices.Count; i++)
            {
                int index = missingIndices[i];
                missingChunks[i] = chunks[index];
                missingTexts[i] = texts[index];
            }

            int offset = 0;
            while (offset < missingChunks.Length)
            {
                if (offset > 0)
                {
                    await host.Wait(token, static () => { }).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if (host.ShouldYield()) return new(SemanticDocumentState.Deferred, 0, chunks.Count);
                    await host.CheckBudget(token).ConfigureAwait(false);
                    if (!await Task.Run(() => source.IsCurrent(doc), token).ConfigureAwait(false))
                        return new(SemanticDocumentState.Changed, 0, chunks.Count);
                }

                int take = host.Budget.BatchCount(inputTitle, missingChunks, offset, SemanticResourceBudget.MaxBatchInputs);
                string[] sliceTexts = offset == 0 && take == missingTexts.Length ? missingTexts : missingTexts[offset..(offset + take)];
                host.ObserveBatch(sliceTexts);

                SemanticDocumentEncoding sliceResult;
                try
                {
                    sliceResult = await host.Encode(sliceTexts, token).ConfigureAwait(false);
                }
                catch (BackendResourceBudgetException)
                {
                    host.Progress?.Invoke(new("deferred", cacheHits + offset, chunks.Count, cacheHits + offset, cacheHits + duplicateHits, encodedInputs,
                        cacheHits, duplicateHits, loadMs, encodeMs, 0, microbatch, watch.Elapsed.TotalSeconds, calibration));
                    return new(SemanticDocumentState.Deferred, 0, chunks.Count);
                }

                if (sliceResult.Batch.Vectors.Length != take)
                    throw new InvalidOperationException("El lote no coincide con el plan de fragmentos.");

                for (int k = 0; k < take; k++)
                {
                    var vector = sliceResult.Batch.Vectors[k];
                    missingVectors[offset + k] = vector;
                    allVectors[missingIndices[offset + k]] = vector;
                }
                encodedInputs += sliceResult.Batch.EncodedInputs;
                cacheHits += sliceResult.Batch.CacheHits;
                duplicateHits += sliceResult.Batch.DuplicateHits;
                loadMs += sliceResult.LoadMs;
                encodeMs += sliceResult.EncodeMs;
                if (sliceResult.Microbatch > 0) microbatch = sliceResult.Microbatch;
                calibration |= sliceResult.Calibration;
                offset += take;
            }
        }
        watch.Stop();

        if (!await Task.Run(() => source.IsCurrent(doc), token).ConfigureAwait(false))
            return new(SemanticDocumentState.Changed, 0, chunks.Count);

        bool writeCache = encodedInputs > 0 || duplicateHits > 0;
        var cacheInputs = writeCache ? missingTexts : Array.Empty<string>();
        var cacheVectors = writeCache ? missingVectors : Array.Empty<float[]>();

        committer.Enqueue(new(doc, profile, sourceGroup, chunks, allVectors, dimension, inputTitle, cacheInputs, cacheVectors));
        int reused = cacheHits + duplicateHits;
        host.Progress?.Invoke(new("committed", chunks.Count, chunks.Count, chunks.Count, reused, encodedInputs,
            cacheHits, duplicateHits, loadMs, encodeMs, 0, microbatch, watch.Elapsed.TotalSeconds, calibration));
        if (options.Economic) await Task.Delay(100, token).ConfigureAwait(false);
        return new(SemanticDocumentState.Committed, chunks.Count, chunks.Count);
    }

    public static WorkRecoveryResult ReconcilePublished(IndexStore source, SemanticStore vectors, string profile, CancellationToken token,SemanticJobStore? jobs=null)
    {
        var graph = source.WorkGraph;
        return new WorkRecoveryCoordinator(graph).Run(profile,new TextRecoveryStore(source,vectors,profile,jobs),ResourceGovernor.Process.WorkBudget,token:token);
    }
    sealed class TextRecoveryStore(IndexStore source,SemanticStore vectors,string profile,SemanticJobStore? jobs):IWorkRecoveryStore
    {
        public bool IsCurrent(WorkBinding binding)=>source.IsCurrent(binding.Document);
        public MaterializationEvidence Inspect(WorkBinding binding,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();var doc=binding.Document;
            if(!IsCurrent(binding))return new(MaterializationState.Obsolete,"embedding");
            var body=source.DocumentBodySnapshot(doc);if(body is null)return new(MaterializationState.Obsolete,"embedding");
            string expected = DurableWorkGraph.Source(doc, profile + "|" + NativeHashing.BodyDigest128(body));
            if (expected != binding.Source)
            {
                string legacy = DurableWorkGraph.Source(doc, profile + "|" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(body))));
                if (legacy != binding.Source) return new(MaterializationState.Obsolete, "embedding");
            }
            bool present=vectors.Current(doc,profile);
            if(present)jobs?.ReconcilePublished(doc,profile,()=>source.IsCurrent(doc)&&vectors.Current(doc,profile),token);
            return new(present?MaterializationState.Present:MaterializationState.Missing,"embedding");
        }
    }
    internal static IReadOnlyList<string> SelectChunks(string path, string profile, string body) =>
        SearchQuery.IsCode(path) ? CodeEvidence.Chunks(body) : SemanticMath.Chunks(body);

    IReadOnlyList<string> Chunks(IndexedDocument doc, string body) => SelectChunks(doc.Path, profile, body);

    const int LargeDocumentChunkThreshold = 64;
    const int LargeDocumentCheckpointStride = 128;

    sealed record PendingCheckpointSegment(int Start, string[] Texts, float[][] Vectors, string[]? Chunks, bool WriteCache);

    async Task<SemanticDocumentResult> ProcessCoreAsync(IndexedDocument doc, string? body, SemanticDocumentOptions options, SemanticDocumentHost host, IReadOnlyList<string>? precomputedChunks, DurableWorkGraph graph, WorkLease? graphLease, CancellationToken token)
    {
        if (options.InitialBudget < 1) throw new ArgumentOutOfRangeException(nameof(options));
        token.ThrowIfCancellationRequested();
        SemanticJobLease? lease = jobs is not null
            ? await Task.Run(() => jobs.Claim(jobs.Enqueue(doc, profile, rebuildMissing: true)), token)
            : null;
        if (jobs is not null && lease is null) return new(SemanticDocumentState.Deferred, 0, 0);
        if (jobs is null && graphLease is null && !vectors.Current(doc, profile)) return new(SemanticDocumentState.Deferred, 0, 0);
        await using var job = lease is not null ? new SemanticJobSession(jobs!, lease) : null;
        if (string.IsNullOrWhiteSpace(body))
        {
            if (lease is not null) jobs!.Retry(lease, "body-unavailable", TimeSpan.FromMinutes(1));
            else if (graphLease is not null) graph.Yield(graphLease, "body-unavailable", TimeSpan.FromMinutes(1));
            return new(SemanticDocumentState.Deferred, 0, 0);
        }
        SemanticResourceBudget.ValidateBody(body);
        var inputTitleTask = Task.Run(() => vectors.InputTitle(doc, profile), token);
        var chunksTask = precomputedChunks is not null
            ? Task.FromResult(precomputedChunks)
            : Task.Run(() => Chunks(doc, body), token);
        await Task.WhenAll(inputTitleTask, chunksTask);
        string inputTitle = inputTitleTask.Result;
        var chunks = chunksTask.Result;
        var bindTask = Task.Run(() =>
        {
            var plan = SemanticInputPlan.ForText(inputTitle, chunks);
            if (lease is not null) jobs!.BindInputPlan(lease, plan, () => source.IsCurrent(doc));
            else if (graphLease is not null) graph.BindInputPlan(graphLease, plan, () => source.IsCurrent(doc));
        }, token);
        var savedTask = Task.Run(() => vectors.PendingVerified(doc, profile, dimension, chunks, inputTitle), token);
        var reusableTask = Task.Run(() => vectors.Reusable(doc, profile, dimension, inputTitle), token);
        await Task.WhenAll(bindTask, savedTask, reusableTask);
        var saved = savedTask.Result;
        var reusable = reusableTask.Result;
        var output = new List<float[]>(chunks.Count);
        int offset = 0, advanced = 0, reused = 0, encoded = 0, cacheHits = 0, duplicates = 0, microbatch = 0;
        double loadMs = 0, encodeMs = 0, saveMs = 0, batchSeconds = 0; bool calibration = false;
        int budget = options.Continuing ? int.MaxValue : options.Automatic ? Math.Max(options.InitialBudget, saved.Count + options.InitialBudget) : options.InitialBudget;
        int quantumWork = 0;
        // This signal crosses the single asynchronous checkpoint writer boundary.
        int invalid = 0; bool changed = false;
        (int Offset, string[] Texts)? prefetchedBatch = null;
        Task<(int Offset, string[] Texts)?>? prefetchTask = null;
        bool batchLargeCheckpoints = chunks.Count > LargeDocumentChunkThreshold;
        var pendingSegments = batchLargeCheckpoints ? new List<PendingCheckpointSegment>() : null;
        int pendingSegmentChunks = 0;
        void Notify(string phase) => host.Progress?.Invoke(new(phase, offset, chunks.Count, advanced, reused, encoded, cacheHits, duplicates, loadMs, encodeMs, Volatile.Read(ref saveMs), microbatch, batchSeconds, calibration));
        Notify("prepared");
        try
        {
            await SemanticBatchPipeline.RunAsync(async checkpoints =>
            {
                async Task FlushBufferedCheckpointsAsync(bool skipPendingVectors, CancellationToken flushToken)
                {
                    if (pendingSegments is null || pendingSegments.Count == 0) return;
                    var segments = pendingSegments.ToArray();
                    pendingSegments.Clear();
                    pendingSegmentChunks = 0;

                    int cacheInputCount = 0;
                    bool hasPendingVectors = false;
                    foreach (var seg in segments)
                    {
                        if (seg.WriteCache) cacheInputCount += seg.Texts.Length;
                        if (!skipPendingVectors && seg.Chunks is not null) hasPendingVectors = true;
                    }
                    if (cacheInputCount == 0 && !hasPendingVectors) return;

                    string[]? combinedCacheTexts = null;
                    float[][]? combinedCacheVectors = null;
                    if (cacheInputCount > 0)
                    {
                        combinedCacheTexts = new string[cacheInputCount];
                        combinedCacheVectors = new float[cacheInputCount][];
                        int pos = 0;
                        foreach (var seg in segments)
                        {
                            if (!seg.WriteCache) continue;
                            Array.Copy(seg.Texts, 0, combinedCacheTexts, pos, seg.Texts.Length);
                            Array.Copy(seg.Vectors, 0, combinedCacheVectors, pos, seg.Vectors.Length);
                            pos += seg.Texts.Length;
                        }
                    }

                    List<(int Start, float[][] Vectors, string[] Chunks)>? mergedPending = null;
                    int maxEnd = 0;
                    if (hasPendingVectors)
                    {
                        mergedPending = new List<(int, float[][], string[])>();
                        int idx = 0;
                        while (idx < segments.Length)
                        {
                            var first = segments[idx];
                            if (first.Chunks is null) { idx++; continue; }
                            int runStart = first.Start;
                            int runLen = first.Vectors.Length;
                            int endIdx = idx + 1;
                            while (endIdx < segments.Length
                                && segments[endIdx].Chunks is not null
                                && segments[endIdx].Start == runStart + runLen)
                            {
                                runLen += segments[endIdx].Vectors.Length;
                                endIdx++;
                            }
                            if (endIdx == idx + 1)
                            {
                                mergedPending.Add((runStart, first.Vectors, first.Chunks));
                            }
                            else
                            {
                                var runVectors = new float[runLen][];
                                var runChunks = new string[runLen];
                                int pos = 0;
                                for (int k = idx; k < endIdx; k++)
                                {
                                    Array.Copy(segments[k].Vectors, 0, runVectors, pos, segments[k].Vectors.Length);
                                    Array.Copy(segments[k].Chunks!, 0, runChunks, pos, segments[k].Chunks!.Length);
                                    pos += segments[k].Vectors.Length;
                                }
                                mergedPending.Add((runStart, runVectors, runChunks));
                            }
                            maxEnd = Math.Max(maxEnd, runStart + runLen);
                            idx = endIdx;
                        }
                    }

                    await checkpoints.QueueSaveAsync(saveToken =>
                    {
                        saveToken.ThrowIfCancellationRequested(); job?.Check();
                        if (Volatile.Read(ref invalid) != 0) return Task.CompletedTask;
                        var watch = Stopwatch.StartNew();
                        if (combinedCacheTexts is not null && combinedCacheVectors is not null)
                        {
                            if (!source.IsCurrent(doc)) { Volatile.Write(ref invalid, 1); return Task.CompletedTask; }
                            cache.Put(profile, dimension, combinedCacheTexts, combinedCacheVectors, saveToken);
                            saveToken.ThrowIfCancellationRequested();
                        }
                        if (mergedPending is { Count: > 0 })
                        {
                            bool CheckCurrent()
                            {
                                if (Volatile.Read(ref invalid) != 0) return false;
                                if (source.IsCurrent(doc)) return true;
                                Volatile.Write(ref invalid, 1);
                                return false;
                            }
                            void SaveRuns()
                            {
                                foreach (var run in mergedPending)
                                    vectors.SavePending(doc, profile, run.Start, run.Vectors, dimension, run.Chunks, inputTitle);
                            }
                            if (lease is not null)
                                jobs!.Checkpoint(lease, maxEnd, CheckCurrent, SaveRuns);
                            else if (graphLease is not null)
                                graph.Checkpoint(graphLease, maxEnd, CheckCurrent, SaveRuns);
                        }
                        saveMs += watch.Elapsed.TotalMilliseconds; return Task.CompletedTask;
                    }, flushToken);
                }

                try
                {
                while (offset < chunks.Count && (options.BoundedQuantum ? saved.ContainsKey(offset) || quantumWork < options.InitialBudget : offset < budget))
                {
                    await host.Wait(token, () => { checkpoints.ThrowIfFailed(); job?.Check(); });
                    token.ThrowIfCancellationRequested(); if (host.ShouldYield()) break; job?.Check(); await host.CheckBudget(token);
                    if (Volatile.Read(ref invalid) != 0) { changed = true; break; }
                    if (saved.TryGetValue(offset, out var restored))
                    {
                        output.Add(restored); if (!options.Continuing) advanced++;
                        offset++; Notify("restored"); continue;
                    }
                    bool reuse = reusable.TryGetValue(chunks[offset], out var identical);
                    int desired = options.Economic && !reuse ? 1 : SemanticResourceBudget.TextBatchSize(ResourceGovernor.Process.InferencePolicy);
                    int available = options.BoundedQuantum ? options.InitialBudget - quantumWork : budget - offset;
                    int take = reuse
                        ? Math.Min(64, Math.Min(chunks.Count - offset, available))
                        : Math.Min(host.Budget.BatchCount(inputTitle, chunks, offset, desired), Math.Min(chunks.Count - offset, available));
                    var batch = new List<float[]>(take);
                    if (reuse)
                    {
                        batch.Add(identical!);
                        for (int i = 1; i < take; i++) { if (saved.ContainsKey(offset + i) || !reusable.TryGetValue(chunks[offset + i], out var value)) break; batch.Add(value); }
                        take = batch.Count;
                    }
                    else for (int i = 1; i < take; i++) if (saved.ContainsKey(offset + i) || reusable.ContainsKey(chunks[offset + i])) { take = i; break; }

                    if (prefetchTask is not null)
                    {
                        prefetchedBatch = await prefetchTask;
                        prefetchTask = null;
                    }
                    // Reused runs (up to 64 stored vectors) never reach the backend: only an
                    // encode request is built and checked against the encode payload budget.
                    string[] texts;
                    if (reuse) texts = [];
                    else if (prefetchedBatch is { } ready && ready.Offset == offset && ready.Texts.Length >= take)
                    {
                        texts = ready.Texts.Length == take ? ready.Texts : ready.Texts[..take];
                    }
                    else
                    {
                        texts = new string[take];
                        for (int i = 0; i < take; i++)
                        {
                            texts[i] = "title: " + inputTitle + " | text: " + chunks[offset + i];
                        }
                    }
                    prefetchedBatch = null;
                    bool writeCache = false;
                    if (reuse) reused += take;
                    else
                    {
                        host.ObserveBatch(texts);
                        if (!await Task.Run(() => source.IsCurrent(doc), token)) { changed = true; break; }
                        int nextOffset = offset + take;
                        int nextAvailable = options.BoundedQuantum ? options.InitialBudget - (quantumWork + take) : budget - nextOffset;
                        if (nextOffset < chunks.Count && nextAvailable > 0 && !saved.ContainsKey(nextOffset) && !reusable.ContainsKey(chunks[nextOffset]))
                        {
                            int nextDesired = options.Economic ? 1 : SemanticResourceBudget.TextBatchSize(ResourceGovernor.Process.InferencePolicy);
                            int nextMax = Math.Min(host.Budget.BatchCount(inputTitle, chunks, nextOffset, nextDesired), Math.Min(chunks.Count - nextOffset, nextAvailable));
                            prefetchTask = Task.Run(() =>
                            {
                                token.ThrowIfCancellationRequested();
                                var nextTexts = new string[nextMax];
                                for (int i = 0; i < nextMax; i++)
                                {
                                    nextTexts[i] = "title: " + inputTitle + " | text: " + chunks[nextOffset + i];
                                }
                                return ((int Offset, string[] Texts)?)(nextOffset, nextTexts);
                            }, token);
                        }
                        Notify("encoding"); var watch = Stopwatch.StartNew(); var result = await host.Encode(texts, token); watch.Stop();
                        batch = result.Batch.Vectors.ToList();
                        if (batch.Count != take) throw new InvalidOperationException("El lote no coincide con el plan de fragmentos.");
                        encoded += result.Batch.EncodedInputs; cacheHits += result.Batch.CacheHits; duplicates += result.Batch.DuplicateHits;
                        reused += result.Batch.CacheHits + result.Batch.DuplicateHits;
                        loadMs += result.LoadMs; encodeMs += result.EncodeMs; microbatch = result.Microbatch; batchSeconds = watch.Elapsed.TotalSeconds; calibration = result.Calibration;
                        // Skip cache writes when every input was already served from cache
                        // (no fresh encoding and no joined in-flight duplicates).
                        writeCache = result.Batch.EncodedInputs > 0 || result.Batch.DuplicateHits > 0;
                    }
                    token.ThrowIfCancellationRequested(); job?.Check();
                    if (Volatile.Read(ref invalid) != 0) { changed = true; break; }
                    int start = offset; var batchSnapshot = batch.ToArray();
                    bool singleBatchComplete = start == 0 && start + take == chunks.Count;
                    if (writeCache || !singleBatchComplete)
                    {
                        var chunkSnapshot = !singleBatchComplete ? chunks.Skip(start).Take(take).ToArray() : null;
                        if (pendingSegments is not null)
                        {
                            pendingSegments.Add(new(start, texts, batchSnapshot, chunkSnapshot, writeCache));
                            pendingSegmentChunks += batchSnapshot.Length;
                            if (pendingSegmentChunks >= LargeDocumentCheckpointStride)
                            {
                                await FlushBufferedCheckpointsAsync(skipPendingVectors: false, token);
                            }
                        }
                        else
                        {
                            await checkpoints.QueueSaveAsync(saveToken =>
                            {
                                saveToken.ThrowIfCancellationRequested(); job?.Check();
                                if (Volatile.Read(ref invalid) != 0) return Task.CompletedTask;
                                var watch = Stopwatch.StartNew();
                                if (writeCache)
                                {
                                    if (!source.IsCurrent(doc)) { Volatile.Write(ref invalid, 1); return Task.CompletedTask; }
                                    cache.Put(profile, dimension, texts, batchSnapshot, saveToken);
                                    saveToken.ThrowIfCancellationRequested();
                                }
                                if (chunkSnapshot is not null)
                                {
                                    bool CheckCurrent()
                                    {
                                        if (Volatile.Read(ref invalid) != 0) return false;
                                        if (source.IsCurrent(doc)) return true;
                                        Volatile.Write(ref invalid, 1);
                                        return false;
                                    }
                                    if (lease is not null)
                                        jobs!.Checkpoint(lease, start + batchSnapshot.Length, CheckCurrent, () => vectors.SavePending(doc, profile, start, batchSnapshot, dimension, chunkSnapshot, inputTitle));
                                    else if (graphLease is not null)
                                        graph.Checkpoint(graphLease, start + batchSnapshot.Length, CheckCurrent, () => vectors.SavePending(doc, profile, start, batchSnapshot, dimension, chunkSnapshot, inputTitle));
                                }
                                saveMs += watch.Elapsed.TotalMilliseconds; return Task.CompletedTask;
                            }, token);
                        }
                    }
                    for (int i = 0; i < take; i++) reusable.TryAdd(chunks[offset + i], batchSnapshot[i]);
                    output.AddRange(batchSnapshot); offset += take; advanced += take; quantumWork += take; Notify(reuse ? "reused" : "encoded");
                    if (options.Economic && !reuse) await Task.Delay(100, token);
                }
                if (prefetchTask is not null)
                {
                    _ = prefetchTask.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                    prefetchTask = null;
                }
                if (pendingSegments is { Count: > 0 } && !changed && Volatile.Read(ref invalid) == 0)
                {
                    bool allEncoded = offset == chunks.Count;
                    await FlushBufferedCheckpointsAsync(skipPendingVectors: allEncoded, token);
                }
                await checkpoints.FlushAsync();
                }
                catch (BackendResourceBudgetException)
                {
                    if (pendingSegments is { Count: > 0 } && Volatile.Read(ref invalid) == 0)
                    {
                        await FlushBufferedCheckpointsAsync(skipPendingVectors: false, token);
                    }
                    await checkpoints.FlushAsync();
                    throw;
                }
            });
            token.ThrowIfCancellationRequested(); job?.Check();
            if (changed || Volatile.Read(ref invalid) != 0 || !await Task.Run(() => source.IsCurrent(doc), token))
            {
                if (lease is not null) jobs!.Yield(lease);
                Notify("changed");
                return new(SemanticDocumentState.Changed, offset, chunks.Count);
            }
            if (offset < chunks.Count)
            {
                // Yield cooperative partial progress to pending instead of retry_wait,
                // so normal multi-part continuation never pollutes PendingIssues.
                if (lease is not null) jobs!.Yield(lease);
                Notify("partial");
                return new(SemanticDocumentState.Partial, offset, chunks.Count);
            }
            Notify("publishing"); var commitWatch = Stopwatch.StartNew();
            await Task.Run(() =>
            {
                if (lease is not null)
                    jobs!.Checkpoint(lease, chunks.Count, () => source.IsCurrent(doc), () => vectors.Put(doc, profile, chunks, output, dimension, inputTitle), commit: true);
                else if (graphLease is not null)
                    graph.Checkpoint(graphLease, chunks.Count, () => source.IsCurrent(doc), () => vectors.Put(doc, profile, chunks, output, dimension, inputTitle), commit: false);
                else
                    vectors.Put(doc, profile, chunks, output, dimension, inputTitle);
            }, token);
            saveMs += commitWatch.Elapsed.TotalMilliseconds; Notify("committed");
            return new(SemanticDocumentState.Committed, offset, chunks.Count);
        }
        catch (BackendResourceBudgetException)
        {
            // Budget rejections are resource deferrals, never 30-minute faults in PendingIssues.
            if (lease is not null) jobs!.Yield(lease);
            Notify("deferred");
            return new(SemanticDocumentState.Deferred, offset, chunks.Count);
        }
        catch (MediaResourceBudgetException)
        {
            if (lease is not null) jobs!.Yield(lease);
            throw;
        }
        catch (Exception error) when (error is not OperationCanceledException and not SemanticSourceChangedException)
        {
            // Record the failure message without stranding the job lease behind a
            // 30-minute timer; DurableWorkGraph/WorkPassCoordinator owns retry backoff.
            if (lease is not null) jobs!.Retry(lease, doc.Title + " · " + error.Message);
            throw;
        }
    }
}
