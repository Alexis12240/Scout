using Microsoft.Data.Sqlite;
using Scout.Core;

static class IncrementalPlanningChecks
{
    static float[] Vector()
    {
        var v = new float[256];
        v[0] = 1;
        return v;
    }

    public static async Task Run(string parent, Action<bool, string> check)
    {
        string root = Path.Combine(parent, "incremental-text-plan");
        string corpus = Path.Combine(root, "corpus");
        Directory.CreateDirectory(corpus);

        var files = Enumerable.Range(0, 260)
            .Select(i => Path.Combine(corpus, $"item-{i:D3}.txt"))
            .ToArray();
        foreach (string file in files)
        {
            await File.WriteAllTextAsync(file, "incremental text planning fixture " + Path.GetFileNameWithoutExtension(file));
        }

        var store = new IndexStore(Path.Combine(root, "catalog.sqlite"));
        store.ConfigureAccess([corpus]);
        await store.IndexMetadataAsync([corpus], null, default);
        while (await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256) > 0) { }

        var vectors = new SemanticStore(Path.Combine(root, "vectors.sqlite"));
        var cache = new SemanticEmbeddingCache(Path.Combine(root, "vectors.sqlite"));
        using var jobs = new SemanticJobStore(Path.Combine(root, "jobs.sqlite"));
        var graph = new DurableWorkGraph(store.WorkGraphPath);

        foreach (var doc in store.Documents())
        {
            vectors.Put(doc, "profile", [store.DocumentBodySnapshot(doc)!], [Vector()], 256);
        }

        var autoDefinition = new TextPlanDefinition(
            "profile",
            256,
            true,
            new(Automatic: true, BoundedQuantum: true),
            new());

        int pages = 0;
        var progress = new InlineProgress(_ => pages++);

        // Cold automatic sweep scans all 3 pages (260 docs = 128 + 128 + 4) and saves durable checkpoint.
        var planner1 = new TextWorkPlanner(store, vectors, jobs, cache, graph);
        var dispatcher1 = new DurableWorkDispatcher(graph);
        var cold = await planner1.PrepareAsync(autoDefinition, dispatcher1, progress: progress);
        check(cold.Documents == 260 && cold.Current == 260 && cold.Pending == 0 && pages == 3,
            "initial automatic text planning scans all catalog pages and persists durable checkpoint");

        // Second automatic pass with fresh planner/dispatcher skips O(N) catalog scan completely.
        pages = 0;
        var planner2 = new TextWorkPlanner(store, vectors, jobs, cache, graph);
        var dispatcher2 = new DurableWorkDispatcher(graph);
        var idle = await planner2.PrepareAsync(autoDefinition, dispatcher2, progress: progress);
        check(idle.Documents == 260 && idle.Current == 260 && idle.Pending == 0 && pages == 0 && dispatcher2.RegisteredCount == 0,
            "unchanged catalog skips O(N) TextPlanningPage enumeration across automatic cycles");

        // Insert a new document: delta is detected immediately without scanning all 260 unchanged docs.
        string inserted = Path.Combine(corpus, "item-260-new.txt");
        await File.WriteAllTextAsync(inserted, "newly arrived automatic text planning fixture");
        await store.IndexMetadataAsync([corpus], null, default);
        while (await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256) > 0) { }

        pages = 0;
        var planner3 = new TextWorkPlanner(store, vectors, jobs, cache, graph);
        var dispatcher3 = new DurableWorkDispatcher(graph);
        var afterInsert = await planner3.PrepareAsync(autoDefinition, dispatcher3, progress: progress);
        check(afterInsert.Documents == 261 && afterInsert.Current == 260 && afterInsert.Pending == 1 && pages == 1 && dispatcher3.RegisteredCount == 1,
            "newly inserted document is detected immediately via metadata delta without full O(N) scan");

        // Modify an existing embedded document: delta catches both pending docs without full O(N) scan.
        await File.WriteAllTextAsync(files[5], "modified text planning content " + Guid.NewGuid().ToString("N"));
        File.SetLastWriteTimeUtc(files[5], DateTime.UtcNow.AddSeconds(5));
        await store.IndexMetadataAsync([corpus], null, default);
        while (await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256) > 0) { }

        pages = 0;
        var planner4 = new TextWorkPlanner(store, vectors, jobs, cache, graph);
        var dispatcher4 = new DurableWorkDispatcher(graph);
        var afterModify = await planner4.PrepareAsync(autoDefinition, dispatcher4, progress: progress);
        check(afterModify.Documents == 261 && afterModify.Current == 259 && afterModify.Pending == 2 && pages == 1 && dispatcher4.RegisteredCount == 2,
            "modified document is detected immediately alongside existing pending work without full O(N) scan");

        // Unchanged pending work reuses its durable plan: no page is re-evaluated (no body
        // reads, no stage re-registration), yet both routes stay dispatchable.
        pages = 0;
        var reuseDispatcher = new DurableWorkDispatcher(graph);
        long accessBefore = ContentAccessPolicy.EntryChecks;
        var reused = await new TextWorkPlanner(store, vectors, jobs, cache, graph).PrepareAsync(autoDefinition, reuseDispatcher, progress: progress);
        long reuseAccessChecks = ContentAccessPolicy.EntryChecks - accessBefore;
        // Only the bounded recovery page (3 checks per inspected source) may open files;
        // reusing a pending route must not, or a pass with thousands pending opens them all.
        check(reuseAccessChecks <= 3 * reused.Recovery.Inspected,
            $"reusing unchanged pending routes opens no file beyond the bounded recovery page ({reuseAccessChecks} checks, {reused.Recovery.Inspected} inspected)");
        check(reused.Documents == 261 && reused.Current == 259 && reused.Pending == 2 && pages == 0 && reuseDispatcher.RegisteredCount == 2
              && reuseDispatcher.NextForDispatch(ResourceGovernor.Process.WorkBudget) is not null,
            "unchanged pending documents reuse their durable routes without re-reading bodies on every automatic pass");

        // A pending document published by an earlier pass becomes current without re-planning.
        var insertedDoc = store.Documents().First(d => string.Equals(d.Path, inserted, StringComparison.OrdinalIgnoreCase));
        vectors.Put(insertedDoc, "profile", [store.DocumentBodySnapshot(insertedDoc)!], [Vector()], 256);
        pages = 0;
        var afterPublishDispatcher = new DurableWorkDispatcher(graph);
        var afterPublish = await new TextWorkPlanner(store, vectors, jobs, cache, graph).PrepareAsync(autoDefinition, afterPublishDispatcher, progress: progress);
        check(afterPublish.Documents == 261 && afterPublish.Current == 260 && afterPublish.Pending == 1 && pages == 0 && afterPublishDispatcher.RegisteredCount == 1,
            "published pending document is reclassified as current while the remaining route is reused");

        // Explicit full pass (Automatic == false) remains fully compatible and traverses all pages.
        pages = 0;
        var fullDispatcher = new DurableWorkDispatcher(graph);
        var full = await new TextWorkPlanner(store, vectors, jobs, cache, graph).PrepareAsync(
            autoDefinition with { Options = new(Automatic: false, BoundedQuantum: true) },
            fullDispatcher,
            progress: progress);
        check(full.Documents == 261 && full.Current == 260 && full.Pending == 1 && pages == 3 && fullDispatcher.RegisteredCount == 1,
            "explicit full pass preserves complete paged enumeration when requested");

        // Interrupted automatic sweep resumes from cursor_path without losing pending documents from earlier pages.
        var resumeDefinition = autoDefinition with { Profile = "resume-profile" };
        using var cancel = new CancellationTokenSource();
        int interruptedPages = 0;
        bool cancelled = false;
        try
        {
            await new TextWorkPlanner(store, vectors, jobs, cache, graph).PrepareAsync(
                resumeDefinition,
                new DurableWorkDispatcher(graph),
                cancel.Token,
                new InlineProgress(_ =>
                {
                    interruptedPages++;
                    if (interruptedPages == 1)
                    {
                        cancel.Cancel();
                    }
                }));
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        check(cancelled && interruptedPages == 1,
            "automatic sweep can be interrupted cleanly after persisting its first page cursor");

        int resumedPages = 0;
        var resumedDispatcher = new DurableWorkDispatcher(graph);
        var resumed = await new TextWorkPlanner(store, vectors, jobs, cache, graph).PrepareAsync(
            resumeDefinition,
            resumedDispatcher,
            progress: new InlineProgress(_ => resumedPages++));
        check(resumed.Documents == 261 && resumed.Pending == 261 && resumedDispatcher.RegisteredCount == 261 && resumedPages == 2,
            "resumed automatic sweep continues from saved cursor and preserves all pending documents from earlier pages");

        // The other profile's pending plan can never run in a resume-profile pass: it is
        // retired from the graph, and a return to that profile re-plans the document.
        long UnfinishedOf(string profile)
        {
            using var db = new SqliteConnection($"Data Source={graph.DatabasePath};Mode=ReadOnly;Pooling=False"); db.Open();
            using var c = db.CreateCommand();
            c.CommandText = "SELECT count(*) FROM work_node n JOIN work_source s ON s.source=n.source WHERE s.profile=$p AND n.state IN ('ready','retry')";
            c.Parameters.AddWithValue("$p", profile);
            return Convert.ToInt64(c.ExecuteScalar());
        }
        check(UnfinishedOf("profile") == 0 && UnfinishedOf("resume-profile") > 0,
            "a pass retires the unstarted text plans of another profile and keeps its own");
        var returnDispatcher = new DurableWorkDispatcher(graph);
        var returned = await new TextWorkPlanner(store, vectors, jobs, cache, graph).PrepareAsync(autoDefinition, returnDispatcher);
        check(returned.Pending == 1 && returnDispatcher.RegisteredCount == 1 && UnfinishedOf("profile") > 0
              && returnDispatcher.NextForDispatch(ResourceGovernor.Process.WorkBudget) is not null,
            "returning to a retired profile re-plans its pending document instead of losing it");

        // Duplicate PendingBindings for the same path across epochs must not crash PendingCount.
        var dupDoc = store.Documents().First(d => !vectors.Current(d, "profile"));
        var dupBody = store.DocumentBodySnapshot(dupDoc)!;
        var dupOld = dupDoc with { RevisionEpoch = dupDoc.RevisionEpoch + 1 };
        var dupNew = dupDoc with { RevisionEpoch = dupDoc.RevisionEpoch + 2 };
        var dupProc = new SemanticDocumentProcessor(store, vectors, jobs, cache, "profile", 256);
        dupProc.PreparePlan(dupOld, dupBody, autoDefinition.Options, autoDefinition.Budget, graph);
        dupProc.PreparePlan(dupNew, dupBody, autoDefinition.Options, autoDefinition.Budget, graph);
        vectors.SavePending(dupNew, "profile", 0, [Vector()], 256, [dupBody], dupNew.Title);
        check(vectors.PendingCount([dupNew, dupNew], "profile", 256) == 1
              && graph.PendingBindings("profile").First(b => string.Equals(b.Document.Path, dupDoc.Path, StringComparison.OrdinalIgnoreCase)).Document.RevisionEpoch == dupNew.RevisionEpoch,
            "PendingCount tolerates duplicate document paths and PendingBindings orders newest epoch first");
        var dupDispatcher = new DurableWorkDispatcher(graph);
        var afterDupPlan = await new TextWorkPlanner(store, vectors, jobs, cache, graph).PrepareAsync(autoDefinition, dupDispatcher);
        check(afterDupPlan.Pending == 1 && dupDispatcher.RegisteredCount == 1,
            "TextWorkPlanner deduplicates multi-epoch PendingBindings without throwing ArgumentException");

        // Bumping content_epoch on an already-published document with identical chunks promotes it without GPU re-encoding.
        var epochDoc = store.Documents().First(d => vectors.Current(d, "profile"));
        using (var db = new SqliteConnection($"Data Source={store.DatabasePath};Pooling=False"))
        {
            db.Open();
            using var bump = db.CreateCommand();
            bump.CommandText = "UPDATE files SET content_epoch=content_epoch+1 WHERE path=$p";
            bump.Parameters.AddWithValue("$p", epochDoc.Path);
            bump.ExecuteNonQuery();
        }
        var bumpedDoc = store.Documents().First(d => string.Equals(d.Path, epochDoc.Path, StringComparison.OrdinalIgnoreCase));
        check(!vectors.Current(bumpedDoc, "profile") && bumpedDoc.RevisionEpoch == epochDoc.RevisionEpoch + 1,
            "fixture bumped content_epoch invalidates raw signature before promotion");
        var epochDispatcher = new DurableWorkDispatcher(graph);
        var afterEpoch = await new TextWorkPlanner(store, vectors, jobs, cache, graph).PrepareAsync(autoDefinition, epochDispatcher);
        check(afterEpoch.Pending == 1 && vectors.Current(bumpedDoc, "profile"),
            "TextWorkPlanner promotes epoch-bumped documents with unchanged chunks without queuing GPU re-encoding");

        await CrossDomainDispatcher.ForGraph(graph).DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
    }

    sealed class InlineProgress(Action<TextPlanningProgress> report) : IProgress<TextPlanningProgress>
    {
        public void Report(TextPlanningProgress value) => report(value);
    }
}
