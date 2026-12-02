using Scout.Core;
using Microsoft.Data.Sqlite;

if(args.Contains("--benchmark")||args.Contains("--benchmark-legacy")){await ScalingBenchmark.Run(args.Contains("--benchmark-legacy"));return;}

int checks=0;
void Check(bool value,string name){if(!value)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
string root=Path.Combine(Path.GetTempPath(),"Scout-text-plan-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
try
{
    string library=Path.Combine(root,"library"),excluded=Path.Combine(library,"excluded");Directory.CreateDirectory(excluded);
    var paths=Enumerable.Range(0,129).Select(i=>Path.Combine(library,$"document-{i:D3}.txt")).ToArray();
    foreach(string path in paths)File.WriteAllText(path,"scout unique-content "+Path.GetFileNameWithoutExtension(path));
    string code=Path.Combine(library,"source.cs"),secret=Path.Combine(excluded,"secret.txt");File.WriteAllText(code,"public class C { public int Value = 1; }");File.WriteAllText(secret,"private contents");
    var store=new IndexStore(Path.Combine(root,"catalog.sqlite"));store.ConfigureAccess([library],[excluded]);await store.IndexMetadataAsync([library],null,default);while(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
    Check(store.SearchNames("document-128").Any(h=>h.Path==paths[^1])&&store.SearchContent("unique-content").Count>0,"own catalog names and FTS work in a Core-only process without Windows Search or a model");
    var first=store.TextPlanningPage("",true);var second=store.TextPlanningPage(first[^1].Path,true);
    Check(first.Count==128&&second.Count==1,"text candidates are keyset-paged rather than retaining every document body");
    Check(store.TextPlanningPage(first[^1].Path,false).Count==2&&store.TextPlanningPage("",true).All(d=>d.Path!=secret),"documents-only scope and catalog access apply before exposing planning candidates");
    Check(SemanticScopePolicy.Contains(code,false)&&!SemanticScopePolicy.Contains(code,true)&&SemanticScopePolicy.Contains("example.PDF",true)&&SemanticScopePolicy.Contains("deck.pptx",true)&&SemanticScopePolicy.Contains("sheet.XLSX",true),"shared scope policy preserves all-content and documents-only behavior including .pptx and .xlsx");
    var vectors=new SemanticStore(Path.Combine(root,"vectors.sqlite"));var cache=new SemanticEmbeddingCache(Path.Combine(root,"vectors.sqlite"));
    using var jobs=new SemanticJobStore(Path.Combine(root,"jobs.sqlite"));var graph=new DurableWorkGraph(store.WorkGraphPath);
    float[] Vector(){var v=new float[256];v[0]=1;return v;}
    var published=first[0];vectors.Put(published,"profile",[store.DocumentBodySnapshot(published)!],[Vector()],256);
    var definition=new TextPlanDefinition("profile",256,true,new(BoundedQuantum:true),new());
    var planner=new TextWorkPlanner(store,vectors,jobs,cache,graph);var dispatcher=new DurableWorkDispatcher(graph);int pages=0;
    var plan=await planner.PrepareAsync(definition,dispatcher,progress:new ProgressInline<TextPlanningProgress>(_=>pages++));
    Check(plan.Documents==129&&plan.Current==1&&plan.Pending==128&&plan.Unavailable==0&&pages==2,"Core planner reconciles published text and prepares all remaining metadata pages");
    Check(dispatcher.RegisteredCount==128&&plan.Fragments==128,"route publication and fragment estimates describe pending work only");
    Check(vectors.State().Documents==1,"planning performs no inference or speculative vector publication");
    var scoped=new DurableWorkDispatcher(graph);var all=await planner.PrepareAsync(definition with{DocumentsOnly=false},scoped);
    Check(all.Documents==130&&all.Pending==129,"all-content planning preserves code eligibility as well as documents");
    using(var cancel=new CancellationTokenSource())
    {
        var cancelledRoutes=new DurableWorkDispatcher(graph);bool stopped=false;
        try{await planner.PrepareAsync(definition,cancelledRoutes,cancel.Token,new ProgressInline<TextPlanningProgress>(_=>cancel.Cancel()));}catch(OperationCanceledException){stopped=true;}
        Check(stopped&&cancelledRoutes.RegisteredCount==0,"cancellation after a prepared page leaves durable checkpoints but no partially published text routes");
        Check(CrossDomainDispatcher.SnapshotFor(graph.DatabasePath) is {Active:0,Waiting:0},"cancelled planning drains its actual ordering turns before returning");
    }
    var retryRoutes=new DurableWorkDispatcher(graph);Check((await planner.PrepareAsync(definition,retryRoutes)).Pending==128,"cancelled preparation can replay under the same immutable profiles");
    var processor=new SemanticDocumentProcessor(store,vectors,jobs,cache,"profile",256);
    string conflict=processor.PreparePlan(first[1],store.DocumentBodySnapshot(first[1]),definition.Options,definition.Budget,graph);
    var conflicting=new DurableWorkDispatcher(graph);conflicting.Register(conflict,WorkDispatchRoute.Media);bool rejected=false;
    try{await planner.PrepareAsync(definition,conflicting);}catch(InvalidOperationException){rejected=true;}
    Check(rejected&&conflicting.RegisteredCount==1,"conflicting handler registration cannot expose a prefix of newly prepared text routes");
    int encoded=0,observed=0;var executor=new TextUnitExecutor(store,processor,graph);
    SemanticDocumentHost Host()=>new()
    {
        Wait=(_,check)=>{check();return Task.CompletedTask;},CheckBudget=_=>Task.CompletedTask,Budget=new(),ObserveBatch=_=>{},ObserveBody=_=>observed++,
        Encode=async(texts,ct)=>new(await SemanticBatchEncoder.EncodeAsync(cache,"profile",256,texts,(missing,_)=>{encoded+=missing.Length;return Task.FromResult(missing.Select(_=>Vector()).ToArray());},ct))
    };
    var wake=new AutomaticWorkPolicy();var run=await new WorkPassCoordinator(graph,retryRoutes,wake).RunAsync(new(2,TimeSpan.FromSeconds(30)),new()
    {
        Wait=_=>Task.CompletedTask,Execute=async(selected,continuing,ct)=>(await executor.RunAsync(selected,continuing,definition.Options,Host(),ct)).Outcome
    });
    Check(run.Selections==2&&run.Finished==2&&vectors.State().Documents==3&&observed==2,"real Core planner selector text executor and processor publish without any App source links");
    Check(encoded==2&&wake.Requested,"bounded Core pass encodes only its admitted documents and schedules the remaining plan");
    var failedRoutes=new DurableWorkDispatcher(graph);var failedDoc=first.First(d=>!vectors.Current(d,"profile"));string failedSource=processor.PreparePlan(failedDoc,store.DocumentBodySnapshot(failedDoc),definition.Options,definition.Budget,graph);failedRoutes.Register(failedSource,WorkDispatchRoute.Text);
    var broken=new SemanticDocumentHost{Wait=(_,check)=>{check();return Task.CompletedTask;},CheckBudget=_=>Task.CompletedTask,Budget=new(),ObserveBatch=_=>{},Encode=(_,_)=>throw new TimeoutException("fixture")};
    var failure=await executor.RunAsync(failedRoutes.NextForDispatch(ResourceGovernor.Process.WorkBudget)!,false,definition.Options,broken,default);
    Check(failure.Outcome.State==WorkUnitState.Failed&&failure.Failure is TimeoutException,"Core execution isolates a model timeout while preserving the queued source");
    var gate=new IndexActivitySnapshot(false,false,false,0,false,TimeSpan.FromSeconds(1));
    Check(gate.CanExecute&&!((gate with{Querying=true}).CanExecute)&&!(gate with{Debouncing=true}).CanExecute&&!(gate with{SinceInput=TimeSpan.FromMilliseconds(349)}).CanExecute,"Core activity policy protects queries debounce and the typing grace");
    Check(!await IndexActivityGate.WaitAsync(()=>gate with{Paused=true},default,yieldOnPause:true),"cooperative pause yields through the Core gate without a model or UI thread");
    Check((gate with{Suspended=true}).Mode==SemanticSessionMode.Suspended&&(gate with{Paused=true}).Mode==SemanticSessionMode.Paused,"Core owns exclusive pause and suspend activity modes");
    using(var stop=new CancellationTokenSource())
    {var waiting=IndexActivityGate.WaitAsync(()=>gate with{Querying=true},stop.Token);stop.Cancel();bool cancelled=false;try{await waiting;}catch(OperationCanceledException){cancelled=true;}Check(cancelled,"activity wait remains cancellable while a foreground query is active");}
    await ReconciliationChecks.Run(root,Check);
    LauncherChecks.Run(Check);
    await using(var resourceSession=new SemanticResourceSession(jobs))
    {resourceSession.ObserveBody("😀");resourceSession.Transition(SemanticSessionMode.Paused);}
    Check(jobs.Sessions().Any(s=>s.State=="Ended"&&s.PeakBodyBytes==4),"Core resource session persists payload metrics and drains to Ended before the queue closes");

    using(var db=new SqliteConnection("Data Source="+Path.Combine(root,"vectors.sqlite")))
    {
        db.Open();using var c=db.CreateCommand();
        c.CommandText="SELECT count(*) FROM sqlite_master WHERE type='index' AND name='semantic_search_changes_revision'";
        Check(Convert.ToInt64(c.ExecuteScalar())==1,"semantic_search_changes(revision) index exists");
    }

    string codeRoot=Path.Combine(root,"code-move"),codeA=Path.Combine(codeRoot,"a"),codeB=Path.Combine(codeRoot,"b");
    Directory.CreateDirectory(codeA);Directory.CreateDirectory(codeB);
    string codeOld=Path.Combine(codeA,"Sample.cs"),codeNew=Path.Combine(codeB,"SampleRenamed.cs");
    string partialOld=Path.Combine(codeA,"Partial.cs"),partialNew=Path.Combine(codeB,"PartialRenamed.cs");
    string codeBody=string.Join("\n",Enumerable.Range(0,40).Select(i=>$"public class Type{i} {{ public int Value{i} => {i}; }}"));
    File.WriteAllText(codeOld,codeBody);File.WriteAllText(partialOld,codeBody);
    var codeIndex=new IndexStore(Path.Combine(root,"code-index.sqlite"));codeIndex.ConfigureAccess([codeA,codeB]);
    await codeIndex.IndexMetadataAsync([codeA,codeB],null,default);while(await codeIndex.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
    var codeVectors=new SemanticStore(Path.Combine(root,"code-vectors.sqlite"));
    const string codeProfile="profile|ipc-b11671-v1";
    var codeChunks=CodeEvidence.Chunks(codeBody);
    var oldDocs=codeIndex.Documents().ToDictionary(d=>d.Path,StringComparer.OrdinalIgnoreCase);
    codeVectors.Put(oldDocs[codeOld],codeProfile,codeChunks,codeChunks.Select(_=>Vector()).ToArray(),256);
    codeVectors.SavePending(oldDocs[partialOld],codeProfile,0,[Vector()],256,codeChunks.Take(1).ToArray(),oldDocs[partialOld].Title);
    File.Move(codeOld,codeNew);File.Move(partialOld,partialNew);
    await codeIndex.UpdatePathsAsync([codeOld,codeNew,partialOld,partialNew],[codeA,codeB]);
    await codeIndex.IndexMetadataAsync([codeA,codeB],null,default);while(await codeIndex.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
    var codeRelocation=codeVectors.RelocateExactMoves(codeIndex,codeProfile,256);
    Check(codeRelocation.MovedDocuments==2&&codeRelocation.ReusedChunks==codeChunks.Count+1&&codeRelocation.PendingDocuments==1,
        "code files under |ipc-b11671-v1 relocate both committed and pending CodeEvidence.Chunks without re-inference");
    await IncrementalPlanningChecks.Run(root,Check);
    Console.WriteLine($"{checks} Core text planning checks passed; no WPF model Windows Search or native NTFS acceptance.");
}
finally{SqliteConnection.ClearAllPools();Directory.Delete(root,true);}
sealed class ProgressInline<T>(Action<T> report):IProgress<T>{public void Report(T value)=>report(value);}
