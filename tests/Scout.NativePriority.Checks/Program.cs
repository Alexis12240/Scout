using Scout.Core;
using Microsoft.Data.Sqlite;
using System.Reflection;

int checks=0;void Check(bool value,string name){if(!value)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
string directory=Path.Combine(Path.GetTempPath(),"Scout-native-first-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);
try
{
    if(!args.Contains("--catalog-only"))
    {
        await RuntimeChecks.Run(Check);
        PreparationReceiptChecks.Run(directory,Check);
    }
    string root=Path.Combine(directory,"library");Directory.CreateDirectory(root);string file=Path.Combine(root,"sample.txt");File.WriteAllText(file,"original body");
    var clock=new Clock();var policy=new CatalogRefreshPolicy(clock);var clean=new ChangeSnapshot(0,[],[]);
    CatalogScanEvidence[] evidence=[new(root,"scan-1","complete",0)];
    NtfsRootHealth[] Native()=>[new(root,true,clock.GetUtcNow(),"continuous")];
    Check(policy.Decide([root],Native(),clean,evidence).Reconcile,"new session establishes catalog coverage before trusting native continuity");
    var persisted=evidence.Select(e=>e with{ObservedAt=clock.GetUtcNow().AddMinutes(-1)}).ToArray();
    for(int restart=0;restart<3;restart++)
        Check(new CatalogRefreshPolicy(clock).Decide([root],Native(),clean,persisted) is {Reconcile:false,NativePreferred:true},"restart reuses recent persisted catalogue only with continuous USN: "+restart);
    Check(new CatalogRefreshPolicy(clock).Decide([root],[],clean,persisted).Reconcile,"restart without continuous USN still reconciles offline changes");
    // A saved USN cursor can replay the offline window once the NTFS service answers, which
    // it often does a few seconds after the session starts. Wait for it before sweeping.
    var starting=new CatalogRefreshPolicy(clock);
    Check(starting.Decide([root],[],clean,persisted,resumableNative:true) is {Reconcile:false,Reason:"native-starting"},
        "restart with a saved USN cursor waits for the NTFS service instead of sweeping every root at once");
    Check(starting.Decide([root],[],gap0(),persisted,resumableNative:true).Reconcile,"a recorded gap is still reconciled during the startup grace");
    Check(starting.Decide([root],[],clean,[new(root,"scan-0","incomplete",1)],resumableNative:true).Reconcile,"an incomplete catalogue is still reconciled during the startup grace");
    clock.Advance(CatalogRefreshPolicy.NativeStartupGrace);
    Check(starting.Decide([root],[],clean,persisted,resumableNative:true) is {Reconcile:true,Reason:"win32-fallback"},
        "after the startup grace an unavailable NTFS service falls back to the Win32 reconciliation");
    ChangeSnapshot gap0()=>new(1,[],[new(root,"usn-gap",1)]);
    Check(new CatalogRefreshPolicy(clock).Decide([root],Native(),clean,evidence.Select(e=>e with{ObservedAt=clock.GetUtcNow().AddHours(-25)}).ToArray()).Reconcile,"persisted baseline older than a day still schedules coverage audit");
    policy.Started();policy.Finished(true);clock.Advance(TimeSpan.FromMinutes(6));
    Check(policy.Decide([root],Native(),clean,evidence) is {Reconcile:false,NativePreferred:true},"fresh continuous NTFS avoids the old five-minute full sweep");
    Check(policy.Decide([root],[],clean,evidence) is {Reconcile:true,NativePreferred:false},"missing native source keeps periodic Win32 fallback");
    Check(policy.Decide([root],[new(root,true,clock.GetUtcNow().AddSeconds(-21),"old")],clean,evidence).Reconcile,"stale native observation cannot suppress fallback reconciliation");
    var gap=new ChangeSnapshot(1,[],[new(root,"usn-gap",1)]);
    Check(policy.Decide([root],Native(),gap,evidence) is {Reconcile:true,NativePreferred:false},"journal gap overrides native preference");
    Check(policy.Decide([root],Native(),clean,[new(root,"scan-2","incomplete",1)]).Reconcile,"incomplete baseline cannot become native-only by an optimistic status");
    Check(policy.Decide([root],Native(),clean,evidence,true).Reconcile,"explicit extraction or access-policy changes request reconciliation");
    // A record of the disk nobody could place asks for a sweep now and then, not one after another.
    {
        var resting=new CatalogRefreshPolicy(clock);resting.Started();resting.Finished(true);clock.Advance(TimeSpan.FromSeconds(2));
        ChangeSnapshot Gap(params string[] reasons)=>new(1,[],reasons.Select((reason,i)=>new ChangeGap(root+i,reason,1)).ToArray());
        int sweeps=0;
        for(int second=0;second<4*3600;second+=2)
        {
            if(resting.Decide([root],Native(),Gap("usn-unresolved"),evidence).Reconcile){sweeps++;resting.Started();clock.Advance(TimeSpan.FromSeconds(40));resting.Finished(true);}
            clock.Advance(TimeSpan.FromSeconds(2));
        }
        Check(sweeps is >=5 and <=9,$"records nobody can place, without end, ask for a few sweeps in hours ({sweeps})");
        Check(resting.Decide([root],Native(),Gap("usn-unresolved"),evidence) is {Reconcile:false,Reason:"usn-unresolved-rest"},"meanwhile it says it is resting");
        Check(resting.Decide([root],Native(),Gap("usn-unresolved","usn-namespace-change"),evidence).Reconcile,"a change known to be in a folder does not wait for that rest");
        Check(resting.Decide([root],[],Gap("usn-unresolved"),evidence).Reconcile,"without the disk's journal nothing waits for that rest");
        Check(resting.Decide([root],Native(),Gap("usn-unresolved"),evidence,force:true).Reconcile,"a change of folders in Settings does not wait for that rest");
        clock.Advance(TimeSpan.FromHours(3));
        Check(resting.Decide([root],Native(),Gap("usn-unresolved"),evidence).Reconcile,"after the rest it is swept");
        resting.Started();resting.Finished(true);clock.Advance(CatalogRefreshPolicy.FirstUnplacedRest+TimeSpan.FromSeconds(1));
        Check(resting.Decide([root],Native(),Gap("usn-unresolved"),evidence).Reconcile,"a disk that went quiet starts over with the short rest");
    }
    policy.Started();policy.Finished(false);
    Check(!policy.Decide([root],Native(),gap,evidence).Reconcile,"failed scan backs off instead of re-running every timer tick");
    clock.Advance(TimeSpan.FromSeconds(30));Check(policy.Decide([root],Native(),gap,evidence).Reconcile,"failed reconciliation becomes eligible after its retry delay");
    policy.Finished(true);clock.Advance(TimeSpan.FromHours(25));Check(policy.Decide([root],Native(),clean,evidence).Reconcile,"native preference retains a bounded daily coverage audit");

    var store=new IndexStore(Path.Combine(directory,"catalog.sqlite"));store.ConfigureAccess([root]);
    var source=new Source(root,file);var pump=new NtfsChangePump(_=>(source,"fixture"),clock);
    await using var journal=new ChangeJournal(Path.Combine(directory,"changes.sqlite"));
    await journal.CommitNtfsAsync(null,new(source.Key,"000000000000000A",100),[],[root]);
    await using var maintenance=new MaintenanceCoordinator(store,journal);var backend=new Backend(store);
    await using var catalog=new CatalogCoordinator(backend,clock:clock,discoveryDelay:()=>0,nativeChanges:pump);
    await catalog.ReconcileAsync([root],null,maintenance,nativeJournal:journal);
    Check((await journal.SnapshotAsync()).Gaps.Count==0&&store.SearchContent("original").Count>0,"native baseline and initial own-content scan reconcile before incremental maintenance");
    clock.Advance(TimeSpan.FromMinutes(6));
    var idle=await catalog.ApplyChangesAsync([root],journal);
    Check(idle.Refresh is {Reconcile:false,NativePreferred:true},"production coordinator selects native maintenance after the five-minute boundary");
    // Hidden, Scout asks every two seconds. Nothing changed: the catalog must stay closed.
    int evidenceReads=backend.EvidenceReads;
    for(int i=0;i<10;i++){clock.Advance(TimeSpan.FromSeconds(2));Check(!(await catalog.ApplyChangesAsync([root],journal)).Refresh.Reconcile,"idle pass "+i+" asks for no sweep");}
    Check(backend.EvidenceReads-evidenceReads<=1,"ten idle passes read the scan receipts at most once, not ten times");
    evidenceReads=backend.EvidenceReads;clock.Advance(TimeSpan.FromSeconds(31));await catalog.ApplyChangesAsync([root],journal);
    Check(backend.EvidenceReads==evidenceReads+1,"idle scan receipts are read again after half a minute");
    await catalog.ContinueExtractionAsync([root]);evidenceReads=backend.EvidenceReads;await catalog.ApplyChangesAsync([root],journal);
    Check(backend.EvidenceReads==evidenceReads+1,"any other catalog work makes the next pass read the receipts again");
    File.WriteAllText(file,"incremental replacement body");journal.TryRecord(root,file);await journal.FlushAsync();
    var changed=await catalog.ApplyChangesAsync([root],journal);
    Check(changed.Applied==1&&changed.Changes.Events.Count==0&&!changed.Refresh.Reconcile,"verified ordinary change confirms its exact event without a full-root scan");
    Check(store.SearchNames("sample").Count>0&&store.SearchContent("incremental").Count==0,"metadata/name publication stays independent from pending content extraction");
    Check(await catalog.ContinueExtractionAsync([root])&&store.SearchContent("incremental").Count>0,"incremental extraction updates own FTS without a directory reconciliation");
    Check(!await catalog.ContinueExtractionAsync([root]),"fully extracted queue returns idle without reopening a body");
    var priorDoc=store.Documents().Single();var stamp=File.GetLastWriteTimeUtc(file);long size=new FileInfo(file).Length;
    File.WriteAllText(file,new string('z',(int)size));File.SetLastWriteTimeUtc(file,stamp);
    source.Records=[new(42,1,150,1,0,"sample.txt")];source.State=new(10,0,200,0);clock.Advance(TimeSpan.FromSeconds(6));
    var sameMetadata=await catalog.ApplyChangesAsync([root],journal);
    Check(sameMetadata.Applied==1&&!store.IsCurrent(priorDoc),"USN data-write invalidates old content even when size timestamp and file identity are unchanged");
    bool refreshed=await catalog.ContinueExtractionAsync([root]);
    // Windows strong-hash verification may discover the changed bytes after the
    // USN invalidation and advance the epoch again. The old CAS must then defer;
    // a bounded following maintenance turn captures the verified revision.
    if(!refreshed&&OperatingSystem.IsWindows())refreshed=await catalog.ContinueExtractionAsync([root]);
    Check(refreshed&&store.Documents().Single().RevisionEpoch>priorDoc.RevisionEpoch,"same-metadata write publishes a fresh source epoch and extraction");
    source.Records=[];
    journal.TryRecord(root,file);await journal.FlushAsync();var duplicate=await catalog.ApplyChangesAsync([root],journal);
    Check(duplicate.Applied==0&&duplicate.Changes.Events.Count==0,"duplicate unchanged notifications are acknowledged without requesting semantic work");
    string other=Path.Combine(directory,"other-root");Directory.CreateDirectory(other);for(int i=0;i<520;i++)journal.TryRecord(other,"ignored-"+i);
    journal.TryRecord(root,file);await journal.FlushAsync();var selected=await journal.SnapshotAsync(512,[root]);
    Check(selected.Events.Count==1&&selected.Events[0].Root==root,"old events outside the active scope cannot starve its bounded page");
    journal.TryRecord(root,file,true);await journal.FlushAsync();journal.TryRecord(root,file);await journal.FlushAsync();
    selected=await journal.SnapshotAsync(512,[root]);Check(selected.Events.Single().ContentChanged,"coalesced metadata notifications preserve a pending data invalidation");
    var old=selected.Events.Single();journal.TryRecord(root,file);await journal.FlushAsync();
    var confirm=typeof(ChangeJournal).GetMethod("ConfirmEventsAsync",BindingFlags.Instance|BindingFlags.NonPublic)!;
    await (Task)confirm.Invoke(journal,[new[]{old},CancellationToken.None])!;
    Check((await journal.SnapshotAsync(512,[root])).Events.Single() is var newer&&newer.Generation>old.Generation&&newer.ContentChanged,"old incremental receipt cannot clear a newer generation for the same path");
    journal.TryGap(root,"watcher-overflow");await journal.FlushAsync();await catalog.ApplyChangesAsync([root],journal);
    Check((await journal.SnapshotAsync(512,[root])).Gaps.Any(g=>g.Reason=="watcher-overflow"),"path receipts never clear an overflow or other root coverage gap");
    clock.Advance(TimeSpan.FromSeconds(2));var required=await catalog.ApplyChangesAsync([root],journal);
    Check(required.Refresh.Reconcile&&!required.Refresh.NativePreferred,"live core decision requests reconciliation when a durable gap exists");
    await catalog.ReconcileAsync([root],null,maintenance,nativeJournal:journal);clock.Advance(TimeSpan.FromSeconds(2));
    Check(!(await catalog.ApplyChangesAsync([root],journal)).Refresh.Reconcile,"successful reconciliation restores incremental preference without another immediate sweep");
    string folder=Path.Combine(root,"incoming");Directory.CreateDirectory(folder);File.WriteAllText(Path.Combine(folder,"nested.txt"),"nested body");journal.TryRecord(root,folder);await journal.FlushAsync();
    Check((await catalog.ApplyChangesAsync([root],journal)).Refresh.Reconcile,"directory namespace change cannot be certified by a single-file receipt");
    Check(store.SearchNames("nested").Count==0,"incremental directory event does not recursively discover files before supervised reconciliation");
    Check((await journal.SnapshotAsync(512,[root])).Events.Any(e=>e.Path==folder),"unverified directory change remains durable until reconciliation");
    source.State=new(11,0,300,0);clock.Advance(TimeSpan.FromSeconds(6));await pump.PollAsync([root],journal);
    Check(pump.Health.All(h=>!h.Healthy)&&(await journal.SnapshotAsync(512,[root])).Gaps.Any(g=>g.Reason=="usn-baseline-or-gap"),"journal replacement resets native health and records a coverage gap");
    await MetadataDispatchChecks.Run(directory,root,store,Check);
    await SessionAndDiscoveryChecks.Run(directory,Check);
    UnverifiedChecks.Rules(Check);
    await UnverifiedChecks.Run(directory,Check);
    Console.WriteLine($"{checks} native-priority contracts passed; NTFS source is synthetic, live Windows remains pending.");
}
finally{SqliteConnection.ClearAllPools();Directory.Delete(directory,true);}
sealed class Clock:TimeProvider
{
    long stamp=1000;readonly DateTimeOffset epoch=DateTimeOffset.UtcNow;
    public override long TimestampFrequency=>1000;public override long GetTimestamp()=>stamp;
    public override DateTimeOffset GetUtcNow()=>epoch.AddMilliseconds(stamp);
    public void Advance(TimeSpan elapsed)=>stamp+=(long)elapsed.TotalMilliseconds;
}
sealed class Source(string root,string file):INtfsChangeSource
{
    public string Key=>"native-priority-volume";public NtfsJournalState State=new(10,0,100,0);public NtfsRecord[] Records=[];
    public NtfsJournalState Query()=>State;
    public NtfsPage Read(long start,ulong journal)=>new((ulong)State.Next,Records);
    public string? Resolve(ulong id)=>id==42?file:root;
    public void Dispose(){}
}
sealed class Backend(IndexStore store):ICatalogBackend
{
    public DurableWorkGraph DispatchGraph {get;}=new(store.WorkGraphPath);
    public void ConfigureAccess(IReadOnlyList<string> roots,IReadOnlyList<string> exclusions)=>store.ConfigureAccess(roots,exclusions);
    public async Task ScanAsync(IReadOnlyList<string> roots,IProgress<IndexProgress>? progress,CancellationToken token){await store.IndexMetadataAsync(roots,progress,token);while(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256,token)>0){}}
    public Task UpdatePathsAsync(IReadOnlyList<string> paths,IReadOnlyList<string> roots,CancellationToken token)=>store.UpdatePathsAsync(paths,roots,token);
    public Task SeedAsync(IReadOnlyList<string> seedRoots,IReadOnlyList<string> roots,CancellationToken token)=>Task.CompletedTask;
    public Task<IReadOnlyList<string>> PendingMftRootsAsync(IReadOnlyList<string> roots,CancellationToken token)=>Task.FromResult<IReadOnlyList<string>>([]);
    public Task<IReadOnlyList<CatalogPathReceipt>> UpdateVerifiedPathsAsync(IReadOnlyList<string> paths,IReadOnlyList<string> roots,CancellationToken token,IReadOnlySet<string>? contentChanges=null)=>store.UpdateVerifiedPathsAsync(paths,roots,token,contentChanges);
    public int EvidenceReads;
    public Task<IReadOnlyList<CatalogScanEvidence>> EvidenceAsync(IReadOnlyList<string> roots,CancellationToken token){EvidenceReads++;return store.ReconciliationEvidenceAsync(roots,token);}
    public Task<bool> ContinueExtractionAsync(CancellationToken token)=>store.ContinueExtractionAsync(token);
}
