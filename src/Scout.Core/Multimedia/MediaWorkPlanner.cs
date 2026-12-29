using System.Text.Json;
namespace Scout.Core;

public sealed class MediaPlanDefinition
{
    readonly string optionsJson;
    readonly string pdfWorkProfile;
    readonly string timelineWorkProfile;

    public string TextProfile { get; }
    public string Profile { get; }
    public int Priority { get; }
    public bool DocumentsOnly { get; }
    public string PdfContract { get; }
    public string TimelineContract { get; }

    public MediaPlanDefinition(string textProfile, string profile, MediaOptions options, int priority, bool documentsOnly)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(textProfile);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        optionsJson = JsonSerializer.Serialize(options);
        var captured = CopyOptions();
        if (!captured.IsValid)
        {
            throw new InvalidDataException("Opciones multimedia inválidas.");
        }
        TextProfile = textProfile;
        Profile = profile;
        Priority = priority;
        DocumentsOnly = documentsOnly;
        PdfContract = PdfMediaProcessor.Contract(captured);
        TimelineContract = MediaTimelineProcessor.Contract(captured);
        pdfWorkProfile = Profile + "|" + PdfContract;
        timelineWorkProfile = Profile + "|" + TimelineContract;
    }

    public MediaOptions CopyOptions() => JsonSerializer.Deserialize<MediaOptions>(optionsJson)!;
    public string WorkProfile(IndexedDocument doc) => MediaFormats.IsAudioVideo(doc.Path) ? timelineWorkProfile : pdfWorkProfile;
}
public sealed record MediaPlanProgress(int Documents,int Current,int Empty,int Scheduled,int Unavailable);
public sealed record MediaPlanningResult(MediaPlanDefinition Definition,int Documents,int Current,int Empty,int Scheduled,int Unavailable);

public sealed class MediaPlanLiveCache
{
    readonly object gate = new();
    string cacheKey = "";
    string metaIdentity = "";
    long metaRevision = -1;
    string moveIdentity = "";
    long moveRevision = -1;
    string accessIdentity = "";
    int documents, current, empty, unavailable;
    readonly Dictionary<string, string> plannedRoutes = new(StringComparer.OrdinalIgnoreCase);

    internal bool TryMatch(string cacheKey, string metaIdentity, string moveIdentity,
        string accessIdentity, out long cachedMetaRevision, out long cachedMoveRevision)
    {
        lock (gate)
        {
            if (this.cacheKey == cacheKey
                && this.metaIdentity == metaIdentity
                && this.moveIdentity == moveIdentity
                && this.accessIdentity == accessIdentity
                && this.metaRevision >= 0)
            {
                cachedMetaRevision = this.metaRevision;
                cachedMoveRevision = this.moveRevision;
                return true;
            }
            cachedMetaRevision = -1;
            cachedMoveRevision = -1;
            return false;
        }
    }

    internal MediaPlanningResult SnapshotAndRegister(MediaPlanDefinition definition, DurableWorkDispatcher dispatcher, CancellationToken token)
    {
        string[] routes;
        int docs, cur, emp, unavail;
        lock (gate)
        {
            routes = plannedRoutes.Values.ToArray();
            docs = documents;
            cur = current;
            emp = empty;
            unavail = unavailable;
        }
        dispatcher.RegisterBatch(routes, WorkDispatchRoute.Media, token);
        return new(definition, docs, cur, emp, routes.Length, unavail);
    }

    internal void AdvanceRevisions(long metaRevision, long moveRevision)
    {
        lock (gate)
        {
            this.metaRevision = metaRevision;
            this.moveRevision = moveRevision;
        }
    }

    internal void Populate(string cacheKey, string metaIdentity, long metaRevision, string moveIdentity, long moveRevision,
        string accessIdentity, int documents, int current, int empty, int unavailable, IEnumerable<(string Path, string Route)> entries)
    {
        lock (gate)
        {
            this.cacheKey = cacheKey;
            this.metaIdentity = metaIdentity;
            this.metaRevision = metaRevision;
            this.moveIdentity = moveIdentity;
            this.moveRevision = moveRevision;
            this.accessIdentity = accessIdentity;
            this.documents = documents;
            this.current = current;
            this.empty = empty;
            this.unavailable = unavailable;
            plannedRoutes.Clear();
            foreach (var (path, route) in entries)
            {
                if (!string.IsNullOrEmpty(route))
                    plannedRoutes[path] = route;
            }
        }
    }

    public void MarkCommitted(string path)
    {
        lock (gate)
        {
            if (plannedRoutes.Remove(path))
            {
                current++;
            }
        }
    }

    public void Invalidate()
    {
        lock (gate)
        {
            cacheKey = "";
            metaRevision = -1;
            plannedRoutes.Clear();
        }
    }
}

/// <summary>Owns media eligibility, empty-file exclusion, receipt reconciliation,
/// durable graph preparation and atomic routing publication. Pages hold metadata
/// only; the runtime/model resolver and presentation stay in their adapters.</summary>
public sealed class MediaWorkPlanner(IndexStore store,SemanticJobStore? jobs,MultimodalStore sidecar,DurableWorkGraph graph,string mediaDatabase)
{
    int active;
    /// <summary>Plans of earlier revisions retired per page of 128 documents (~0.25 s). A real
    /// profile held ~80k; each pass plans every current document, so passes drain the rest.</summary>
    internal const int RetiredRevisionsPerPage = 256;
    /// <summary>Planned paths checked against the catalog per pass (pages of 256). Plans of
    /// any kind or profile whose path left the catalog are retired; the durable cursor
    /// continues on the next pass, so the whole graph is covered over successive passes.</summary>
    internal const int AbsentPathPagesPerPass = 8, AbsentPathPage = 256;
    /// <summary>Plans of absent paths retired per page (~0.25 s at ~1 ms each).</summary>
    internal const int AbsentPlansPerPage = 256;
    internal const int RetiredSourcesPerPass = 2000;

    async Task RetireAbsentPathsAsync(CancellationToken token)
    {
        string source = "media-absent/" + Guid.NewGuid().ToString("N");
        using var turn = await DomainWorkTurn.EnterAsync(graph, WorkDispatchRoute.Maintenance, source, "maintenance.retire", token, BackendWorkKind.Discovery).ConfigureAwait(false);
        await Task.Run(() =>
        {
            graph.RetireSupersededPending(RetiredSourcesPerPass, token);
            for (int page = 0; page < AbsentPathPagesPerPass; page++)
            {
                token.ThrowIfCancellationRequested();
                if (graph.RetireAbsentPaths(store.CatalogedPaths, AbsentPathPage, AbsentPlansPerPage, token).Complete) break;
            }
            for (int page = 0; page < AbsentPathPagesPerPass; page++)
            {
                token.ThrowIfCancellationRequested();
                if (sidecar.PruneAbsentPaths(store.CatalogedPaths, AbsentPathPage, AbsentPlansPerPage, token).Complete) break;
            }
        }, token).ConfigureAwait(false);
    }
    public async Task<MediaPlanningResult> PrepareAsync(MediaPlanDefinition definition,DurableWorkDispatcher dispatcher,
        CancellationToken token=default,IProgress<MediaPlanProgress>? progress=null,MediaPlanLiveCache? liveCache=null)
    {
        token.ThrowIfCancellationRequested();
        if(Interlocked.CompareExchange(ref active,1,0)!=0)throw new InvalidOperationException("Ya hay una preparación multimedia en curso.");
        try
        {
            string source="media-planning/"+Guid.NewGuid().ToString("N");
            await Task.Run(()=>
            {
                graph.RearmRecoverableDeadLetters(DurableWorkGraph.CurrentBuildStamp,token);
                if (jobs is not null) jobs.RearmImageDimensionRetries(definition.Profile);
                else graph.RearmImageDimensionRetries(definition.Profile);
            },token).ConfigureAwait(false);
            var options=definition.CopyOptions();
            string cacheKey=$"{definition.Profile}|{(definition.DocumentsOnly?1:0)}|{definition.PdfContract}|{definition.TimelineContract}";
            var metaGen=store.MetadataGeneration();
            var moveGen=store.MoveGeneration();
            string accessId=store.MoveAccessIdentity;
            if(liveCache is not null&&metaGen.Revision>=0&&liveCache.TryMatch(cacheKey,metaGen.Identity,moveGen.Identity,accessId,out long cachedMetaRev,out long cachedMoveRev))
            {
                if(cachedMetaRev==metaGen.Revision&&cachedMoveRev==moveGen.Revision)
                {
                    return liveCache.SnapshotAndRegister(definition,dispatcher,token);
                }
                if(cachedMetaRev!=metaGen.Revision)
                {
                    var delta=store.MetadataChanges(metaGen.Identity,cachedMetaRev,metaGen.Revision);
                    if(delta is not null&&!delta.Any(static p=>MediaFormats.IsImage(p)||MediaFormats.IsAudioVideo(p)||Path.GetExtension(p.AsSpan()).Equals(".pdf",StringComparison.OrdinalIgnoreCase)))
                    {
                        // Only non-media files changed: reuse media routes in O(1) without rescanning.
                        liveCache.AdvanceRevisions(metaGen.Revision,moveGen.Revision);
                        return liveCache.SnapshotAndRegister(definition,dispatcher,token);
                    }
                }
            }
            bool selectiveOcrEnabled=options.PdfSelectiveOcrEnabled;
            bool speechEnabled=MediaTimelineProcessor.SpeechContract(options) is not null;
            string pdfTextPath=store.PdfTextPath;
            string mediaDir=Path.GetDirectoryName(Path.GetFullPath(sidecar.DatabasePath))!;
            string legacySpeech=Path.Combine(mediaDir,ScoutStoragePaths.LegacyTranscriptsFileName);
            string transcriptsPath=ScoutStoragePaths.IsConsolidatedMediaPath(sidecar.DatabasePath)&&!File.Exists(legacySpeech)
                ? sidecar.DatabasePath
                : legacySpeech;
            PdfPageTextStore? pdfPages=null;
            TranscriptStore? transcriptWindows=null;
            int documents=0,current=0,empty=0,unavailable=0;string after="";var planned=new List<string>();var liveEntries=new List<(string Path,string Route)>();
            while(true)
            {
                token.ThrowIfCancellationRequested();
                IReadOnlyList<IndexedDocument> page;
                using(var turn=await DomainWorkTurn.EnterAsync(graph,WorkDispatchRoute.Catalog,source,"media.plan",token,BackendWorkKind.Discovery).ConfigureAwait(false))
                {
                    page=await Task.Run(()=>store.MediaPlanningPage(after,definition.DocumentsOnly,token:token),token).ConfigureAwait(false);
                }
                if(page.Count==0)break;
                // Acquire one shared turn and batch CurrentPaths per 128-item page
                // (matching TextWorkPlanner) instead of 128 route writes per page.
                using(var turn=await DomainWorkTurn.EnterAsync(graph,WorkDispatchRoute.Catalog,source,"media.sources",token,BackendWorkKind.Discovery).ConfigureAwait(false))
                {
                    await Task.Run(()=>
                    {
                        token.ThrowIfCancellationRequested();
                        DerivedMediaRelocation.Relocate(store,mediaDatabase,page,token);
                        var eligible=new List<IndexedDocument>(page.Count);
                        foreach(var doc in page)
                        {
                            token.ThrowIfCancellationRequested();
                            if(!store.IsMediaCurrent(doc))
                            {
                                unavailable++;
                                continue;
                            }
                            if(doc.Bytes==0)
                            {
                                bool excluded=jobs is not null
                                    ? jobs.ExcludeEmpty(doc,definition.Profile,()=>store.IsMediaCurrent(doc))
                                    : graph.ExcludeEmpty(doc,definition.WorkProfile(doc),()=>store.IsMediaCurrent(doc));
                                if(excluded)empty++;
                                else unavailable++;
                                continue;
                            }
                            // Only run legacy PDF/ASR review when the file's media type
                            // and captured options can actually trigger one, avoiding an
                            // extra IsMediaCurrent filesystem/SQLite check per image.
                            bool isPdf=selectiveOcrEnabled&&Path.GetExtension(doc.Path.AsSpan()).Equals(".pdf",StringComparison.OrdinalIgnoreCase);
                            bool isAudioVideo=!isPdf&&speechEnabled&&MediaFormats.IsAudioVideo(doc.Path);
                            if(isPdf)
                            {
                                if(pdfPages is null&&File.Exists(pdfTextPath))
                                {
                                    pdfPages=new PdfPageTextStore(pdfTextPath);
                                }
                                if(pdfPages is not null)
                                {
                                    LegacyDerivedReview.Review(store,sidecar,doc,definition.Profile,options,()=>store.IsMediaCurrent(doc),pdfPages,transcriptWindows,token);
                                }
                            }
                            else if(isAudioVideo)
                            {
                                if(transcriptWindows is null&&File.Exists(transcriptsPath))
                                {
                                    transcriptWindows=new TranscriptStore(transcriptsPath,store.Health);
                                }
                                if(transcriptWindows is not null)
                                {
                                    LegacyDerivedReview.Review(store,sidecar,doc,definition.Profile,options,()=>store.IsMediaCurrent(doc),pdfPages,transcriptWindows,token);
                                }
                            }
                            eligible.Add(doc);
                        }
                        if(eligible.Count>0)
                        {
                            var published=sidecar.CurrentPaths(eligible,definition.Profile,definition.PdfContract,definition.TimelineContract);
                            foreach(var doc in eligible)
                            {
                                token.ThrowIfCancellationRequested();
                                documents++;
                                if(published.Contains(doc.Path))
                                {
                                    jobs?.ReconcilePublished(doc,definition.Profile,()=>store.IsMediaCurrent(doc)&&sidecar.IsCurrent(doc,definition.Profile,definition.PdfContract,definition.TimelineContract),token);
                                    DerivedWorkSession.ReconcilePublished(store,doc,definition.WorkProfile(doc),graph);
                                    current++;
                                }
                                else
                                {
                                    string route=DerivedWorkSession.Prepare(store,doc,definition.WorkProfile(doc),definition.Priority,graph);
                                    planned.Add(route);
                                    liveEntries.Add((doc.Path,route));
                                }
                            }
                            // Each eligible document was just verified current: plans of its
                            // earlier revisions can never be registered again.
                            graph.RetireSupersededRevisions(eligible.Select(doc=>(doc,definition.WorkProfile(doc))).ToArray(),RetiredRevisionsPerPage,token);
                        }
                    },token).ConfigureAwait(false);
                }
                after=page[^1].Path;progress?.Report(new(documents,current,empty,planned.Count,unavailable));
            }
            await RetireAbsentPathsAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();dispatcher.RegisterBatch(planned,WorkDispatchRoute.Media,token);
            if(metaGen.Revision>=0)
                liveCache?.Populate(cacheKey,metaGen.Identity,metaGen.Revision,moveGen.Identity,moveGen.Revision,accessId,documents,current,empty,unavailable,liveEntries);
            return new(definition,documents,current,empty,planned.Count,unavailable);
        }
        finally{Volatile.Write(ref active,0);}
    }
}
