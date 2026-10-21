using Microsoft.Data.Sqlite;
using Scout;
using Scout.Core;
using System.Diagnostics;

int checks=0;
void Check(bool ok,string name){if(!ok)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
async Task Reject<T>(Func<Task> action,string name) where T:Exception
{try{await action();}catch(T){Check(true,name);return;}throw new Exception(name);}
var folder=Path.Combine(Path.GetTempPath(),"Scout-documents-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
try
{
    string library=Path.Combine(folder,"library");Directory.CreateDirectory(library);
    var source=new IndexStore(Path.Combine(folder,"index.sqlite"));
    string vectorPath=Path.Combine(folder,"vectors.sqlite"),jobPath=Path.Combine(folder,"jobs.sqlite");
    var vectors=new SemanticStore(vectorPath);var cache=new SemanticEmbeddingCache(vectorPath);
    const string profile="documents-fixture-v1";var inputs=new List<string>();
    float[] Unit(){var v=new float[256];v[0]=1;return v;}
    SemanticDocumentHost Host(Action<SemanticDocumentProgress>? progress=null,Func<CancellationToken,Action,Task>? wait=null,Func<string[],CancellationToken,Task<SemanticDocumentEncoding>>? encode=null)=>new()
    {
        Budget=new(),Wait=wait??((ct,check)=>{ct.ThrowIfCancellationRequested();check();return Task.CompletedTask;}),
        CheckBudget=ct=>Task.CompletedTask,ObserveBatch=_=>{},Progress=progress,
        Encode=encode??((texts,ct)=>{ct.ThrowIfCancellationRequested();inputs.AddRange(texts);return Task.FromResult(new SemanticDocumentEncoding(new(texts.Select(_=>Unit()).ToArray(),0,0,texts.Length)));})
    };
    async Task<IndexedDocument> Document(string name,string text)
    {
        string file=Path.Combine(library,name);File.WriteAllText(file,text);await source.IndexAsync([library],null,default);
        return source.Documents().Single(d=>d.Path==file);
    }
    SemanticDocumentProcessor Processor(SemanticJobStore jobs)=>new(source,vectors,jobs,cache,profile,256);

    var strictUtf8=new System.Text.UTF8Encoding(false,true);
    foreach(int boundary in new[]{2649,2999})
    {
        string unicode=new string('a',boundary)+"😀"+new string('b',4000);
        var parts=SemanticMath.Chunks(unicode);
        Check(parts.All(p=>strictUtf8.GetByteCount(p)>0)&&parts[0].Length<=3000,"valid surrogate pairs survive chunk edge and overlap boundary "+boundary);
    }
    Check(SemanticMath.Chunks("😀a",1,0).SequenceEqual(new[]{"😀","a"}),"one-unit chunk configuration still advances over a surrogate pair");
    Check(SemanticMath.Chunks(new string('a',5000)).SequenceEqual(new[]{new string('a',3000),new string('a',2350)}),"ASCII chunk boundaries and model input remain unchanged");
    Check(SemanticInputPlan.ForText("ab",new[]{"c"}).InputDigest!=SemanticInputPlan.ForText("a",new[]{"bc"}).InputDigest,"input plan hash uses length framing rather than ambiguous concatenation");

    var small=await Document("short.txt","documento corto para comprobar publicación durable");
    using(var jobs=new SemanticJobStore(jobPath))
    {
        var result=await Processor(jobs).ProcessAsync(small,source.DocumentBodySnapshot(small),new(),Host(),default);
        Check(result.State==SemanticDocumentState.Committed&&vectors.Current(small,profile),"headless document processor publishes a current document");
        var stages=jobs.Stages(jobs.Enqueue(small,profile));
        Check(stages.Count==3&&stages.All(s=>s.State=="completed"),"all durable stages complete only after publication");
        Check(stages[0].Dependency is null&&stages[1].Dependency==stages[0].Id&&stages[2].Dependency==stages[1].Id,"durable graph encodes ordered dependencies under the document job");
        Check(jobs.InputPlan(jobs.Enqueue(small,profile)) is {Transform:"text-chunks-v2-utf16-safe",Inputs:1},"prepared input plan is durable and identifies its transform");
    }
    using(var jobs=new SemanticJobStore(jobPath))Check(jobs.Stages(jobs.Enqueue(small,profile)).All(s=>s.State=="completed"),"stage graph survives reopening the database");

    string longBody=string.Join(" ",Enumerable.Range(0,18000).Select(i=>$"fragment-{i:D5}"));
    var large=await Document("long.txt",longBody);longBody=source.DocumentBodySnapshot(large)!;var chunks=SemanticMath.Chunks(longBody);
    using(var jobs=new SemanticJobStore(jobPath))
    {
        inputs.Clear();var first=await Processor(jobs).ProcessAsync(large,longBody,new(),Host(),default);
        Check(first is {State:SemanticDocumentState.Partial,Completed:30}&&!vectors.Current(large,profile),"initial document slice saves thirty chunks without searchable publication");
        Check(vectors.PendingVerified(large,profile,256,chunks,large.Title).Count==30,"all initial checkpoints carry exact input proofs");
        var stages=jobs.Stages(jobs.Enqueue(large,profile));
        Check(stages[0].State=="completed"&&stages[1].State=="pending"&&stages[1].Checkpoint==30&&stages[2].State=="pending","yield retains confirmed process progress and a pending publish dependency");
    }
    using(var jobs=new SemanticJobStore(jobPath))
    {
        inputs.Clear();var resumed=await Processor(jobs).ProcessAsync(large,longBody,new(Continuing:true),Host(),default);
        Check(resumed.State==SemanticDocumentState.Committed&&vectors.Current(large,profile),"restart resumes and publishes the complete long document");
        Check(inputs.Count==chunks.Count-30&&inputs[0]=="title: "+large.Title+" | text: "+chunks[30],"restart encodes only missing exact inputs in their original order");
        Check(vectors.Pending(large,profile,256).Count==0&&jobs.Stages(jobs.Enqueue(large,profile)).All(s=>s.State=="completed"),"full publication removes pending vectors and completes the graph");
    }

    var untrusted=await Document("proof.txt",new string('x',16000));var proofBody=source.DocumentBodySnapshot(untrusted)!;var proofChunks=SemanticMath.Chunks(proofBody);
    vectors.SavePending(untrusted,profile,0,[Unit()],256,["wrong chunk"],untrusted.Title);
    vectors.SavePending(untrusted,profile,1,[Unit()],256);
    vectors.SavePending(untrusted,profile,2,[Unit()],256,[proofChunks[2]],"wrong title");
    vectors.SavePending(untrusted,profile,3,[Unit()],256,[proofChunks[3]],untrusted.Title);
    using(var db=new SqliteConnection($"Data Source={vectorPath}"))
    {db.Open();using var c=db.CreateCommand();c.CommandText="UPDATE semantic_pending SET vector=zeroblob(1024) WHERE path=$p AND ordinal=3";c.Parameters.AddWithValue("$p",untrusted.Path);c.ExecuteNonQuery();}
    Check(vectors.PendingVerified(untrusted,profile,256,proofChunks,untrusted.Title).Count==0,"wrong text, proofless, wrong title and corrupt vector checkpoints are excluded");
    using(var jobs=new SemanticJobStore(jobPath))
    {
        inputs.Clear();var result=await Processor(jobs).ProcessAsync(untrusted,proofBody,new(),Host(),default);
        Check(result.State==SemanticDocumentState.Committed&&inputs.Contains("title: "+untrusted.Title+" | text: "+proofChunks[0]),"untrusted ordinal zero is recomputed before publication");
    }

    var interrupted=await Document("cancelled.txt",string.Join(" ",Enumerable.Range(0,6000).Select(i=>$"cancel-{i:D5}")));var interruptedBody=source.DocumentBodySnapshot(interrupted)!;
    using(var jobs=new SemanticJobStore(jobPath))
    using(var cancel=new CancellationTokenSource())
    {
        int turns=0;
        var host=Host(wait:async(ct,check)=>
        {
            check();if(++turns==2)
            {
                var wait=Stopwatch.StartNew();
                while(vectors.Pending(interrupted,profile,256).Count==0){check();if(wait.Elapsed>TimeSpan.FromSeconds(10))throw new TimeoutException("checkpoint");await Task.Delay(5);}
                cancel.Cancel();
            }
            ct.ThrowIfCancellationRequested();
        });
        await Reject<OperationCanceledException>(()=>Processor(jobs).ProcessAsync(interrupted,interruptedBody,new(),host,cancel.Token),"cancellation is observed after draining the in-flight checkpoint");
        Check(vectors.Pending(interrupted,profile,256).Count>0&&!vectors.Current(interrupted,profile),"cancellation preserves saved fragments without exposing a partial document");
        var stages=jobs.Stages(jobs.Enqueue(interrupted,profile));Check(stages[1].State=="pending"&&stages[2].State=="pending","cancelled execution releases stages for immediate retry");
        var resumed=await Processor(jobs).ProcessAsync(interrupted,interruptedBody,new(Continuing:true),Host(),default);
        Check(resumed.State==SemanticDocumentState.Committed,"cancelled lease is immediately resumable after asynchronous cleanup");
    }

    var edited=await Document("edited.txt","source before edit");var editedBody=source.DocumentBodySnapshot(edited)!;
    using(var jobs=new SemanticJobStore(jobPath))
    {
        var host=Host(encode:async(texts,ct)=>
        {
            File.WriteAllText(edited.Path,"new source which must invalidate an in-flight old embedding");await source.UpdatePathsAsync([edited.Path],[library],ct);
            return new(new(texts.Select(_=>Unit()).ToArray(),0,0,texts.Length));
        });
        var result=await Processor(jobs).ProcessAsync(edited,editedBody,new(),host,default);
        Check(result.State==SemanticDocumentState.Changed&&!vectors.Current(edited,profile),"editing a document during inference prevents stale publication");
    }
    using(var jobs=new SemanticJobStore(jobPath))
    {
        var changed=await Processor(jobs).ProcessAsync(edited,editedBody,new(),Host(),default);
        Check(changed.State==SemanticDocumentState.Changed,"an edit before input preparation is deferred without aborting the whole pass");
        var next=await Document("after-edit.txt","next healthy document");
        var result=await Processor(jobs).ProcessAsync(next,source.DocumentBodySnapshot(next),new(),Host(),default);
        Check(result.State==SemanticDocumentState.Committed,"a healthy document still publishes after a stale snapshot is deferred");
    }

    var failed=await Document("failure.txt","document for backend failure");
    using(var jobs=new SemanticJobStore(jobPath))
    {
        await Reject<IOException>(()=>Processor(jobs).ProcessAsync(failed,source.DocumentBodySnapshot(failed),new(),Host(encode:(_,_)=>throw new IOException("backend fixture failure")),default),"backend failure remains visible to the coordinator");
        Check(jobs.Claim(jobs.Enqueue(failed,profile)) is not null,"backend failure does not strand the durable lease");
    }
    Console.WriteLine($"{checks} document pipeline checks passed");
}
finally{SqliteConnection.ClearAllPools();Directory.Delete(folder,true);}
