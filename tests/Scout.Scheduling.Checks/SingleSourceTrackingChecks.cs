using Microsoft.Data.Sqlite;
using Scout.Core;

static class SingleSourceTrackingChecks
{
    static float[] UnitVector(int index = 0)
    {
        var v = new float[SemanticModelContract.Dimension];
        v[index % v.Length] = 1f;
        return v;
    }

    static long Scalar(string dbPath, string sql, params (string Name, object Value)[] parameters)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    public static async Task RunAsync(Action<bool, string> check)
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "Scout-single-source-" + Guid.NewGuid().ToString("N"));
        string dataDir = Path.Combine(tempRoot, "data");
        string corpus = Path.Combine(tempRoot, "corpus");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(corpus);
        try
        {
            string readyFile = Path.Combine(corpus, "ready.txt");
            string partialFile = Path.Combine(corpus, "partial.txt");
            string emptyFile = Path.Combine(corpus, "empty.txt");
            string imageFile = Path.Combine(corpus, "photo.png");
            await File.WriteAllTextAsync(readyFile, "single source of truth text document with enough content to embed");
            await File.WriteAllTextAsync(partialFile, string.Join("\n\n", Enumerable.Range(0, 22).Select(i => $"section {i} " + new string((char)('a' + (i % 26)), 1500))));
            await File.WriteAllTextAsync(emptyFile, "");
            await File.WriteAllBytesAsync(imageFile, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

            string catalogPath = ScoutStoragePaths.Catalog(dataDir);
            var store = new IndexStore(catalogPath);
            store.ConfigureAccess([corpus]);
            await store.IndexMetadataAsync([corpus], null, default);
            while (await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256) > 0) { }

            check(store.WorkGraphPath.Equals(catalogPath, StringComparison.OrdinalIgnoreCase)
                  && store.ChangeJournalPath.Equals(catalogPath, StringComparison.OrdinalIgnoreCase)
                  && store.ContentHashesPath.Equals(catalogPath, StringComparison.OrdinalIgnoreCase)
                  && store.MftCachePath.Equals(catalogPath, StringComparison.OrdinalIgnoreCase)
                  && store.PdfTextPath.Equals(ScoutStoragePaths.Media(dataDir), StringComparison.OrdinalIgnoreCase)
                  && store.MediaDatabasePath.Equals(ScoutStoragePaths.Media(dataDir), StringComparison.OrdinalIgnoreCase)
                  && store.ResolveTranscriptPath().Equals(ScoutStoragePaths.Media(dataDir), StringComparison.OrdinalIgnoreCase),
                "consolidated catalog.sqlite routes catalog/graph/journal/hashes/mft to catalog.sqlite and pdf/media/transcripts to media.sqlite");

            const string profile = "single-source-profile";
            string vectorPath = ScoutStoragePaths.NativeVectors(dataDir, profile);
            using var vectors = new SemanticStore(vectorPath);
            var cache = new SemanticEmbeddingCache(vectorPath);
            var graph = store.WorkGraph;
            var dispatcher = new DurableWorkDispatcher(graph);

            await using var resources = new SemanticResourceSession(graph);
            resources.ObserveBody("sample-body-text");
            resources.Transition(SemanticSessionMode.Paused);

            graph.Paused = true;
            graph.Cursor(profile, readyFile);
            check(graph.Paused && graph.Cursor(profile) == readyFile && !File.Exists(Path.Combine(dataDir, ScoutStoragePaths.LegacySemanticJobsFileName)),
                "pause and cursor persist directly in DurableWorkGraph without creating semantic-jobs.sqlite");
            graph.Paused = false;

            var planner = new TextWorkPlanner(store, vectors, jobs: null, cache, graph);
            var definition = new TextPlanDefinition(profile, SemanticModelContract.Dimension, DocumentsOnly: false,
                new(Automatic: true, Economic: false, BoundedQuantum: true), resources.Budget);
            var plan = await planner.PrepareAsync(definition, dispatcher);
            check(plan.Pending == 2 && plan.Unavailable == 0,
                "single-source planner plans ready/partial text documents without SemanticJobStore");

            // Check collapsed 2-stage DAG for text semantic plans & zero Current/Pending duplication in text_planning_known.
            long totalWorkNodes = Scalar(catalogPath, "SELECT count(*) FROM work_node n JOIN work_source s ON s.source=n.source WHERE substr(s.profile,1,length($p))=$p AND n.stage IN ('observe','verify','read','prepare','embedding','publish')", ("$p", profile));
            long obsoleteSetupStages = Scalar(catalogPath, "SELECT count(*) FROM work_node n JOIN work_source s ON s.source=n.source WHERE substr(s.profile,1,length($p))=$p AND n.stage IN ('observe','verify','read','prepare')", ("$p", profile));
            long duplicatedKnownRows = Scalar(catalogPath, "SELECT count(*) FROM text_planning_known WHERE state IN (0, 1)");
            check(obsoleteSetupStages == 0 && totalWorkNodes == 4 && duplicatedKnownRows == 0,
                $"text planning uses 2-stage DAG (embedding, publish) and zero Current/Pending duplication in text_planning_known (nodes={totalWorkNodes}, obsolete={obsoleteSetupStages}, dup={duplicatedKnownRows})");

            // Check partial crash-safe fragment checkpoint + fence + final publish via TextUnitExecutor (jobs: null).
            var docs = store.CatalogMetadataForPaths([readyFile, partialFile]).ToDictionary(d => d.Path, StringComparer.OrdinalIgnoreCase);
            var docPartial = docs[partialFile];
            var bindings = graph.PendingBindings(profile).ToDictionary(b => b.Document.Path, StringComparer.OrdinalIgnoreCase);
            string readySource = bindings[readyFile].Source;
            string partialSource = bindings[partialFile].Source;

            // Claim and yield readyFile with error/backoff so NextForDispatch focuses on partialFile and readyFile remains pending for diagnostics/fencing checks.
            var readyClaim = graph.Claim(readySource + "/embedding")!;
            graph.Yield(readyClaim, "simulated-worker-stall", TimeSpan.FromMinutes(10));

            var processor = new SemanticDocumentProcessor(store, vectors, jobs: null, cache, profile, SemanticModelContract.Dimension);
            var executor = new TextUnitExecutor(store, processor, graph);

            var partialDispatch = dispatcher.NextForDispatch(ResourceGovernor.Process.WorkBudget)!;
            check(string.Equals(partialDispatch.Work.Source, partialSource, StringComparison.Ordinal),
                "dispatcher selects partial text source when peer source is in retry backoff");

            int chunkBatchCount = 0;
            var partialOutcome = await executor.RunAsync(partialDispatch, false, new(Automatic: true, BoundedQuantum: true), new SemanticDocumentHost
            {
                Wait = (_, _) => Task.CompletedTask,
                CheckBudget = _ => Task.CompletedTask,
                Budget = resources.Budget,
                ObserveBatch = _ => { },
                ShouldYield = () => chunkBatchCount >= 1,
                Encode = (inputs, _) =>
                {
                    chunkBatchCount++;
                    return Task.FromResult(new SemanticDocumentEncoding(
                        new SemanticBatchEncoding(inputs.Select((_, i) => UnitVector(i)).ToArray(), 0, 0, inputs.Length),
                        1, 1, inputs.Length, false));
                }
            }, default);

            check(partialOutcome.Outcome.State == WorkUnitState.Partial
                  && graph.InputPlan(partialSource) is { Inputs: >= 2 }
                  && Scalar(catalogPath, "SELECT checkpoint FROM work_node WHERE id=$id", ("$id", partialSource + "/embedding")) >= 1,
                "partial text execution saves fragment checkpoint and input plan directly in DurableWorkGraph without SemanticJobStore");

            // Resume partial document and commit cleanly.
            var plan2 = await planner.PrepareAsync(definition, dispatcher);
            var resumeDispatch = dispatcher.NextForDispatch(ResourceGovernor.Process.WorkBudget)!;
            var commitOutcome = await executor.RunAsync(resumeDispatch, true, new(Automatic: true, BoundedQuantum: true), new SemanticDocumentHost
            {
                Wait = (_, _) => Task.CompletedTask,
                CheckBudget = _ => Task.CompletedTask,
                Budget = resources.Budget,
                ObserveBatch = _ => { },
                Encode = (inputs, _) => Task.FromResult(new SemanticDocumentEncoding(
                    new SemanticBatchEncoding(inputs.Select((_, i) => UnitVector(i + 5)).ToArray(), 0, 0, inputs.Length),
                    1, 1, inputs.Length, false))
            }, default);
            check(commitOutcome.Outcome.State == WorkUnitState.Committed && vectors.Current(docPartial, profile),
                "resumed text execution completes and publishes 256D vectors with jobs=null");

            // Check stale lease fencing against DurableWorkGraph.Checkpoint directly using yielded readyClaim.
            bool fenced = false;
            try
            {
                graph.Checkpoint(readyClaim, 99, () => true, () => { });
            }
            catch (SemanticSourceChangedException)
            {
                fenced = true;
            }
            check(fenced, "DurableWorkGraph.Checkpoint rejects stale lease fencing cleanly");

            // Check ActivitySummary, PendingIssues, Report directly on DurableWorkGraph.
            var (pending, done) = graph.ActivitySummary(DateTimeOffset.UtcNow.AddHours(-1), [profile]);
            check(pending == 1 && done == 1,
                "DurableWorkGraph.ActivitySummary reflects exact pending (1 readyFile) and recently done (1 partialFile) counts");

            check(graph.PendingIssues([docs[readyFile], docPartial]).Contains("simulated-worker-stall", StringComparison.Ordinal)
                  && graph.Report().Contains("fragmentos confirmados", StringComparison.Ordinal),
                "DurableWorkGraph surfaces PendingIssues and Report directly for Diagnostics");

            // Media single-source pass (jobs: null)
            var mediaDbPath = ScoutStoragePaths.Media(dataDir);
            var sidecar = new MultimodalStore(mediaDbPath);
            var mediaDef = new MediaPlanDefinition(profile, profile + "|media-v1|test", new MediaOptions(), 10, documentsOnly: false);
            var mediaPlanner = new MediaWorkPlanner(store, jobs: null, sidecar, graph, mediaDbPath);
            var mediaPlan = await mediaPlanner.PrepareAsync(mediaDef, dispatcher);
            var docImage = store.CatalogMetadataForPaths([imageFile]).Single();
            var mediaExec = new MediaUnitExecutor(store, jobs: null, sidecar, graph);
            var mediaRes = await mediaExec.RunAsync(mediaDef, docImage, new MediaUnitExecution
            {
                Wait = _ => Task.CompletedTask,
                Run = async (_, lease, checkpoint, ct) =>
                {
                    var imgProc = new ImageMediaProcessor(sidecar, jobs: null, store.IsMediaCurrent);
                    await imgProc.RunAsync(docImage, mediaDef.Profile, lease, new ImageExecution
                    {
                        Read = _ => AsyncBytes([1, 2, 3, 4]),
                        State = () => new("complete", "1/1"),
                        Encode = (_, _) => Task.FromResult(new ImageEncodedVector(mediaDef.Profile, UnitVector(3), 1.0)),
                        Wait = (_, _) => Task.CompletedTask,
                        CheckBudget = _ => Task.CompletedTask,
                        GraphCheckpoint = checkpoint
                    }, ct);
                    return true;
                }
            }, default);
            check(mediaPlan.Scheduled == 1
                  && mediaRes.State == MediaUnitState.Committed
                  && !File.Exists(Path.Combine(dataDir, ScoutStoragePaths.LegacySemanticJobsFileName))
                  && graph.ActivitySummary(DateTimeOffset.UtcNow.AddHours(-1), [profile, mediaDef.Profile, mediaDef.WorkProfile(docImage)]).Done == 2,
                "media planning and execution run end-to-end with jobs=null without creating semantic-jobs.sqlite");
        }
        finally
        {
            await CrossDomainDispatcher.ForGraph(new DurableWorkGraph(ScoutStoragePaths.Catalog(dataDir))).DisposeAsync();
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    static async IAsyncEnumerable<ImagePiece> AsyncBytes(byte[] bytes)
    {
        await Task.CompletedTask;
        yield return new(bytes);
    }
}
