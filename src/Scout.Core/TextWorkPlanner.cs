namespace Scout.Core;

public sealed record TextPlanDefinition(string Profile,int Dimension,bool DocumentsOnly,SemanticDocumentOptions Options,SemanticResourceBudget Budget);
public sealed record TextPlanningProgress(int Documents,int Current,int Pending,int Unavailable);
public sealed record TextPlanningResult(int Documents,int Current,int Pending,int Unavailable,int Fragments,int Restored,
    WorkRecoveryResult Recovery,SemanticRelocationReport Relocation)
{public SemanticReconciliationReport? Reconciliation {get;init;}}

/// <summary>Owns text recovery, reconciliation, eligibility, queue preparation and
/// atomic route publication. Bodies are read one at a time; metadata pages are <=128.
/// Reconciliation and relocation yield bounded metadata pages in their own turns.
/// No model, control, dispatcher thread or worker process is needed to prepare.</summary>
public sealed class TextWorkPlanner(IndexStore store,SemanticStore vectors,SemanticJobStore jobs,SemanticEmbeddingCache cache,DurableWorkGraph graph)
{
    int active;
    public async Task<TextPlanningResult> PrepareAsync(TextPlanDefinition definition,DurableWorkDispatcher dispatcher,CancellationToken token=default,IProgress<TextPlanningProgress>? progress=null)
    {
        ArgumentNullException.ThrowIfNull(definition);ArgumentNullException.ThrowIfNull(definition.Options);ArgumentNullException.ThrowIfNull(definition.Budget);ArgumentException.ThrowIfNullOrWhiteSpace(definition.Profile);
        if(definition.Dimension!=SemanticModelContract.Dimension)throw new ArgumentOutOfRangeException(nameof(definition));
        if(dispatcher.DatabasePath!=graph.DatabasePath)throw new ArgumentException("Dispatcher de otro grafo.",nameof(dispatcher));
        token.ThrowIfCancellationRequested();if(Interlocked.CompareExchange(ref active,1,0)!=0)throw new InvalidOperationException("Preparación textual ya activa.");
        try
        {
            var recovery=await Task.Run(()=>SemanticDocumentProcessor.ReconcilePublished(store,vectors,definition.Profile,token,jobs),token).ConfigureAwait(false);
            var relocation=await vectors.RelocateExactMovesAsync(store,definition.Profile,definition.Dimension,graph,token).ConfigureAwait(false);
            var reconciliation=await vectors.ReconcileAsync(store,graph,token).ConfigureAwait(false);
            var processor=new SemanticDocumentProcessor(store,vectors,jobs,cache,definition.Profile,definition.Dimension);
            int documents=0,current=0,pending=0,unavailable=0,fragments=0,restored=0;string after="";
            var routes=new List<string>();string source="text-planning/"+Guid.NewGuid().ToString("N");
            while(true)
            {
                token.ThrowIfCancellationRequested();IReadOnlyList<IndexedDocument> page;
                using(var turn=await DomainWorkTurn.EnterAsync(graph,WorkDispatchRoute.Catalog,source,"text.plan",token,BackendWorkKind.Discovery).ConfigureAwait(false))
                    page=await Task.Run(()=>store.TextPlanningPage(after,definition.DocumentsOnly,token:token),token).ConfigureAwait(false);
                if(page.Count==0)break;
                using(var turn=await DomainWorkTurn.EnterAsync(graph,WorkDispatchRoute.Catalog,source,"text.sources",token,BackendWorkKind.Discovery).ConfigureAwait(false))
                {
                    await Task.Run(()=>
                    {
                        var published=vectors.CurrentPaths(page,definition.Profile);var waiting=new List<IndexedDocument>();
                        foreach(var doc in page)
                        {
                            token.ThrowIfCancellationRequested();documents++;
                            if(!store.IsCurrent(doc)){unavailable++;continue;}
                            if(published.Contains(doc.Path))
                            {jobs.ReconcilePublished(doc,definition.Profile,()=>store.IsCurrent(doc)&&vectors.Current(doc,definition.Profile),token);current++;continue;}
                            var body=store.DocumentBodySnapshot(doc);if(body is null){unavailable++;continue;}
                            jobs.Enqueue(doc,definition.Profile,rebuildMissing:true);
                            routes.Add(processor.PreparePlan(doc,body,definition.Options,definition.Budget,graph));
                            pending++;fragments+=SemanticScopePolicy.EstimateChunks(doc.Characters);waiting.Add(doc);
                        }
                        restored+=vectors.PendingCount(waiting,definition.Profile,definition.Dimension);
                    },token).ConfigureAwait(false);
                }
                after=page[^1].Path;progress?.Report(new(documents,current,pending,unavailable));
            }
            token.ThrowIfCancellationRequested();dispatcher.RegisterBatch(routes,WorkDispatchRoute.Text,token);
            return new(documents,current,pending,unavailable,fragments,restored,recovery,relocation){Reconciliation=reconciliation};
        }
        finally{Volatile.Write(ref active,0);}
    }
}
