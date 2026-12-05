using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using Scout.Core;

static class StreamingAccelerationChecks
{
    internal static async Task Run(Action<bool, string> check)
    {
        await TextFirstLaneOrdering(check).ConfigureAwait(false);
        await TextFirstWindowAvoidsExactOnUnaffordableMedia(check).ConfigureAwait(false);
        await LivePlanCacheDeltaReuse(check).ConfigureAwait(false);
        await LengthBucketedMegaBatching(check).ConfigureAwait(false);
        await EpochBatchCommitterEndToEnd(check).ConfigureAwait(false);
        await BulkEpochRespectsPayloadBudget(check).ConfigureAwait(false);
    }

    static Task TextFirstLaneOrdering(Action<bool, string> check)
    {
        string folder = CheckScratch.New("text-first-lane-");
        Directory.CreateDirectory(folder);
        try
        {
            var clock = new FixtureTime();
            var graph = new DurableWorkGraph(Path.Combine(folder, "graph.sqlite"), clock);
            var dispatcher = new DurableWorkDispatcher(graph);
            var budget = new WorkBudget(8, 1_000_000, long.MaxValue, long.MaxValue, long.MaxValue);

            long oldTicks = clock.GetUtcNow().AddDays(-10).UtcTicks;
            long recentTicks = clock.GetUtcNow().AddHours(-2).UtcTicks;

            void Add(string source, WorkDispatchRoute route, long stamp, int priority = 0)
            {
                string ext = route == WorkDispatchRoute.Text ? ".txt" : ".pdf";
                graph.Bind(source, new(Path.Combine(folder, source + ext), source, folder, stamp, 128), "profile");
                graph.Schedule(graph.Enqueue(source, route == WorkDispatchRoute.Text ? "embedding" : "media"),
                    new(route.ToString(), priority, new(MemoryBytes: 1)));
                dispatcher.Register(source, route);
            }

            // Old media backlog vs bulk text backlog.
            for (int i = 0; i < 4; i++) Add($"old-media-{i}", WorkDispatchRoute.Media, oldTicks);
            for (int i = 0; i < 5; i++) Add($"bulk-text-{i}", WorkDispatchRoute.Text, oldTicks);

            var selectedRoutes = new List<(string Source, WorkDispatchRoute Route)>();
            while (dispatcher.NextForDispatch(budget, DispatchLanePolicy.TextFirst) is { } next)
            {
                selectedRoutes.Add((next.Work.Source, next.Route));
                graph.Complete(graph.ClaimScheduled(next.Work.Id, budget)!, "ok", () => true);
                dispatcher.Defer(next.Work.Source);
            }

            bool allTextBeforeOldMedia = selectedRoutes.Take(5).All(x => x.Route == WorkDispatchRoute.Text)
                && selectedRoutes.Skip(5).All(x => x.Route == WorkDispatchRoute.Media);
            check(selectedRoutes.Count == 9 && allTextBeforeOldMedia,
                "DispatchLanePolicy.TextFirst drains all bulk text units before older media backlog");

            // Tier-0 recent media (< 24h) preempts bulk text cleanly.
            Add("recent-media", WorkDispatchRoute.Media, recentTicks);
            Add("bulk-text-late", WorkDispatchRoute.Text, oldTicks);
            var first = dispatcher.NextForDispatch(budget, DispatchLanePolicy.TextFirst);
            check(first?.Work.Source == "recent-media",
                "Tier-0 recent media (<24h) preempts bulk text under TextFirst policy");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
        return Task.CompletedTask;
    }

    static Task TextFirstWindowAvoidsExactOnUnaffordableMedia(Action<bool, string> check)
    {
        string folder = CheckScratch.New("text-first-window-");
        Directory.CreateDirectory(folder);
        try
        {
            var clock = new FixtureTime();
            var graph = new DurableWorkGraph(Path.Combine(folder, "graph.sqlite"), clock);
            var dispatcher = new DurableWorkDispatcher(graph);
            var budget = new WorkBudget(8, 1_000, long.MaxValue, long.MaxValue, long.MaxValue);
            long oldTicks = clock.GetUtcNow().AddDays(-10).UtcTicks;
            long recentTicks = clock.GetUtcNow().AddHours(-1).UtcTicks;

            var textSources = new List<string>(600);
            var mediaSources = new List<string>(600);
            for (int i = 0; i < 600; i++)
            {
                string ts = $"text-{i:D4}";
                graph.Bind(ts, new(Path.Combine(folder, ts + ".txt"), ts, folder, oldTicks, 128), "profile");
                graph.Schedule(graph.Enqueue(ts, "embedding"), new("Text", 0, new(MemoryBytes: 1)));
                textSources.Add(ts);

                string ms = $"media-{i:D4}";
                graph.Bind(ms, new(Path.Combine(folder, ms + ".pdf"), ms, folder, oldTicks, 128), "profile");
                graph.Schedule(graph.Enqueue(ms, "media"), new("Media", 0, new(MemoryBytes: 50_000)));
                mediaSources.Add(ms);
            }
            dispatcher.RegisterBatch(textSources, WorkDispatchRoute.Text);
            dispatcher.RegisterBatch(mediaSources, WorkDispatchRoute.Media);

            long scopedBefore = graph.ScopedCandidateQueries;
            long buildsBefore = dispatcher.WindowBuilds;
            int served = 0;
            for (int i = 0; i < 200; i++)
            {
                var next = dispatcher.NextForDispatch(budget, DispatchLanePolicy.TextFirst);
                if (next is null || next.Route != WorkDispatchRoute.Text) break;
                served++;
                dispatcher.Defer(next.Work.Source);
            }
            long scopedDelta = graph.ScopedCandidateQueries - scopedBefore;
            long buildsDelta = dispatcher.WindowBuilds - buildsBefore;
            check(served == 200 && buildsDelta == 1 && scopedDelta <= 2,
                $"TextFirst window serves 200 text units with 600 unaffordable media units using {buildsDelta} build and {scopedDelta} scoped queries");

            // Registering a new affordable Tier-0 media unit invalidates the cached unaffordable-other proof.
            string urgent = "media-urgent";
            graph.Bind(urgent, new(Path.Combine(folder, urgent + ".pdf"), urgent, folder, recentTicks, 128), "profile");
            graph.Schedule(graph.Enqueue(urgent, "media"), new("Media", 0, new(MemoryBytes: 1)));
            dispatcher.Register(urgent, WorkDispatchRoute.Media);
            var preempt = dispatcher.NextForDispatch(budget, DispatchLanePolicy.TextFirst);
            check(preempt?.Work.Source == urgent,
                "newly registered affordable Tier-0 media unit still preempts bulk text");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
        return Task.CompletedTask;
    }

    static async Task LivePlanCacheDeltaReuse(Action<bool, string> check)
    {
        string folder = CheckScratch.New("live-plan-cache-");
        string corpus = Path.Combine(folder, "corpus");
        Directory.CreateDirectory(corpus);
        try
        {
            string docA = Path.Combine(corpus, "a.txt");
            string docB = Path.Combine(corpus, "b.txt");
            File.WriteAllText(docA, "Contenido inicial del documento A para cache viva.");
            File.WriteAllText(docB, "Contenido inicial del documento B para cache viva.");

            var index = new IndexStore(Path.Combine(folder, "index.sqlite"));
            index.ConfigureAccess([corpus], Array.Empty<string>());
            await index.IndexMetadataAsync([corpus], null, default).ConfigureAwait(false);
            while (await index.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256).ConfigureAwait(false) > 0) { }

            string profile = "live-cache-test-profile";
            using var vectors = new SemanticStore(Path.Combine(folder, "vectors.sqlite"));
            using var jobs = new SemanticJobStore(Path.Combine(folder, "jobs.sqlite"));
            var cache = new SemanticEmbeddingCache(Path.Combine(folder, "vectors.sqlite"));
            var graph = index.WorkGraph;
            var planner = new TextWorkPlanner(index, vectors, jobs, cache, graph);
            var liveCache = new TextPlanLiveCache();
            var budget = new SemanticResourceBudget();
            var def = new TextPlanDefinition(profile, 256, false, new(Automatic: true), budget);

            var dispatcher1 = new DurableWorkDispatcher(graph);
            var first = await planner.PrepareAsync(def, dispatcher1, liveCache: liveCache).ConfigureAwait(false);
            check(first.Pending == 2 && dispatcher1.RegisteredCount == 2,
                "initial TextWorkPlanner.PrepareAsync populates TextPlanLiveCache with 2 pending docs");

            // Second prepare with unchanged catalog reuses RAM cache in O(1).
            var dispatcher2 = new DurableWorkDispatcher(graph);
            var second = await planner.PrepareAsync(def, dispatcher2, liveCache: liveCache).ConfigureAwait(false);
            check(second.Pending == 2 && dispatcher2.RegisteredCount == 2,
                "unchanged second TextWorkPlanner.PrepareAsync reuses TextPlanLiveCache routes");

            // Mark one doc committed in RAM and verify cache drops it without full rescan.
            liveCache.MarkCommitted(docA);
            var dispatcher3 = new DurableWorkDispatcher(graph);
            var third = await planner.PrepareAsync(def, dispatcher3, liveCache: liveCache).ConfigureAwait(false);
            check(third.Pending == 1 && dispatcher3.RegisteredCount == 1,
                "TextPlanLiveCache.MarkCommitted removes finished path in memory");

            // Add a third file and verify delta update adds it incrementally.
            string docC = Path.Combine(corpus, "c.txt");
            File.WriteAllText(docC, "Contenido del documento C agregado incrementalmente.");
            await index.UpdatePathsAsync([docC], [corpus]).ConfigureAwait(false);
            while (await index.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256).ConfigureAwait(false) > 0) { }

            var dispatcher4 = new DurableWorkDispatcher(graph);
            var fourth = await planner.PrepareAsync(def, dispatcher4, liveCache: liveCache).ConfigureAwait(false);
            check(fourth.Pending == 2 && dispatcher4.RegisteredCount == 2,
                "TextPlanLiveCache applies incremental MetadataChanges delta cleanly");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }

    static async Task LengthBucketedMegaBatching(Action<bool, string> check)
    {
        var batchCalls = new ConcurrentQueue<string[]>();
        await using var coalescer = new EmbeddingCoalescer(async (texts, _) =>
        {
            batchCalls.Enqueue(texts.ToArray());
            await Task.Yield();
            return texts.Select(DummyVector).ToArray();
        },
        maxBatchInputs: SemanticResourceBudget.MaxCoalescedBatchInputs,
        maxBatchBytes: SemanticResourceBudget.MaxCoalescedBatchBytes);

        // Submit 24 requests of 3 chunks each (72 chunks total > 64) with alternating short & long lengths.
        const int reqCount = 24;
        var inputs = new string[reqCount][];
        for (int i = 0; i < reqCount; i++)
        {
            int len = (i % 2 == 0) ? 40 : 1400;
            inputs[i] = Enumerable.Range(0, 3).Select(c => $"r{i:D2}-c{c}-" + new string('x', len)).ToArray();
        }

        Task<float[][]>[] tasks;
        using (coalescer.BeginFilling())
        {
            using var p = coalescer.EnterProducer();
            tasks = inputs.Select(arr => coalescer.SubmitAsync(arr)).ToArray();
        }
        var results = await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10));

        bool valid = results.Length == reqCount && results.Select((r, idx) => r.Length == inputs[idx].Length).All(x => x);
        var batches = batchCalls.ToArray();
        check(valid && batches.Length >= 2 && batches.Any(b => b.Length > 16 && b.Length <= 64),
            $"EmbeddingCoalescer packs >16 and <=64 inputs with length-bucketing ({string.Join(",", batches.Select(b => b.Length))})");
    }

    static async Task EpochBatchCommitterEndToEnd(Action<bool, string> check)
    {
        string folder = CheckScratch.New("epoch-committer-");
        string corpus = Path.Combine(folder, "corpus");
        Directory.CreateDirectory(corpus);
        try
        {
            var files = new List<string>();
            for (int i = 0; i < 18; i++)
            {
                string file = Path.Combine(corpus, $"small-{i:D2}.txt");
                File.WriteAllText(file, $"Texto corto de prueba #{i} para epoch batch committer.");
                files.Add(file);
            }
            string staleFile = Path.Combine(corpus, "stale.txt");
            File.WriteAllText(staleFile, "Contenido antes de cambiar en disco.");
            string largeFile = Path.Combine(corpus, "large.txt");
            File.WriteAllText(largeFile, string.Join("\n\n", Enumerable.Range(0, 90).Select(k => $"Sección {k}: " + new string('a', 1500))));

            var index = new IndexStore(Path.Combine(folder, "index.sqlite"));
            index.ConfigureAccess([corpus], Array.Empty<string>());
            await index.IndexMetadataAsync([corpus], null, default).ConfigureAwait(false);
            while (await index.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256).ConfigureAwait(false) > 0) { }

            string profile = "epoch-profile";
            using var vectors = new SemanticStore(Path.Combine(folder, "vectors.sqlite"));
            using var jobs = new SemanticJobStore(Path.Combine(folder, "jobs.sqlite"));
            var cache = new SemanticEmbeddingCache(Path.Combine(folder, "vectors.sqlite"));
            var graph = index.WorkGraph;
            var dispatcher = new DurableWorkDispatcher(graph);
            var planner = new TextWorkPlanner(index, vectors, jobs, cache, graph);
            await using var committer = new SemanticEpochCommitter(index, vectors, jobs, cache, graph, maxDocs: 8, maxChunks: 64);

            var options = new SemanticDocumentOptions(Automatic: true, BoundedQuantum: true, EpochCommitter: committer);
            var def = new TextPlanDefinition(profile, 256, false, options, new SemanticResourceBudget());
            await planner.PrepareAsync(def, dispatcher).ConfigureAwait(false);

            var wake = new AutomaticWorkPolicy();
            var processor = new SemanticDocumentProcessor(index, vectors, jobs, cache, profile, 256);
            var budget = new WorkBudget(12, 128L * 1024 * 1024, long.MaxValue, long.MaxValue, long.MaxValue);
            var coordinator = new WorkPassCoordinator(graph, dispatcher, wake, budget: () => budget, textConcurrency: () => 4);

            var resourceBudget = new SemanticResourceBudget();
            var host = new SemanticDocumentHost
            {
                Wait = (_, _) => Task.CompletedTask,
                CheckBudget = _ => Task.CompletedTask,
                Budget = resourceBudget,
                ObserveBatch = inputs => resourceBudget.ValidateBatch(inputs, 256, out _, out _),
                Encode = async (texts, _) =>
                {
                    var enc = await SemanticBatchEncoder.EncodeAsync(cache, profile, 256, texts,
                        (missing, _) => Task.FromResult(missing.Select(DummyVector).ToArray()), CancellationToken.None).ConfigureAwait(false);
                    return new(enc);
                }
            };

            var passResult = await coordinator.RunAsync(WorkPassOptions.Manual with { LanePolicy = DispatchLanePolicy.TextFirst }, new WorkPassHost
            {
                Wait = _ => Task.CompletedTask,
                Execute = async (selected, continuing, ct) =>
                {
                    if (selected.Work.Binding!.Document.Path.Equals(staleFile, StringComparison.OrdinalIgnoreCase))
                    {
                        // Simulate file modified after planning so EpochCommitter must skip stale commit.
                        File.WriteAllText(staleFile, "Modificado concurrentemente para invalidar el epoch.");
                    }
                    var outcome = await new TextUnitExecutor(index, processor, graph)
                        .RunAsync(selected, continuing, options, host, ct).ConfigureAwait(false);
                    return outcome.Outcome;
                }
            }).ConfigureAwait(false);

            await committer.FlushAsync().ConfigureAwait(false);

            var allSmallDocs = index.Documents().Where(d => Path.GetFileName(d.Path).StartsWith("small-", StringComparison.Ordinal)).ToArray();
            int currentSmall = vectors.CurrentPaths(allSmallDocs, profile).Count;
            var staleDoc = index.Documents().Single(d => d.Path.Equals(staleFile, StringComparison.OrdinalIgnoreCase));
            var largeDoc = index.Documents().Single(d => d.Path.Equals(largeFile, StringComparison.OrdinalIgnoreCase));
            var jobSummary = jobs.ActivitySummary(DateTimeOffset.UtcNow.AddHours(-1), new[] { profile });

            check(currentSmall == 18, $"EpochBatchCommitter persisted all 18 small docs ({currentSmall}/18)");
            check(committer.EpochsCommitted >= 1 && committer.EpochsCommitted < 18,
                $"18 small docs committed in {committer.EpochsCommitted} batched epoch(s) instead of 18 individual commits");
            check(!vectors.Current(staleDoc, profile),
                "EpochBatchCommitter verifies source.IsCurrent before commit and skips stale documents");
            check(vectors.PendingVerified(largeDoc, profile, 256, processor.PrepareChunks(largeDoc, index.DocumentBodySnapshot(largeDoc)!), largeDoc.Title).Count > 0 || vectors.Current(largeDoc, profile),
                "large documents (>64 chunks) preserve granular checkpointing path");
            check(jobSummary.Done >= 18,
                $"SemanticJobStore.MarkCommittedBatch recorded {jobSummary.Done} committed jobs");
            check(passResult.Selections > 0, "WorkPassCoordinator completed pass cleanly");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }

    static async Task BulkEpochRespectsPayloadBudget(Action<bool, string> check)
    {
        string folder = CheckScratch.New("bulk-epoch-budget-");
        string corpus = Path.Combine(folder, "corpus");
        Directory.CreateDirectory(corpus);
        try
        {
            // Issue #11: a 32-chunk document (> MaxBatchInputs=16 and > DefaultBatchBytes=64 KiB,
            // <= BulkMaxChunksPerDocument=64) must sub-batch under ValidateBatch without throwing
            // and still commit atomically in one EpochCommitter transaction.
            string mediumFile = Path.Combine(corpus, "medium-32.txt");
            File.WriteAllText(mediumFile, string.Join("\n\n", Enumerable.Range(0, 32).Select(k => $"Sección {k}: " + new string('b', 1500))));

            var index = new IndexStore(Path.Combine(folder, "index.sqlite"));
            index.ConfigureAccess([corpus], Array.Empty<string>());
            await index.IndexMetadataAsync([corpus], null, default).ConfigureAwait(false);
            while (await index.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 64).ConfigureAwait(false) > 0) { }

            string profile = "epoch-budget-profile";
            using var vectors = new SemanticStore(Path.Combine(folder, "vectors.sqlite"));
            using var jobs = new SemanticJobStore(Path.Combine(folder, "jobs.sqlite"));
            var cache = new SemanticEmbeddingCache(Path.Combine(folder, "vectors.sqlite"));
            var graph = index.WorkGraph;
            var dispatcher = new DurableWorkDispatcher(graph);
            var resourceBudget = new SemanticResourceBudget();
            var planner = new TextWorkPlanner(index, vectors, jobs, cache, graph);
            await using var committer = new SemanticEpochCommitter(index, vectors, jobs, cache, graph, maxDocs: 8, maxChunks: 64);

            var options = new SemanticDocumentOptions(Automatic: true, BoundedQuantum: false, EpochCommitter: committer);
            await planner.PrepareAsync(new TextPlanDefinition(profile, 256, false, options, resourceBudget), dispatcher).ConfigureAwait(false);

            var processor = new SemanticDocumentProcessor(index, vectors, jobs, cache, profile, 256);
            var mediumDoc = index.Documents().Single(d => d.Path.Equals(mediumFile, StringComparison.OrdinalIgnoreCase));
            var chunks = processor.PrepareChunks(mediumDoc, index.DocumentBodySnapshot(mediumDoc)!);
            int maxObservedBatch = 0;
            int observedCalls = 0;
            var host = new SemanticDocumentHost
            {
                Wait = (_, _) => Task.CompletedTask,
                CheckBudget = _ => Task.CompletedTask,
                Budget = resourceBudget,
                ObserveBatch = inputs =>
                {
                    observedCalls++;
                    maxObservedBatch = Math.Max(maxObservedBatch, inputs.Length);
                    resourceBudget.ValidateBatch(inputs, 256, out _, out _);
                },
                Encode = async (texts, _) =>
                {
                    var enc = await SemanticBatchEncoder.EncodeAsync(cache, profile, 256, texts,
                        (missing, _) => Task.FromResult(missing.Select(DummyVector).ToArray()), CancellationToken.None).ConfigureAwait(false);
                    return new(enc);
                }
            };

            var body = index.DocumentBodySnapshot(mediumDoc)!;
            var result = await processor.ProcessAsync(mediumDoc, body, options, host, CancellationToken.None).ConfigureAwait(false);
            await committer.FlushAsync().ConfigureAwait(false);

            check(chunks.Count > SemanticResourceBudget.MaxBatchInputs && chunks.Count <= SemanticEpochCommitter.BulkMaxChunksPerDocument,
                $"32-section fixture enters bulk epoch range ({chunks.Count} chunks)");
            check(result.State == SemanticDocumentState.Committed
                && result.Completed == chunks.Count
                && vectors.Current(mediumDoc, profile)
                && observedCalls >= 2
                && maxObservedBatch <= SemanticResourceBudget.MaxBatchInputs,
                $"ProcessBulkEpochAsync slices {chunks.Count} chunks into {observedCalls} ValidateBatch-safe batches (max {maxObservedBatch}) and commits atomically");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }

    static float[] DummyVector(string text)
    {
        var vector = new float[256];
        int hash = StringComparer.Ordinal.GetHashCode(text);
        vector[0] = 1.0f;
        vector[1] = (hash & 0xFFFF) / 65536.0f + 0.01f;
        double norm = Math.Sqrt(vector.Sum(v => (double)v * v));
        for (int i = 0; i < vector.Length; i++) vector[i] = (float)(vector[i] / norm);
        return vector;
    }
}
