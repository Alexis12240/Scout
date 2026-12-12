namespace Scout.Core;

public sealed record TextPlanDefinition(string Profile, int Dimension, bool DocumentsOnly, SemanticDocumentOptions Options, SemanticResourceBudget Budget);
public sealed record TextPlanningProgress(int Documents, int Current, int Pending, int Unavailable);
public sealed record TextPlanningResult(int Documents, int Current, int Pending, int Unavailable, int Fragments, int Restored,
    WorkRecoveryResult Recovery, SemanticRelocationReport Relocation)
{
    public SemanticReconciliationReport? Reconciliation { get; init; }
}

public sealed class TextPlanLiveCache
{
    readonly object gate = new();
    string planKey = "";
    string metaIdentity = "";
    long metaRevision = -1;
    string moveIdentity = "";
    long moveRevision = -1;
    string accessIdentity = "";
    string vectorsState = "";
    int documents, current, unavailable, fragments, restored;
    readonly Dictionary<string, string> pendingRoutes = new(StringComparer.OrdinalIgnoreCase);

    internal bool TryMatch(string planKey, string metaIdentity, string moveIdentity, string accessIdentity,
        out long metaRevision, out long moveRevision, out string vectorsState, out bool hasUnavailable)
    {
        lock (gate)
        {
            if (this.planKey == planKey
                && this.metaIdentity == metaIdentity
                && this.moveIdentity == moveIdentity
                && this.accessIdentity == accessIdentity
                && this.metaRevision >= 0)
            {
                metaRevision = this.metaRevision;
                moveRevision = this.moveRevision;
                vectorsState = this.vectorsState;
                hasUnavailable = this.unavailable > 0;
                return true;
            }
            metaRevision = -1;
            moveRevision = -1;
            vectorsState = "";
            hasUnavailable = false;
            return false;
        }
    }

    internal TextPlanningResult SnapshotAndRegister(DurableWorkDispatcher dispatcher, WorkRecoveryResult recovery,
        SemanticRelocationReport relocation, SemanticReconciliationReport? reconciliation, CancellationToken token)
    {
        string[] routes;
        int docs, cur, pending, unavail, frags, rest;
        lock (gate)
        {
            routes = pendingRoutes.Values.ToArray();
            docs = documents;
            cur = current;
            pending = pendingRoutes.Count;
            unavail = unavailable;
            frags = fragments;
            rest = restored;
        }
        dispatcher.RegisterBatch(routes, WorkDispatchRoute.Text, token);
        return new(docs, cur, pending, unavail, frags, rest, recovery, relocation) { Reconciliation = reconciliation };
    }

    internal void Populate(string planKey, string metaIdentity, long metaRevision, string moveIdentity, long moveRevision,
        string accessIdentity, string vectorsState, int documents, int current, int unavailable, int fragments, int restored,
        IEnumerable<(string Path, string Route)> pendingEntries)
    {
        lock (gate)
        {
            this.planKey = planKey;
            this.metaIdentity = metaIdentity;
            this.metaRevision = metaRevision;
            this.moveIdentity = moveIdentity;
            this.moveRevision = moveRevision;
            this.accessIdentity = accessIdentity;
            this.vectorsState = vectorsState;
            this.documents = documents;
            this.current = current;
            this.unavailable = unavailable;
            this.fragments = fragments;
            this.restored = restored;
            pendingRoutes.Clear();
            foreach (var (path, route) in pendingEntries)
            {
                if (!string.IsNullOrEmpty(route))
                    pendingRoutes[path] = route;
            }
        }
    }

    internal int ApplyDelta(long metaRevision, long moveRevision, string vectorsState, IReadOnlyList<string> removedPaths,
        IReadOnlyList<TextPlanningKnownEntry> upserts, int documents, int current, int unavailable)
    {
        lock (gate)
        {
            this.metaRevision = metaRevision;
            this.moveRevision = moveRevision;
            this.vectorsState = vectorsState;
            this.documents = documents;
            this.current = current;
            this.unavailable = unavailable;
            foreach (string path in removedPaths) pendingRoutes.Remove(path);
            foreach (var entry in upserts)
            {
                if (entry.State == TextPlanningItemState.Pending && !string.IsNullOrEmpty(entry.Route))
                    pendingRoutes[entry.Path] = entry.Route;
                else
                    pendingRoutes.Remove(entry.Path);
            }
            return pendingRoutes.Count;
        }
    }

    internal int PendingCountSnapshot
    {
        get { lock (gate) return pendingRoutes.Count; }
    }

    public void MarkCommitted(string path)
    {
        lock (gate)
        {
            if (pendingRoutes.Remove(path))
            {
                current++;
            }
        }
    }

    public void Invalidate()
    {
        lock (gate)
        {
            planKey = "";
            metaRevision = -1;
            pendingRoutes.Clear();
        }
    }
}

/// <summary>Owns text recovery, reconciliation, eligibility, queue preparation and
/// atomic route publication. Bodies are read one at a time; metadata pages are <=128.
/// Automatic passes reuse persisted generation checkpoints and metadata change logs
/// to avoid O(N) full-catalog scans when unchanged, and resume interrupted sweeps.</summary>
public sealed class TextWorkPlanner(IndexStore store, SemanticStore vectors, SemanticJobStore? jobs, SemanticEmbeddingCache cache, DurableWorkGraph graph)
{
    public TextWorkPlanner(IndexStore store, SemanticStore vectors, SemanticEmbeddingCache cache, DurableWorkGraph graph)
        : this(store, vectors, null, cache, graph) { }

    int active;

    public async Task<TextPlanningResult> PrepareAsync(
        TextPlanDefinition definition,
        DurableWorkDispatcher dispatcher,
        CancellationToken token = default,
        IProgress<TextPlanningProgress>? progress = null,
        TextPlanLiveCache? liveCache = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(definition.Options);
        ArgumentNullException.ThrowIfNull(definition.Budget);
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.Profile);
        if (definition.Dimension != SemanticModelContract.Dimension)
        {
            throw new ArgumentOutOfRangeException(nameof(definition));
        }
        if (dispatcher.DatabasePath != graph.DatabasePath)
        {
            throw new ArgumentException("Dispatcher de otro grafo.", nameof(dispatcher));
        }
        token.ThrowIfCancellationRequested();
        if (Interlocked.CompareExchange(ref active, 1, 0) != 0)
        {
            throw new InvalidOperationException("Preparación textual ya activa.");
        }
        try
        {
            int rearmed = await Task.Run(() => graph.RearmRecoverableDeadLetters(DurableWorkGraph.CurrentBuildStamp, token), token).ConfigureAwait(false);
            var recovery = await Task.Run(() => SemanticDocumentProcessor.ReconcilePublished(store, vectors, definition.Profile, token, jobs), token).ConfigureAwait(false);
            var relocation = await vectors.RelocateExactMovesAsync(store, definition.Profile, definition.Dimension, graph, token).ConfigureAwait(false);
            var reconciliation = await vectors.ReconcileAsync(store, graph, token).ConfigureAwait(false);
            await RetireOtherProfilesAsync(definition.Profile, token).ConfigureAwait(false);
            var processor = new SemanticDocumentProcessor(store, vectors, jobs, cache, definition.Profile, definition.Dimension);

            string planKey = $"{definition.Profile}|{definition.Dimension}|{(definition.DocumentsOnly ? 1 : 0)}|{definition.Budget.BatchBytes}";
            var metaGen = store.MetadataGeneration();
            var moveGen = store.MoveGeneration();
            string accessId = store.MoveAccessIdentity;
            var vecState = vectors.State();
            string vecKey = $"{vecState.Documents}:{vecState.Chunks}:{vecState.Pending}";
            var checkpoint = metaGen.Revision >= 0 ? store.ReadTextPlanningState(planKey, token) : null;

            bool automatic = definition.Options.Automatic;
            bool canReuseBase = automatic
                && checkpoint is not null
                && metaGen.Revision >= 0
                && checkpoint.MetaIdentity == metaGen.Identity
                && checkpoint.AccessIdentity == accessId
                && recovery.Reopened == 0
                && rearmed == 0
                && (checkpoint.VectorsState == vecKey || vecState.Documents >= checkpoint.CurrentCount);

            // Fast path 0 (in-memory O(1)/O(delta) live cache): avoid scanning 19k+ pending
            // entries every 4-minute automatic pass when catalog generation is unchanged or small delta.
            if (canReuseBase
                && checkpoint!.SweepComplete
                && liveCache is not null
                && liveCache.TryMatch(planKey, metaGen.Identity, moveGen.Identity, accessId, out long cachedMetaRev, out long cachedMoveRev, out _, out bool hasUnavailable))
            {
                if (cachedMetaRev == metaGen.Revision && cachedMoveRev == moveGen.Revision && !hasUnavailable)
                {
                    return liveCache.SnapshotAndRegister(dispatcher, recovery, relocation, reconciliation, token);
                }
                if (cachedMetaRev != metaGen.Revision && !hasUnavailable && relocation.MovedDocuments == 0 && relocation.ReusedChunks == 0)
                {
                    var liveDelta = store.MetadataChanges(metaGen.Identity, cachedMetaRev, metaGen.Revision);
                    if (liveDelta is not null)
                    {
                        return await ApplyLiveDeltaAsync(
                            planKey, definition, dispatcher, processor, liveCache, liveDelta,
                            checkpoint, metaGen, moveGen, accessId, vecKey,
                            recovery, relocation, reconciliation, token, progress).ConfigureAwait(false);
                    }
                }
            }

            // Fast path 1: catalog, moves, access and vectors unchanged after a completed sweep.
            if (canReuseBase
                && checkpoint!.SweepComplete
                && checkpoint.MetaRevision == metaGen.Revision
                && checkpoint.MoveIdentity == moveGen.Identity
                && checkpoint.MoveRevision == moveGen.Revision
                && (checkpoint.VectorsState == vecKey || checkpoint.PendingCount > 0 || checkpoint.UnavailableCount > 0))
            {
                if (checkpoint.PendingCount == 0 && checkpoint.UnavailableCount == 0)
                {
                    dispatcher.RegisterBatch(Array.Empty<string>(), WorkDispatchRoute.Text, token);
                    liveCache?.Populate(planKey, metaGen.Identity, metaGen.Revision, moveGen.Identity, moveGen.Revision, accessId, vecKey,
                        checkpoint.Documents, checkpoint.CurrentCount, 0, 0, 0, Array.Empty<(string, string)>());
                    return new(checkpoint.Documents, checkpoint.CurrentCount, 0, 0, 0, 0, recovery, relocation)
                    {
                        Reconciliation = reconciliation
                    };
                }
                return await PrepareDeltaOrPendingAsync(
                    planKey, definition, dispatcher, processor, Array.Empty<string>(),
                    checkpoint, metaGen, moveGen, accessId, vecKey,
                    recovery, relocation, reconciliation, token, progress, liveCache).ConfigureAwait(false);
            }

            // Fast path 2: small catalog delta after a completed sweep (<= 512 changed paths).
            if (canReuseBase && checkpoint!.SweepComplete)
            {
                var changed = metaGen.Revision == checkpoint.MetaRevision
                    ? Array.Empty<string>()
                    : store.MetadataChanges(checkpoint.MetaIdentity, checkpoint.MetaRevision, metaGen.Revision);
                if (changed is not null)
                {
                    return await PrepareDeltaOrPendingAsync(
                        planKey, definition, dispatcher, processor, changed,
                        checkpoint, metaGen, moveGen, accessId, vecKey,
                        recovery, relocation, reconciliation, token, progress, liveCache).ConfigureAwait(false);
                }
            }

            // Resumable or full paged sweep.
            bool resume = canReuseBase && !checkpoint!.SweepComplete && !string.IsNullOrEmpty(checkpoint.CursorPath);
            IReadOnlyList<string>? resumedChanges = null;
            if (resume && metaGen.Revision != checkpoint!.MetaRevision)
            {
                resumedChanges = store.MetadataChanges(checkpoint.MetaIdentity, checkpoint.MetaRevision, metaGen.Revision);
                if (resumedChanges is null)
                {
                    resume = false;
                }
            }

            return await PreparePagedSweepAsync(
                planKey, definition, dispatcher, processor,
                resume ? checkpoint! : null, resumedChanges,
                metaGen, moveGen, accessId, vecKey,
                recovery, relocation, reconciliation, token, progress, liveCache).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref active, 0);
        }
    }

    // Bounded per pass so one pass never holds the graph writer for long; a few passes
    // retire the plans a profile change leaves behind.
    internal const int RetiredSourcesPerPass = 512;

    /// <summary>Text plans of another profile can never run in this pass. Retire a bounded
    /// batch so they stop weighing on every graph query; a return to that profile finds no
    /// open publication for them and re-plans the documents.</summary>
    async Task RetireOtherProfilesAsync(string profile, CancellationToken token)
    {
        string source = "text-retire/" + Guid.NewGuid().ToString("N");
        using var turn = await DomainWorkTurn.EnterAsync(graph, WorkDispatchRoute.Maintenance, source, "maintenance.retire", token, BackendWorkKind.Discovery).ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                if (graph.RetireOtherTextProfiles(profile, RetiredSourcesPerPass, token) > 0)
                {
                    store.InvalidateOtherTextPlanningStates(profile, token);
                }
                graph.RetireSupersededPending(RetiredSourcesPerPass, token);
            }, token).ConfigureAwait(false);
        }
        catch (Microsoft.Data.Sqlite.SqliteException error) when (DurableWorkGraph.IsTransientBusy(error)) { }
    }

    async Task<TextPlanningResult> ApplyLiveDeltaAsync(
        string planKey,
        TextPlanDefinition definition,
        DurableWorkDispatcher dispatcher,
        SemanticDocumentProcessor processor,
        TextPlanLiveCache liveCache,
        IReadOnlyList<string> changedPaths,
        TextPlanningCheckpoint checkpoint,
        (string Identity, long Revision) metaGen,
        (string Identity, long Revision) moveGen,
        string accessId,
        string vecKey,
        WorkRecoveryResult recovery,
        SemanticRelocationReport relocation,
        SemanticReconciliationReport reconciliation,
        CancellationToken token,
        IProgress<TextPlanningProgress>? progress)
    {
        var deltaRoutes = new List<string>();
        var upserts = new List<TextPlanningKnownEntry>();
        var deletes = new List<string>();
        string source = "text-delta/" + Guid.NewGuid().ToString("N");
        var ordered = changedPaths.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, AsciiNoCaseComparer.Instance).ToArray();
        var latestState = checkpoint with
        {
            MetaIdentity = metaGen.Identity,
            MetaRevision = metaGen.Revision,
            MoveIdentity = moveGen.Identity,
            MoveRevision = moveGen.Revision,
            AccessIdentity = accessId,
            VectorsState = vecKey,
            CursorPath = "",
            SweepComplete = true
        };
        var interimState = checkpoint with { CursorPath = "", SweepComplete = true };

        for (int offset = 0; offset < ordered.Length; offset += 128)
        {
            token.ThrowIfCancellationRequested();
            int take = Math.Min(128, ordered.Length - offset);
            var slice = new string[take];
            Array.Copy(ordered, offset, slice, 0, take);

            IReadOnlyList<IndexedDocument> docs;
            using (var turn = await DomainWorkTurn.EnterAsync(graph, WorkDispatchRoute.Catalog, source, "text.plan", token, BackendWorkKind.Discovery).ConfigureAwait(false))
            {
                docs = await Task.Run(() => store.TextPlanningMetadataForPaths(slice, definition.DocumentsOnly, token), token).ConfigureAwait(false);
            }

            var pageUpserts = new List<TextPlanningKnownEntry>(docs.Count);
            var presentPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (docs.Count > 0)
            {
                using (var turn = await DomainWorkTurn.EnterAsync(graph, WorkDispatchRoute.Catalog, source, "text.sources", token, BackendWorkKind.Discovery).ConfigureAwait(false))
                {
                    await Task.Run(() => EvaluatePage(docs, definition, processor, deltaRoutes, pageUpserts, token), token).ConfigureAwait(false);
                }
                foreach (var doc in docs) presentPaths.Add(doc.Path);
            }

            var pageDeletes = new List<string>();
            foreach (string path in slice)
            {
                if (!presentPaths.Contains(path)) pageDeletes.Add(path);
            }
            upserts.AddRange(pageUpserts);
            deletes.AddRange(pageDeletes);

            bool isLast = offset + take >= ordered.Length;
            latestState = store.SaveTextPlanningPage(planKey, pageUpserts, pageDeletes,
                isLast ? latestState with { Documents = store.CountTextEligibleDocuments(definition.DocumentsOnly, token) } : interimState,
                recomputeCounts: false, token);
            if (!isLast)
            {
                progress?.Report(new(latestState.Documents, latestState.CurrentCount, latestState.PendingCount, latestState.UnavailableCount));
            }
        }

        int totalDocuments = store.CountTextEligibleDocuments(definition.DocumentsOnly, token);
        int updatedPending = liveCache.ApplyDelta(metaGen.Revision, moveGen.Revision, vecKey, deletes, upserts, totalDocuments, 0, latestState.UnavailableCount);
        int updatedCurrent = Math.Max(0, totalDocuments - updatedPending - latestState.UnavailableCount);
        latestState = latestState with
        {
            Documents = totalDocuments,
            CurrentCount = updatedCurrent,
            PendingCount = updatedPending
        };
        latestState = store.SaveTextPlanningPage(planKey, Array.Empty<TextPlanningKnownEntry>(), Array.Empty<string>(), latestState, recomputeCounts: true, token);
        liveCache.ApplyDelta(metaGen.Revision, moveGen.Revision, vecKey, Array.Empty<string>(), Array.Empty<TextPlanningKnownEntry>(), latestState.Documents, latestState.CurrentCount, latestState.UnavailableCount);
        progress?.Report(new(latestState.Documents, latestState.CurrentCount, latestState.PendingCount, latestState.UnavailableCount));
        return liveCache.SnapshotAndRegister(dispatcher, recovery, relocation, reconciliation, token);
    }

    async Task<TextPlanningResult> PrepareDeltaOrPendingAsync(
        string planKey,
        TextPlanDefinition definition,
        DurableWorkDispatcher dispatcher,
        SemanticDocumentProcessor processor,
        IReadOnlyList<string> changedPaths,
        TextPlanningCheckpoint checkpoint,
        (string Identity, long Revision) metaGen,
        (string Identity, long Revision) moveGen,
        string accessId,
        string vecKey,
        WorkRecoveryResult recovery,
        SemanticRelocationReport relocation,
        SemanticReconciliationReport reconciliation,
        CancellationToken token,
        IProgress<TextPlanningProgress>? progress,
        TextPlanLiveCache? liveCache = null)
    {
        var routes = new List<string>();
        var liveEntries = new List<(string Path, string Route)>();
        int fragments = 0;
        int restored = 0;
        string source = "text-planning/" + Guid.NewGuid().ToString("N");
        var changedSet = new HashSet<string>(changedPaths, StringComparer.OrdinalIgnoreCase);
        var pathsToEvaluate = new HashSet<string>(changedSet, StringComparer.OrdinalIgnoreCase);

        // Unavailable entries registered no plan; re-checking them is cheap and lets a
        // body that arrived since the last pass become pending.
        string knownAfter = "";
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var unavailablePage = store.TextPlanningKnownEntriesPage(planKey, TextPlanningItemState.Unavailable, knownAfter, 128, token);
            if (unavailablePage.Count == 0)
            {
                break;
            }
            foreach (var entry in unavailablePage)
            {
                pathsToEvaluate.Add(entry.Path);
            }
            knownAfter = unavailablePage[^1].Path;
        }

        var latestState = checkpoint with
        {
            MetaIdentity = metaGen.Identity,
            MetaRevision = metaGen.Revision,
            MoveIdentity = moveGen.Identity,
            MoveRevision = moveGen.Revision,
            AccessIdentity = accessId,
            VectorsState = vecKey,
            CursorPath = "",
            SweepComplete = true
        };
        // Interim saves keep the previous revisions: an interrupted delta replays the
        // same changes on the next pass instead of degrading into a full sweep.
        var interimState = checkpoint with { CursorPath = "", SweepComplete = true };

        TextPlanningCheckpoint KeepCounts(TextPlanningCheckpoint saved) => latestState with
        {
            Documents = saved.Documents,
            CurrentCount = saved.CurrentCount,
            PendingCount = saved.PendingCount,
            UnavailableCount = saved.UnavailableCount
        };

        // Pending documents whose metadata did not change keep their durable plan: the
        // route is still registered in the graph, so the pass reuses it without reading
        // the body or re-registering stages. Execution still verifies the source and
        // replaces a stale route. Documents published meanwhile become current here.
        var graphPending = new List<TextPlanningKnownEntry>();
        var seenPendingPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rawBindings = await Task.Run(() => graph.PendingBindings(definition.Profile), token).ConfigureAwait(false);
        foreach (var b in rawBindings)
        {
            if (!SemanticScopePolicy.Contains(b.Document.Path, definition.DocumentsOnly))
            {
                continue;
            }
            if (seenPendingPaths.Add(b.Document.Path))
            {
                graphPending.Add(new TextPlanningKnownEntry(b.Document.Path, TextPlanningItemState.Pending, b.Source, SemanticScopePolicy.EstimateChunks(b.Document.Characters)));
            }
        }

        // Also include any legacy pending rows still present in text_planning_known from before #5.
        knownAfter = "";
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var legacyPendingPage = store.TextPlanningKnownEntriesPage(planKey, TextPlanningItemState.Pending, knownAfter, 128, token);
            if (legacyPendingPage.Count == 0) break;
            knownAfter = legacyPendingPage[^1].Path;
            foreach (var entry in legacyPendingPage)
            {
                if (seenPendingPaths.Add(entry.Path)) graphPending.Add(entry);
            }
        }

        for (int offset = 0; offset < graphPending.Count; offset += 128)
        {
            token.ThrowIfCancellationRequested();
            int take = Math.Min(128, graphPending.Count - offset);
            var pendingPage = graphPending.GetRange(offset, take);
            var unchanged = pendingPage.Where(entry => !changedSet.Contains(entry.Path)).ToArray();
            if (unchanged.Length == 0)
            {
                continue;
            }
            var upserts = new List<TextPlanningKnownEntry>();
            var deletes = new List<string>();
            using (var turn = await DomainWorkTurn.EnterAsync(graph, WorkDispatchRoute.Catalog, source, "text.plan", token, BackendWorkKind.Discovery).ConfigureAwait(false))
            {
                await Task.Run(() =>
                {
                    // Catalog rows only: reusing a route reads no content, and the executor
                    // proves access and identity before it does (TextUnitExecutor). Opening
                    // every unchanged pending file on every pass is what kept a pass busy
                    // for minutes with thousands pending while the GPU waited.
                    var docs = store.TextPlanningMetadataForPaths(unchanged.Select(entry => entry.Path).ToArray(), definition.DocumentsOnly, token, verifyAccess: false);
                    var byPath = new Dictionary<string, IndexedDocument>(StringComparer.OrdinalIgnoreCase);
                    foreach (var doc in docs)
                    {
                        byPath[doc.Path] = doc;
                    }
                    var published = new HashSet<string>(vectors.CurrentPaths(docs, definition.Profile), StringComparer.OrdinalIgnoreCase);
                    var unpublishedDocs = docs.Where(d => !published.Contains(d.Path)).ToArray();
                    if (unpublishedDocs.Length > 0)
                    {
                        foreach (string promoted in vectors.TryPromoteMatchingEpochBatch(store, unpublishedDocs, definition.Profile, definition.Dimension, token))
                        {
                            published.Add(promoted);
                        }
                    }
                    var open = graph.UnfinishedPublications(unchanged.Select(entry => entry.Route).Where(route => route.Length > 0).Distinct(StringComparer.Ordinal).ToArray());
                    var reused = new List<IndexedDocument>();
                    var recoverCandidates = new List<(string Route, IndexedDocument Doc)>();
                    foreach (var entry in unchanged)
                    {
                        token.ThrowIfCancellationRequested();
                        if (!byPath.TryGetValue(entry.Path, out var doc))
                        {
                            deletes.Add(entry.Path);
                            continue;
                        }
                        if (published.Contains(doc.Path))
                        {
                            jobs?.ReconcilePublished(doc, definition.Profile, () => store.IsCurrent(doc) && vectors.Current(doc, definition.Profile), token);
                            if (!string.IsNullOrEmpty(entry.Route)) recoverCandidates.Add((entry.Route, doc));
                            upserts.Add(new(doc.Path, TextPlanningItemState.Current, "", 0));
                            continue;
                        }
                        if (open.Contains(entry.Route))
                        {
                            routes.Add(entry.Route);
                            liveEntries.Add((entry.Path, entry.Route));
                            fragments += entry.Fragments;
                            reused.Add(doc);
                            continue;
                        }
                        pathsToEvaluate.Add(entry.Path);
                    }
                    if (recoverCandidates.Count > 0)
                    {
                        var stillCurrent = store.FilterCurrentBatch(recoverCandidates.Select(x => x.Doc).ToArray(), token);
                        var routesToRecover = recoverCandidates.Where(x => stillCurrent.Contains(x.Doc.Path)).Select(x => x.Route).ToArray();
                        if (routesToRecover.Length > 0)
                        {
                            graph.RecoverMaterializedBatch(routesToRecover, "embedding", token);
                        }
                    }
                    if (reused.Count > 0)
                    {
                        restored += vectors.PendingCount(reused, definition.Profile, definition.Dimension);
                    }
                }, token).ConfigureAwait(false);
            }
            if (upserts.Count > 0 || deletes.Count > 0)
            {
                latestState = KeepCounts(store.SaveTextPlanningPage(planKey, upserts, deletes, interimState, recomputeCounts: false, token));
            }
        }

        if (pathsToEvaluate.Count == 0)
        {
            int totalDocs = store.CountTextEligibleDocuments(definition.DocumentsOnly, token);
            latestState = store.SaveTextPlanningPage(planKey, Array.Empty<TextPlanningKnownEntry>(), Array.Empty<string>(),
                latestState with { Documents = totalDocs, PendingCount = liveEntries.Count }, recomputeCounts: true, token);
            dispatcher.RegisterBatch(routes, WorkDispatchRoute.Text, token);
            liveCache?.Populate(planKey, metaGen.Identity, metaGen.Revision, moveGen.Identity, moveGen.Revision, accessId, vecKey,
                latestState.Documents, latestState.CurrentCount, latestState.UnavailableCount, fragments, restored, liveEntries);
            return new(latestState.Documents, latestState.CurrentCount, latestState.PendingCount, latestState.UnavailableCount, fragments, restored, recovery, relocation)
            {
                Reconciliation = reconciliation
            };
        }

        var ordered = pathsToEvaluate.OrderBy(p => p, AsciiNoCaseComparer.Instance).ToArray();
        for (int offset = 0; offset < ordered.Length; offset += 128)
        {
            token.ThrowIfCancellationRequested();
            int take = Math.Min(128, ordered.Length - offset);
            var slice = new string[take];
            Array.Copy(ordered, offset, slice, 0, take);

            IReadOnlyList<IndexedDocument> docs;
            using (var turn = await DomainWorkTurn.EnterAsync(graph, WorkDispatchRoute.Catalog, source, "text.plan", token, BackendWorkKind.Discovery).ConfigureAwait(false))
            {
                docs = await Task.Run(() => store.TextPlanningMetadataForPaths(slice, definition.DocumentsOnly, token), token).ConfigureAwait(false);
            }

            var pageUpserts = new List<TextPlanningKnownEntry>(docs.Count);
            var presentPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (docs.Count > 0)
            {
                using (var turn = await DomainWorkTurn.EnterAsync(graph, WorkDispatchRoute.Catalog, source, "text.sources", token, BackendWorkKind.Discovery).ConfigureAwait(false))
                {
                    await Task.Run(() =>
                    {
                        var stats = EvaluatePage(docs, definition, processor, routes, pageUpserts, token);
                        foreach (var up in pageUpserts)
                        {
                            if (up.State == TextPlanningItemState.Pending && !string.IsNullOrEmpty(up.Route))
                                liveEntries.Add((up.Path, up.Route));
                        }
                        fragments += stats.Fragments;
                        restored += stats.Restored;
                    }, token).ConfigureAwait(false);
                }
                foreach (var doc in docs)
                {
                    presentPaths.Add(doc.Path);
                }
            }

            var deletes = new List<string>();
            foreach (string path in slice)
            {
                if (!presentPaths.Contains(path))
                {
                    deletes.Add(path);
                }
            }

            bool isLast = offset + take >= ordered.Length;
            int totalDocs = isLast ? store.CountTextEligibleDocuments(definition.DocumentsOnly, token) : latestState.Documents;
            var saved = store.SaveTextPlanningPage(
                planKey,
                pageUpserts,
                deletes,
                isLast ? latestState with { Documents = totalDocs, PendingCount = liveEntries.Count } : interimState,
                recomputeCounts: isLast,
                token);
            latestState = isLast ? saved : KeepCounts(saved);
            progress?.Report(new(latestState.Documents, latestState.CurrentCount, latestState.PendingCount, latestState.UnavailableCount));
        }

        token.ThrowIfCancellationRequested();
        dispatcher.RegisterBatch(routes, WorkDispatchRoute.Text, token);
        liveCache?.Populate(planKey, metaGen.Identity, metaGen.Revision, moveGen.Identity, moveGen.Revision, accessId, vecKey,
            latestState.Documents, latestState.CurrentCount, latestState.UnavailableCount, fragments, restored, liveEntries);
        return new(latestState.Documents, latestState.CurrentCount, latestState.PendingCount, latestState.UnavailableCount, fragments, restored, recovery, relocation)
        {
            Reconciliation = reconciliation
        };
    }

    async Task<TextPlanningResult> PreparePagedSweepAsync(
        string planKey,
        TextPlanDefinition definition,
        DurableWorkDispatcher dispatcher,
        SemanticDocumentProcessor processor,
        TextPlanningCheckpoint? resumeFrom,
        IReadOnlyList<string>? resumedChanges,
        (string Identity, long Revision) metaGen,
        (string Identity, long Revision) moveGen,
        string accessId,
        string vecKey,
        WorkRecoveryResult recovery,
        SemanticRelocationReport relocation,
        SemanticReconciliationReport reconciliation,
        CancellationToken token,
        IProgress<TextPlanningProgress>? progress,
        TextPlanLiveCache? liveCache = null)
    {
        var routes = new List<string>();
        var liveEntries = new List<(string Path, string Route)>();
        int documents = 0;
        int current = 0;
        int pending = 0;
        int unavailable = 0;
        int fragments = 0;
        int restored = 0;
        string after = "";
        string source = "text-planning/" + Guid.NewGuid().ToString("N");

        var baseState = new TextPlanningCheckpoint(
            planKey,
            metaGen.Identity,
            metaGen.Revision,
            moveGen.Identity,
            moveGen.Revision,
            accessId,
            vecKey,
            "",
            false,
            0,
            0,
            0,
            0);

        if (resumeFrom is null)
        {
            if (metaGen.Revision >= 0)
            {
                store.ResetTextPlanningState(planKey, baseState, token);
            }
        }
        else
        {
            after = resumeFrom.CursorPath;
            var prefixPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var binding in graph.PendingBindings(definition.Profile))
            {
                if (SemanticScopePolicy.Contains(binding.Document.Path, definition.DocumentsOnly)
                    && AsciiNoCaseComparer.Instance.Compare(binding.Document.Path, after) <= 0)
                {
                    prefixPaths.Add(binding.Document.Path);
                }
            }
            string knownAfter = "";
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var knownPage = store.TextPlanningKnownPathsPage(planKey, includeCurrent: false, knownAfter, 128, token);
                if (knownPage.Count == 0)
                {
                    break;
                }
                foreach (string path in knownPage)
                {
                    if (AsciiNoCaseComparer.Instance.Compare(path, after) <= 0)
                    {
                        prefixPaths.Add(path);
                    }
                }
                knownAfter = knownPage[^1];
            }
            if (resumedChanges is not null)
            {
                foreach (string changed in resumedChanges)
                {
                    if (AsciiNoCaseComparer.Instance.Compare(changed, after) <= 0)
                    {
                        prefixPaths.Add(changed);
                    }
                }
            }
            baseState = resumeFrom with
            {
                MetaIdentity = metaGen.Identity,
                MetaRevision = metaGen.Revision,
                MoveIdentity = moveGen.Identity,
                MoveRevision = moveGen.Revision,
                AccessIdentity = accessId,
                VectorsState = vecKey,
                SweepComplete = false
            };
            if (prefixPaths.Count > 0)
            {
                int prefixUnavailable = 0;
                var orderedPrefix = prefixPaths.OrderBy(p => p, AsciiNoCaseComparer.Instance).ToArray();
                for (int offset = 0; offset < orderedPrefix.Length; offset += 128)
                {
                    token.ThrowIfCancellationRequested();
                    int take = Math.Min(128, orderedPrefix.Length - offset);
                    var slice = new string[take];
                    Array.Copy(orderedPrefix, offset, slice, 0, take);

                    IReadOnlyList<IndexedDocument> docs;
                    using (var turn = await DomainWorkTurn.EnterAsync(graph, WorkDispatchRoute.Catalog, source, "text.plan", token, BackendWorkKind.Discovery).ConfigureAwait(false))
                    {
                        docs = await Task.Run(() => store.TextPlanningMetadataForPaths(slice, definition.DocumentsOnly, token), token).ConfigureAwait(false);
                    }
                    var pageUpserts = new List<TextPlanningKnownEntry>(docs.Count);
                    var presentPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (docs.Count > 0)
                    {
                        using (var turn = await DomainWorkTurn.EnterAsync(graph, WorkDispatchRoute.Catalog, source, "text.sources", token, BackendWorkKind.Discovery).ConfigureAwait(false))
                        {
                            await Task.Run(() =>
                            {
                                var stats = EvaluatePage(docs, definition, processor, routes, pageUpserts, token);
                                foreach (var up in pageUpserts)
                                {
                                    if (up.State == TextPlanningItemState.Pending && !string.IsNullOrEmpty(up.Route))
                                        liveEntries.Add((up.Path, up.Route));
                                    else if (up.State == TextPlanningItemState.Unavailable)
                                        prefixUnavailable++;
                                }
                                fragments += stats.Fragments;
                                restored += stats.Restored;
                            }, token).ConfigureAwait(false);
                        }
                        foreach (var doc in docs)
                        {
                            presentPaths.Add(doc.Path);
                        }
                    }
                    var deletes = new List<string>();
                    foreach (string path in slice)
                    {
                        if (!presentPaths.Contains(path))
                        {
                            deletes.Add(path);
                        }
                    }
                    baseState = store.SaveTextPlanningPage(planKey, pageUpserts, deletes, baseState with { CursorPath = after }, recomputeCounts: false, token);
                }
                int prefixDocs = store.CountTextEligibleDocuments(definition.DocumentsOnly, token, after);
                int prefixPending = routes.Count;
                int prefixCurrent = Math.Max(0, prefixDocs - prefixPending - prefixUnavailable);
                baseState = store.SaveTextPlanningPage(
                    planKey,
                    Array.Empty<TextPlanningKnownEntry>(),
                    Array.Empty<string>(),
                    baseState with
                    {
                        CursorPath = after,
                        Documents = prefixDocs,
                        CurrentCount = prefixCurrent,
                        PendingCount = prefixPending,
                        UnavailableCount = prefixUnavailable
                    },
                    recomputeCounts: false,
                    token);
            }
            documents = baseState.Documents;
            current = baseState.CurrentCount;
            pending = baseState.PendingCount;
            unavailable = baseState.UnavailableCount;
        }

        while (true)
        {
            token.ThrowIfCancellationRequested();
            IReadOnlyList<IndexedDocument> page;
            using (var turn = await DomainWorkTurn.EnterAsync(graph, WorkDispatchRoute.Catalog, source, "text.plan", token, BackendWorkKind.Discovery).ConfigureAwait(false))
            {
                page = await Task.Run(() => store.TextPlanningPage(after, definition.DocumentsOnly, token: token), token).ConfigureAwait(false);
            }
            if (page.Count == 0)
            {
                break;
            }
            var pageUpserts = new List<TextPlanningKnownEntry>(page.Count);
            using (var turn = await DomainWorkTurn.EnterAsync(graph, WorkDispatchRoute.Catalog, source, "text.sources", token, BackendWorkKind.Discovery).ConfigureAwait(false))
            {
                await Task.Run(() =>
                {
                    var stats = EvaluatePage(page, definition, processor, routes, pageUpserts, token);
                    foreach (var up in pageUpserts)
                    {
                        if (up.State == TextPlanningItemState.Pending && !string.IsNullOrEmpty(up.Route))
                            liveEntries.Add((up.Path, up.Route));
                    }
                    documents += stats.Documents;
                    current += stats.Current;
                    pending += stats.Pending;
                    unavailable += stats.Unavailable;
                    fragments += stats.Fragments;
                    restored += stats.Restored;
                }, token).ConfigureAwait(false);
            }
            after = page[^1].Path;
            if (metaGen.Revision >= 0)
            {
                baseState = baseState with
                {
                    CursorPath = after,
                    SweepComplete = false,
                    Documents = documents,
                    CurrentCount = current,
                    PendingCount = pending,
                    UnavailableCount = unavailable
                };
                store.SaveTextPlanningPage(planKey, pageUpserts, Array.Empty<string>(), baseState, recomputeCounts: false, token);
            }
            progress?.Report(new(documents, current, pending, unavailable));
        }

        token.ThrowIfCancellationRequested();
        if (metaGen.Revision >= 0)
        {
            var finalState = baseState with
            {
                CursorPath = "",
                SweepComplete = true,
                Documents = documents,
                CurrentCount = current,
                PendingCount = pending,
                UnavailableCount = unavailable
            };
            store.SaveTextPlanningPage(planKey, Array.Empty<TextPlanningKnownEntry>(), Array.Empty<string>(), finalState, recomputeCounts: false, token);
        }
        dispatcher.RegisterBatch(routes, WorkDispatchRoute.Text, token);
        if (metaGen.Revision >= 0)
        {
            liveCache?.Populate(planKey, metaGen.Identity, metaGen.Revision, moveGen.Identity, moveGen.Revision, accessId, vecKey,
                documents, current, unavailable, fragments, restored, liveEntries);
        }
        return new(documents, current, pending, unavailable, fragments, restored, recovery, relocation)
        {
            Reconciliation = reconciliation
        };
    }

    (int Documents, int Current, int Pending, int Unavailable, int Fragments, int Restored) EvaluatePage(
        IReadOnlyList<IndexedDocument> page,
        TextPlanDefinition definition,
        SemanticDocumentProcessor processor,
        List<string> routes,
        List<TextPlanningKnownEntry> upserts,
        CancellationToken token)
    {
        var published = vectors.CurrentPaths(page, definition.Profile);
        var unpublished = page.Where(d => !published.Contains(d.Path)).ToArray();
        if (unpublished.Length > 0)
        {
            foreach (string promoted in vectors.TryPromoteMatchingEpochBatch(store, unpublished, definition.Profile, definition.Dimension, token))
            {
                published.Add(promoted);
            }
        }
        var currentSet = store.FilterCurrentBatch(page, token);
        var needBodies = unpublished.Where(d => currentSet.Contains(d.Path)).ToArray();
        var currentBodies = needBodies.Length > 0
            ? store.LoadCurrentBodiesBatch(needBodies, knownBodies: null, token)
            : new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var waiting = new List<IndexedDocument>();
        int documents = 0;
        int current = 0;
        int pending = 0;
        int unavailable = 0;
        int fragments = 0;

        foreach (var doc in page)
        {
            token.ThrowIfCancellationRequested();
            documents++;
            if (!currentSet.Contains(doc.Path))
            {
                unavailable++;
                upserts.Add(new(doc.Path, TextPlanningItemState.Unavailable, "", 0));
                continue;
            }
            if (published.Contains(doc.Path))
            {
                jobs?.ReconcilePublished(doc, definition.Profile, () => store.IsCurrent(doc) && vectors.Current(doc, definition.Profile), token);
                current++;
                upserts.Add(new(doc.Path, TextPlanningItemState.Current, "", 0));
                continue;
            }
            if (!currentBodies.TryGetValue(doc.Path, out string? body) || body is null)
            {
                unavailable++;
                upserts.Add(new(doc.Path, TextPlanningItemState.Unavailable, "", 0));
                continue;
            }
            jobs?.Enqueue(doc, definition.Profile, rebuildMissing: true);
            string route = processor.PreparePlan(doc, body, definition.Options, definition.Budget, graph);
            int docFragments = SemanticScopePolicy.EstimateChunks(doc.Characters);
            routes.Add(route);
            upserts.Add(new(doc.Path, TextPlanningItemState.Pending, route, docFragments));
            pending++;
            fragments += docFragments;
            waiting.Add(doc);
        }

        int restored = waiting.Count > 0 ? vectors.PendingCount(waiting, definition.Profile, definition.Dimension) : 0;
        return (documents, current, pending, unavailable, fragments, restored);
    }

    sealed class AsciiNoCaseComparer : IComparer<string>
    {
        public static readonly AsciiNoCaseComparer Instance = new();

        static char Fold(char c) => c is >= 'A' and <= 'Z' ? (char)(c + 32) : c;

        public int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y))
            {
                return 0;
            }
            if (x is null)
            {
                return -1;
            }
            if (y is null)
            {
                return 1;
            }
            int len = Math.Min(x.Length, y.Length);
            for (int i = 0; i < len; i++)
            {
                int cmp = Fold(x[i]).CompareTo(Fold(y[i]));
                if (cmp != 0)
                {
                    return cmp;
                }
            }
            return x.Length.CompareTo(y.Length);
        }
    }
}

