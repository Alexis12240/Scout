using Scout.Core;

var evidence=Path.Combine(Environment.CurrentDirectory,".evaluation","batch-checks-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(evidence);
var database=Path.Combine(evidence,"semantic.sqlite");var store=new SemanticStore(database);var cache=new SemanticEmbeddingCache(database);
int checks=0,encoded=0;string[]? sent=null;var token=CancellationToken.None;
void Check(bool ok,string message){if(!ok)throw new Exception(message);checks++;Console.WriteLine("PASS "+message);}
float[] Vector(int lane){var v=new float[256];v[lane]=1;return v;}
Task<float[][]> Encode(string[] inputs,CancellationToken ct){ct.ThrowIfCancellationRequested();encoded+=inputs.Length;sent=inputs;return Task.FromResult(inputs.Select(input=>Vector(input.Contains("alpha")?0:1)).ToArray());}
string A="title: identical.txt | text: alpha",B="title: identical.txt | text: beta";
cache.Put("profile",256,new[]{A},new[]{Vector(0)},token);
var batch=await SemanticBatchEncoder.EncodeAsync(cache,"profile",256,new[]{A,B,B},Encode,token);
Check(batch.CacheHits==1&&batch.DuplicateHits==1&&batch.EncodedInputs==1&&encoded==1&&sent!.SequenceEqual(new[]{B}),"Only the unique missing input reaches the encoder");
Check(batch.Vectors.Length==3&&batch.Vectors[0][0]==1&&batch.Vectors[1][1]==1&&batch.Vectors[2][1]==1,"Cached and duplicate outputs preserve their original positions");
await SemanticBatchPipeline.RunAsync(async pipeline=>
{
    await pipeline.QueueSaveAsync(ct=>Task.Run(()=>{cache.Put("profile",256,new[]{A,B,B},batch.Vectors,ct);},ct),token);
});
var reopened=new SemanticEmbeddingCache(database);
var next=await SemanticBatchEncoder.EncodeAsync(reopened,"profile",256,new[]{B,A},Encode,token);
Check(next.EncodedInputs==0&&next.CacheHits==2&&encoded==1,"Reopening reuses persisted inputs without running the model");
var profileChanged=await SemanticBatchEncoder.EncodeAsync(reopened,"different-profile",256,new[]{A},Encode,token);
Check(profileChanged.EncodedInputs==1&&encoded==2,"A different profile recomputes its input");
var titleChanged=await SemanticBatchEncoder.EncodeAsync(reopened,"profile",256,new[]{A.Replace("identical.txt","renamed.txt")},Encode,token);
Check(titleChanged.EncodedInputs==1&&encoded==3,"A changed title does not reuse a title-free body");
var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var doc=new IndexedDocument(Path.Combine(evidence,"doc.txt"),"identical.txt",evidence,1,4);bool current=true;
await SemanticBatchPipeline.RunAsync(async pipeline=>
{
    await pipeline.QueueSaveAsync(async ct=>{ready.SetResult();await release.Task;ct.ThrowIfCancellationRequested();if(current)store.SavePending(doc,"profile",0,new[]{Vector(0)},256);},token);
    await ready.Task;current=false;release.SetResult();await pipeline.FlushAsync();
});
Check(store.State().Pending==0,"A snapshot invalidated before checkpointing publishes no pending rows");
var cancellation=new CancellationTokenSource();var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var finish=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
try
{
    await SemanticBatchPipeline.RunAsync(async pipeline=>
    {
        await pipeline.QueueSaveAsync(async ct=>{entered.SetResult();await finish.Task;ct.ThrowIfCancellationRequested();store.SavePending(doc,"profile",0,new[]{Vector(0)},256);},cancellation.Token);
        await entered.Task;cancellation.Cancel();finish.SetResult();
    });
    throw new Exception("Cancellation was not observed");
}
catch(OperationCanceledException){Check(store.State().Pending==0,"Cancellation drains the checkpoint and prevents a new write");}
await SemanticBatchPipeline.RunAsync(async pipeline=>
{
    await pipeline.QueueSaveAsync(ct=>Task.Run(()=>{ct.ThrowIfCancellationRequested();store.SavePending(doc,"profile",0,new[]{Vector(0)},256);},ct),token);
});
Check(store.PendingCount([doc],"profile",256)==1,"A subsequent session can persist and resume after cancellation");
await SemanticBatchPipeline.RunAsync(async pipeline=>
{
    await pipeline.QueueSaveAsync(ct=>Task.Run(()=>{ct.ThrowIfCancellationRequested();store.SavePending(doc,"profile",1,new[]{Vector(1)},256);},ct),token);
    await pipeline.FlushAsync();store.Put(doc,"profile",new[]{"alpha","beta"},new[]{Vector(0),Vector(1)},256);
});
Check(store.State()==(1,2L,0L),"Atomic document completion happens after pending saves and clears checkpoints");
bool rejected=false;
try{await SemanticBatchEncoder.EncodeAsync(reopened,"uncached",256,new[]{A},(_,_)=>Task.FromResult(new[]{new float[256]}),token);}catch(InvalidOperationException){rejected=true;}
Check(rejected&&reopened.Find("uncached",256,new[]{A},token).Count==0,"An invalid model response is rejected before any cache publication");
string splitSurrogate="title: emoji.txt | text: alpha\ud800";
var malformed=await SemanticBatchEncoder.EncodeAsync(reopened,"profile",256,new[]{splitSurrogate},Encode,token);
reopened.Put("profile",256,new[]{splitSurrogate},malformed.Vectors,token);
Check(malformed.EncodedInputs==1&&reopened.Find("profile",256,new[]{splitSurrogate},token).Count==0,"A split UTF16 surrogate bypasses caching without blocking inference");

async Task WaitFor(Func<bool> condition)
{
    var limit=DateTime.UtcNow.AddSeconds(5);
    while(!condition()){if(DateTime.UtcNow>limit)throw new TimeoutException("Single-flight barrier timed out");await Task.Delay(5);}
}
async Task Canceled(Task task){try{await task;throw new Exception("Expected cancellation");}catch(OperationCanceledException){}}

// Same database through distinct cache wrappers, overlapping batches, exact order.
var sharedEntered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var sharedRelease=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
int sharedEncoded=0;var observedBatches=new List<string[]>();
async Task<float[][]> SharedEncode(string[] values,CancellationToken ct)
{
    Interlocked.Add(ref sharedEncoded,values.Length);lock(observedBatches)observedBatches.Add(values);
    sharedEntered.TrySetResult();await sharedRelease.Task.WaitAsync(ct);
    return values.Select(v=>Vector(v=="shared-a"?2:3)).ToArray();
}
var ownerCts=new CancellationTokenSource();
var first=SemanticBatchEncoder.EncodeAsync(cache,"shared",256,new[]{"shared-a","shared-b"},SharedEncode,ownerCts.Token);
await sharedEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
var second=SemanticBatchEncoder.EncodeAsync(reopened,"shared",256,new[]{"shared-b","shared-a","shared-a"},SharedEncode,token);
await WaitFor(()=>SemanticBatchEncoder.InFlightConsumers==4);
ownerCts.Cancel();await Canceled(first);
Check(sharedEncoded==2&&observedBatches.Count==1&&observedBatches[0].SequenceEqual(new[]{"shared-a","shared-b"}),"Concurrent consumers share one ordered backend batch across cache wrappers");
sharedRelease.SetResult();var joined=await second;
Check(joined.EncodedInputs==0&&joined.DuplicateHits==3&&joined.Vectors[0][3]==1&&joined.Vectors[1][2]==1,"Canceling owner preserves joined consumer and output order");
joined.Vectors[1][2]=9;
Check(joined.Vectors[2][2]==1,"Shared output vectors are independent copies");
await WaitFor(()=>SemanticBatchEncoder.InFlightConsumers==0);

// Last departure cancels the backend; a later request can retry cleanly.
var allEntered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var allStopped=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
async Task<float[][]> UntilCanceled(string[] values,CancellationToken ct)
{
    allEntered.SetResult();try{await Task.Delay(Timeout.Infinite,ct);}finally{allStopped.SetResult();}
    return values.Select(_=>Vector(4)).ToArray();
}
var allCts=new CancellationTokenSource();
var abandoned=SemanticBatchEncoder.EncodeAsync(cache,"abandoned",256,new[]{"same"},UntilCanceled,allCts.Token);
await allEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));allCts.Cancel();await Canceled(abandoned);
await allStopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
var retry=await SemanticBatchEncoder.EncodeAsync(cache,"abandoned",256,new[]{"same"},Encode,token);
Check(retry.EncodedInputs==1,"Last canceled consumer stops cooperative backend and later request retries");

var errorEntered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var errorRelease=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
int errorCalls=0;
async Task<float[][]> Fail(string[] values,CancellationToken ct)
{Interlocked.Increment(ref errorCalls);errorEntered.SetResult();await errorRelease.Task;throw new InvalidDataException("synthetic backend error");}
var failingA=SemanticBatchEncoder.EncodeAsync(cache,"failure",256,new[]{"same"},Fail,token);
await errorEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
var failingB=SemanticBatchEncoder.EncodeAsync(reopened,"failure",256,new[]{"same"},Fail,token);
await WaitFor(()=>SemanticBatchEncoder.InFlightConsumers==2);errorRelease.SetResult();
int errors=0;foreach(var failing in new[]{failingA,failingB})try{await failing;}catch(InvalidDataException){errors++;}
Check(errors==2&&errorCalls==1,"Backend failure reaches every concurrent consumer exactly once");
var errorRetry=await SemanticBatchEncoder.EncodeAsync(cache,"failure",256,new[]{"same"},Encode,token);
Check(errorRetry.EncodedInputs==1,"Backend failure releases the exact-input claim for retry");

// Different profile, dimension, scope and ordinal text are independent, while
// all backends remain blocked so accidental joining is detected deterministically.
var isolationRelease=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);int isolated=0;
async Task<float[][]> RunIsolation(int dim,string[] values,CancellationToken ct)
{Interlocked.Add(ref isolated,values.Length);await isolationRelease.Task.WaitAsync(ct);return values.Select(_=>Enumerable.Repeat(1f,dim).ToArray()).ToArray();}
var otherCache=new SemanticEmbeddingCache(Path.Combine(evidence,"other.sqlite"));
Task<SemanticBatchEncoding> Isolated(SemanticEmbeddingCache scope,string profile,int dim,string input)=>SemanticBatchEncoder.EncodeAsync(scope,profile,dim,new[]{input},(values,ct)=>RunIsolation(dim,values,ct),token);
var independent=new[]{Isolated(cache,"isolation",256,"same"),Isolated(cache,"other-profile",256,"same"),Isolated(cache,"isolation",2,"same"),Isolated(otherCache,"isolation",256,"same"),Isolated(cache,"isolation",256,"Same")};
await WaitFor(()=>Volatile.Read(ref isolated)==5);isolationRelease.SetResult();await Task.WhenAll(independent);
Check(independent.All(t=>t.Result.EncodedInputs==1),"Concurrent differing profile, dimension, library scope and exact text never share work");
Check(cache.Find("shared",256,new[]{"shared-a"},token).Count==0,"Single-flight does not add a second cache/checkpoint writer");

var contract=new EmbeddingContractDescriptor("synthetic-model","revision-1",new string('a',64),"tokenizer-1",
    "title: {title} | text: {text}","task: search result | query: {query}","text","mean",256,"l2-after-truncate",
    "fp32","reject-over-budget-4096",new string('b',64));
var contractId=contract.ProfileId;
Check(contractId==(contract with {}).ProfileId&&contractId.StartsWith("scout.embedding.v1:"),"Versioned contract identity is deterministic for identical explicit fields");
EmbeddingContractDescriptor[] changedContracts=[
    contract with {Model="other"},contract with {Revision="revision-2"},contract with {WeightsSha256=new string('c',64)},
    contract with {TokenizerProcessor="other"},contract with {DocumentTemplate="other"},contract with {QueryTemplate="other"},
    contract with {Modality="image"},contract with {Pooling="last"},contract with {Dimension=768},contract with {Normalization="none"},
    contract with {NumericPolicy="q8"},contract with {TokenCoverage="reject-over-budget-8192"},contract with {RuntimeSha256=new string('d',64)},
    contract with {VectorEncoding="float16-little-endian"}];
Check(changedContracts.All(c=>c.ProfileId!=contractId)&&changedContracts.Select(c=>c.ProfileId).Distinct().Count()==changedContracts.Length,"Every model, processor, prompt, modality, dimension, numerical, coverage and runtime field isolates its profile");
bool incomplete=false;try{_= (contract with {TokenizerProcessor=""}).ProfileId;}catch(ArgumentException){incomplete=true;}
Check(incomplete,"Incomplete legacy metadata is rejected rather than assigned invented compatibility");
bool malformedHash=false;try{_= (contract with {WeightsSha256="not-a-sha"}).ProfileId;}catch(ArgumentException){malformedHash=true;}
Check(malformedHash,"Future contracts require explicit SHA-256 weights and runtime identities");
var contentContract=ContentEmbeddingExperiment.Profile(contract);
Check(contentContract.ProfileId!=contractId&&ContentEmbeddingExperiment.Prepare("body")=="title: document | text: body","Inactive content-only experiment uses a distinct versioned input contract");
var experimentVector=await SemanticBatchEncoder.EncodeAsync(cache,contentContract.ProfileId,256,new[]{ContentEmbeddingExperiment.Prepare("body")},Encode,token);
Check(experimentVector.EncodedInputs==1&&cache.Find(contentContract.ProfileId,256,new[]{ContentEmbeddingExperiment.Prepare("body")},token).Count==0,"Opt-in synthetic content contract does not activate persistence or backfill");

var departingStarted=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var departingStopped=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
async Task<float[][]> Departing(string[] values,CancellationToken ct)
{
    departingStarted.SetResult();try{await Task.Delay(Timeout.Infinite,ct);}finally{departingStopped.SetResult();}
    return values.Select(_=>Vector(7)).ToArray();
}
using var departA=new CancellationTokenSource();using var departB=new CancellationTokenSource();
var departFirst=SemanticBatchEncoder.EncodeAsync(cache,"departing",256,new[]{"same"},Departing,departA.Token);
await departingStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
var departSecond=SemanticBatchEncoder.EncodeAsync(cache,"departing",256,new[]{"same"},Departing,departB.Token);
await WaitFor(()=>SemanticBatchEncoder.InFlightConsumers==2);
departB.Cancel();await Canceled(departSecond);
Check(!departingStopped.Task.IsCompleted,"Canceling a joined consumer keeps the original backend running");
departA.Cancel();await Canceled(departFirst);await departingStopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
Check(SemanticBatchEncoder.InFlightConsumers==0,"Both canceled consumers release all in-flight state and stop cooperative work");
var isolatedBatch=await SemanticBatchEncoder.EncodeAsync(cache,"mutation-profile",256,new[]{B,B},Encode,token);
isolatedBatch.Vectors[0][1]=42f;
Check(isolatedBatch.Vectors[1][1]==1f,"Duplicate positions in a single EncodeAsync batch receive independent vector copies");
var batch32Inputs=Enumerable.Range(0,32).Select(i=>i%2==0?$"title: Batch32 | text: alpha-{i}":$"title: Batch32 | text: beta-{i}").ToArray();
batch32Inputs[5]=batch32Inputs[1];
var batch32=await SemanticBatchEncoder.EncodeAsync(cache,"batch32-profile",256,batch32Inputs,Encode,token);
Check(batch32.Vectors.Length==32&&batch32.EncodedInputs==31&&batch32.DuplicateHits==1&&batch32.Vectors[5][1]==1f&&batch32.Vectors[0][0]==1f,"SemanticBatchEncoder supports 32-item batches while preserving duplicates and order");
bool rejectedOver32=false;
try{await SemanticBatchEncoder.EncodeAsync(cache,"batch32-profile",256,Enumerable.Range(0,33).Select(i=>$"text-{i}").ToArray(),Encode,token);}catch(ArgumentException){rejectedOver32=true;}
Check(rejectedOver32,"SemanticBatchEncoder rejects batches exceeding MaximumBatchSize (32)");
Console.WriteLine($"FINAL TOTAL: {checks} batch/cache/checkpoint/contract checks passed.");
