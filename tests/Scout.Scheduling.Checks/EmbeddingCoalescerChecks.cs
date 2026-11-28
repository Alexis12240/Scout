using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using Scout.Core;

static class EmbeddingCoalescerChecks
{
    static float[] VectorFor(string text)
    {
        var vector = new float[256];
        int hash = StringComparer.Ordinal.GetHashCode(text);
        vector[0] = 1.0f;
        vector[1] = (hash & 0xFFFF) / 65536.0f + 0.01f;
        vector[2] = ((hash >> 16) & 0xFFFF) / 65536.0f + 0.01f;
        double norm = Math.Sqrt(vector.Sum(v => (double)v * v));
        for (int i = 0; i < vector.Length; i++)
        {
            vector[i] = (float)(vector[i] / norm);
        }
        return vector;
    }

    public static async Task Run(Action<bool, string> check)
    {
        await DirectCoalescerPacking(check).ConfigureAwait(false);
        await CancellationIsolation(check).ConfigureAwait(false);
        await FailureIsolation(check).ConfigureAwait(false);
        await CoordinatorWindowAndRotation(check).ConfigureAwait(false);
        await AutomaticBackoffPolicy(check).ConfigureAwait(false);
    }

    static async Task DirectCoalescerPacking(Action<bool, string> check)
    {
        var batchSizes = new ConcurrentQueue<int>();
        var batchCalls = new ConcurrentQueue<string[]>();
        await using var coalescer = new EmbeddingCoalescer(async (texts, token) =>
        {
            batchSizes.Enqueue(texts.Length);
            batchCalls.Enqueue(texts.ToArray());
            await Task.Yield();
            return texts.Select(VectorFor).ToArray();
        }, maxBatchInputs: 16);

        // 32 small 1..3 chunk docs across K = 8 producers (average 2 chunks = 64 total inputs).
        const int docCount = 32;
        const int producerCount = 8;
        var results = new float[docCount][][];
        var expected = new string[docCount][];
        for (int d = 0; d < docCount; d++)
        {
            int chunks = 1 + (d % 3); // 1, 2, 3 -> total = 63 chunks across 32 docs
            expected[d] = Enumerable.Range(0, chunks).Select(c => $"doc-{d:D2}-chunk-{c}").ToArray();
        }

        int nextDoc = -1;
        Task[] workers;
        using (coalescer.BeginFilling())
        {
            using var entered = new CountdownEvent(producerCount);
            workers = Enumerable.Range(0, producerCount).Select(_ => Task.Run(async () =>
            {
                using var producer = coalescer.EnterProducer();
                entered.Signal();
                while (true)
                {
                    int docIndex = Interlocked.Increment(ref nextDoc);
                    if (docIndex >= docCount)
                    {
                        break;
                    }
                    results[docIndex] = await coalescer.SubmitAsync(expected[docIndex]).ConfigureAwait(false);
                }
            })).ToArray();
            entered.Wait();
        }
        await Task.WhenAll(workers).WaitAsync(TimeSpan.FromSeconds(10));

        var sizes = batchSizes.ToArray();
        double average = sizes.Average();
        bool allVectorsMatch = true;
        for (int d = 0; d < docCount; d++)
        {
            if (results[d] is null || results[d].Length != expected[d].Length)
            {
                allVectorsMatch = false;
                break;
            }
            for (int c = 0; c < expected[d].Length; c++)
            {
                if (!results[d][c].SequenceEqual(VectorFor(expected[d][c])))
                {
                    allVectorsMatch = false;
                    break;
                }
            }
        }

        // Verify no single producer request was split across batches.
        var flattened = batchCalls.SelectMany(b => b).ToArray();
        var batchSet = batchCalls.Select(b => new HashSet<string>(b, StringComparer.Ordinal)).ToArray();
        bool noSplit = true;
        for (int d = 0; d < docCount; d++)
        {
            int matchingBatches = batchSet.Count(set => set.Contains(expected[d][0]));
            if (matchingBatches != 1 || !expected[d].All(t => batchSet.Single(set => set.Contains(expected[d][0])).Contains(t)))
            {
                noSplit = false;
                break;
            }
        }

        check(sizes.Length > 0 && sizes.All(s => s is >= 1 and <= 16) && average >= 12.0 && flattened.Length == 63,
            $"EmbeddingCoalescer packs 32 1-3 chunk docs across K=8 producers into avg {average:F2} >= 12 inputs/batch");
        check(noSplit && allVectorsMatch,
            "EmbeddingCoalescer preserves unsplit producer requests and exact per-chunk vector mapping");

        // Verify immediate flush when all active producers are waiting (< maxBatchInputs, zero sleep timer).
        batchSizes.Clear();
        using var p1 = coalescer.EnterProducer();
        using var p2 = coalescer.EnterProducer();
        var t1 = coalescer.SubmitAsync(["solo-a"]);
        var t2 = coalescer.SubmitAsync(["solo-b"]);
        await Task.WhenAll(t1, t2).WaitAsync(TimeSpan.FromSeconds(5));
        check(batchSizes.ToArray().SequenceEqual([2]),
            "EmbeddingCoalescer flushes immediately when all active producers wait without sleeping");
    }

    static async Task CancellationIsolation(Action<bool, string> check)
    {
        var encodeEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseEncode = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seenInputs = new ConcurrentQueue<string[]>();

        await using var coalescer = new EmbeddingCoalescer(async (texts, token) =>
        {
            seenInputs.Enqueue(texts.ToArray());
            if (seenInputs.Count == 1)
            {
                encodeEntered.TrySetResult();
                await releaseEncode.Task.WaitAsync(token).ConfigureAwait(false);
            }
            return texts.Select(VectorFor).ToArray();
        }, maxBatchInputs: 16);

        // Phase 1: pre-dispatch cancellation removes only the cancelled request.
        using (var filling = coalescer.BeginFilling())
        {
            using var pKeep = coalescer.EnterProducer();
            var pCancel = coalescer.EnterProducer();
            using var cancelCts = new CancellationTokenSource();

            var keepTask = coalescer.SubmitAsync(["keep-1", "keep-2"]);
            var cancelTask = coalescer.SubmitAsync(["drop-1", "drop-2"], cancelCts.Token);
            while (coalescer.WaitingProducers < 2)
            {
                await Task.Delay(1);
            }
            cancelCts.Cancel();
            bool preCancelled = false;
            try { await cancelTask.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (OperationCanceledException) { preCancelled = true; }
            pCancel.Dispose();

            filling.Dispose();
            releaseEncode.TrySetResult();
            var keepVectors = await keepTask.WaitAsync(TimeSpan.FromSeconds(5));
            check(preCancelled && keepVectors.Length == 2 && seenInputs.Single().SequenceEqual(["keep-1", "keep-2"]),
                "pre-dispatch cancellation skips only the cancelled unit while keeping remaining batch clean");
        }

        // Phase 2: in-flight cancellation of 1 item in a shared batch does not abort the batch for others.
        seenInputs.Clear();
        encodeEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        releaseEncode = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var pA = coalescer.EnterProducer())
        using (var pB = coalescer.EnterProducer())
        using (var ctsB = new CancellationTokenSource())
        {
            var taskA = coalescer.SubmitAsync(["inflight-a"]);
            var taskB = coalescer.SubmitAsync(["inflight-b"], ctsB.Token);
            await encodeEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            ctsB.Cancel();
            releaseEncode.SetResult();

            var vecA = await taskA.WaitAsync(TimeSpan.FromSeconds(5));
            bool bCancelled = false;
            try { await taskB.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (OperationCanceledException) { bCancelled = true; }

            check(bCancelled && vecA[0].SequenceEqual(VectorFor("inflight-a")),
                "in-flight cancellation of one producer leaves batchmates completing cleanly");
        }
    }

    static async Task FailureIsolation(Action<bool, string> check)
    {
        int call = 0;
        await using var coalescer = new EmbeddingCoalescer(async (texts, token) =>
        {
            await Task.Yield();
            int current = Interlocked.Increment(ref call);
            if (current == 1)
            {
                throw new TimeoutException("simulated GPU timeout");
            }
            return texts.Select(VectorFor).ToArray();
        }, maxBatchInputs: 16);

        using (var p1 = coalescer.EnterProducer())
        using (var p2 = coalescer.EnterProducer())
        {
            var f1 = coalescer.SubmitAsync(["fail-1"]);
            var f2 = coalescer.SubmitAsync(["fail-2"]);
            bool ex1 = false, ex2 = false;
            try { await f1.WaitAsync(TimeSpan.FromSeconds(5)); } catch (TimeoutException) { ex1 = true; }
            try { await f2.WaitAsync(TimeSpan.FromSeconds(5)); } catch (TimeoutException) { ex2 = true; }
            check(ex1 && ex2, "encode exception fails every producer in that batch cleanly");
        }

        // Subsequent batch continues normally after failure.
        using (var p3 = coalescer.EnterProducer())
        {
            var ok = await coalescer.SubmitAsync(["recover-1"]).WaitAsync(TimeSpan.FromSeconds(5));
            check(ok[0].SequenceEqual(VectorFor("recover-1")),
                "consumer loop recovers cleanly after a failed batch for subsequent retries");
        }
    }

    static async Task CoordinatorWindowAndRotation(Action<bool, string> check)
    {
        string folder = CheckScratch.New("coalescer-pass-");
        Directory.CreateDirectory(folder);
        try
        {
            var graph = new DurableWorkGraph(Path.Combine(folder, "graph.sqlite"));
            var dispatcher = new DurableWorkDispatcher(graph);
            var wake = new AutomaticWorkPolicy();
            var budget = new WorkBudget(8, 1_000_000, long.MaxValue, long.MaxValue, long.MaxValue);

            var batchSizes = new ConcurrentQueue<int>();
            await using var coalescer = new EmbeddingCoalescer(async (texts, _) =>
            {
                batchSizes.Enqueue(texts.Length);
                await Task.Yield();
                return texts.Select(VectorFor).ToArray();
            }, maxBatchInputs: 16);

            void Plan(string source, WorkDispatchRoute route, int priority = 10)
            {
                graph.Bind(source, new(source + ".txt", source, folder, 1, 1), "profile");
                string stage = route == WorkDispatchRoute.Text ? "embedding" : "media";
                string id = graph.Enqueue(source, stage);
                graph.Schedule(id, new("family/" + stage, priority, new(MemoryBytes: 1)));
                dispatcher.Register(source, route);
            }

            for (int i = 0; i < 32; i++)
            {
                Plan($"doc-{i:D2}", WorkDispatchRoute.Text, priority: 10);
            }
            // Add a Media unit with equal priority to confirm rotation still hands off to Media.
            Plan("media-00", WorkDispatchRoute.Media, priority: 10);

            var executionOrder = new ConcurrentQueue<(string Source, WorkDispatchRoute Route)>();
            var coordinator = new WorkPassCoordinator(
                graph,
                dispatcher,
                wake,
                budget: () => budget,
                textConcurrency: () => 8);

            var result = await coordinator.RunAsync(WorkPassOptions.Manual, new WorkPassHost
            {
                Wait = _ => Task.CompletedTask,
                Coalescer = coalescer,
                Execute = async (work, _, ct) =>
                {
                    executionOrder.Enqueue((work.Work.Source, work.Route));
                    var lease = graph.ClaimScheduled(work.Work.Id, budget, ct)
                        ?? throw new Exception("Missing lease for " + work.Work.Id);
                    if (work.Route == WorkDispatchRoute.Text)
                    {
                        int num = int.Parse(work.Work.Source["doc-".Length..]);
                        int chunkCount = 1 + (num % 3);
                        var chunks = Enumerable.Range(0, chunkCount).Select(c => $"{work.Work.Source}-{c}").ToArray();
                        var vectors = await coalescer.SubmitAsync(chunks, ct).ConfigureAwait(false);
                        if (vectors.Length != chunkCount)
                        {
                            throw new Exception("Vector count mismatch");
                        }
                        if (num == 5)
                        {
                            graph.Yield(lease, "transient-doc-failure", TimeSpan.FromMinutes(30));
                            return new(WorkUnitState.Failed);
                        }
                    }
                    graph.Complete(lease, "done", () => true);
                    return new(WorkUnitState.Committed);
                }
            }).WaitAsync(TimeSpan.FromSeconds(15));

            var sizes = batchSizes.ToArray();
            double avg = sizes.Average();
            check(result is { Stop: WorkPassStop.Blocked, Selections: 33, Finished: 33, Failed: 1 },
                "WorkPassCoordinator K=8 completes 31 text + 1 media while isolating 1 failed text unit");
            check(avg >= 12.0 && sizes.All(s => s <= 16),
                $"WorkPassCoordinator K=8 + EmbeddingCoalescer achieves avg batch size {avg:F2} >= 12");
            check(executionOrder.Any(e => e.Route == WorkDispatchRoute.Media) && CrossDomainDispatcher.ForGraph(graph).Snapshot.Active == 0,
                "Media unit executes cleanly alongside K=8 text window and releases all ordering turns");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }

    static async Task AutomaticBackoffPolicy(Action<bool, string> check)
    {
        check(WorkPassOptions.Automatic.MaxSelections >= 512 && WorkPassOptions.Automatic.TimeLimit >= TimeSpan.FromMinutes(4),
            "WorkPassOptions.Automatic uses raised bounded pass limits (512 selections / 4 min)");

        string folder = CheckScratch.New("auto-nobackoff-");
        Directory.CreateDirectory(folder);
        try
        {
            var clock = new FixtureClock();
            var graph = new DurableWorkGraph(Path.Combine(folder, "graph.sqlite"), clock);
            var dispatcher = new DurableWorkDispatcher(graph);
            var wake = new AutomaticWorkPolicy(clock);
            var budget = new WorkBudget(4, 1_000_000, long.MaxValue, long.MaxValue, long.MaxValue);

            for (int i = 0; i < 6; i++)
            {
                string src = $"doc-{i}";
                graph.Bind(src, new(src + ".txt", src, folder, 1, 1), "profile");
                string id = graph.Enqueue(src, "embedding");
                graph.Schedule(id, new("text/embedding", 10, new(MemoryBytes: 1)));
                dispatcher.Register(src, WorkDispatchRoute.Text);
            }

            wake.Request();
            check(wake.TryStart(true), "automatic pass starts immediately when requested");
            var coordinator = new WorkPassCoordinator(graph, dispatcher, wake, clock, () => budget);

            // Finish 3 units (one Deferred, two Committed) while 3 dispatchable units remain (MaxSelections = 3).
            var result = await coordinator.RunAsync(new(3, TimeSpan.FromMinutes(4)), new WorkPassHost
            {
                Wait = _ => Task.CompletedTask,
                Execute = (work, _, _) =>
                {
                    if (work.Work.Source == "doc-0")
                    {
                        return Task.FromResult(new WorkUnitOutcome(WorkUnitState.Deferred));
                    }
                    var lease = graph.ClaimScheduled(work.Work.Id, budget)!;
                    graph.Complete(lease, "ok", () => true);
                    return Task.FromResult(new WorkUnitOutcome(WorkUnitState.Committed));
                }
            }).WaitAsync(TimeSpan.FromSeconds(5));
            wake.Complete();

            check(result is { Stop: WorkPassStop.UnitLimit, Selections: 3, Deferred: 1 }
                && wake.State == AutomaticWorkState.Scheduled
                && wake.NextAttempt <= clock.GetUtcNow(),
                "AutomaticWorkPolicy does not sleep 30s when runnable units finished and dispatchable backlog remains");

            // Even after advancing only the 10s restart cadence (not 30s Blocked sleep), next pass can start.
            clock.Advance(10);
            check(wake.TryStart(true), "follow-up automatic pass starts after 10s cadence without 30s Blocked delay");
            wake.Complete();

            // Verify Changed/Deferred at end of a pass where runnable work DID finish does not trigger 30s sleep.
            var endFolder = CheckScratch.New("auto-end-deferred-");
            Directory.CreateDirectory(endFolder);
            try
            {
                var g2 = new DurableWorkGraph(Path.Combine(endFolder, "graph.sqlite"), clock);
                var d2 = new DurableWorkDispatcher(g2);
                var w2 = new AutomaticWorkPolicy(clock);
                for (int i = 0; i < 2; i++)
                {
                    string src = $"item-{i}";
                    g2.Bind(src, new(src + ".txt", src, endFolder, 1, 1), "profile");
                    string id = g2.Enqueue(src, "embedding");
                    g2.Schedule(id, new("text/embedding", 10, new(MemoryBytes: 1)));
                    d2.Register(src, WorkDispatchRoute.Text);
                }
                w2.Request();
                w2.TryStart(true);
                var c2 = new WorkPassCoordinator(g2, d2, w2, clock, () => budget);
                var r2 = await c2.RunAsync(WorkPassOptions.Automatic, new WorkPassHost
                {
                    Wait = _ => Task.CompletedTask,
                    Execute = (work, _, _) =>
                    {
                        if (work.Work.Source == "item-0")
                        {
                            return Task.FromResult(new WorkUnitOutcome(WorkUnitState.Changed));
                        }
                        var lease = g2.ClaimScheduled(work.Work.Id, budget)!;
                        g2.Complete(lease, "ok", () => true);
                        return Task.FromResult(new WorkUnitOutcome(WorkUnitState.Committed));
                    }
                }).WaitAsync(TimeSpan.FromSeconds(5));
                w2.Complete();
                check(r2 is { Selections: 2, Deferred: 1 } && w2.State == AutomaticWorkState.Idle,
                    "single Changed unit alongside committed work does not arm 30s-300s Blocked backoff");
            }
            finally
            {
                SqliteConnection.ClearAllPools();
                try { Directory.Delete(endFolder, true); } catch (IOException) { }
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }

    sealed class FixtureClock : TimeProvider
    {
        DateTimeOffset now = DateTimeOffset.FromUnixTimeSeconds(2_000_000);
        long stamp;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => stamp;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(int seconds)
        {
            stamp += seconds * 1000L;
            now = now.AddSeconds(seconds);
        }
    }
}
