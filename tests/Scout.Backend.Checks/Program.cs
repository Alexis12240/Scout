using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Microsoft.Data.Sqlite;
using Scout.Core;
using Scout;

int checks=0;
void Check(bool ok,string label){if(!ok)throw new Exception(label);checks++;Console.WriteLine("PASS "+label);}
async Task Reject<T>(Func<Task> operation,string label) where T:Exception
{try{await operation();}catch(T){Check(true,label);return;}throw new Exception(label);}
TemporaryLeftoversChecks.Run(Check);
string folder=Path.Combine(Path.GetTempPath(),"scout-backend-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
try
{
    string fresh=Path.Combine(folder,"new-profile"),legacy=Path.Combine(folder,"legacy-profile");Directory.CreateDirectory(legacy);
    File.WriteAllText(Path.Combine(legacy,"settings.json"),"{\"Roots\":[]}");
    Check(ScoutSettings.Load(fresh).SemanticBackend=="LlamaCpp","new profiles select the native backend without downloading models");
    Check(ScoutSettings.Load(legacy).SemanticBackend=="Pytorch"&&File.ReadAllText(Path.Combine(legacy,"settings.json"))=="{\"Roots\":[]}","legacy backend identity is retained without rewriting preferences");
    var icons=new AsyncIconCache<string>(512);int iconLoads=0;
    for(int number=0;number<1700;number++)
        await icons.GetAsync("icon-"+number,()=>{iconLoads++;return Task.FromResult<string?>("loaded");});
    Check(iconLoads==1700&&icons.Count==512,"new icons still load after 1500 paths while the cache stays bounded");
    var pendingIcon=new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
    int sharedLoads=0;
    var firstIcon=icons.GetAsync("shared",()=>{Interlocked.Increment(ref sharedLoads);return pendingIcon.Task;});
    var sameIcon=icons.GetAsync("SHARED",()=>throw new Exception("duplicate loader"));pendingIcon.SetResult("icon");
    Check(ReferenceEquals(firstIcon,sameIcon)&&await firstIcon=="icon"&&sharedLoads==1,"concurrent case aliases share one icon request");
    Check(await icons.GetAsync("missing",()=>Task.FromResult<string?>(null)) is null&&await icons.GetAsync("missing",()=>Task.FromResult<string?>("recovered"))=="recovered","missing icons are retryable instead of permanently cached as null");
    await Reject<IOException>(async()=>await icons.GetAsync("faulted",()=>throw new IOException("fixture")),"icon faults are observable");
    Check(await icons.GetAsync("faulted",()=>Task.FromResult<string?>("recovered"))=="recovered","failed icon entries can recover");
    var eviction=new AsyncIconCache<string>(1);var oldLoad=new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
    var oldIcon=eviction.GetAsync("old",()=>oldLoad.Task);await eviction.GetAsync("other",()=>Task.FromResult<string?>("other"));
    var replacement=eviction.GetAsync("old",()=>Task.FromResult<string?>("replacement"));await replacement;
    oldLoad.SetException(new IOException("old fault"));await Reject<IOException>(async()=>await oldIcon,"an evicted request can finish after its replacement");
    Check(ReferenceEquals(replacement,eviction.GetAsync("old",()=>throw new Exception("replacement removed"))),"stale failed icon request cannot evict its newer replacement");
    MediaSearchChecks.Run(folder,Check);
    // This concurrency scenario explicitly needs two expensive background slots;
    // it must not depend on whether the test machine happens to run on battery.
    var policy=new ResourceGovernor(()=>new ResourcePolicy(2,8,32*1024*1024,8*1024*1024,0,"test AC fixture"));
    using var scheduler=new BackendOrchestrator(8,governor:policy);
    var active=await scheduler.AcquireAsync(BackendWorkKind.Text);
    var background=scheduler.AcquireAsync(BackendWorkKind.Media);
    var query=scheduler.AcquireAsync(BackendWorkKind.Query);
    using(var catalog=await scheduler.AcquireAsync(BackendWorkKind.Catalog))
    using(var discovery=await scheduler.AcquireAsync(BackendWorkKind.Discovery))
        Check(scheduler.Snapshot.Active==3&&!background.IsCompleted&&!query.IsCompleted,"catalog changes and discovery overlap; inference is exclusive");
    using var cancelled=new CancellationTokenSource();var abandoned=scheduler.AcquireAsync(BackendWorkKind.Query,cancelled.Token);cancelled.Cancel();
    await Reject<OperationCanceledException>(async()=>await abandoned,"queued cancellation removes admission without releasing active worker");
    active.Dispose();using(var first=await query.WaitAsync(TimeSpan.FromSeconds(2)))Check(!background.IsCompleted,"interactive query overtakes queued background inference");
    using(await background.WaitAsync(TimeSpan.FromSeconds(2))){}
    active.Dispose();Check(scheduler.Snapshot is {Active:0,Waiting:0,Cancelled:1},"idempotent release and no cancelled admission leak");
    var held=await scheduler.AcquireAsync(BackendWorkKind.Text);
    var maintained=scheduler.AcquireAsync(BackendWorkKind.Media);
    var queries=Enumerable.Range(0,5).Select(_=>scheduler.AcquireAsync(BackendWorkKind.Query)).ToArray();held.Dispose();
    for(int i=0;i<3;i++){using(await queries[i]){} }
    using(await maintained.WaitAsync(TimeSpan.FromSeconds(2)))Check(!queries[3].IsCompleted,"three-query burst cannot starve durable media work");
    for(int i=3;i<5;i++){using(await queries[i]){} }
    using var bounded=new BackendOrchestrator(1,governor:policy);using var blocker=await bounded.AcquireAsync(BackendWorkKind.Query);
    using var boundCancel=new CancellationTokenSource();var wait=bounded.AcquireAsync(BackendWorkKind.Text,boundCancel.Token);
    await Reject<InvalidOperationException>(async()=>await bounded.AcquireAsync(BackendWorkKind.Media),"admission is bounded");
    boundCancel.Cancel();await Reject<OperationCanceledException>(async()=>await wait,"bounded queue remains cancellable");

    var lifetime=new BackendActivityScope();var finishing=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);bool cleaned=false;
    var operation=lifetime.RunAsync(async()=>{try{await finishing.Task;}finally{await Task.Yield();cleaned=true;}});
    var drain=lifetime.DrainAsync();Check(lifetime.Active==1&&lifetime.Closing&&!drain.IsCompleted,"shutdown waits for admitted work without blocking the caller");
    bool late=false;await lifetime.RunAsync(()=>{late=true;return Task.CompletedTask;});
    Check(!late&&lifetime.Active==1,"shutdown prevents late host operations from opening stores or models");
    finishing.SetResult();await operation;await drain;
    Check(cleaned&&lifetime.Active==0&&ReferenceEquals(drain,lifetime.DrainAsync()),"shutdown drains asynchronous finally blocks and is idempotent");
    await Reject<OperationCanceledException>(async()=>await lifetime.RunAsync(()=>Task.FromResult(1)),"queued result-bearing requests are cancelled after shutdown starts");
    var failedLifetime=new BackendActivityScope();await Reject<IOException>(()=>failedLifetime.RunAsync(()=>throw new IOException("fixture")),"host failure remains observable while activity accounting completes");
    await failedLifetime.DrainAsync().WaitAsync(TimeSpan.FromSeconds(2));Check(failedLifetime.Active==0,"failed work cannot strand shutdown admission accounting");

    var sampler=new BoundedResourceSampler<int>();var sampleStarted=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);using var counterRelease=new ManualResetEventSlim();int counterReads=0;
    int SlowCounter(){Interlocked.Increment(ref counterReads);sampleStarted.TrySetResult();counterRelease.Wait(TimeSpan.FromSeconds(10));return 42;}
    var initialSample=sampler.SampleAsync(SlowCounter,TimeSpan.FromMilliseconds(100));await sampleStarted.Task;
    Check(!(await initialSample).Available,"slow resource counters respect the caller deadline");
    Check(!(await sampler.SampleAsync(SlowCounter,TimeSpan.FromMilliseconds(50))).Available&&counterReads==1,"counter timeouts do not accumulate blocked WMI workers");
    counterRelease.Set();var recoveredSample=await sampler.SampleAsync(()=>99,TimeSpan.FromSeconds(2));
    Check(recoveredSample.Available&&recoveredSample.Value==42,"late resource sample remains observable without starting a replacement");
    Check((await sampler.SampleAsync(()=>99,TimeSpan.FromSeconds(2))).Value==99,"a completed system counter allows a fresh bounded sample");

    var doc=new IndexedDocument(Path.Combine(folder,"source.txt"),"source",folder,1,12,12,2,3);
    string jobsPath=Path.Combine(folder,"jobs.sqlite");string jobKey;
    using(var jobs=new SemanticJobStore(jobsPath))
    {
        jobKey=jobs.Enqueue(doc,"same-profile");var contract=jobs.Contract(jobKey)!;
        Check(contract is {Version:1,Stage:"text",Dimension:256}&&contract.SourceRevision==SemanticJobStore.Revision(doc)&&contract.Parent.StartsWith("root:"),"durable source/transform/profile contract has a hierarchical parent");
        Check(jobs.Enqueue(doc,"same-profile")==jobKey,"contract persistence preserves legacy job identity");
        var lease=jobs.Claim(jobKey)!;jobs.Checkpoint(lease,4,()=>true,()=>{},commit:true);
    }
    using(var jobs=new SemanticJobStore(jobsPath))
        Check(jobs.Contract(jobKey)!.Profile=="same-profile"&&jobs.Claim(jobKey) is null&&jobs.Report().Contains("4 fragmentos"),"restart preserves committed work and its contract");

    var journalPath=Path.Combine(folder,"changes.sqlite");var cursor=new NtfsCursor("volume-fixture","A",100);
    await using(var journal=new ChangeJournal(journalPath))
    {
        await Reject<InvalidOperationException>(()=>journal.CommitNtfsAsync(null,cursor,[],[]),"USN baseline cannot skip history without a durable reconciliation gap");
        await journal.CommitNtfsAsync(null,cursor,[(folder,doc.Path)],[folder],"usn-baseline-or-gap");
        var snapshot=await journal.SnapshotAsync();Check(snapshot.Events.Count==1&&snapshot.Gaps.Count==1&&journal.ReadNtfsCursor(cursor.Volume)==cursor,"USN cursor, events and gap commit together");
        await Reject<InvalidOperationException>(()=>journal.CommitNtfsAsync(null,cursor with{NextUsn=200},[],[]),"stale USN poller is fenced");
        using(var db=new SqliteConnection($"Data Source={journalPath}"))
        {
            db.Open();using var c=db.CreateCommand();c.CommandText="CREATE TRIGGER reject_usn BEFORE UPDATE ON ntfs_cursor BEGIN SELECT RAISE(ABORT,'injected failure'); END";c.ExecuteNonQuery();
            await Reject<SqliteException>(()=>journal.CommitNtfsAsync(cursor,cursor with{NextUsn=200},[(folder,"failed.txt")],[]),"injected cursor failure rejects publication");
            Check(journal.ReadNtfsCursor(cursor.Volume)==cursor&&(await journal.SnapshotAsync()).Events.All(e=>e.Path!="failed.txt"),"cursor failure rolls back its events");
            c.CommandText="DROP TRIGGER reject_usn";c.ExecuteNonQuery();
        }
        // Hold the SQLite writer beyond DefaultTimeout to exercise retry, then release it.
        using(var lockedDb=new SqliteConnection($"Data Source={journalPath}"))
        {
            lockedDb.Open();using var tx=lockedDb.BeginTransaction();using var c=lockedDb.CreateCommand();c.Transaction=tx;c.CommandText="UPDATE change_clock SET generation=generation";c.ExecuteNonQuery();
            journal.TryRecord(folder,"after-lock.txt");var flush=journal.FlushAsync();await Task.Delay(1300);tx.Commit();await flush.WaitAsync(TimeSpan.FromSeconds(8));
        }
        Check((await journal.SnapshotAsync()).Events.Any(e=>e.Path=="after-lock.txt"),"transient SQLite lock does not permanently kill the writer");
    }
    await using(var journal=new ChangeJournal(journalPath))Check(journal.ReadNtfsCursor(cursor.Volume)==cursor,"USN durable position survives process-style reopen");

    await using(var journal=new ChangeJournal(Path.Combine(folder,"pump.sqlite")))
    {
        var source=new FixtureNtfs(folder);
        await journal.CommitNtfsAsync(null,new(source.Key,"000000000000000A",100),[],[folder]);
        // An unplaceable record holds the cursor for one poll before it becomes a gap.
        var pumpClock=new StepClock();var pump=new NtfsChangePump(_=>(source,"fixture"),pumpClock);
        async Task PollTwice(){await pump.PollAsync([folder],journal);pumpClock.Advance(TimeSpan.FromSeconds(6));await pump.PollAsync([folder],journal);pumpClock.Advance(TimeSpan.FromSeconds(6));}
        await PollTwice();
        var snapshot=await journal.SnapshotAsync();
        Check(snapshot.Events.Any(e=>e.Path==doc.Path)&&snapshot.Events.Any(e=>e.Path==Path.Combine(folder,"deleted.txt")),"USN pump scopes current and deleted filenames through parent identity");
        Check(snapshot.Gaps.Single().Reason=="usn-unresolved"&&snapshot.Events.All(e=>e.Path.StartsWith(folder))&&journal.ReadNtfsCursor(source.Key)!.NextUsn==200,"out-of-root changes and exact in-root file deletions add no reconciliation gap");
        await journal.ConfirmAsync(snapshot,[folder]);
        source.State=new(10,0,300,0);source.Extra=
        [
            new(80,81,201,0x200,0,"temp.tmp"),          // deleted file inside a deleted out-of-root folder
            new(81,71,202,0x200,FileAttributes.Directory,"cache"),
            new(90,5,203,0x1000,FileAttributes.Directory,"moved-folder"),
        ];
        await new NtfsChangePump(_=>(source,"fixture")).PollAsync([folder],journal);
        var churn=await journal.SnapshotAsync();
        Check(churn.Gaps.Single().Reason=="usn-namespace-change"&&churn.Events.Any(e=>e.Path==Path.Combine(folder,"moved-folder")),"deleted out-of-root trees are dismissed; in-root folder moves still reconcile");
        await journal.ConfirmAsync(churn,[folder]);
        source.State=new(10,0,400,0);source.Extra=[new(95,96,301,0x200,0,"orphan.tmp")];
        await PollTwice();
        Check((await journal.SnapshotAsync()).Gaps.Single().Reason=="usn-unresolved","an unplaceable deletion still requests reconciliation");
        await journal.ConfirmAsync(await journal.SnapshotAsync(),[folder]);source.Extra=null;
        source.State=new(11,0,300,0);
        await new NtfsChangePump(_=>(source,"fixture")).PollAsync([folder],journal);
        Check(journal.ReadNtfsCursor(source.Key) is {Journal:"000000000000000B",NextUsn:300}&&(await journal.SnapshotAsync()).Gaps.Single().Reason=="usn-baseline-or-gap","journal replacement is a durable baseline gap, never silent cursor reuse");
        source.State=new(11,0,400,0);source.FailRead=true;
        await new NtfsChangePump(_=>(source,"fixture")).PollAsync([folder],journal);
        Check(journal.ReadNtfsCursor(source.Key)!.NextUsn==300&&(await journal.SnapshotAsync()).Gaps.Single().Reason=="usn-read-gap","native read failure retains cursor and requests Win32 reconciliation");
    }

    if(args is ["--managed-only"])
        Console.WriteLine("SKIP Rust ABI decoder and live NTFS probe: explicitly selected --managed-only.");
    else
    {
    // Real Rust ABI decoder, synthetic NTFS kernel-layout buffers.
    byte[] name=Encoding.Unicode.GetBytes("archivo-ñ.txt");int length=(60+name.Length+7)&~7;
    byte[] page=new byte[8+length];BinaryPrimitives.WriteUInt64LittleEndian(page,200);
    var record=page.AsSpan(8);BinaryPrimitives.WriteUInt32LittleEndian(record,(uint)length);BinaryPrimitives.WriteUInt16LittleEndian(record[4..],2);
    BinaryPrimitives.WriteUInt64LittleEndian(record[8..],42);BinaryPrimitives.WriteUInt64LittleEndian(record[16..],5);BinaryPrimitives.WriteInt64LittleEndian(record[24..],99);
    BinaryPrimitives.WriteUInt16LittleEndian(record[56..],(ushort)name.Length);BinaryPrimitives.WriteUInt16LittleEndian(record[58..],60);name.CopyTo(record[60..]);
    var decoded=NtfsVolume.DecodePage(page);
    Check(decoded.Next==200&&decoded.Records.Single() is {File:42,Parent:5,Name:"archivo-ñ.txt"},"Rust parses a bounded UTF-16 NTFS V2 record");
    int rejected=0;for(int bytes=9;bytes<page.Length;bytes++)try{NtfsVolume.DecodePage(page[..bytes]);}catch(Win32Exception){rejected++;}
    Check(rejected==page.Length-9,"Rust rejects every truncated record boundary");
    page[12]=3;try{NtfsVolume.DecodePage(page);throw new Exception("unsupported record accepted");}catch(Win32Exception ex){Check(ex.NativeErrorCode==50,"unsupported USN version requests fallback instead of losing identifiers");}
    using(var volume=NtfsVolume.TryOpen(folder,out var reason))
    {
        Console.WriteLine("NTFS_PROBE "+reason);
        if(volume is not null)
        {
            var state=volume.Query();var nowPage=volume.Read(state.Next,state.Id);var mft=volume.Enumerate(0,long.MaxValue);
            Check(state.Next>=state.First&&nowPage.Next>=(ulong)state.Next&&(mft.End||mft.Records.Count>0),"live read-only USN and MFT calls succeed");
        }
        else Check(reason.Length>0,"unprivileged NTFS access reports an explicit Win32 fallback");
    }

    }

    var weak=new Hit("reference.txt","C:/weak.txt","","contraseña genérica","Archivo");
    var complete=new Hit("notes.txt","C:/notes.txt","","La contraseña registrada para ignis se consulta aquí","Archivo");
    var relevant=HybridSearch.Fuse("contraseña de ignis",[weak,complete],[weak],[new(weak,.7f)]);
    Check(relevant.First().Hit==complete,"verified multi-term lexical evidence beats weak cross-source agreement");
    var ownCode=complete with{Path="C:/project/source.cs",Title="source.cs"};
    Check(HybridSearch.Fuse("contraseña de ignis",[weak,ownCode],[weak],[new(weak,.7f)]).First().Hit==ownCode,"user code keeps the same evidence tier as documents");
    var render=new PdfRenderQueue();render.Request();Check(render.TryBegin(out long revision),"render begins once");
    int doubleAdmissions=0;Parallel.For(0,64,index=>{render.Request();if(render.TryBegin(out _))Interlocked.Increment(ref doubleAdmissions);});
    Check(doubleAdmissions==0&&render.Complete(revision)&&!render.IsCurrent(revision),"concurrent viewport updates preserve single renderer and invalidate stale results");
    Console.WriteLine($"{checks} backend integration checks passed"+(args is ["--managed-only"]?" (managed-only; native decoder and NTFS are excluded)":""));
}
finally{SqliteConnection.ClearAllPools();Directory.Delete(folder,true);}

sealed class FixtureNtfs(string root) : INtfsChangeSource
{
    public string Key=>"volume-pump";
    public NtfsJournalState State=new(10,0,200,0);
    public bool FailRead;
    public NtfsJournalState Query()=>State;
    public NtfsRecord[]? Extra;
    public NtfsPage Read(long start,ulong journal)=>FailRead?throw new Win32Exception(50):start<200?new(200,
    [new(42,5,101,1,0,"source.txt"),new(43,5,102,0x200,0,"deleted.txt"),new(70,71,103,0x1000,FileAttributes.Directory,"unrelated")]):new((ulong)State.Next,Extra??[]);
    public string? Resolve(ulong id)=>id switch{42=>Path.Combine(root,"source.txt"),5=>root,90=>Path.Combine(root,"moved-folder"),70=>Path.Combine(Path.GetPathRoot(root)!,"outside-scout-fixture","unrelated"),71=>Path.Combine(Path.GetPathRoot(root)!,"outside-scout-fixture"),_=>null};
    public void Dispose(){}
}

sealed class StepClock:TimeProvider
{
    long stamp=1000;readonly DateTimeOffset epoch=DateTimeOffset.UtcNow;
    public override long TimestampFrequency=>1000;public override long GetTimestamp()=>stamp;
    public override DateTimeOffset GetUtcNow()=>epoch.AddMilliseconds(stamp);
    public void Advance(TimeSpan elapsed)=>stamp+=(long)elapsed.TotalMilliseconds;
}
