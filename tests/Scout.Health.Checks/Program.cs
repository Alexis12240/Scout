using Scout.Core;
using Microsoft.Data.Sqlite;

int checks=0;void Check(bool value,string name){if(!value)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
var health=new CoordinatorHealthSupervisor();
ComponentHealthSnapshot Read(ScoutComponent kind)=>health.Snapshot.Components.Single(c=>c.Component==kind);
Check(health.Snapshot.Components.All(c=>c.State==ComponentHealthState.Unobserved)&&health.Snapshot.Active==0,"unused components remain unobserved without loading a model or starting work");
using(var old=health.Begin(ScoutComponent.SearchNames))
{
    using(var newer=health.Begin(ScoutComponent.SearchNames))newer.Fail(new IOException("private path and query"));
    old.Succeed();
    Check(Read(ScoutComponent.SearchNames) is {State:ComponentHealthState.Degraded,CurrentFailureClass:nameof(IOException),Active:0},"older success cannot clear a newer failure and diagnostics retain only the exception class");
}
using(var cancelled=health.Begin(ScoutComponent.SearchNames))cancelled.Cancel();
using(var deferred=health.Begin(ScoutComponent.SearchNames))deferred.Defer();
Check(Read(ScoutComponent.SearchNames) is {State:ComponentHealthState.Degraded,Cancelled:1,Deferred:1},"cancellation and a deferred revision do not certify component recovery");
using(var recovery=health.Begin(ScoutComponent.SearchNames)){recovery.Succeed();recovery.Fail(new IOException());}
Check(Read(ScoutComponent.SearchNames) is {State:ComponentHealthState.Healthy,Failed:1,Recovered:1,CurrentFailureClass:null},"later actual success clears current fault and settling a ticket twice cannot alter history");
using(var old=health.Begin(ScoutComponent.SearchNames))
{
    using(var newer=health.Begin(ScoutComponent.SearchNames))newer.Succeed();old.Fail(new IOException());
}
Check(Read(ScoutComponent.SearchNames) is {State:ComponentHealthState.Healthy,Failed:2},"late failure from an older operation cannot poison newer successful evidence");
using(health.Begin(ScoutComponent.SearchLexical)){}
Check(Read(ScoutComponent.SearchLexical).CurrentFailureClass=="UnsettledOperation","an abandoned health operation cannot silently appear successful");
var parallel=Enumerable.Range(0,100).Select(_=>health.Begin(ScoutComponent.PersistenceBody)).ToArray();
await Task.WhenAll(parallel.Select((op,i)=>Task.Run(()=>{if(i%2==0)op.Succeed();else op.Fail(new IOException());})));
Check(Read(ScoutComponent.PersistenceBody) is {Active:0,Succeeded:50,Failed:50,State:ComponentHealthState.Degraded},"concurrent outcomes retain counts and the latest operation fence independently of completion order");
string directory=Path.Combine(Path.GetTempPath(),"scout-health-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);
try
{
    await SearchChecks.Run(Check);
    await InferenceChecks.Run(Check);
    await PersistenceChecks.Run(directory,Check);
    DerivedPersistenceChecks.Run(directory,Check);
    await using var background=new BackgroundMaintenanceSupervisor();
    var combined=health.Capture(background.Snapshot);
    Check(combined.Faulted==health.Snapshot.Faulted&&combined.Maintenance.Domains.Count==6&&combined.Maintenance.Domains.Any(d=>d.Kind==BackgroundMaintenanceKind.NtfsRuntime)&&combined.Maintenance.Domains.Any(d=>d.Kind==BackgroundMaintenanceKind.MediaRelocation),"joint supervisor snapshot includes independent media relocation and coordinator health without polling storage");
    var (_,_,batterySpeechRows)=ScoutHealth.Evaluate(new HealthFacts(true,100,0,true,false,false,100,100,0,0,"CPU · en batería",false,true,"Whisper base",false,null,null,Array.Empty<(string,int)>(),Array.Empty<UiStall>()),"es-MX");
    var batterySpeechRow=batterySpeechRows.Single(r=>r.Area=="Transcripción de audio y vídeo");
    Check(batterySpeechRow.Level==HealthLevel.Ok&&batterySpeechRow.Action is null,"conservative battery speech without pending recommendation stays informative and never prompts downloading Whisper small");
    HealthRow Meaning(int pending,int? names)=>ScoutHealth.Evaluate(new HealthFacts(true,100,0,true,false,false,100,100,pending,0,"RTX",true,false,null,false,null,null,Array.Empty<(string,int)>(),Array.Empty<UiStall>(),names),"es-MX").Rows.Single(r=>r.Area=="Búsqueda por significado");
    Check(Meaning(0,1234) is {Level:HealthLevel.Working} left&&left.Text.Contains(1234.ToString("N0"))&&Meaning(0,0) is {Level:HealthLevel.Ok} all&&all.Text.Contains("nombres")&&Meaning(0,null) is {Level:HealthLevel.Ok} unknown&&!unknown.Text.Contains("nombres")&&Meaning(5,1234).Text.StartsWith("5 "),"the status says how many file names are left, and claims they are complete only when it counted them");
    Check(UiStallSampleFormatter.Format(42,Array.Empty<UiStallSample>()) is null,"empty UI stall samples produce null stack");
    string? formattedStall=UiStallSampleFormatter.Format(42,new[]
    {
        new UiStallSample(510,@"C:\Users\private-user\AppData\Local\Programs\Scout\e_sqlite3.dll",0x1A2B),
        new UiStallSample(1020,"/home/private-user/atidxx64.dll",0x40),
        new UiStallSample(1530,null,0xBEEF)
    });
    Check(formattedStall is not null&&formattedStall.Contains("os-tid=42")&&formattedStall.Contains("+510ms ip=e_sqlite3.dll+0x1A2B")&&formattedStall.Contains("+1020ms ip=atidxx64.dll+0x40")&&formattedStall.Contains("+1530ms ip=unmapped+0xBEEF")&&!formattedStall.Contains("private-user")&&!formattedStall.Contains("AppData"),"UI stall sample formatter strips directories and records bare module+offset");
    var manySamples=Enumerable.Range(0,20).Select(i=>new UiStallSample(500*(i+1),"ntdll.dll",(ulong)i)).ToArray();
    string? boundedStall=UiStallSampleFormatter.Format(7,manySamples);
    Check(boundedStall is not null&&boundedStall.Split('\n').Length==UiStallSampleFormatter.MaxSamples+1,"UI stall sample formatter caps samples to MaxSamples");
    Console.WriteLine($"{checks} health checks passed; inference and search sources are synthetic, persistence/FTS are real temporary SQLite.");
}
finally{SqliteConnection.ClearAllPools();Directory.Delete(directory,true);}
