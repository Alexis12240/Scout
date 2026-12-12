using Scout.Core;
using System.Runtime.CompilerServices;

static class IntegrationChecks
{
    public static async Task Run(string temporary,SemanticJobStore jobs,Action<bool,string> check)
    {
        string folder=Path.Combine(temporary,"integration");Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"source.mp4");File.WriteAllBytes(path,new byte[16]);
        var store=new IndexStore(Path.Combine(folder,"index.sqlite"));
        await using var catalog=new CatalogCoordinator(store);
        await catalog.ConfigureAccessAsync([folder],[]);
        await catalog.UpdatePathsAsync([path],[folder]);
        var doc=store.CatalogMetadataForPaths([path]).Single();var options=new MediaOptions();
        string profile="integration-profile",processor=MediaTimelineProcessor.Contract(options);
        var graph=new DurableWorkGraph(store.WorkGraphPath);
        string source=DerivedWorkSession.Prepare(store,doc,profile+"|"+processor,graph:graph);
        var lane=new DurableWorkDispatcher(graph);lane.Register(source,WorkDispatchRoute.Media);
        WorkBudget Budget()=>new(1,long.MaxValue,long.MaxValue,long.MaxValue,long.MaxValue);
        using var ordering=new CrossDomainDispatcher(graph,Budget);
        using var turn=await ordering.EnterAsync(lane.NextForDispatch(Budget())!);
        await using var work=await DerivedWorkSession.BeginAsync(store,doc,profile+"|"+processor,default,graph:graph);
        check(work is not null&&ordering.Snapshot.Active==1,"production media graph admits temporal processing with only one shared slot");
        var sidecar=new MultimodalStore(Path.Combine(folder,"media.sqlite"));
        var transcripts=new TranscriptStore(Path.Combine(folder,"transcripts.sqlite"));
        var engine=new MediaTimelineProcessor(sidecar,jobs,transcripts,store.IsMediaCurrent);
        var lease=jobs.Claim(jobs.Enqueue(doc,profile))!;
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async IAsyncEnumerable<TimelinePiece> Read(double start,[EnumeratorCancellation]CancellationToken token)
        {token.ThrowIfCancellationRequested();await Task.Yield();yield return new([1,2,3],InferenceMediaKind.Image,"video_frame",start,start);}
        Task<TimelineResult>? running=null;
        try
        {
            running=engine.RunAsync(doc,profile,options,lease,new()
            {
                Read=Read,State=()=>new(30,30,"partial","sampled frame"),
                Wait=(_,renew)=>{renew();return Task.CompletedTask;},GraphCheckpoint=work!.Checkpoint,
                CheckBudget=ct=>{ct.ThrowIfCancellationRequested();return Task.CompletedTask;},
                Encode=async(_,ct)=>{entered.TrySetResult();await release.Task.WaitAsync(ct);var vector=new float[256];vector[0]=1;return new(profile,vector,1);}
            },work!.Token);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await catalog.UpdatePathsAsync([path],[folder]).WaitAsync(TimeSpan.FromSeconds(10));
            check(!running.IsCompleted&&store.Count()==1,"metadata lane remains usable while temporal inference owns the shared turn");
            release.TrySetResult();var result=await running.WaitAsync(TimeSpan.FromSeconds(10));work.Complete();
            check(result.Complete&&sidecar.IsCurrent(doc,profile,timelineProcessor:processor),"core processor publishes real timeline under graph and job fences");
            check(graph.Completed(source+"/media")&&graph.Completed(source+"/publish"),"sidecar publication is followed by durable graph receipts");
            check(ordering.Snapshot is {Active:1,Waiting:0},"temporal processor never waits for a second shared slot inside its parent turn");
        }
        finally
        {
            release.TrySetResult();
            if(running is not null)try{await running.WaitAsync(TimeSpan.FromSeconds(10));}catch{}
            jobs.Retry(lease);
        }
    }
}
