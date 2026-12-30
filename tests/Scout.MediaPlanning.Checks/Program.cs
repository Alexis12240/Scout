using Scout.Core;
using Microsoft.Data.Sqlite;

int checks=0;
void Check(bool ok,string name){if(!ok)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
async Task Reject<T>(Task task,string name) where T:Exception
{try{await task.WaitAsync(TimeSpan.FromSeconds(30));throw new Exception("Expected "+typeof(T).Name+": "+name);}catch(T){Check(true,name);}}
string temporary=Path.Combine(Path.GetTempPath(),"Scout-media-planning-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temporary);
try
{
    using var fixture=await Fixture.Create(temporary,"catalog",130);
    var options=new MediaOptions{MaxPages=4,OcrLanguage="es"};
    var definition=new MediaPlanDefinition("text","media",options,10,false);
    options.OcrLanguage="fr";options.MaxPages=100;
    Check(definition.CopyOptions().OcrLanguage=="es"&&definition.CopyOptions().MaxPages==4,"planner captures mutable preferences before asynchronous preparation");
    var copy=definition.CopyOptions();copy.AsrLanguage="en";
    Check(definition.CopyOptions().AsrLanguage=="auto","runtime adapters cannot mutate the plan's captured options");
    Check(definition.WorkProfile(fixture.Pdf).EndsWith("pdf-pages-selective-ocr-v2:es")&&definition.WorkProfile(fixture.Audio).EndsWith("timeline-v2-trim-edges-100ms|asr-off"),"PDF and timeline keep their existing versioned work-profile identities");
    var firstPage=fixture.Store.MediaPlanningPage("",false);var secondPage=fixture.Store.MediaPlanningPage(firstPage[^1].Path,false);
    Check(firstPage.Count==128&&secondPage.Count==6,"multimedia candidates are keyset-paged without loading all document bodies");
    Check(fixture.Store.MediaPlanningPage("",true).Single().Path==fixture.Pdf.Path,"documents-only scope preserves PDF eligibility and excludes image/audio/video");
    fixture.Sidecar.Publish(State(fixture.Image,definition.Profile,"complete"),[new("image","image_visual",null,null,null,Vector())],()=>fixture.Store.IsMediaCurrent(fixture.Image));
    fixture.Sidecar.PublishPdfPage(State(fixture.Pdf,definition.Profile,"partial"),1,2,[new("pdf","pdf_visual",1,null,null,Vector())],()=>true,definition.PdfContract);
    fixture.Sidecar.PublishTimeline(State(fixture.Audio,definition.Profile,"partial"),0,30,60,[new("audio","audio_native",null,0,5,Vector())],()=>true,definition.TimelineContract);
    fixture.Sidecar.PublishTimeline(State(fixture.Video,definition.Profile,"partial"),0,60,60,[new("video","video_frame",null,0,0,Vector())],()=>true,definition.TimelineContract);
    Check(fixture.Sidecar.CurrentPaths([fixture.Image],definition.Profile,definition.PdfContract,definition.TimelineContract).SetEquals([fixture.Image.Path]),"current-state lookup returns only requested source metadata");
    string imageSource=DerivedWorkSession.Prepare(fixture.Store,fixture.Image,definition.WorkProfile(fixture.Image),graph:fixture.Graph);
    await using(var work=await DerivedWorkSession.BeginAsync(fixture.Store,fixture.Image,definition.WorkProfile(fixture.Image),default,graph:fixture.Graph))
        Check(work is not null,"fixture simulates sidecar commit before durable media receipt");
    string publishedKey=fixture.Jobs.Enqueue(fixture.Image,definition.Profile);var publishedLease=fixture.Jobs.Claim(publishedKey)!;
    fixture.Jobs.Retry(publishedLease,"publication confirmed before crash",TimeSpan.FromMinutes(30));
    var retryDoc=fixture.Store.MediaPlanningPage("",false).First(d=>d.Path.EndsWith("image-001.png"));
    string retry=fixture.Jobs.Enqueue(retryDoc,definition.Profile);var retryLease=fixture.Jobs.Claim(retry)!;
    fixture.Jobs.Retry(retryLease,"El lector multimedia terminó con error 6",TimeSpan.FromMinutes(30));
    var dispatcher=new DurableWorkDispatcher(fixture.Graph);dispatcher.Register("unrelated-text",WorkDispatchRoute.Text);
    var planner=fixture.Planner();int pages=0;
    var plan=await planner.PrepareAsync(definition,dispatcher,progress:new InlineProgress<MediaPlanProgress>(_=>pages++));
    Check(plan.Documents==133&&plan.Empty==1&&plan.Current==2&&plan.Scheduled==131&&pages==2,"core planner accounts current, pending, empty and multi-page media catalog");
    Check(dispatcher.RegisteredCount==132,"successful preparation atomically adds media routes while preserving text handlers");
    Check(fixture.Graph.Completed(imageSource+"/media")&&fixture.Graph.Completed(imageSource+"/publish"),"planner reconciles committed sidecar after a missing graph receipt");
    Check(fixture.Jobs.Stages(publishedKey).All(s=>s.State=="completed"),"production media planning repairs the job receipt as well as graph publication without inference");
    Check(fixture.Sidecar.State().Units==4,"planning never decodes media or rewrites persisted vectors");
    using(var db=new SqliteConnection("Data Source="+fixture.JobsPath))
    {
        db.Open();using var c=db.CreateCommand();c.CommandText="SELECT state FROM semantic_job WHERE path=$path";c.Parameters.AddWithValue("$path",fixture.Empty.Path);
        Check(c.ExecuteScalar() as string=="empty","zero-byte source is durably excluded without inference");
    }
    var rearmed=fixture.Jobs.Claim(retry);Check(rearmed is not null,"legacy image-dimension retry is rearmed by the core planner");fixture.Jobs.Retry(rearmed!);
    var selected=dispatcher.NextForDispatch(ResourceGovernor.Process.WorkBudget);
    Check(selected is {Route:WorkDispatchRoute.Media}&&selected.Work.Binding!.Profile==definition.WorkProfile(selected.Work.Binding.Document),"dispatcher reads a real media binding with the captured work profile");

    var docsDispatcher=new DurableWorkDispatcher(fixture.Graph);
    var documentPlan=await fixture.Planner().PrepareAsync(new("text","media",definition.CopyOptions(),0,true),docsDispatcher);
    Check(documentPlan.Documents==1&&documentPlan.Scheduled==1&&documentPlan.Empty==0,"documents-only planning preserves partially covered PDF as pending");
    Check(fixture.Sidecar.PdfProgress(fixture.Pdf,definition.Profile,definition.PdfContract)==new PdfTextProgress(1,2),"planning retains partial PDF checkpoint");

    using(var cancelled=new CancellationTokenSource())
    {
        var cancelledDispatcher=new DurableWorkDispatcher(fixture.Graph);cancelledDispatcher.Register("keep-text",WorkDispatchRoute.Text);
        await Reject<OperationCanceledException>(fixture.Planner().PrepareAsync(definition,cancelledDispatcher,cancelled.Token,
            new InlineProgress<MediaPlanProgress>(_=>cancelled.Cancel())),"cancellation after a catalog page aborts routing publication");
        Check(cancelledDispatcher.RegisteredCount==1&&fixture.Sidecar.State().Units==4,"cancelled plan preserves existing routes and materializations");
        var replay=new DurableWorkDispatcher(fixture.Graph);await planner.PrepareAsync(definition,replay);
        Check(replay.RegisteredCount==131,"durable graph plans replay idempotently after an interrupted preparation");
    }

    using var conflict=await Fixture.Create(temporary,"conflict",2);
    var conflictDefinition=new MediaPlanDefinition("text","conflict",new(),10,true);
    var conflictingDispatcher=new DurableWorkDispatcher(conflict.Graph);
    string conflictingSource=DurableWorkGraph.Source(conflict.Pdf,conflictDefinition.WorkProfile(conflict.Pdf));
    conflictingDispatcher.Register(conflictingSource,WorkDispatchRoute.Text);
    await Reject<InvalidOperationException>(conflict.Planner().PrepareAsync(conflictDefinition,conflictingDispatcher),"conflicting source route cannot enable a malformed media preparation");
    Check(conflictingDispatcher.RegisteredCount==1,"routing conflict leaves all prior registrations unchanged");
    // Test atomicity directly with a nonconflicting prefix before the conflict.
    try{conflictingDispatcher.RegisterBatch(["would-be-media",conflictingSource],WorkDispatchRoute.Media);throw new Exception("Expected conflict");}
    catch(InvalidOperationException){Check(conflictingDispatcher.RegisteredCount==1,"batch validation never leaks an executable prefix before a later conflict");}
    using(var cancelled=new CancellationTokenSource())
    {
        cancelled.Cancel();try{conflictingDispatcher.RegisterBatch(["cancelled"],WorkDispatchRoute.Media,cancelled.Token);throw new Exception("Expected cancellation");}
        catch(OperationCanceledException){Check(conflictingDispatcher.RegisteredCount==1,"cancelled route batch changes no registration");}
    }

    await OrderingChecks.Run(temporary,Check);
    await MoveChecks.Run(temporary,Check);
    await LegacyReviewChecks.Run(temporary,Check);
    await SupersededRevisionChecks.Run(temporary,Check);
    await AbsentPathChecks.Run(temporary,Check);

    // Videos with < 0.5 s remaining (e.g. 60.0s / 60.1s) settle cleanly to complete.
    using var nearEnd=await Fixture.Create(temporary,"near-end",1);
    var timelineProcessor=new MediaTimelineProcessor(nearEnd.Sidecar,nearEnd.Jobs,new TranscriptStore(Path.Combine(nearEnd.Root,"transcripts.sqlite")),nearEnd.Store.IsMediaCurrent,(_, _)=>Task.FromResult<ITimelineSpeechSession?>(null));
    var timelineOptions=new MediaOptions{AsrEnabled=false};
    string timelineKey=nearEnd.Jobs.Enqueue(nearEnd.Video,definition.Profile);
    var timelineLease=nearEnd.Jobs.Claim(timelineKey)!;
    var nearEndResult=await timelineProcessor.RunAsync(nearEnd.Video,definition.Profile,timelineOptions,timelineLease,new TimelineExecution
    {
        Read=(_, _)=>new AsyncPieceEnumerable([new TimelinePiece([1,2,3,4],InferenceMediaKind.Image,"video_frame",0,0)]),
        State=()=>new(60.0,60.1,"partial","60s"),
        Encode=(_, _)=>Task.FromResult(new TimelineEncodedVector(definition.Profile,Vector(),1)),
        Wait=(_, _)=>Task.CompletedTask,
        CheckBudget=_=>Task.CompletedTask
    },default);
    var nearEndProgress=nearEnd.Sidecar.TimelineProgress(nearEnd.Video,definition.Profile,MediaTimelineProcessor.Contract(timelineOptions));
    Check(nearEndResult.Complete&&Math.Abs(nearEndResult.Completed-60.1)<0.001&&Math.Abs(nearEndProgress.Completed-60.1)<0.001,"timeline processor treats < 0.5 s remaining (60.0/60.1) as complete");

    // ReconcilePublished settles already-published PDFs whose observe/verify stages never completed.
    using var unverified=await Fixture.Create(temporary,"reconcile-unverified-pdf",1);
    var pdfDef=new MediaPlanDefinition("text","reconcile-profile",new MediaOptions(),10,true);
    string pdfWorkProfile=pdfDef.WorkProfile(unverified.Pdf);
    string pdfSource=DerivedWorkSession.Prepare(unverified.Store,unverified.Pdf,pdfWorkProfile,graph:unverified.Graph);
    unverified.Sidecar.PublishPdfPage(State(unverified.Pdf,pdfDef.Profile,"complete"),1,1,[new("pdf","pdf_visual",1,null,null,Vector())],()=>true,pdfDef.PdfContract);
    Check(unverified.Graph.ActivitySummary(DateTimeOffset.UtcNow.AddHours(-1),[pdfWorkProfile]).Pending==1,"unverified ready PDF media source counts as pending before reconciliation");
    var unverifiedPlanner=new MediaWorkPlanner(unverified.Store,jobs:null,unverified.Sidecar,unverified.Graph,unverified.MediaPath);
    var unverifiedPlan=await unverifiedPlanner.PrepareAsync(pdfDef,new DurableWorkDispatcher(unverified.Graph));
    Check(unverifiedPlan.Current==1&&unverifiedPlan.Scheduled==0
        &&unverified.Graph.Completed(pdfSource+"/observe")
        &&unverified.Graph.Completed(pdfSource+"/verify")
        &&unverified.Graph.Completed(pdfSource+"/media")
        &&unverified.Graph.Completed(pdfSource+"/publish")
        &&unverified.Graph.ActivitySummary(DateTimeOffset.UtcNow.AddHours(-1),[pdfWorkProfile]).Pending==0,
        "MediaWorkPlanner reconciles already-published PDFs whose observe/verify/media/publish nodes were stranded in ready");

    Console.WriteLine($"{checks} media planning checks passed; no model/decoder execution or native filesystem acceptance is implied.");
}
finally{SqliteConnection.ClearAllPools();Directory.Delete(temporary,true);}

static float[] Vector(){var v=new float[256];v[0]=1;return v;}
static MediaDocumentState State(IndexedDocument doc,string profile,string coverage)=>new(doc.Path,doc.Title,doc.Root,doc.Stamp,doc.Bytes,profile,coverage,"fixture",doc.RevisionEpoch);
sealed class AsyncPieceEnumerable(TimelinePiece[] pieces):IAsyncEnumerable<TimelinePiece>
{
    public async IAsyncEnumerator<TimelinePiece> GetAsyncEnumerator(CancellationToken cancellationToken=default)
    {
        foreach(var piece in pieces){await Task.Yield();yield return piece;}
    }
}
sealed class InlineProgress<T>(Action<T> report):IProgress<T>{public void Report(T value)=>report(value);}
sealed class Fixture:IDisposable
{
    public IndexStore Store=null!;public SemanticJobStore Jobs=null!;public MultimodalStore Sidecar=null!;public DurableWorkGraph Graph=null!;
    public string Database="",JobsPath="",MediaPath="",Root="";public IndexedDocument Pdf=null!,Image=null!,Audio=null!,Video=null!,Empty=null!;
    public MediaWorkPlanner Planner()=>new(Store,Jobs,Sidecar,Graph,MediaPath);
    public static async Task<Fixture> Create(string parent,string name,int images)
    {
        var f=new Fixture{Root=Path.Combine(parent,name)};Directory.CreateDirectory(f.Root);
        var files=Enumerable.Range(0,images).Select(i=>Path.Combine(f.Root,$"image-{i:D3}.png")).ToList();
        files.AddRange(new[]{"sample.pdf","sample.mp3","sample.mp4","empty.png","other.txt","excluded.png"}.Select(n=>Path.Combine(f.Root,n)));
        foreach(string path in files)File.WriteAllBytes(path,Path.GetFileName(path)=="empty.png"?[]:new byte[16]);
        f.Database=Path.Combine(f.Root,"index.sqlite");f.JobsPath=Path.Combine(f.Root,"jobs.sqlite");f.MediaPath=Path.Combine(f.Root,"media.sqlite");
        f.Store=new(f.Database);f.Store.ConfigureAccess([f.Root]);await f.Store.UpdatePathsAsync(files,[f.Root]);
        f.Store.ConfigureAccess([f.Root],[Path.Combine(f.Root,"excluded.png")]);
        var docs=f.Store.MediaDocuments();f.Pdf=docs.Single(d=>d.Path.EndsWith("sample.pdf"));f.Audio=docs.Single(d=>d.Path.EndsWith("sample.mp3"));f.Video=docs.Single(d=>d.Path.EndsWith("sample.mp4"));
        f.Image=docs.Single(d=>d.Path.EndsWith("image-000.png"));f.Empty=docs.Single(d=>d.Path.EndsWith("empty.png"));
        f.Jobs=new(f.JobsPath);f.Sidecar=new(f.MediaPath);f.Graph=new(f.Store.WorkGraphPath);return f;
    }
    // The dispatcher writes down the last turn after it is given back: until it ends, the index is still open.
    public void Dispose(){Jobs.Dispose();CrossDomainDispatcher.ForGraph(Graph).DisposeAsync().AsTask().GetAwaiter().GetResult();}
}
