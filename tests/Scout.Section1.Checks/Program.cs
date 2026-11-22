using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;
using Scout;
using Scout.Core;

if(args.Length!=3||args[0] is not ("--hardware" or "--power" or "--power-selftest" or "--relocation"))
    throw new ArgumentException("Usage: --hardware|--power|--power-selftest|--relocation <new absolute .evaluation directory> <CPU|NVIDIA|Integrada|Auto>");
var workspace=Environment.CurrentDirectory;
var output=Path.GetFullPath(args[1]);
if(!Path.IsPathFullyQualified(args[1])||!ContentAccessPolicy.IsWithin(output,Path.Combine(workspace,".evaluation"))||Directory.Exists(output))
    throw new ArgumentException("A new isolated .evaluation directory is required.");
Directory.CreateDirectory(output);ScoutSettings.ConfigureDataDirectory(output);
var options=new SemanticEngineOptions("LlamaCpp","Auto",args[2],Path.Combine(workspace,".evaluation/llama-b11671-vulkan/llama-server.exe"),Path.Combine(workspace,".evaluation/embeddinggemma-2-Q8_0.gguf"),"Economico");
var report=new Dictionary<string,object?>{{"schema",1},{"mode",args[0]},{"requested_device",args[2]},
    {"physical_power_validated",false},{"success",false},{"scope","Synthetic text and real pinned local model; isolated index, no personal documents, energy or global quality claim"}};
void Write(string name,object value)=>File.WriteAllText(Path.Combine(output,name),JsonSerializer.Serialize(value,new JsonSerializerOptions{WriteIndented=true}));
var watch=Stopwatch.StartNew();SemanticEngineSession? engine=null;int? pid=null;
using var deadline=new CancellationTokenSource(args[0]=="--power"?TimeSpan.FromMinutes(45):TimeSpan.FromMinutes(6));
var token=deadline.Token;
try
{
    engine=new(options,output);var info=await engine.Info(token);pid=engine.ProcessId;
    report["profile"]=info.Profile;report["device"]=engine.DeviceDescription;report["dimension"]=info.Dimension;
    report["startup_ms"]=watch.Elapsed.TotalMilliseconds;
    if(args[0]=="--relocation")
    {
        var oldRoot=Path.Combine(output,"before");var newRoot=Path.Combine(output,"after");Directory.CreateDirectory(oldRoot);Directory.CreateDirectory(newRoot);
        var oldPath=Path.Combine(oldRoot,"document.txt");var newPath=Path.Combine(newRoot,"document.txt");
        File.WriteAllText(oldPath,string.Concat(Enumerable.Repeat("La biblioteca conserva el significado del contenido cuando un archivo cambia de carpeta. ",80)));
        var index=new IndexStore(Path.Combine(output,"lexical.sqlite"));index.ConfigureAccess([oldRoot,newRoot]);await index.IndexMetadataAsync([oldRoot,newRoot],null,token);while(await index.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256,token)>0){}
        var original=index.Documents().Single();var chunks=SemanticMath.Chunks(index.DocumentBody(oldPath));
        var encoded=await engine.Embed(chunks.Select(c=>EmbeddingText.Document(original.Title,c)).ToArray(),"document",token);
        var semantic=new SemanticStore(engine.StorePath!);semantic.Put(original,info.Profile,chunks,encoded,info.Dimension);
        File.Move(oldPath,newPath);await index.UpdatePathsAsync([oldPath,newPath],[oldRoot,newRoot]);await index.IndexMetadataAsync([oldRoot,newRoot],null,token);while(await index.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256,token)>0){}
        var relocation=semantic.RelocateExactMoves(index,info.Profile,info.Dimension,token);
        if(relocation.MovedDocuments!=1||relocation.ReusedChunks!=chunks.Count)throw new InvalidDataException("Actual model vectors were not relocated");
        await semantic.ReconcileAsync(index,token:token);var moved=index.Documents().Single();
        if(!semantic.Current(moved,info.Profile))throw new InvalidDataException("Relocated document not current");
        var moveQuery=(await engine.Embed(["¿Qué ocurre cuando un archivo cambia de carpeta?"],"query",token))[0];
        var eligibility=index.CreateSemanticEligibility(token);var current=semantic.CurrentPaths(eligibility.Documents,info.Profile);
        var moveHits=semantic.Search(moveQuery,info.Profile,info.Dimension,newRoot,token,current,canAdmit:eligibility.CanAdmit);
        if(moveHits.Count!=1||moveHits[0].Hit.Path!=newPath)throw new InvalidDataException("New path not retrieved after actual move");
        report["original_document_inputs"]=chunks.Count;report["document_inputs_after_move"]=0;
        report["reused_chunks"]=relocation.ReusedChunks;report["query_inputs"]=1;report["search_hits"]=moveHits.Count;report["success"]=true;
        Console.WriteLine("PASS real pinned model: physical move, exact vector reuse without document inference, query at new root");
        return;
    }
    var doc=new IndexedDocument(Path.Combine(output,"fixture.txt"),"Sección uno",output,1,100,100);
    string[] texts=["La biblioteca local conserva el trabajo confirmado aunque se interrumpa la sesión.","La búsqueda recupera nombres y contenido sin depender de un servicio externo."];
    string[] inputs=texts.Select(t=>EmbeddingText.Document(doc.Title,t)).ToArray();
    var vectors=new SemanticStore(engine.StorePath!);var cache=new SemanticEmbeddingCache(engine.StorePath!);
    using var jobs=new SemanticJobStore(Path.Combine(output,"jobs.sqlite"));
    var sessionClock=jobs.StartSession();var key=jobs.Enqueue(doc,info.Profile);var lease=jobs.Claim(key)!;
    var first=(await engine.Embed([inputs[0]],"document",token))[0];
    jobs.Checkpoint(lease,1,()=>true,()=>{cache.Put(info.Profile,info.Dimension,[inputs[0]],[first],token);vectors.SavePending(doc,info.Profile,0,[first],info.Dimension);});
    report["initial_document_inputs"]=1;
    // Pause at a durable frontier, release model resources before a physical power event.
    engine.Dispose();engine=null;
    if(pid is int stopped){try{using var process=Process.GetProcessById(stopped);await process.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(15),token);}catch(ArgumentException){}}
    if(args[0]!="--hardware")
    {
        var resumed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate=new object();bool suspended=false;int sequence=0;
        PowerModeChangedEventHandler handler=(_,evt)=>
        {
            lock(gate)
            {
                try
                {
                    if(evt.Mode==PowerModes.Suspend){suspended=true;sessionClock.Transition(SemanticSessionMode.Suspended);}
                    else if(evt.Mode==PowerModes.Resume){sessionClock.Transition(SemanticSessionMode.Active);if(suspended)resumed.TrySetResult();}
                    Write($"event-{++sequence:D3}.json",new{mode=evt.Mode.ToString(),utc=DateTimeOffset.UtcNow,physical=args[0]=="--power"});
                }catch(Exception ex){resumed.TrySetException(ex);}
            }
        };
        if(args[0]=="--power")SystemEvents.PowerModeChanged+=handler;
        try
        {
            Write("ready.json",new{pid=Environment.ProcessId,utc=DateTimeOffset.UtcNow,checkpoint=1,model_released=true,
                instruction="Suspend or hibernate Windows manually, then wake it. This probe never changes machine power state."});
            Console.WriteLine("READY: checkpoint persisted, model released; "+output);
            if(args[0]=="--power-selftest")
            {handler(new object(),new PowerModeChangedEventArgs(PowerModes.Suspend));await Task.Delay(100,token);handler(new object(),new PowerModeChangedEventArgs(PowerModes.Resume));}
            await resumed.Task.WaitAsync(token);
            report["observed_suspend_resume_pair"]=true;
            report["physical_power_validated"]=args[0]=="--power";
        }
        finally{if(args[0]=="--power")SystemEvents.PowerModeChanged-=handler;}
    }
    if(vectors.PendingCount([doc],info.Profile,info.Dimension)!=1||!jobs.Report().Contains("1 fragmentos"))throw new InvalidDataException("Checkpoint lost before reopening model");
    jobs.Retry(lease);lease=jobs.Claim(key)??throw new InvalidDataException("Cannot reclaim work");
    engine=new(options,output);var reopenedInfo=await engine.Info(token);pid=engine.ProcessId;
    if(reopenedInfo.Profile!=info.Profile)throw new InvalidDataException("Profile changed on resume");
    var resolved=await SemanticBatchEncoder.EncodeAsync(cache,info.Profile,info.Dimension,inputs,(missing,ct)=>engine.Embed(missing,"document",ct),token);
    if(resolved.CacheHits!=1||resolved.EncodedInputs!=1)throw new InvalidDataException("Confirmed input was recomputed");
    jobs.Checkpoint(lease,2,()=>true,()=>vectors.Put(doc,info.Profile,texts,resolved.Vectors,info.Dimension),commit:true);
    var query=(await engine.Embed(["¿Cómo se conserva el trabajo de la biblioteca?"],"query",token))[0];
    var hits=vectors.Search(query,info.Profile,info.Dimension,null,token,new HashSet<string>(StringComparer.OrdinalIgnoreCase){doc.Path});
    if(hits.Count!=1||!vectors.Current(doc,info.Profile))throw new InvalidDataException("Reopened semantic query failed");
    sessionClock.Transition(SemanticSessionMode.Ended);
    report["continued_document_inputs"]=resolved.EncodedInputs;report["reused_confirmed_inputs"]=resolved.CacheHits;
    report["query_inputs"]=1;report["search_hits"]=hits.Count;report["session"]=sessionClock.Snapshot;
    report["reopened_device"]=engine.DeviceDescription;report["success"]=true;
    Console.WriteLine("PASS real model checkpoint, reopen, exact reuse, continuation and semantic retrieval: "+engine.DeviceDescription);
}
catch(Exception ex){report["error"]=ex.GetType().Name+": "+ex.Message;Console.Error.WriteLine(ex.Message);Environment.ExitCode=1;}
finally
{
    engine?.Dispose();report["elapsed_ms"]=watch.Elapsed.TotalMilliseconds;
    Write("result.json",report);
}
