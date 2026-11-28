using Scout.Core;
using Microsoft.Data.Sqlite;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;

int checks=0;
void Check(bool value,string name){if(!value)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
async Task Reject<T>(Func<Task> action,string name) where T:Exception
{try{await action();throw new Exception("Expected "+typeof(T).Name+": "+name);}catch(T){Check(true,name);}}
string root=Path.Combine(Path.GetTempPath(),"Scout-timeline-checks-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
try
{
    using var jobs=new SemanticJobStore(Path.Combine(root,"jobs.sqlite"));
    Fixture Create(string name,string profile="profile",Func<MediaOptions,CancellationToken,Task<ITimelineSpeechSession?>>? speech=null)
        =>new(root,name,profile,jobs,speech);
    var first=Create("continue");double firstStart=-1;
    var partial=await first.Run([Piece(0),Piece(25)],new(40,90,"partial","first"),start=>firstStart=start);
    Check(!partial.Complete&&partial.Completed==40&&firstStart==0,"first quantum publishes a bounded partial timeline");
    Check(first.Sidecar.TimelineProgress(first.Document,first.Profile,MediaTimelineProcessor.Processor+"|asr-off")==new MediaTimelineProgress(40,90),"timeline checkpoint is persisted in real SQLite");
    Check(first.Calls==2&&first.Sidecar.State().Units==2,"first quantum publishes exactly its encoded units");
    // Reopen stores/process-like processor; persisted coverage determines the next reader offset.
    var reopened=Create("continue");double resumedAt=-1;
    var finished=await reopened.Run([Piece(40),Piece(65)],new(90,90,"partial","sampled video"),start=>resumedAt=start);
    Check(resumedAt==40&&finished.Complete&&reopened.Sidecar.State().Units==4,"new processor resumes without replacing preceding timeline links");
    Check(reopened.Sidecar.IsCurrent(reopened.Document,reopened.Profile,timelineProcessor:MediaTimelineProcessor.Processor+"|asr-off"),"examined sampled video stays partial while its temporal work completes");
    int beforeComplete=reopened.Calls;
    await reopened.Run([],new(90,90,"partial","already"),_=>throw new Exception("decoder must not reopen"));
    using(var db=new SqliteConnection("Data Source="+Path.Combine(root,"jobs.sqlite")))
    {
        db.Open();using var c=db.CreateCommand();c.CommandText="SELECT state FROM semantic_job WHERE path=$path";c.Parameters.AddWithValue("$path",reopened.Document.Path);
        Check(reopened.Calls==beforeComplete&&c.ExecuteScalar() as string=="committed","complete timeline reconciles job receipt without decoding again");
    }

    var cached=Create("cache");await cached.Run([Piece(0)],new(30,60,"partial","first"));
    long cacheSavesAfterFirst=cached.Health.Snapshot.Components.Single(c=>c.Component==ScoutComponent.PersistenceMediaCache).Succeeded;
    var cacheResult=await cached.Run([Piece(30,bytes:Piece(0).Bytes)],new(60,60,"complete","second"));
    long cacheSavesAfterReused=cached.Health.Snapshot.Components.Single(c=>c.Component==ScoutComponent.PersistenceMediaCache).Succeeded;
    Check(cacheResult.Reused==1&&cached.Calls==1&&cached.Sidecar.State().Units==2,"identical payload reuses inference while retaining distinct time locators");
    Check(cacheSavesAfterFirst==1&&cacheSavesAfterReused==1,"reused timeline piece skips redundant sidecar.Cache checkpoint while completing timeline publication");
    var otherProfile=Create("cache",profile:"other");await otherProfile.Run([Piece(0)],new(30,60,"partial","other"));
    Check(otherProfile.Calls==1,"another immutable media profile cannot consume preceding vectors");

    var cancelled=Create("cancel");using(var cancel=new CancellationTokenSource())
    {
        cancelled.OnEncode=(_,_)=>{cancel.Cancel();return Task.FromResult(new TimelineEncodedVector(cancelled.Profile,Vector(),1));};
        await Reject<OperationCanceledException>(()=>cancelled.Run([Piece(0)],new(30,60,"partial","cancelled"),token:cancel.Token),"cancellation during inference does not publish a temporal checkpoint");
        Check(cancelled.Sidecar.TimelineProgress(cancelled.Document,cancelled.Profile)==new MediaTimelineProgress(0,0)&&cancelled.Sidecar.State().Units==0,"cancelled quantum leaves no published links or coverage");
    }
    cancelled.OnEncode=null;await cancelled.Run([Piece(0)],new(30,60,"partial","retry"));
    Check(cancelled.Sidecar.State().Units==1,"cancelled job can retry with its durable lease safely released");

    var stale=Create("stale");stale.OnEncode=(_,_)=>{stale.Current=false;return Task.FromResult(new TimelineEncodedVector(stale.Profile,Vector(),1));};
    await Reject<SemanticSourceChangedException>(()=>stale.Run([Piece(0)],new(30,60,"partial","stale")),"source revision change after inference prevents publication");
    Check(stale.Sidecar.State().Units==0&&stale.Sidecar.Cached(Key(Piece(0)),stale.Profile) is null,"stale source cannot seed the temporal vector cache");

    var mismatch=Create("profile-mismatch");mismatch.OnEncode=(_,_)=>Task.FromResult(new TimelineEncodedVector("different",Vector(),1));
    await Reject<InvalidDataException>(()=>mismatch.Run([Piece(0)],new(30,60,"partial","bad")),"model/profile mismatch is rejected before cache publication");
    Check(mismatch.Sidecar.Cached(Key(Piece(0)),mismatch.Profile) is null,"wrong-profile vector is absent from cache");
    foreach(var invalid in new[]{new float[256],new float[255],Enumerable.Repeat(float.NaN,256).ToArray()})
    {
        var bad=Create("bad-vector-"+checks);bad.OnEncode=(_,_)=>Task.FromResult(new TimelineEncodedVector(bad.Profile,invalid,1));
        await Reject<InvalidDataException>(()=>bad.Run([Piece(0)],new(30,60,"partial","bad")),"invalid vector shape/norm/finiteness rejected "+checks);
    }

    foreach(var piece in new[]{Piece(double.NaN),Piece(-1),Piece(60),Piece(0) with{End=61},Piece(0) with{Channel="pdf_text"},Piece(0) with{Bytes=[]}})
    {
        var bad=Create("bad-piece-"+checks);
        await Reject<InvalidDataException>(()=>bad.Run([piece],new(30,60,"partial","bad")),"decoder unit outside bounded temporal contract rejected "+checks);
        Check(bad.Calls==0,"invalid decoder output cannot invoke inference "+checks);
    }
    foreach(var state in new[]{new TimelineReadState(0,60,"partial","no progress"),new(61,90,"partial","too long"),new(30,double.NaN,"partial","invalid"),new(30,60,"complete","false complete")})
    {
        var bad=Create("bad-coverage-"+checks);
        await Reject<InvalidDataException>(()=>bad.Run([],state),"false or unbounded coverage cannot advance the checkpoint "+checks);
        Check(bad.Sidecar.State().Documents==0,"invalid coverage preserves absent materialization "+checks);
    }
    var duration=Create("changed-duration");await duration.Run([Piece(0)],new(30,60,"partial","first"));
    await Reject<InvalidDataException>(()=>duration.Run([Piece(30)],new(60,90,"partial","changed")),"same revision cannot change its recorded total duration");
    Check(duration.Sidecar.TimelineProgress(duration.Document,duration.Profile,MediaTimelineProcessor.Processor+"|asr-off")==new MediaTimelineProgress(30,60),"duration disagreement preserves previous checkpoint");

    int disposed=0,transcribed=0;bool capturedOptions=false;
    var options=new MediaOptions{AsrLanguage="es"};
    var speechFixture=Create("speech",speech:async(snapshot,ct)=>
    {
        await Task.Yield();capturedOptions=snapshot.AsrLanguage=="es";return new Speech(()=>disposed++,()=>transcribed++);
    });
    var speechTask=speechFixture.Run([Piece(0)],new(30,60,"partial","speech"),options:options);options.AsrLanguage="en";await speechTask;
    Check(capturedOptions&&disposed==1&&transcribed==1,"speech session owns a captured preference snapshot and drains after its quantum");
    Check(speechFixture.Transcripts.Contains(speechFixture.Document,"speech-test",0),"transcript window commits independently with source revision binding");
    // Fail after ASR commits but before timeline publication. A replay must consume
    // that idempotent transcript rather than transcribe the same window twice.
    var replay=Create("speech-replay",speech:(_,_)=>Task.FromResult<ITimelineSpeechSession?>(new Speech(()=>disposed++,()=>transcribed++)));
    using(var db=new SqliteConnection("Data Source="+Path.Combine(root,"speech-replay","media.sqlite")))
    {
        db.Open();using var command=db.CreateCommand();command.CommandText="INSERT INTO derived_source_proof(path,stamp,bytes,hash,epoch) VALUES($p,100,1000,$h,0)";
        command.Parameters.AddWithValue("$p",replay.Document.Path);command.Parameters.AddWithValue("$h",new string('A',64));command.ExecuteNonQuery();
    }
    replay.OnEncode=(_,_)=>throw new IOException("synthetic inference failure");
    await Reject<IOException>(()=>replay.Run([Piece(0)],new(30,60,"partial","failure")),"failed model call leaves transcript durable without claiming timeline coverage");
    using(var db=new SqliteConnection("Data Source="+Path.Combine(root,"speech-replay","transcripts.sqlite")))
    {
        db.Open();using var command=db.CreateCommand();command.CommandText="SELECT count(*) FROM derived_source_proof p JOIN transcript_window w ON w.path=p.path WHERE p.epoch=0";
        Check(Convert.ToInt64(command.ExecuteScalar())==1,"production ASR writes its prepared source proof with the transcript even if downstream inference fails");
    }
    int speechCalls=transcribed;replay.OnEncode=null;
    await replay.Run([Piece(0)],new(30,60,"partial","replay"));
    Check(transcribed==speechCalls&&disposed==3,"replay reuses its transcript and disposes speech sessions after success/failure");

    var silent=Create("silence");var silence=await silent.Run([],new(60,60,"complete","silence examined"));
    Check(silence.Complete&&silent.Calls==0&&silent.Sidecar.State().Units==0,"silent examined interval can complete without fabricating embeddings");
    Check(silent.Sidecar.IsCurrent(silent.Document,silent.Profile,timelineProcessor:MediaTimelineProcessor.Processor+"|asr-off"),"silent interval still records durable examined coverage");
    var incompleteSpeech=new MediaOptions{AsrEnabled=true,AllowExternalProcesses=true,
        Whisper=new(){Path=Path.Combine(root,"whisper.exe"),Sha256=new string('A',64),License="fixture",Build="fixture"}};
    Check(MediaTimelineProcessor.Contract(incompleteSpeech).EndsWith("|asr-off"),"incomplete speech artifacts cannot advertise an active ASR processor");
    incompleteSpeech.WhisperModel=new(){Path=Path.Combine(root,"speech.gguf"),Sha256=new string('B',64),License="fixture",Build="fixture"};
    // v2 transcripts suppress non-speech tokens and, with a VAD model, read only speech:
    // a deliberate new identity, so v1 windows are transcribed again.
    Check(MediaTimelineProcessor.Contract(incompleteSpeech)==MediaTimelineProcessor.Processor+"|whisper-window-v2|"+new string('A',64)+"|"+new string('B',64)+"|auto|sns|vad:none","valid speech configuration names its decoder, its non-speech suppression and its absent VAD");
    Check(WhisperWindowSession.DecoderArguments(incompleteSpeech).SequenceEqual(["-ng","-sns"]),"without a VAD model or GPU the decoder runs on CPU and still suppresses non-speech tokens");
    incompleteSpeech.WhisperVad=new(){Path=Path.Combine(root,"silero.bin"),Sha256=new string('C',64),License="fixture",Build="fixture"};incompleteSpeech.AsrDevice="Vulkan1";
    Check(MediaTimelineProcessor.Contract(incompleteSpeech).EndsWith("|sns|vad:"+new string('C',64))
        &&WhisperWindowSession.DecoderArguments(incompleteSpeech).SequenceEqual(["-dev","1","-sns","--vad","-vm",Path.Combine(root,"silero.bin")]),
        "a VAD model joins the transcript identity and the decoder; a GPU choice selects the device without changing the identity");
    incompleteSpeech.AsrDevice="";incompleteSpeech.WhisperVad=new();
    var unitLimit=Create("unit-limit");
    await Reject<InvalidDataException>(()=>unitLimit.Run(Enumerable.Repeat(Piece(0),257).ToArray(),new(30,60,"partial","overflow")),"unbounded decoder stream is stopped at the vector-count budget");
    Check(unitLimit.Calls==1&&unitLimit.ReadDisposed&&unitLimit.Sidecar.State().Units==0,"unit cap drains reader and retains exact cache without publishing excess links");
    var configuredLimit=Create("configured-limit");
    await Reject<InvalidDataException>(()=>configuredLimit.Run([Piece(5)],new(10,60,"partial","outside"),options:new(){MaxSeconds=5}),"captured shorter time budget is enforced before inference");

    var fence=Create("fence");fence.OnEncode=(_,_)=>
    {jobs.Yield(fence.LastLease!);return Task.FromResult(new TimelineEncodedVector(fence.Profile,Vector(),1));};
    await Reject<InvalidOperationException>(()=>fence.Run([Piece(0)],new(30,60,"partial","fenced")),"superseded semantic lease cannot checkpoint a vector");
    Check(fence.Sidecar.Cached(Key(Piece(0)),fence.Profile) is null&&fence.Sidecar.State().Units==0,"lost lease leaves cache and materialization unchanged");
    fence.OnEncode=null;await fence.Run([Piece(0)],new(30,60,"partial","retry"));
    Check(fence.Sidecar.State().Units==1,"fresh lease can recover the fenced timeline quantum");

    var paused=Create("pause");await paused.Run([Piece(0)],new(30,60,"partial","first"));
    paused.OnWait=()=>throw new CooperativeYield();
    await Reject<CooperativeYield>(()=>paused.Run([Piece(30)],new(60,60,"complete","paused")),"cooperative yield propagates to the shared dispatcher owner");
    Check(paused.Sidecar.TimelineProgress(paused.Document,paused.Profile,MediaTimelineProcessor.Processor+"|asr-off").Completed==30&&paused.ReadDisposed,"yield preserves confirmed timeline and disposes the active decoder enumerator");
    paused.OnWait=null;await paused.Run([Piece(30)],new(60,60,"complete","resumed"));
    Check(paused.Sidecar.State().Units==2,"resumption after yield retains old links exactly once");

    int epochTranscriptions=0;
    var epoch=Create("epoch",speech:(_,_)=>Task.FromResult<ITimelineSpeechSession?>(new Speech(()=>{},()=>epochTranscriptions++)));
    await epoch.Run([Piece(0)],new(30,60,"partial","old"));
    epoch.Document=epoch.Document with{RevisionEpoch=1};double epochStart=-1;
    await epoch.Run([Piece(0)],new(30,60,"partial","new"),start=>epochStart=start);
    Check(epochStart==0&&epochTranscriptions==2&&epoch.Sidecar.State().Units==1,"source epoch change rebuilds locators/transcript while resetting coverage");
    Check(epoch.Calls==1,"unchanged payload and media profile retain exact inference across source epochs");
    await IntegrationChecks.Run(root,jobs,Check);
    int legacySpeechCalls=0;var legacyTimeline=Create("legacy-complete-asr",speech:(_,_)=>Task.FromResult<ITimelineSpeechSession?>(new Speech(()=>{},()=>legacySpeechCalls++)));
    await legacyTimeline.Run([Piece(0)],new(10,10,"complete","fixture"));
    string legacyTranscriptDb=Path.Combine(Path.GetDirectoryName(legacyTimeline.Document.Path)!,"transcripts.sqlite");
    using(var db=new SqliteConnection("Data Source="+legacyTranscriptDb)){db.Open();using var c=db.CreateCommand();c.CommandText="UPDATE transcript_window SET validated_origin=0";c.ExecuteNonQuery();}
    double legacyStart=-1;var repairedTimeline=await legacyTimeline.Run([Piece(0)],new(10,10,"complete","fixture"),start=>legacyStart=start);
    Check(repairedTimeline.Complete&&legacyStart==0&&legacySpeechCalls==2&&legacyTimeline.Calls==1,"production timeline processor re-transcribes unknown legacy origin while reusing its published raw vector");
    Check(legacyTimeline.Transcripts.Contains(legacyTimeline.Document,"speech-test",0),"production ASR repair validates the freshly transcribed window instead of skipping its legacy duplicate");
    await legacyTimeline.Run([],new(10,10,"complete","already"),_=>throw new Exception("legacy recheck must finish once"));
    Check(legacySpeechCalls==2,"completed legacy ASR recheck does not transcribe again on the next pass");
    Console.WriteLine($"{checks} timeline checks passed; decoder/model adapters are synthetic, Windows acceptance remains excluded.");
}
finally{SqliteConnection.ClearAllPools();Directory.Delete(root,true);}

static float[] Vector(){var value=new float[256];value[0]=1;return value;}
static string Key(TimelinePiece piece)=>Convert.ToHexString(SHA256.HashData(piece.Bytes));
static TimelinePiece Piece(double start,byte[]? bytes=null)=>new(bytes??BitConverter.GetBytes(start),InferenceMediaKind.Audio,"audio_native",start,start+5);

sealed class Fixture
{
    readonly SemanticJobStore jobs;readonly MediaTimelineProcessor processor;
    public IndexedDocument Document {get;set;}public string Profile {get;}
    public CoordinatorHealthSupervisor Health {get;}=new();
    public MultimodalStore Sidecar {get;}public TranscriptStore Transcripts {get;}
    public int Calls;public bool Current=true;
    public bool ReadDisposed;public Action? OnWait;public SemanticJobLease? LastLease;
    public Func<TimelinePiece,CancellationToken,Task<TimelineEncodedVector>>? OnEncode;
    public Fixture(string root,string name,string profile,SemanticJobStore jobs,Func<MediaOptions,CancellationToken,Task<ITimelineSpeechSession?>>? speech)
    {
        this.jobs=jobs;Profile=profile;
        string folder=Path.Combine(root,name);Directory.CreateDirectory(folder);
        Document=new(Path.Combine(folder,"fixture.mp4"),"fixture",folder,100,1000);
        Sidecar=new(Path.Combine(folder,"media.sqlite"),Health);Transcripts=new(Path.Combine(folder,"transcripts.sqlite"),Health);
        processor=new(Sidecar,jobs,Transcripts,_=>Current,speech);
    }
    public async Task<TimelineResult> Run(TimelinePiece[] pieces,TimelineReadState state,Action<double>? started=null,CancellationToken token=default,MediaOptions? options=null)
    {
        // A caller owns the lease and its retry policy, just as the production
        // DerivedWorkSession/SemanticJobSession and shared dispatcher do.
        var lease=jobs.Claim(jobs.Enqueue(Document,Profile,rebuildMissing:true))??throw new Exception("No fixture lease");
        LastLease=lease;ReadDisposed=false;
        async IAsyncEnumerable<TimelinePiece> Read(double first,[EnumeratorCancellation]CancellationToken ct)
        {try{started?.Invoke(first);foreach(var piece in pieces){ct.ThrowIfCancellationRequested();await Task.Yield();yield return piece;}}finally{ReadDisposed=true;}}
        try{return await processor.RunAsync(Document,Profile,options??new(),lease,new()
        {
            Read=Read,State=()=>state,Wait=(_,check)=>{OnWait?.Invoke();check();return Task.CompletedTask;},CheckBudget=ct=>{ct.ThrowIfCancellationRequested();return Task.CompletedTask;},
            Encode=(piece,ct)=>
            {
                Calls++;if(OnEncode is not null)return OnEncode(piece,ct);
                var vector=new float[256];vector[0]=1;return Task.FromResult(new TimelineEncodedVector(Profile,vector,1));
            }
        },token);}
        finally{jobs.Retry(lease);}
    }
}
sealed class Speech(Action disposed,Action transcribed):ITimelineSpeechSession
{
    public string Profile=>"speech-test";
    public Task<MediaText> TranscribeAsync(byte[] wave,double start,double duration,CancellationToken token)
    {transcribed();return Task.FromResult(new MediaText("hola",[new("audio_asr",0,4,StartSeconds:start,EndSeconds:start+duration)]));}
    public ValueTask DisposeAsync(){disposed();return ValueTask.CompletedTask;}
}
sealed class CooperativeYield:Exception;
