using System.Text.Json;
namespace Scout.Core;

/// <summary>The extraction domain's real durable frontier. Observation is the
/// already committed catalog revision; extraction includes its atomic body/FTS
/// commit, followed by a replayable publication receipt.</summary>
internal sealed class ExtractionWorkPlan
{
    readonly DurableWorkGraph graph;
    readonly IndexStore store;
    readonly ExtractionRevision revision;
    internal string Source {get;}
    internal string Materialization=>Source+"/extract";
    internal string Publish=>Source+"/publish";
    internal bool InitialMaterialized {get;}
    internal ExtractionWorkPlan(DurableWorkGraph graph,IndexStore store,ExtractionRevision revision)
    {
        this.graph=graph;this.store=store;this.revision=revision;
        string profile="extraction-v1|"+JsonSerializer.Serialize(new object[]{revision.RequestedVersion,revision.FileId,revision.RevisionId});
        Source=DurableWorkGraph.Source(revision.Document,profile);
        InitialMaterialized=store.ExtractionMaterialized(revision);
        graph.RegisterAndObserveExtraction(Source,revision.Document,profile,
        [
            ("observe",[],new("catalog.observation",10,new(MemoryBytes:4096))),
            ("extract",[Source+"/observe"],new("extraction.body",10,new(MemoryBytes:4*1024*1024,ReadBytes:65536,WriteBytes:65536))),
            ("publish",[Source+"/extract"],new("extraction.publication",100,new(MemoryBytes:4096)))
        ],InitialMaterialized,Source+"/observe",Materialization);
    }
    bool Current()=>store.IsMediaCurrent(revision.Document);
    internal void RefreshMaterialization()
    {
        if(Current()&&!store.ExtractionMaterialized(revision))graph.TryInvalidateMaterialization(Materialization);
    }
    internal WorkLease? Claim(CancellationToken token)
    {
        // Observation and missing-body invalidation were already applied atomically
        // in RegisterAndObserveExtraction. If already materialized, reconcile receipts.
        if(InitialMaterialized && store.ExtractionMaterialized(revision))
        {
            Reconcile(token);return null;
        }
        return graph.ClaimScheduled(Materialization,ResourceGovernor.Process.WorkBudget,token);
    }
    internal void Reconcile(CancellationToken token)
    {
        if(!store.ExtractionMaterialized(revision))return;
        foreach(string id in new[]{Materialization,Source+"/publish"})
        {
            if(graph.Completed(id))continue;
            if(graph.ClaimScheduled(id,ResourceGovernor.Process.WorkBudget,token) is {} claim)
                graph.Complete(claim,"body-fts-manifest-committed",Current);
        }
    }
    internal bool Materialized=>store.ExtractionMaterialized(revision);
}
