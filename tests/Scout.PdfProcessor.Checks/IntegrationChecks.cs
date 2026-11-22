using Scout.Core;
using System.Runtime.CompilerServices;

static class IntegrationChecks
{
    public static async Task Run(string temporary,SemanticJobStore jobs,Action<bool,string> check)
    {
        string folder=Path.Combine(temporary,"integrated");Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"source.pdf");File.WriteAllBytes(path,new byte[16]);
        var store=new IndexStore(Path.Combine(folder,"index.sqlite"));
        await using var catalog=new CatalogCoordinator(store);await catalog.ConfigureAccessAsync([folder],[]);
        await catalog.UpdatePathsAsync([path],[folder]);var doc=store.CatalogMetadataForPaths([path]).Single();
        var options=new MediaOptions();string profile="media",textProfile="text",contract=PdfMediaProcessor.Contract(options);
        var graph=new DurableWorkGraph(store.WorkGraphPath);
        string source=DerivedWorkSession.Prepare(store,doc,profile+"|"+contract,graph:graph);
        var lane=new DurableWorkDispatcher(graph);lane.Register(source,WorkDispatchRoute.Media);
        WorkBudget Budget()=>new(1,long.MaxValue,long.MaxValue,long.MaxValue,long.MaxValue);
        using var order=new CrossDomainDispatcher(graph,Budget);
        using var turn=await order.EnterAsync(lane.NextForDispatch(Budget())!);
        await using var work=await DerivedWorkSession.BeginAsync(store,doc,profile+"|"+contract,default,graph:graph);
        check(work is not null&&order.Snapshot.Active==1,"production PDF graph admits one page quantum in a single shared slot");
        var pages=new PdfPageTextStore(store.PdfTextPath);var sidecar=new MultimodalStore(Path.Combine(folder,"media.sqlite"));
        var processor=new PdfMediaProcessor(sidecar,pages,jobs,store.IsMediaCurrent);
        var lease=jobs.Claim(jobs.Enqueue(doc,profile))!;
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async IAsyncEnumerable<PdfVisualPage> Read(int first,int total,int count,[EnumeratorCancellation]CancellationToken token)
        {token.ThrowIfCancellationRequested();await Task.Yield();yield return new(first+1,[1,2,3]);}
        static float[] Vector(){var v=new float[256];v[0]=1;return v;}
        Task<PdfMediaResult>? running=null;
        try
        {
            running=processor.RunAsync(doc,textProfile,profile,options,lease,new()
            {
                Read=Read,EnsureText=(_,ct)=>{ct.ThrowIfCancellationRequested();pages.Commit(doc,0,new(1,[new(1,"native",true)]),()=>store.IsMediaCurrent(doc));return Task.FromResult(pages.Progress(doc));},
                Wait=(_,renew)=>{renew();return Task.CompletedTask;},GraphCheckpoint=work!.Checkpoint,
                CheckBudget=ct=>{ct.ThrowIfCancellationRequested();return Task.CompletedTask;},
                EncodeVisual=async(_,ct)=>{entered.TrySetResult();await release.Task.WaitAsync(ct);return new(profile,Vector(),1);},
                EncodeText=(_,_)=>Task.FromResult(new PdfEncodedVector(textProfile,Vector(),1)),
                Ocr=(_,_,_,_)=>Task.FromResult(new ContentExtraction("recognized","windows-ocr-v1-fixture",1,ExtractionCoverage.Complete,"fixture",[],Media:[new("image_ocr",0,10,Region:new(0,0,10,10,100,100))]))
            },work!.Token);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await catalog.UpdatePathsAsync([path],[folder]).WaitAsync(TimeSpan.FromSeconds(10));
            check(!running.IsCompleted&&store.Count()==1,"PDF inference leaves catalog metadata lane available");
            release.TrySetResult();var result=await running.WaitAsync(TimeSpan.FromSeconds(10));work.Complete();
            check(result.Complete&&sidecar.IsCurrent(doc,profile,contract)&&sidecar.State().Units==3,"native text, selective OCR and visual vectors publish under real job/sidecar fences");
            check(graph.Completed(source+"/media")&&graph.Completed(source+"/publish"),"PDF page publication is followed by durable graph receipts");
            check(order.Snapshot is {Active:1,Waiting:0},"PDF processing requests no second shared turn inside its parent quantum");
        }
        finally
        {
            release.TrySetResult();if(running is not null)try{await running.WaitAsync(TimeSpan.FromSeconds(10));}catch{}
            jobs.Retry(lease);
        }
    }
}
