using Scout.Core;
using Microsoft.Data.Sqlite;

int passed=0;
void Check(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("PASS "+name);passed++;}
// Catalog and file work reads its policy all day; only inference may start the GPU counters.
{
    var quiet=new ResourceGovernor();_=quiet.Policy;quiet.NotifyInput();_=quiet.Policy;
    await Task.Delay(700);
    Check(!GpuContention.Process.Sampling,"file and catalog policies never start the GPU counters");
    _=quiet.InferencePolicy;
    Check(GpuContention.KeepSampling(TimeSpan.FromSeconds(29))&&!GpuContention.KeepSampling(GpuContention.UnreadLimit),"GPU sampling stops half a minute after its last reader");
}
void Reject(Action action,string name){bool rejected=false;try{action();}catch(Exception e)when(e is InvalidDataException or ArgumentOutOfRangeException){rejected=true;}Check(rejected,name);}
var time=new FixtureTime();SemanticSessionSnapshot? last=null;int writes=0;
var clock=new SemanticSessionClock(s=>{last=s;writes++;},time);
time.Advance(5000);clock.Transition(SemanticSessionMode.Paused);
time.Advance(10000);clock.Transition(SemanticSessionMode.Waiting);
time.Advance(3000);clock.Transition(SemanticSessionMode.Suspended);
time.Advance(0,3600000);clock.Transition(SemanticSessionMode.Active);
time.Advance(4000);var snapshot=clock.Flush();
Check(snapshot.ActiveMs==9000,"awake active uses monotonic clock");
Check(snapshot.PausedMs==10000,"pause exclusive interval");Check(snapshot.QueueMs==3000,"queue wait exclusive interval");
Check(snapshot.SuspendedMs==3600000,"suspend counted even when monotonic excludes sleep");
Check(snapshot.CalendarMs==3622000,"wall calendar includes sleep");Check(snapshot.ClockAnomalies==0,"normal suspend not clock anomaly");
int previous=writes;clock.Transition(SemanticSessionMode.Active);Check(writes==previous,"same mode does not persist each wait poll");
time.Advance(5000,-120000);snapshot=clock.Flush();Check(snapshot.ActiveMs==14000&&snapshot.ClockAnomalies==1,"backward wall jump does not subtract active time");
Check(snapshot.CalendarMs==3622000,"calendar never becomes negative or shrinks");
time.Advance(60000);snapshot=clock.Flush();Check(snapshot.UnobservedMs==60000&&snapshot.ActiveMs==14000,"unsampled long gap not invented active work");
clock.ObserveBytes(body:100,batch:20,vectors:1024);clock.ObserveBytes(body:80);snapshot=clock.Flush();Check(snapshot.PeakBodyBytes==100&&snapshot.PeakVectorBytes==1024,"payload high-water metrics");
clock.Transition(SemanticSessionMode.Ended);time.Advance(2000);Check(clock.Flush().ActiveMs==14000,"ended session does not keep running");

var folder=Path.Combine(Path.GetTempPath(),"Scout-scheduling-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);var path=Path.Combine(folder,"jobs.sqlite");
try
{
    var sessionTime=new FixtureTime();string oldId;
    using(var jobs=new SemanticJobStore(path))
    {
        var running=jobs.StartSession(sessionTime);sessionTime.Advance(10000);var saved=running.Flush();oldId=saved.Id;
        Check(jobs.Sessions().Single().ActiveMs==10000,"active totals persist in SQLite");
    }
    sessionTime.Advance(0,3600000);
    using(var jobs=new SemanticJobStore(path))
    {
        var next=jobs.StartSession(sessionTime);var recovered=jobs.Sessions().Single(s=>s.Id==oldId);
        Check(recovered.State=="Interrupted"&&recovered.ActiveMs==10000,"restart seals prior session without claiming offline work");
        Check(recovered.UnobservedMs==3600000&&recovered.CalendarMs==3610000,"restart preserves calendar and unobserved interval");
        next.Transition(SemanticSessionMode.Paused);sessionTime.Advance(5000);next.Transition(SemanticSessionMode.Ended);
        Check(jobs.Sessions().Single(s=>s.Id!=oldId).PausedMs==5000,"pause durable at orderly close");
    }
}
finally{SqliteConnection.ClearAllPools();Directory.Delete(folder,true);}

var budget=new SemanticResourceBudget();var chunks=Enumerable.Repeat(new string('x',3000),8).ToArray();
Check(budget.BatchCount("title",chunks,0,8)==8,"default byte budget admits current eight chunks");
Check(new SemanticResourceBudget(8192).BatchCount("title",chunks,0,8)==1,"small byte budget reduces batch without truncation");
var boundaryChunks=Enumerable.Repeat(new string('x',1600),20).ToArray();
Check(budget.BatchCount("Informe anual.docx",boundaryChunks,0,SemanticResourceBudget.MaxBatchInputs)==16,
    "a free machine sends sixteen 1600-character chunks per request, matching the native GPU batch");
Check(SemanticResourceBudget.TextBatchSize(new ResourcePolicy(1,1,0,0,40,"Usuario activo"))==1
    &&SemanticResourceBudget.TextBatchSize(new ResourcePolicy(4,8,0,0,0,"Corriente y equipo libre"))==16,
    "text batches stay single while the user is active and use the full native batch when the machine is free");
// Keyboard and mouse input slow CPU and disk work, not GPU inference; a loaded GPU does.
var (activeWork,activeInference)=ResourceGovernor.Decide(pressure:false,active:true,battery:false,gpuStressed:false);
Check(activeWork.BatchSize==1&&activeWork.DelayMilliseconds>0
    &&SemanticResourceBudget.TextBatchSize(activeInference)==16&&activeInference.DelayMilliseconds==0,
    "while the user types on AC with a free GPU, inference keeps 16-input batches without pauses and file work still yields");
var (_,gpuBusy)=ResourceGovernor.Decide(pressure:false,active:true,battery:false,gpuStressed:true);
Check(SemanticResourceBudget.TextBatchSize(gpuBusy)==1&&gpuBusy.DelayMilliseconds>=150,"inference yields when another program loads the GPU");
Check(SemanticResourceBudget.TextBatchSize(ResourceGovernor.Decide(true,false,false,false).Inference)==1
    &&SemanticResourceBudget.TextBatchSize(ResourceGovernor.Decide(false,false,true,false).Inference)==1,
    "memory/CPU/budget pressure and battery still reduce inference to single batches");
Check(ResourceGovernor.Decide(false,false,false,false).Inference==ResourceGovernor.Decide(false,false,false,false).Work,
    "an idle machine on AC uses one policy for both kinds of work");
const string engine="luid_0x00000000_0x0000D1A2_phys_0_eng_0";
Check(GpuContention.ExternalEngineLoad([($"pid_100_{engine}_engtype_3D",40),($"pid_200_{engine}_engtype_3D",30),($"pid_300_{engine}_engtype_3D",95),
        ("pid_100_luid_0x00000000_0x0000D1A2_phys_0_eng_4_engtype_VideoDecode",90)],pid=>pid==300)==70,
    "GPU load sums other programs per engine, excludes Scout's own processes and ignores video decode");
Check(GpuContention.ExternalEngineLoad([("not a gpu instance",50)],_=>false)==0,"unparsable counter instances never read as GPU stress");
Reject(()=>new SemanticResourceBudget(8192).BatchCount(new string('t',5000),chunks,0,1),"oversized single input rejected intact");
budget.ValidateBatch(new[]{"title: t | text: abc"},256,out long bytes,out long vectors);
Check(bytes==40&&vectors==1024,"bytes measured from prepared UTF16 and float vectors");
Check(SemanticResourceBudget.TextBytes("😀")==4,"supplementary unicode counts UTF16 bytes");
Check(SemanticResourceBudget.CanPrefetch(1000000,250000),"read ahead admits conservative two body budget");
Check(!SemanticResourceBudget.CanPrefetch(1000000,250001),"code point length cannot undercount supplementary read ahead");
Reject(()=>SemanticResourceBudget.ValidateBody(new string('x',500001)),"overbudget body rejected without silent truncation");
Reject(()=>budget.ValidateBatch(new[]{"x"},768,out _,out _),"dimension unchanged by budget policy");
Reject(()=>new SemanticResourceBudget(100),"invalid configured budget rejected");
await ForegroundUseChecks.Run(Check);
await DurableSchedulerChecks.Run(Check);
ScaleClaimChecks.Run(Check);
DispatchChecks.Run(Check);
DispatchWindowChecks.Run(Check);
await InferenceLaneChecks.Run(Check);
await PlannerStatisticsChecks.Run(Check);
await GraphReuseChecks.Run(Check);
await RevisionRetirementChecks.Run(Check);
JobReportPlanChecks.Run(Check);
await ExtractionScanChecks.Run(Check);
AutomaticWorkChecks.Run(Check);
await OwnerChecks.Run(Check);
await PassChecks.Run(Check);
await CrossDomainChecks.Run(Check);
await CrossDomainContentionChecks.Run(Check);
await DerivedAdmissionChecks.Run(Check);
await EmbeddingCoalescerChecks.Run(Check);
await StreamingAccelerationChecks.Run(Check);
CompactionChecks.Run(Check);
CompactionLockChecks.Run(Check);
await SingleSourceTrackingChecks.RunAsync(Check);
Console.WriteLine($"{passed} checks passed");

sealed class FixtureTime:TimeProvider
{
    DateTimeOffset wall=DateTimeOffset.FromUnixTimeMilliseconds(100000000);long stamp;
    public override long TimestampFrequency=>1000;
    public override long GetTimestamp()=>stamp;
    public override DateTimeOffset GetUtcNow()=>wall;
    public void Advance(long milliseconds,long? wallMilliseconds=null){stamp+=milliseconds;wall+=TimeSpan.FromMilliseconds(wallMilliseconds??milliseconds);}
}
