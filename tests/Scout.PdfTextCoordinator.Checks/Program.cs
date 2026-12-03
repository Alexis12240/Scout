using Scout.Core;
using Microsoft.Data.Sqlite;

int checks=0;
void Check(bool value,string name){if(!value)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
async Task Reject<T>(Task task,string name) where T:Exception
{try{await task.WaitAsync(TimeSpan.FromSeconds(10));throw new Exception("Expected "+typeof(T).Name+": "+name);}catch(T){Check(true,name);}}
TaskCompletionSource Signal()=>new(TaskCreationOptions.RunContinuationsAsynchronously);
string temporary=Path.Combine(Path.GetTempPath(),"Scout-pdf-text-checks-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temporary);
async Task<(IndexStore Store,IndexedDocument Doc)> Fixture(string name)
{
    string root=Path.Combine(temporary,name);Directory.CreateDirectory(root);string path=Path.Combine(root,"source.pdf");File.WriteAllBytes(path,new byte[16]);
    var store=new IndexStore(Path.Combine(root,"index.sqlite"));store.ConfigureAccess([root]);await store.UpdatePathsAsync([path],[root]);return(store,store.CatalogMetadataForPaths([path]).Single());
}
try
{
    var basic=await Fixture("basic");var reader=new Reader();
    await using(var owner=new PdfTextCoordinator(basic.Store,reader))
    {
        Check(await owner.ExtractAsync(basic.Doc,1)==new PdfTextProgress(1,3),"foreground batch confirms its page/FTS checkpoint through the core owner");
        Check(owner.Coverage() is {Pages:1,Total:3,Pending:1},"coordinator exposes real persisted partial coverage");
        Check(new PdfPageTextStore(basic.Store.PdfTextPath).Search("page",null,_=>true,default).Count==1,"confirmed native page text is searchable through real FTS");
    }
    await using(var reopened=new PdfTextCoordinator(basic.Store,reader))
    {
        Check(await reopened.ExtractAsync(basic.Doc,2)==new PdfTextProgress(3,3)&&reader.Last!.FirstPage==2,"new coordinator resumes at the durable page offset");
        int before=reader.Calls;await reopened.ExtractAsync(basic.Doc,10);
        Check(reader.Calls==before,"completed text snapshot does not reopen its native reader");
    }

    var bounded=await Fixture("bounded");var entered=Signal();var release=Signal();var slow=new Reader{Read=async(r,_)=>{entered.TrySetResult();await release.Task;return Batch(r);}};
    await using(var owner=new PdfTextCoordinator(bounded.Store,slow,capacity:2))
    {
        var active=owner.ExtractAsync(bounded.Doc,1);await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        using var queuedCancellation=new CancellationTokenSource();var queued=owner.ExtractAsync(bounded.Doc,1,queuedCancellation.Token);
        await Reject<InvalidOperationException>(owner.ExtractAsync(bounded.Doc,1),"bounded PDF mailbox rejects overflow without discarding saved progress");
        Check(owner.Snapshot is {Active:1,Waiting:1,Rejected:1},"health snapshot distinguishes active and queued batches");
        queuedCancellation.Cancel();release.TrySetResult();await active;
        await Reject<OperationCanceledException>(queued,"cancelled queued request never reaches native IO");
        Check(slow.Calls==1&&owner.Snapshot.Cancelled==1,"only admitted live work reaches the physical reader");
    }

    var closing=await Fixture("closing");entered=Signal();release=Signal();slow=new Reader{Read=async(r,_)=>{entered.TrySetResult();await release.Task;return Batch(r);}};
    var retiring=new PdfTextCoordinator(closing.Store,slow);var inFlight=retiring.ExtractAsync(closing.Doc,1);await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
    var drain=retiring.DisposeAsync().AsTask();
    Check(!drain.IsCompleted&&!inFlight.IsCompleted,"close waits for a cancellation-insensitive physical reader to leave");
    await Reject<ObjectDisposedException>(retiring.ExtractAsync(closing.Doc,1),"closing coordinator rejects new PDF batches");
    release.TrySetResult();await drain.WaitAsync(TimeSpan.FromSeconds(10));
    await Reject<OperationCanceledException>(inFlight,"close cannot publish a late native response");
    Check(new PdfPageTextStore(closing.Store.PdfTextPath).State().Pages==0,"closed batch leaves its unconfirmed pages absent");
    await retiring.DisposeAsync();

    var failed=await Fixture("failed");reader=new Reader();
    await using(var owner=new PdfTextCoordinator(failed.Store,reader))
    {
        await owner.ExtractAsync(failed.Doc,1);reader.Read=(_,_)=>throw new IOException("private synthetic message");
        await Reject<IOException>(owner.ExtractAsync(failed.Doc,1),"reader failure propagates without replacing preceding pages");
        var pages=new PdfPageTextStore(failed.Store.PdfTextPath);
        Check(pages.Progress(failed.Doc)==new PdfTextProgress(1,3)&&pages.Next([failed.Doc]) is null,"failed current batch preserves checkpoint and records durable retry delay");
        using var db=new SqliteConnection("Data Source="+failed.Store.PdfTextPath);db.Open();using var c=db.CreateCommand();c.CommandText="SELECT error FROM pdf_sources";
        Check(c.ExecuteScalar() as string==nameof(IOException)&&owner.Snapshot.LastFailureClass==nameof(IOException),"health and retry record failure class without private exception content");
        reader.Read=null;await owner.ExtractAsync(failed.Doc,2);
        Check(pages.Progress(failed.Doc).Completed==3,"explicit retry can finish an interrupted PDF without losing pages");
    }
    {
        var invalid=await Fixture("invalid-data");
        var badData=new Reader{Read=(_,_)=>throw new InvalidDataException("corrupt stream")};
        await using var owner=new PdfTextCoordinator(invalid.Store,badData);
        await Reject<InvalidDataException>(owner.ExtractAsync(invalid.Doc,1),"InvalidDataException propagates from PDF text batch");
        var pages=new PdfPageTextStore(invalid.Store.PdfTextPath);
        Check(pages.Next([invalid.Doc]) is null,"InvalidDataException records durable retry backoff without hot-looping");
    }

    var stale=await Fixture("stale");entered=Signal();release=Signal();slow=new Reader{Read=async(r,_)=>{entered.TrySetResult();await release.Task;return Batch(r);}};
    await using(var owner=new PdfTextCoordinator(stale.Store,slow))
    {
        var extraction=owner.ExtractAsync(stale.Doc,1);await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        File.WriteAllBytes(stale.Doc.Path,new byte[17]);await stale.Store.UpdatePathsAsync([stale.Doc.Path],[stale.Doc.Root]);release.TrySetResult();
        await Reject<SemanticSourceChangedException>(extraction,"changed source revision refuses late PDF text");
        Check(owner.Coverage().Pages==0,"stale response cannot claim page coverage");
        var changed=stale.Store.CatalogMetadataForPaths([stale.Doc.Path]).Single();await owner.ExtractAsync(changed,1);
        Check(slow.Last!.FirstPage==1&&owner.Coverage().Pages==1,"new source revision restarts at its own first page");
    }

    var scoped=await Fixture("scoped");entered=Signal();release=Signal();slow=new Reader{Read=async(r,_)=>{entered.TrySetResult();await release.Task;return Batch(r);}};
    await using(var owner=new PdfTextCoordinator(scoped.Store,slow))
    await using(var catalog=new CatalogCoordinator(scoped.Store,pdfText:owner))
    {
        await catalog.ConfigureAccessAsync([scoped.Doc.Root],[]);
        var maintenance=catalog.ContinuePdfTextAsync([scoped.Doc.Root]);await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await catalog.UpdatePathsAsync([scoped.Doc.Path],[scoped.Doc.Root]).WaitAsync(TimeSpan.FromSeconds(10));
        Check(!maintenance.IsCompleted,"metadata lane stays available while PDF text extraction waits");
        var configure=catalog.ConfigureAccessAsync([scoped.Doc.Root],[scoped.Doc.Path]);
        Check(!configure.IsCompleted&&scoped.Store.CanAccessPath(scoped.Doc.Path),"folder revocation waits for the old PDF reader to physically drain");
        release.TrySetResult();await Reject<OperationCanceledException>(maintenance,"superseded catalog generation cancels its PDF batch");await configure;
        Check(!scoped.Store.CanAccessPath(scoped.Doc.Path)&&owner.Coverage().Pages==0,"revoked scope publishes no late pages under the new access policy");
        int calls=slow.Calls;await catalog.ContinuePdfTextAsync([scoped.Doc.Root]);
        Check(slow.Calls==calls,"excluded PDF sources are filtered before native IO");
    }

    foreach(var batch in new[]{new PdfTextBatch(3,[]),new(3,[new(2,"wrong order")]),new(3,[new(1,new string('x',4_000_001))])})
    {
        var bad=await Fixture("bad-"+checks);reader=new Reader{Read=(_,_)=>Task.FromResult(batch)};
        await using var owner=new PdfTextCoordinator(bad.Store,reader);
        await Reject<InvalidDataException>(owner.ExtractAsync(bad.Doc,1),"malformed or excessive native batch cannot advance PDF text "+checks);
        Check(owner.Coverage().Pages==0,"rejected native response retains no false page count "+checks);
    }
    await PagingAndOrdering.Run(temporary,Check);
    await BurstChecks.Run(temporary,Check);
    Console.WriteLine($"{checks} PDF text coordinator checks passed; native process execution remains a Windows acceptance requirement.");
}
finally
{
    // Every catalog update enters the process-wide dispatcher of its work graph, whose
    // pump records released turns in that SQLite file after the caller returns. Drain
    // each fixture's dispatcher before clearing the pools, or a late write keeps it open.
    foreach(string graph in Directory.EnumerateFiles(temporary,"*.work-graph.sqlite",SearchOption.AllDirectories))
        await CrossDomainDispatcher.ForGraph(new DurableWorkGraph(graph)).DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
    SqliteConnection.ClearAllPools();Directory.Delete(temporary,true);
}

static PdfTextBatch Batch(PdfPageTextWorker.Request r)=>new(3,Enumerable.Range(r.FirstPage,Math.Min(r.Count,4-r.FirstPage)).Select(p=>new PdfTextPage(p,"page "+p)).ToArray());
sealed class Reader:IPdfTextBatchReader
{
    public int Calls;public PdfPageTextWorker.Request? Last;
    public Func<PdfPageTextWorker.Request,CancellationToken,Task<PdfTextBatch>>? Read;
    public Task<PdfTextBatch> ReadAsync(PdfPageTextWorker.Request r,CancellationToken token)
    {
        Calls++;Last=r;if(Read is not null)return Read(r,token);
        return Task.FromResult(new PdfTextBatch(3,Enumerable.Range(r.FirstPage,Math.Min(r.Count,4-r.FirstPage)).Select(p=>new PdfTextPage(p,"page "+p)).ToArray()));
    }
}
