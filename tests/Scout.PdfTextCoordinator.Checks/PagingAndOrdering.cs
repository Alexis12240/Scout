using Scout.Core;

static class PagingAndOrdering
{
    public static async Task Run(string temporary,Action<bool,string> check)
    {
        string root=Path.Combine(temporary,"paging");Directory.CreateDirectory(root);
        var files=Enumerable.Range(0,129).Select(i=>Path.Combine(root,$"file-{i:D3}.pdf")).ToArray();
        foreach(string file in files)File.WriteAllBytes(file,new byte[16]);
        var store=new IndexStore(Path.Combine(root,"index.sqlite"));store.ConfigureAccess([root]);await store.UpdatePathsAsync(files,[root]);
        var candidates=store.PdfTextCandidates("");
        check(candidates.Count==128&&store.PdfTextCandidates(candidates[^1].Path).Count==1,"PDF maintenance enumerates metadata in bounded keyset pages");
        var pages=new PdfPageTextStore(store.PdfTextPath);
        foreach(var doc in candidates)pages.Commit(doc,0,new(1,[new(1,"confirmed")]),()=>true);
        var reader=new OnePageReader();
        await using(var owner=new PdfTextCoordinator(store,reader))
        {
            var completedPrefix=await owner.ContinueAsync();
            check(completedPrefix.MoreCandidates,"completed 128-file prefix keeps background continuation awake for the next page");
            check(completedPrefix.State=="idle"&&pages.ContinuationCursor()==candidates[^1].Path,"completed prefix advances the durable selection cursor without reopening files");
            var next=await owner.ContinueAsync();
            check(next.Document?.Path==files[^1]&&next.State=="published"&&reader.Calls==1,"pending PDF beyond the first 128 entries receives its own text turn");
        }
        await using(var reopened=new PdfTextCoordinator(store,reader))
        {
            check((await reopened.ContinueAsync()).State=="idle"&&pages.ContinuationCursor()=="","restart preserves cursor and wraps only after reaching catalog end");
            check(reader.Calls==1,"restart does not reread completed pages in the wrapped catalog");
        }

        // A complete sweep that publishes nothing rests instead of restarting at once:
        // each sweep re-runs relocation over every candidate (it pinned a core at 100%).
        string quietRoot=Path.Combine(temporary,"quiet");Directory.CreateDirectory(quietRoot);
        string done=Path.Combine(quietRoot,"a-done.pdf");File.WriteAllBytes(done,new byte[16]);
        var quietStore=new IndexStore(Path.Combine(quietRoot,"index.sqlite"));quietStore.ConfigureAccess([quietRoot]);await quietStore.UpdatePathsAsync([done],[quietRoot]);
        var quietPages=new PdfPageTextStore(quietStore.PdfTextPath);quietPages.Commit(quietStore.PdfTextCandidates("").Single(),0,new(1,[new(1,"confirmed")]),()=>true);
        var clock=new ManualClock();var quietReader=new OnePageReader();
        await using(var quiet=new PdfTextCoordinator(quietStore,quietReader,clock:clock))
        {
            var fruitless=await quiet.ContinueAsync();
            check(fruitless.State=="idle"&&!fruitless.MoreCandidates&&quietPages.ContinuationCursor()=="","fruitless sweep reaching catalog end wraps its cursor and reports no further candidates");
            string arrived=Path.Combine(quietRoot,"b-new.pdf");File.WriteAllBytes(arrived,new byte[16]);await quietStore.UpdatePathsAsync([done,arrived],[quietRoot]);
            clock.Now+=PdfTextCoordinator.QuietSweep-TimeSpan.FromSeconds(1);
            var resting=await quiet.ContinueAsync();
            check(resting.State=="idle"&&!resting.MoreCandidates&&quietReader.Calls==0,"fruitless sweep rests for its quiet interval without traversing or reading candidates");
            clock.Now+=TimeSpan.FromSeconds(2);
            var resumed=await quiet.ContinueAsync();
            check(resumed.State=="published"&&resumed.Document?.Path==arrived&&quietReader.Calls==1,"quiet interval expiry resumes continuation and reaches newly arrived PDFs");
        }

        string fairRoot=Path.Combine(temporary,"fair");Directory.CreateDirectory(fairRoot);
        string a=Path.Combine(fairRoot,"a-partial.pdf"),b=Path.Combine(fairRoot,"b-new.pdf");File.WriteAllBytes(a,new byte[16]);File.WriteAllBytes(b,new byte[16]);
        var fairStore=new IndexStore(Path.Combine(fairRoot,"index.sqlite"));fairStore.ConfigureAccess([fairRoot]);await fairStore.UpdatePathsAsync([a,b],[fairRoot]);
        var fairDocs=fairStore.PdfTextCandidates("");var fairPages=new PdfPageTextStore(fairStore.PdfTextPath);
        fairPages.Commit(fairDocs[0],0,new(3,[new(1,"confirmed")]),()=>true);
        check(fairPages.Next(fairDocs)?.Path==b,"legacy selection API still supports unseen-document preference");
        await using(var fair=new PdfTextCoordinator(fairStore,new Reader()))
        {
            var continued=await fair.ContinueAsync();
            check(continued.Document?.Path==a&&continued.Progress.Completed==3,"durable cursor gives an earlier partial PDF its turn before newly arrived sources");
            check((await fair.ContinueAsync()).Document?.Path==b,"new PDF receives the following turn without starving existing partial work");
        }

        // A multi-batch PDF (> 20 pages) must not advance the continuation cursor past itself
        // after the first 20-page turn; it finishes before moving to the next PDF.
        string longRoot=Path.Combine(temporary,"long-pdf");Directory.CreateDirectory(longRoot);
        string longA=Path.Combine(longRoot,"a-long.pdf"),longB=Path.Combine(longRoot,"b-next.pdf");
        File.WriteAllBytes(longA,new byte[16]);File.WriteAllBytes(longB,new byte[16]);
        var longStore=new IndexStore(Path.Combine(longRoot,"index.sqlite"));longStore.ConfigureAccess([longRoot]);
        await longStore.UpdatePathsAsync([longA,longB],[longRoot]);
        var longReader=new MultiPageReader(45);
        await using(var longCoordinator=new PdfTextCoordinator(longStore,longReader))
        {
            var r1=await longCoordinator.ContinueAsync();
            var r2=await longCoordinator.ContinueAsync();
            var r3=await longCoordinator.ContinueAsync();
            var r4=await longCoordinator.ContinueAsync();
            check(r1.Document?.Path==longA&&r1.Progress==new PdfTextProgress(20,45)
                &&r2.Document?.Path==longA&&r2.Progress==new PdfTextProgress(40,45)
                &&r3.Document?.Path==longA&&r3.Progress==new PdfTextProgress(45,45)
                &&r4.Document?.Path==longB,"long PDF completes all 45 pages across 20-page batches before cursor advances to next PDF");
        }

        string orderedRoot=Path.Combine(temporary,"ordering");Directory.CreateDirectory(orderedRoot);
        string path=Path.Combine(orderedRoot,"source.pdf");File.WriteAllBytes(path,new byte[16]);
        var orderedStore=new IndexStore(Path.Combine(orderedRoot,"index.sqlite"));
        await using var text=new PdfTextCoordinator(orderedStore,new OnePageReader());
        await using var catalog=new CatalogCoordinator(orderedStore,pdfText:text);
        await catalog.ConfigureAccessAsync([orderedRoot],[]);await catalog.UpdatePathsAsync([path],[orderedRoot]);
        var document=orderedStore.CatalogDocuments().Single();var graph=new DurableWorkGraph(orderedStore.WorkGraphPath);
        var dispatcher=CrossDomainDispatcher.ForGraph(graph);var held=new List<CrossDomainDispatcher.Turn>();
        using var stop=new CancellationTokenSource();Task<bool>? background=null;
        try
        {
            int slots=ResourceGovernor.Process.WorkBudget.MaxConcurrent;
            for(int i=0;i<slots;i++)
            {
                string source="held-"+i;graph.Enqueue(source,"observe");
                held.Add(await dispatcher.EnterAsync(new(new(source+"/observe",source,"observe","fixture",10,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),new()),i==0?WorkDispatchRoute.Media:WorkDispatchRoute.Extraction)));
            }
            background=catalog.ContinuePdfTextAsync([orderedRoot],stop.Token);
            for(int i=0;i<200&&dispatcher.Snapshot.Waiting==0&&!background.IsCompleted;i++)await Task.Delay(10);
            check(!background.IsCompleted&&dispatcher.Snapshot.Waiting==1,"background PDF continuation waits for ordering before entering its text mailbox");
            var foreground=await text.ExtractAsync(document,1).WaitAsync(TimeSpan.FromSeconds(10));
            check(foreground.Completed==1&&!background.IsCompleted,"foreground media owner can extract text while background waits for the same shared capacity");
            await catalog.UpdatePathsAsync([path],[orderedRoot]).WaitAsync(TimeSpan.FromSeconds(10));
            check(orderedStore.Count()==1,"blocked background PDF ordering preserves the metadata lane");
            stop.Cancel();bool cancelled=false;try{await background;}catch(OperationCanceledException){cancelled=true;}
            check(cancelled&&dispatcher.Snapshot.Waiting==0,"cancelled background request releases only its waiting turn");
        }
        finally
        {
            stop.Cancel();foreach(var turn in held)turn.Dispose();
            if(background is not null)try{await background;}catch(OperationCanceledException){}
        }
    }
    sealed class ManualClock:TimeProvider
    {
        public DateTimeOffset Now=new(2026,11,17,0,0,0,TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow()=>Now;
    }
    sealed class OnePageReader:IPdfTextBatchReader
    {
        public int Calls;
        public Task<PdfTextBatch> ReadAsync(PdfPageTextWorker.Request request,CancellationToken token)
        {token.ThrowIfCancellationRequested();Calls++;return Task.FromResult(new PdfTextBatch(1,[new(1,"confirmed")]));}
    }
    sealed class MultiPageReader(int total):IPdfTextBatchReader
    {
        public Task<PdfTextBatch> ReadAsync(PdfPageTextWorker.Request request,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            int docTotal=request.Path.EndsWith("b-next.pdf",StringComparison.OrdinalIgnoreCase)?1:total;
            int take=Math.Min(request.Count,docTotal-request.FirstPage+1);
            return Task.FromResult(new PdfTextBatch(docTotal,Enumerable.Range(request.FirstPage,take).Select(p=>new PdfTextPage(p,"page "+p)).ToArray()));
        }
    }
}
