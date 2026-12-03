using System.Diagnostics;
using System.Threading.Channels;

namespace Scout.Core;

/// <summary>
/// Continuous-batching coalescer for embedding inference. Multiple text-unit producers submit
/// unsplit chunk arrays into a bounded queue; a single consumer packs whole requests up to
/// <see cref="MaxBatchInputs"/> and dispatches one backend encode call as soon as the batch is
/// full or all active producers are waiting (with no fixed sleep timer).
/// </summary>
public sealed class EmbeddingCoalescer : IAsyncDisposable, IDisposable
{
    public const int DefaultMaxBatchInputs = SemanticResourceBudget.MaxBatchInputs;
    public const int MaxSupportedBatchInputs = SemanticResourceBudget.MaxCoalescedBatchInputs;
    public const int DefaultChannelCapacity = 64;
    public const long DefaultMaxBatchBytes = SemanticResourceBudget.DefaultBatchBytes;
    public static readonly TimeSpan DefaultFlushDelay = TimeSpan.FromSeconds(2);

    enum RequestState { Queued, Dispatched, Completed }

    sealed class PendingRequest(
        string[] texts,
        long textBytes,
        long enqueuedTimestamp,
        TaskCompletionSource<float[][]> completion,
        CancellationToken token)
    {
        internal readonly string[] Texts = texts;
        internal readonly long TextBytes = textBytes;
        internal readonly long EnqueuedTimestamp = enqueuedTimestamp;
        internal readonly TaskCompletionSource<float[][]> Completion = completion;
        internal readonly CancellationToken Token = token;
        internal LinkedListNode<PendingRequest>? QueueNode;
        internal CancellationTokenRegistration CancellationRegistration;
        internal RequestState State = RequestState.Queued;
    }

    sealed class ProducerScope(EmbeddingCoalescer owner) : IDisposable
    {
        EmbeddingCoalescer? owner = owner;
        public void Dispose() => Interlocked.Exchange(ref owner, null)?.ExitProducer();
    }

    sealed class PausedProducerScope(EmbeddingCoalescer owner) : IDisposable
    {
        EmbeddingCoalescer? owner = owner;
        public void Dispose() => Interlocked.Exchange(ref owner, null)?.ResumeProducer();
    }

    sealed class FillingScope(EmbeddingCoalescer owner) : IDisposable
    {
        EmbeddingCoalescer? owner = owner;
        public void Dispose() => Interlocked.Exchange(ref owner, null)?.EndFilling();
    }

    readonly Func<string[], CancellationToken, Task<float[][]>> encode;
    readonly Func<int>? maxBatchInputsProvider;
    readonly int channelCapacity;
    readonly TimeSpan flushDelay;
    readonly object gate = new();
    readonly LinkedList<PendingRequest> queue = [];
    readonly SemaphoreSlim capacityGate;
    readonly Channel<bool> signals = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        SingleReader = true,
        SingleWriter = false,
        FullMode = BoundedChannelFullMode.DropWrite,
        AllowSynchronousContinuations = false
    });
    readonly CancellationTokenSource lifetime = new();
    readonly Task consumerLoop;

    int activeProducers;
    int pausedProducers;
    int waitingProducers;
    int fillingCount;
    bool disposing;
    long batchesDispatched;
    long inputsDispatched;

    public EmbeddingCoalescer(
        Func<string[], CancellationToken, Task<float[][]>> encode,
        int maxBatchInputs = DefaultMaxBatchInputs,
        int channelCapacity = DefaultChannelCapacity,
        long maxBatchBytes = DefaultMaxBatchBytes,
        TimeSpan? flushDelay = null,
        Func<int>? maxBatchInputsProvider = null)
    {
        ArgumentNullException.ThrowIfNull(encode);
        if (maxBatchInputs is < 1 or > MaxSupportedBatchInputs)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxBatchInputs),
                $"maxBatchInputs debe estar entre 1 y {MaxSupportedBatchInputs}.");
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(channelCapacity, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBatchBytes, 1L);
        var resolvedFlushDelay = flushDelay ?? DefaultFlushDelay;
        if (resolvedFlushDelay != Timeout.InfiniteTimeSpan && resolvedFlushDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(flushDelay), "flushDelay debe ser no negativo o Timeout.InfiniteTimeSpan.");
        }

        this.encode = encode;
        this.maxBatchInputsProvider = maxBatchInputsProvider;
        MaxBatchInputs = maxBatchInputs;
        MaxBatchBytes = maxBatchBytes;
        this.channelCapacity = channelCapacity;
        this.flushDelay = resolvedFlushDelay;
        capacityGate = new SemaphoreSlim(channelCapacity, channelCapacity);
        consumerLoop = Task.Run(ConsumeAsync);
    }

    public int MaxBatchInputs { get; }
    public long MaxBatchBytes { get; }
    public TimeSpan FlushDelay => flushDelay;
    public int ActiveProducers { get { lock (gate) return activeProducers; } }
    public int PausedProducers { get { lock (gate) return pausedProducers; } }
    public int WaitingProducers { get { lock (gate) return waitingProducers; } }
    public long BatchesDispatched => Interlocked.Read(ref batchesDispatched);
    public long InputsDispatched => Interlocked.Read(ref inputsDispatched);

    /// <summary>Marks a text-unit producer as active for the lifetime of the returned scope.
    /// Continuous batching flushes partial batches immediately when every active producer is waiting.</summary>
    public IDisposable EnterProducer()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposing, this);
            activeProducers++;
        }
        return new ProducerScope(this);
    }

    /// <summary>Temporarily excludes an active producer from the flush quorum while it waits on an
    /// external operation (such as joining an in-flight deduplicated batch in <see cref="SemanticBatchEncoder"/>),
    /// preventing circular waits with queued batchmates.</summary>
    public IDisposable PauseProducer()
    {
        lock (gate)
        {
            if (disposing)
            {
                return new PausedProducerScope(null!);
            }
            pausedProducers++;
            SignalLocked();
        }
        return new PausedProducerScope(this);
    }

    /// <summary>Temporarily holds partial-batch flushing while the coordinator populates a
    /// concurrent window of producers, preventing an early first producer from flushing alone.</summary>
    public IDisposable BeginFilling()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposing, this);
            fillingCount++;
        }
        return new FillingScope(this);
    }

    void ExitProducer()
    {
        lock (gate)
        {
            if (activeProducers > 0)
            {
                activeProducers--;
            }
            SignalLocked();
        }
    }

    void ResumeProducer()
    {
        lock (gate)
        {
            if (pausedProducers > 0)
            {
                pausedProducers--;
            }
            SignalLocked();
        }
    }

    void EndFilling()
    {
        lock (gate)
        {
            if (fillingCount > 0)
            {
                fillingCount--;
            }
            SignalLocked();
        }
    }

    /// <summary>Submits a single unsplit text batch and awaits its embedding vectors.</summary>
    public async Task<float[][]> SubmitAsync(string[] texts, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(texts);
        if (texts.Length < 1 || texts.Length > MaxBatchInputs)
        {
            throw new ArgumentException($"La petición debe contener entre 1 y {MaxBatchInputs} textos.", nameof(texts));
        }
        var snapshot = new string[texts.Length];
        long textBytes = 0;
        for (int i = 0; i < texts.Length; i++)
        {
            snapshot[i] = texts[i] ?? throw new ArgumentException("Texto nulo en lote.", nameof(texts));
            textBytes = checked(textBytes + SemanticResourceBudget.TextBytes(snapshot[i]));
        }
        token.ThrowIfCancellationRequested();

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        bool slotAcquired = false;
        try
        {
            await capacityGate.WaitAsync(linked.Token).ConfigureAwait(false);
            slotAcquired = true;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested && !token.IsCancellationRequested)
        {
            throw new ObjectDisposedException(nameof(EmbeddingCoalescer));
        }

        var request = new PendingRequest(
            snapshot,
            textBytes,
            Stopwatch.GetTimestamp(),
            new TaskCompletionSource<float[][]>(TaskCreationOptions.RunContinuationsAsynchronously),
            token);
        bool enqueued = false;
        try
        {
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposing, this);
                token.ThrowIfCancellationRequested();
                request.QueueNode = queue.AddLast(request);
                waitingProducers++;
                enqueued = true;
                SignalLocked();
            }
        }
        catch
        {
            if (!enqueued && slotAcquired)
            {
                capacityGate.Release();
            }
            throw;
        }

        if (token.CanBeCanceled)
        {
            request.CancellationRegistration = token.Register(static state =>
            {
                var (coalescer, pending) = ((EmbeddingCoalescer, PendingRequest))state!;
                coalescer.CancelQueuedRequest(pending);
            }, (this, request));
        }

        return await request.Completion.Task.ConfigureAwait(false);
    }

    void CancelQueuedRequest(PendingRequest request)
    {
        bool removed = false;
        lock (gate)
        {
            if (request.State == RequestState.Queued)
            {
                if (request.QueueNode?.List is not null)
                {
                    queue.Remove(request.QueueNode);
                }
                request.QueueNode = null;
                request.State = RequestState.Completed;
                if (waitingProducers > 0)
                {
                    waitingProducers--;
                }
                removed = true;
                SignalLocked();
            }
        }
        if (removed)
        {
            request.CancellationRegistration.Dispose();
            capacityGate.Release();
            request.Completion.TrySetCanceled(request.Token);
        }
    }

    void SignalLocked() => signals.Writer.TryWrite(true);

    async Task ConsumeAsync()
    {
        while (true)
        {
            while (signals.Reader.TryRead(out _))
            {
            }

            bool finished = false;
            TimeSpan? nextFlushWait = null;

            while (true)
            {
                List<PendingRequest>? batch = null;
                List<PendingRequest>? cancelled = null;
                int totalTexts = 0;
                bool completeChannel = false;
                nextFlushWait = null;

                lock (gate)
                {
                    // Prune any requests whose token already cancelled before dispatch.
                    var cursor = queue.First;
                    while (cursor is not null)
                    {
                        var next = cursor.Next;
                        var item = cursor.Value;
                        if (item.Token.IsCancellationRequested || lifetime.IsCancellationRequested)
                        {
                            queue.Remove(cursor);
                            item.QueueNode = null;
                            item.State = RequestState.Completed;
                            if (waitingProducers > 0)
                            {
                                waitingProducers--;
                            }
                            (cancelled ??= []).Add(item);
                        }
                        cursor = next;
                    }

                    if (queue.Count == 0)
                    {
                        if (disposing)
                        {
                            completeChannel = true;
                        }
                    }
                    else
                    {
                        var headNode = queue.First!;
                        var headItem = headNode.Value;
                        int effectiveMaxInputs = maxBatchInputsProvider is null
                            ? MaxBatchInputs
                            : Math.Clamp(maxBatchInputsProvider(), 1, MaxBatchInputs);
                        int selectedTexts = headItem.Texts.Length;
                        long selectedBytes = headItem.TextBytes;
                        var selectedNodes = new List<LinkedListNode<PendingRequest>> { headNode };

                        if (queue.Count > 1)
                        {
                            // Length-bucketing anchored on the oldest queued item: pack requests
                            // of similar average chunk length together without starving the queue head.
                            long targetAvg = Math.Max(1L, headItem.TextBytes / Math.Max(1, headItem.Texts.Length));
                            var candidates = new List<(LinkedListNode<PendingRequest> Node, long Distance)>(queue.Count - 1);
                            for (var node = headNode.Next; node is not null; node = node.Next)
                            {
                                var item = node.Value;
                                long avg = Math.Max(1L, item.TextBytes / Math.Max(1, item.Texts.Length));
                                candidates.Add((node, Math.Abs(avg - targetAvg)));
                            }
                            candidates.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));
                            foreach (var (node, _) in candidates)
                            {
                                var item = node.Value;
                                if (selectedTexts + item.Texts.Length > effectiveMaxInputs || item.TextBytes > MaxBatchBytes - selectedBytes)
                                {
                                    continue;
                                }
                                selectedTexts += item.Texts.Length;
                                selectedBytes += item.TextBytes;
                                selectedNodes.Add(node);
                            }
                        }

                        bool batchFull = selectedTexts >= effectiveMaxInputs || selectedBytes >= MaxBatchBytes || selectedNodes.Count < queue.Count;
                        int effectiveActiveProducers = Math.Max(0, activeProducers - pausedProducers);
                        bool allActiveWaiting = fillingCount == 0
                            && waitingProducers > 0
                            && (effectiveActiveProducers == 0 || waitingProducers >= effectiveActiveProducers);

                        bool flushDue = false;
                        if (!batchFull && !allActiveWaiting && !disposing && fillingCount == 0 && flushDelay != Timeout.InfiniteTimeSpan)
                        {
                            var elapsed = Stopwatch.GetElapsedTime(headItem.EnqueuedTimestamp);
                            if (elapsed >= flushDelay)
                            {
                                flushDue = true;
                            }
                            else
                            {
                                nextFlushWait = flushDelay - elapsed;
                            }
                        }

                        if (batchFull || allActiveWaiting || flushDue || disposing)
                        {
                            batch = new List<PendingRequest>(selectedNodes.Count);
                            foreach (var node in selectedNodes)
                            {
                                var item = node.Value;
                                queue.Remove(node);
                                item.QueueNode = null;
                                item.State = RequestState.Dispatched;
                                batch.Add(item);
                            }
                            totalTexts = selectedTexts;
                        }
                    }
                }

                if (cancelled is not null)
                {
                    foreach (var item in cancelled)
                    {
                        item.CancellationRegistration.Dispose();
                        capacityGate.Release();
                        if (item.Token.IsCancellationRequested)
                        {
                            item.Completion.TrySetCanceled(item.Token);
                        }
                        else
                        {
                            item.Completion.TrySetException(new ObjectDisposedException(nameof(EmbeddingCoalescer)));
                        }
                    }
                }

                if (completeChannel)
                {
                    signals.Writer.TryComplete();
                    finished = true;
                    break;
                }

                if (batch is null)
                {
                    break;
                }

                await DispatchBatchAsync(batch, totalTexts).ConfigureAwait(false);
            }

            if (finished)
            {
                break;
            }

            if (nextFlushWait is { } waitDelay)
            {
                using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                delayCts.CancelAfter(waitDelay);
                try
                {
                    if (!await signals.Reader.WaitToReadAsync(delayCts.Token).ConfigureAwait(false))
                    {
                        break;
                    }
                }
                catch (OperationCanceledException) when (!lifetime.IsCancellationRequested)
                {
                    // Flush deadline elapsed; re-evaluate queued requests on next iteration.
                }
                catch (OperationCanceledException)
                {
                    // Lifetime cancelled during disposal; drain and complete on next iteration.
                }
            }
            else
            {
                if (!await signals.Reader.WaitToReadAsync().ConfigureAwait(false))
                {
                    break;
                }
            }
        }
    }

    async Task DispatchBatchAsync(List<PendingRequest> batch, int totalTexts)
    {
        var combined = new string[totalTexts];
        int offset = 0;
        foreach (var item in batch)
        {
            Array.Copy(item.Texts, 0, combined, offset, item.Texts.Length);
            offset += item.Texts.Length;
        }

        // Only cancel the underlying backend call if every item in this batch cancels
        // (or the coalescer itself is disposed). One document cancelling must never abort
        // other documents sharing the same batch.
        using var batchCts = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        await DispatchBatchCoreAsync(batch, combined, batchCts).ConfigureAwait(false);
    }

    async Task DispatchBatchCoreAsync(List<PendingRequest> batch, string[] combined, CancellationTokenSource batchCts)
    {
        var state = new BatchCancellationState(batchCts, batch.Count);
        var registrations = new CancellationTokenRegistration[batch.Count];
        for (int i = 0; i < batch.Count; i++)
        {
            var req = batch[i];
            if (req.Token.CanBeCanceled)
            {
                if (req.Token.IsCancellationRequested)
                {
                    state.MarkOneCancelled();
                }
                else
                {
                    registrations[i] = req.Token.Register(static s => ((BatchCancellationState)s!).MarkOneCancelled(), state);
                }
            }
        }

        float[][]? vectors = null;
        Exception? failure = null;
        try
        {
            Interlocked.Increment(ref batchesDispatched);
            Interlocked.Add(ref inputsDispatched, combined.Length);
            vectors = await encode(combined, batchCts.Token).ConfigureAwait(false);
            if (vectors is null || vectors.Length != combined.Length)
            {
                throw new InvalidDataException($"El motor devolvió {vectors?.Length ?? 0} vectores para {combined.Length} entradas.");
            }
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            for (int i = 0; i < registrations.Length; i++)
            {
                registrations[i].Dispose();
            }
            foreach (var item in batch)
            {
                item.CancellationRegistration.Dispose();
            }
        }

        lock (gate)
        {
            foreach (var item in batch)
            {
                item.State = RequestState.Completed;
                if (waitingProducers > 0)
                {
                    waitingProducers--;
                }
            }
            if (disposing && queue.Count == 0)
            {
                SignalLocked();
            }
        }

        capacityGate.Release(batch.Count);

        if (failure is not null)
        {
            foreach (var item in batch)
            {
                if (failure is OperationCanceledException && item.Token.IsCancellationRequested)
                {
                    item.Completion.TrySetCanceled(item.Token);
                }
                else if (failure is OperationCanceledException && lifetime.IsCancellationRequested)
                {
                    item.Completion.TrySetException(new ObjectDisposedException(nameof(EmbeddingCoalescer), failure));
                }
                else
                {
                    item.Completion.TrySetException(failure);
                    _ = item.Completion.Task.Exception;
                }
            }
            return;
        }

        int cursor = 0;
        foreach (var item in batch)
        {
            int count = item.Texts.Length;
            if (item.Token.IsCancellationRequested)
            {
                item.Completion.TrySetCanceled(item.Token);
            }
            else
            {
                var slice = new float[count][];
                Array.Copy(vectors!, cursor, slice, 0, count);
                item.Completion.TrySetResult(slice);
            }
            cursor += count;
        }
    }

    sealed class BatchCancellationState(CancellationTokenSource cts, int count)
    {
        int remaining = count;
        internal void MarkOneCancelled()
        {
            if (Interlocked.Decrement(ref remaining) == 0)
            {
                try { cts.Cancel(); } catch (ObjectDisposedException) { }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (gate)
        {
            if (disposing)
            {
                return;
            }
            disposing = true;
            SignalLocked();
        }
        lifetime.Cancel();
        await consumerLoop.ConfigureAwait(false);
        lifetime.Dispose();
        capacityGate.Dispose();
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();
}
