using System.Diagnostics;

namespace Scout.Core;

/// <summary>Accumulates small text documents and commits their cache entries, vectors,
/// semantic job receipts, and work-graph completions in batched SQLite epochs while the
/// GPU continues encoding the next batch.</summary>
public sealed class SemanticEpochCommitter : IAsyncDisposable
{
    public const int DefaultMaxDocs = 64;
    public const int DefaultMaxChunks = 512;
    public const int BulkMaxChunksPerDocument = 64;
    public static readonly TimeSpan DefaultFlushDelay = TimeSpan.FromSeconds(2);

    public sealed record EpochEntry(
        IndexedDocument Document,
        string Profile,
        string Source,
        IReadOnlyList<string> Chunks,
        IReadOnlyList<float[]> Vectors,
        int Dimension,
        string InputTitle,
        string[] CacheInputs,
        float[][] CacheVectors,
        Action? OnCommitted = null);

    readonly IndexStore sourceStore;
    readonly SemanticStore vectorStore;
    readonly SemanticJobStore? jobStore;
    readonly SemanticEmbeddingCache embeddingCache;
    readonly DurableWorkGraph workGraph;
    readonly int maxDocs;
    readonly int maxChunks;
    readonly TimeSpan flushDelay;
    readonly object gate = new();
    readonly List<EpochEntry> buffer = new();
    readonly SemaphoreSlim flushLock = new(1);
    readonly CancellationTokenSource lifetime = new();
    readonly Task flushLoop;

    int bufferedChunks;
    long firstQueuedAt;
    bool disposing;
    Exception? writerFailure;
    long epochsCommitted;
    long documentsCommitted;

    public SemanticEpochCommitter(
        IndexStore sourceStore,
        SemanticStore vectorStore,
        SemanticEmbeddingCache embeddingCache,
        DurableWorkGraph workGraph,
        int maxDocs = DefaultMaxDocs,
        int maxChunks = DefaultMaxChunks,
        TimeSpan? flushDelay = null)
        : this(sourceStore, vectorStore, null, embeddingCache, workGraph, maxDocs, maxChunks, flushDelay)
    {
    }

    public SemanticEpochCommitter(
        IndexStore sourceStore,
        SemanticStore vectorStore,
        SemanticJobStore? jobStore,
        SemanticEmbeddingCache embeddingCache,
        DurableWorkGraph workGraph,
        int maxDocs = DefaultMaxDocs,
        int maxChunks = DefaultMaxChunks,
        TimeSpan? flushDelay = null)
    {
        ArgumentNullException.ThrowIfNull(sourceStore);
        ArgumentNullException.ThrowIfNull(vectorStore);
        ArgumentNullException.ThrowIfNull(embeddingCache);
        ArgumentNullException.ThrowIfNull(workGraph);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxDocs, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxChunks, 1);
        this.sourceStore = sourceStore;
        this.vectorStore = vectorStore;
        this.jobStore = jobStore;
        this.embeddingCache = embeddingCache;
        this.workGraph = workGraph;
        this.maxDocs = maxDocs;
        this.maxChunks = maxChunks;
        this.flushDelay = flushDelay ?? DefaultFlushDelay;
        flushLoop = Task.Run(BackgroundFlushLoopAsync);
    }

    public long EpochsCommitted => Interlocked.Read(ref epochsCommitted);
    public long DocumentsCommitted => Interlocked.Read(ref documentsCommitted);

    public void Enqueue(EpochEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        bool triggerFlush;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposing, this);
            if (writerFailure is not null)
            {
                throw new InvalidOperationException("Falló el escritor de épocas semánticas.", writerFailure);
            }
            if (buffer.Count == 0)
            {
                firstQueuedAt = Stopwatch.GetTimestamp();
            }
            buffer.Add(entry);
            bufferedChunks += entry.Chunks.Count;
            triggerFlush = buffer.Count >= maxDocs || bufferedChunks >= maxChunks;
        }
        if (triggerFlush)
        {
            _ = TriggerFlushAsync();
        }
    }

    Task TriggerFlushAsync() => FlushAsync(lifetime.Token);

    async Task BackgroundFlushLoopAsync()
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250), lifetime.Token).ConfigureAwait(false);
                bool due;
                lock (gate)
                {
                    due = buffer.Count > 0 && (buffer.Count >= maxDocs || bufferedChunks >= maxChunks || Stopwatch.GetElapsedTime(firstQueuedAt) >= flushDelay);
                }
                if (due)
                {
                    await FlushAsync(lifetime.Token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async Task FlushAsync(CancellationToken token = default)
    {
        await flushLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                EpochEntry[] snapshot;
                lock (gate)
                {
                    if (writerFailure is not null)
                    {
                        throw new InvalidOperationException("Falló el escritor de épocas semánticas.", writerFailure);
                    }
                    if (buffer.Count == 0)
                    {
                        return;
                    }
                    snapshot = buffer.ToArray();
                    buffer.Clear();
                    bufferedChunks = 0;
                    firstQueuedAt = 0;
                }
                await Task.Run(() => CommitEpoch(snapshot, token), token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            lock (gate)
            {
                writerFailure ??= ex;
            }
            throw;
        }
        finally
        {
            flushLock.Release();
        }
    }

    void CommitEpoch(EpochEntry[] entries, CancellationToken token)
    {
        var currentEntries = new List<EpochEntry>(entries.Length);
        var cacheInputs = new List<string>();
        var cacheVectors = new List<float[]>();
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (!sourceStore.IsCurrent(entry.Document))
            {
                continue;
            }
            currentEntries.Add(entry);
            for (int i = 0; i < entry.CacheInputs.Length; i++)
            {
                cacheInputs.Add(entry.CacheInputs[i]);
                cacheVectors.Add(entry.CacheVectors[i]);
            }
        }
        if (currentEntries.Count == 0)
        {
            return;
        }

        if (cacheInputs.Count > 0)
        {
            embeddingCache.Put(currentEntries[0].Profile, currentEntries[0].Dimension, cacheInputs, cacheVectors, token);
        }

        var vectorItems = new SemanticStore.SemanticBatchPublishItem[currentEntries.Count];
        var jobItems = jobStore is not null ? new (IndexedDocument Document, string Profile, int CompletedChunks)[currentEntries.Count] : null;
        var graphItems = new (string Source, string Receipt, int CompletedChunks)[currentEntries.Count];
        for (int i = 0; i < currentEntries.Count; i++)
        {
            var e = currentEntries[i];
            vectorItems[i] = new(e.Document, e.Profile, e.Chunks, e.Vectors, e.Dimension, e.InputTitle);
            if (jobItems is not null) jobItems[i] = (e.Document, e.Profile, e.Chunks.Count);
            graphItems[i] = (e.Source, "epoch-vectors-committed", e.Chunks.Count);
        }

        vectorStore.PutBatch(vectorItems);
        jobStore?.MarkCommittedBatch(jobItems!);
        workGraph.CompleteSourceBatch(graphItems, token);

        foreach (var entry in currentEntries)
        {
            entry.OnCommitted?.Invoke();
        }
        Interlocked.Increment(ref epochsCommitted);
        Interlocked.Add(ref documentsCommitted, currentEntries.Count);
    }

    public async ValueTask DisposeAsync()
    {
        lock (gate)
        {
            if (disposing) return;
            disposing = true;
        }
        lifetime.Cancel();
        try { await flushLoop.ConfigureAwait(false); } catch { }
        try { await FlushAsync(CancellationToken.None).ConfigureAwait(false); }
        finally
        {
            lifetime.Dispose();
            flushLock.Dispose();
        }
    }
}
