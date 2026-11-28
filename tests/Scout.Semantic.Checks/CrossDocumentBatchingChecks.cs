using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using Scout.Core;

static class CrossDocumentBatchingChecks
{
    static float[] ExpectedVector(string preparedInput)
    {
        var vector = new float[256];
        byte[] hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(preparedInput));
        for (int i = 0; i < 16; i++)
        {
            vector[i] = 0.05f + hash[i] / 255.0f;
        }
        double norm = Math.Sqrt(vector.Sum(v => (double)v * v));
        for (int i = 0; i < vector.Length; i++)
        {
            vector[i] = (float)(vector[i] / norm);
        }
        return vector;
    }

    public static async Task Run()
    {
        int checks = 0;
        void Check(bool ok, string name)
        {
            if (!ok) throw new Exception(name);
            Console.WriteLine("PASS " + name);
            checks++;
        }

        await RunEndToEndCoalescingPass(Check).ConfigureAwait(false);
        await RunCheckpointFailureIsolation(Check).ConfigureAwait(false);
        Console.WriteLine($"{checks} semantic cross-document batching checks passed");
    }

    static async Task RunEndToEndCoalescingPass(Action<bool, string> check)
    {
        string root = Path.Combine(Path.GetTempPath(), "Scout-semantic-coalesce-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string library = Path.Combine(root, "library");
            Directory.CreateDirectory(library);
            const int docCount = 32;
            for (int i = 0; i < docCount; i++)
            {
                // 1, 2, or 3 chunks (SemanticMath chunks at <= 1600 chars with 256 overlap).
                int targetChunks = 1 + (i % 3);
                string body = targetChunks switch
                {
                    1 => $"Documento corto {i:D2} sobre arquitectura de motores locales y búsqueda híbrida.",
                    2 => string.Join(" ", Enumerable.Range(0, 230).Select(w => $"d{i:D2}w{w:D3}")),
                    _ => string.Join(" ", Enumerable.Range(0, 420).Select(w => $"d{i:D2}t{w:D3}"))
                };
                File.WriteAllText(Path.Combine(library, $"doc-{i:D2}.txt"), body);
            }

            var store = new IndexStore(Path.Combine(root, "index.sqlite"));
            store.ConfigureAccess([library]);
            await store.IndexMetadataAsync([library], null, default).ConfigureAwait(false);
            while (await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256).ConfigureAwait(false) > 0) { }

            string vectorPath = Path.Combine(root, "vectors.sqlite");
            var vectors = new SemanticStore(vectorPath);
            var cache = new SemanticEmbeddingCache(vectorPath);
            using var jobs = new SemanticJobStore(Path.Combine(root, "jobs.sqlite"));
            var graph = new DurableWorkGraph(store.WorkGraphPath);
            const string profile = "coalesce-fixture|ipc-b11671-v2";

            var definition = new TextPlanDefinition(profile, 256, DocumentsOnly: true, new SemanticDocumentOptions(Automatic: true, BoundedQuantum: true), new SemanticResourceBudget());
            var planner = new TextWorkPlanner(store, vectors, jobs, cache, graph);
            var dispatcher = new DurableWorkDispatcher(graph);
            var plan = await planner.PrepareAsync(definition, dispatcher).ConfigureAwait(false);
            check(plan.Pending == docCount, $"planned {plan.Pending} small 1-3 chunk documents");

            var batchSizes = new ConcurrentQueue<int>();
            var seenRequests = new ConcurrentQueue<string[]>();
            await using var coalescer = new EmbeddingCoalescer(async (texts, _) =>
            {
                batchSizes.Enqueue(texts.Length);
                seenRequests.Enqueue(texts.ToArray());
                await Task.Yield();
                return texts.Select(ExpectedVector).ToArray();
            }, maxBatchInputs: SemanticResourceBudget.MaxBatchInputs);

            var processor = new SemanticDocumentProcessor(store, vectors, jobs, cache, profile, 256);
            var wake = new AutomaticWorkPolicy();
            var budget = new WorkBudget(8, 256L * 1024 * 1024, long.MaxValue, long.MaxValue, long.MaxValue);
            var coordinator = new WorkPassCoordinator(graph, dispatcher, wake, budget: () => budget, textConcurrency: () => 8);

            var passResult = await coordinator.RunAsync(WorkPassOptions.Automatic, new WorkPassHost
            {
                Wait = _ => Task.CompletedTask,
                Coalescer = coalescer,
                Execute = async (selected, continuing, ct) =>
                {
                    var host = new SemanticDocumentHost
                    {
                        Wait = (_, checkLease) => { checkLease(); return Task.CompletedTask; },
                        CheckBudget = _ => Task.CompletedTask,
                        Budget = definition.Budget,
                        ObserveBatch = _ => { },
                        Encode = async (texts, encodeCt) =>
                        {
                            var batch = await SemanticBatchEncoder.EncodeAsync(cache, profile, 256, texts,
                                (missing, cancel) => coalescer.SubmitAsync(missing, cancel), encodeCt).ConfigureAwait(false);
                            return new(batch);
                        }
                    };
                    var execution = await new TextUnitExecutor(store, processor, graph)
                        .RunAsync(selected, continuing, definition.Options, host, ct).ConfigureAwait(false);
                    return execution.Outcome;
                }
            }).WaitAsync(TimeSpan.FromSeconds(30));

            var sizes = batchSizes.ToArray();
            double average = sizes.Average();
            var docs = store.Documents();
            bool allPublished = docs.All(d => vectors.Current(d, profile));
            check(passResult is { Stop: WorkPassStop.Drained, Finished: docCount } && allPublished,
                "all 32 documents commit cleanly under K=8 cross-document batching");
            check(average >= 12.0 && sizes.All(s => s <= 16),
                $"end-to-end TextWorkPlanner+WorkPassCoordinator+EmbeddingCoalescer averages {average:F2} >= 12 inputs/batch");

            // Spot-check vector math matches single-document baseline using SemanticStore.Search.
            string probeQuery = "title: doc-17.txt | text: " + SemanticMath.Chunks(store.DocumentBodySnapshot(docs.Single(d => d.Title == "doc-17.txt"))!)[0];
            var hits = vectors.Search(ExpectedVector(probeQuery), profile, 256, null, CancellationToken.None, limit: 5);
            check(hits.Count > 0 && hits[0].Hit.Title == "doc-17.txt" && hits[0].Score > 0.999,
                "coalesced vectors match exact single-document vector math and rank top-1");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    static async Task RunCheckpointFailureIsolation(Action<bool, string> check)
    {
        string root = Path.Combine(Path.GetTempPath(), "Scout-semantic-fail-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string library = Path.Combine(root, "library");
            Directory.CreateDirectory(library);
            // Multi-chunk doc (4 chunks) with InitialBudget=2 so chunk batch 1 checkpoints before batch 2 fails.
            string multiBody = string.Join(" ", Enumerable.Range(0, 620).Select(w => $"checkpointword{w:D4}"));
            File.WriteAllText(Path.Combine(library, "00-multi.txt"), multiBody);
            File.WriteAllText(Path.Combine(library, "01-good-a.txt"), "Primer documento sano para lote compartido.");
            File.WriteAllText(Path.Combine(library, "02-good-b.txt"), "Segundo documento sano para lote compartido.");

            var store = new IndexStore(Path.Combine(root, "index.sqlite"));
            store.ConfigureAccess([library]);
            await store.IndexMetadataAsync([library], null, default).ConfigureAwait(false);
            while (await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256).ConfigureAwait(false) > 0) { }

            string vectorPath = Path.Combine(root, "vectors.sqlite");
            var vectors = new SemanticStore(vectorPath);
            var cache = new SemanticEmbeddingCache(vectorPath);
            using var jobs = new SemanticJobStore(Path.Combine(root, "jobs.sqlite"));
            var graph = new DurableWorkGraph(store.WorkGraphPath);
            const string profile = "fail-fixture|ipc-b11671-v2";

            var definition = new TextPlanDefinition(profile, 256, DocumentsOnly: true, new SemanticDocumentOptions(Automatic: true, InitialBudget: 16, BoundedQuantum: true), new SemanticResourceBudget(8192));
            var planner = new TextWorkPlanner(store, vectors, jobs, cache, graph);
            var dispatcher = new DurableWorkDispatcher(graph);
            await planner.PrepareAsync(definition, dispatcher).ConfigureAwait(false);

            bool failSecondMultiBatch = true;
            int totalEncodedChunks = 0;
            await using var coalescer = new EmbeddingCoalescer(async (texts, _) =>
            {
                await Task.Yield();
                // First batch of 00-multi.txt checkpoints chunks 0..1; fail on chunk >= 2 ("checkpointword0250").
                if (failSecondMultiBatch && texts.Any(t => t.Contains("checkpointword0250", StringComparison.Ordinal)))
                {
                    failSecondMultiBatch = false;
                    throw new TimeoutException("transient chunk-batch failure");
                }
                Interlocked.Add(ref totalEncodedChunks, texts.Length);
                return texts.Select(ExpectedVector).ToArray();
            }, maxBatchInputs: 16);

            var processor = new SemanticDocumentProcessor(store, vectors, jobs, cache, profile, 256);
            var wake = new AutomaticWorkPolicy();
            var budget = new WorkBudget(8, 256L * 1024 * 1024, long.MaxValue, long.MaxValue, long.MaxValue);
            var coordinator = new WorkPassCoordinator(graph, dispatcher, wake, budget: () => budget, textConcurrency: () => 4);

            async Task<WorkUnitOutcome> Execute(WorkDispatch selected, bool continuing, CancellationToken ct)
            {
                var host = new SemanticDocumentHost
                {
                    Wait = (_, checkLease) => { checkLease(); return Task.CompletedTask; },
                    CheckBudget = _ => Task.CompletedTask,
                    Budget = definition.Budget,
                    ObserveBatch = _ => { },
                    Encode = async (texts, encodeCt) =>
                    {
                        var batch = await SemanticBatchEncoder.EncodeAsync(cache, profile, 256, texts,
                            (missing, cancel) => coalescer.SubmitAsync(missing, cancel), encodeCt).ConfigureAwait(false);
                        return new(batch);
                    }
                };
                var execution = await new TextUnitExecutor(store, processor, graph)
                    .RunAsync(selected, continuing, definition.Options, host, ct).ConfigureAwait(false);
                return execution.Outcome;
            }

            var firstPass = await coordinator.RunAsync(WorkPassOptions.Manual, new WorkPassHost
            {
                Wait = _ => Task.CompletedTask,
                Coalescer = coalescer,
                Execute = Execute
            }).WaitAsync(TimeSpan.FromSeconds(15));

            var docs = store.Documents().ToDictionary(d => d.Title, StringComparer.Ordinal);
            check(firstPass.Failed == 1
                && vectors.Current(docs["01-good-a.txt"], profile)
                && vectors.Current(docs["02-good-b.txt"], profile)
                && !vectors.Current(docs["00-multi.txt"], profile),
                "failure on multi-chunk doc does not prevent good docs from committing");
            check(vectors.PendingCount([docs["00-multi.txt"]], profile, 256) >= 2,
                "failed multi-chunk doc retains its saved chunk checkpoint in SemanticStore");

            // Retry: force graph retry readiness by creating a new planner pass on remaining pending work.
            int encodedBeforeRetry = Volatile.Read(ref totalEncodedChunks);
            var dispatcher2 = new DurableWorkDispatcher(graph);
            var plan2 = await planner.PrepareAsync(definition, dispatcher2).ConfigureAwait(false);
            var coordinator2 = new WorkPassCoordinator(graph, dispatcher2, wake, budget: () => budget, textConcurrency: () => 4);
            // Make retry immediate in graph so pass 2 claims the failed node right away.
            using (var db = new SqliteConnection("Data Source=" + graph.DatabasePath))
            {
                db.Open();
                using var cmd = db.CreateCommand();
                cmd.CommandText = "UPDATE work_node SET retry_at=0 WHERE state='retry'";
                cmd.ExecuteNonQuery();
            }
            var secondPass = await coordinator2.RunAsync(WorkPassOptions.Manual, new WorkPassHost
            {
                Wait = _ => Task.CompletedTask,
                Coalescer = coalescer,
                Execute = Execute
            }).WaitAsync(TimeSpan.FromSeconds(15));

            int encodedDuringRetry = Volatile.Read(ref totalEncodedChunks) - encodedBeforeRetry;
            int totalMultiChunks = SemanticMath.Chunks(store.DocumentBodySnapshot(docs["00-multi.txt"])!).Count;
            check(vectors.Current(docs["00-multi.txt"], profile) && encodedDuringRetry < totalMultiChunks,
                $"failed doc resumes from checkpoint on retry (re-encoded {encodedDuringRetry} of {totalMultiChunks} chunks)");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }
}
