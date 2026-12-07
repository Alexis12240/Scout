using Scout.Core;
using Microsoft.Data.Sqlite;
var folder=Path.Combine(Path.GetTempPath(),"Scout-recovery-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
int checks=0;void Check(bool ok,string name){if(!ok)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
var budget=new WorkBudget(1,long.MaxValue,long.MaxValue,long.MaxValue,long.MaxValue);
try
{
    string path=Path.Combine(folder,"graph.sqlite");var graph=new DurableWorkGraph(path);var store=new Store();
    foreach(string name in new[]{"a","b","c"})
    {
        var doc=new IndexedDocument(name,name,folder,1,1);graph.Bind(name,doc,"profile");
        var observed=graph.Enqueue(name,"observe");graph.Complete(graph.Claim(observed)!,"observed",()=>true);
        var media=graph.Enqueue(name,"media",observed);graph.Enqueue(name,"publish",media);store.States[name]=MaterializationState.Present;
    }
    var first=new WorkRecoveryCoordinator(graph).Run("profile",store,budget,1);
    Check(first.Inspected==1&&first.Repaired==1&&graph.Completed("a/publish"),"committed sidecar without receipt recovers under stage fence");
    graph=new DurableWorkGraph(path);
    var second=new WorkRecoveryCoordinator(graph).Run("profile",store,budget,1);
    Check(second.Repaired==1&&graph.Completed("b/publish")&&!graph.Completed("c/publish"),"restart resumes durable bounded cursor instead of scanning prefix again");
    var third=new WorkRecoveryCoordinator(graph).Run("profile",store,budget,2);
    Check(third.Inspected==1&&third.SweepComplete&&graph.Completed("c/publish"),"end of sweep resets cursor for future audits");
    store.States["a"]=MaterializationState.Missing;
    var missing=new WorkRecoveryCoordinator(graph).Run("profile",store,budget,1);
    Check(missing.Reopened==1&&!graph.Completed("a/media")&&!graph.Completed("a/publish")&&graph.Completed("a/observe"),"lost sidecar reopens only materialization and publication preserving source work");
    var live=graph.Claim("a/media")!;
    Check(!graph.TryInvalidateMaterialization("a/media"),"maintenance cannot invalidate a live materialization owner");
    Check(graph.RecoverMaterialization("a","media",true,()=>true,budget)==0&&!graph.Completed("a/media"),"recovery cannot publish while another owner holds the stage");
    graph.Complete(live,"real sidecar",()=>true);
    Check(graph.RecoverMaterialization("a","media",true,()=>true,budget)==1&&graph.Completed("a/publish"),"completed materialization reconciles only the missing publication receipt");
    Check(graph.RecoverMaterialization("a","media",false,()=>false,budget)==0&&graph.Completed("a/publish"),"obsolete source cannot invalidate otherwise reusable published work");
    Check(graph.RecoverMaterialization("a","media",true,()=>true,budget)==0,"reconciliation is idempotent");
    bool failed=false;try{new WorkRecoveryCoordinator(graph).Run("profile",store,budget,0);}catch(ArgumentOutOfRangeException){failed=true;}Check(failed,"batch size is bounded and validated");
    using var cancellation=new CancellationTokenSource();cancellation.Cancel();failed=false;
    try{new WorkRecoveryCoordinator(graph).Run("profile",store,budget,1,cancellation.Token);}catch(OperationCanceledException){failed=true;}
    Check(failed,"cancelled sweep cannot inspect or advance past a binding");
    store.Fail=true;failed=false;try{new WorkRecoveryCoordinator(graph).Run("profile",store,budget,1);}catch(IOException){failed=true;}
    store.Fail=false;store.Seen.Clear();new WorkRecoveryCoordinator(new DurableWorkGraph(path)).Run("profile",store,budget,1);
    Check(failed&&store.Seen.Single()=="b","failed inspection is replayed after reopening the graph");
    var familyStore=new Store{Stage="extract"};
    foreach(string name in new[]{"family-a","family-b"})
    {
        var document=new IndexedDocument(name,name,folder,1,1);graph.Bind(name,document,"profile-"+name);
        string extracted=graph.Enqueue(name,"extract");graph.Schedule(extracted,new("extraction.body"));graph.Enqueue(name,"publish",extracted);familyStore.States[name]=MaterializationState.Present;
    }
    var familyFirst=new WorkRecoveryCoordinator(graph).RunFamily("extraction.body",familyStore,budget,1);
    var familyNext=new WorkRecoveryCoordinator(new DurableWorkGraph(path)).RunFamily("extraction.body",familyStore,budget,2);
    Check(familyFirst.Repaired==1&&familyNext.Repaired==1&&familyNext.SweepComplete,"family recovery resumes across bindings with different immutable profiles");
    Check(familyStore.Profiles.SequenceEqual(new[]{"profile-family-a","profile-family-b"}),"family selection preserves each binding's actual profile");
    Check(graph.Completed("family-a/publish")&&graph.Completed("family-b/publish"),"family sweep publishes only its supported extraction stages");
    foreach(string name in new[]{"batch-live","batch-unmet","batch-ready"})
    {
        var doc=new IndexedDocument(name,name,folder,1,1);graph.Bind(name,doc,"profile");
        var obs=graph.Enqueue(name,"observe");
        if(name!="batch-unmet")graph.Complete(graph.Claim(obs)!,"observed",()=>true);
        var mat=graph.Enqueue(name,"media",obs);graph.Enqueue(name,"publish",mat);
    }
    var liveBatchLease=graph.Claim("batch-live/media")!;
    int batchRecovered=graph.RecoverMaterializedBatch(new[]{"batch-live","batch-unmet","batch-ready"},"media");
    Check(batchRecovered==1&&graph.Completed("batch-ready/media")&&graph.Completed("batch-ready/publish")&&!graph.Completed("batch-live/publish")&&!graph.Completed("batch-unmet/media"),"RecoverMaterializedBatch completes ready stages while skipping live leases and unmet dependencies");
    Check(graph.RecoverMaterializedBatch(new[]{"batch-ready"},"media")==0,"RecoverMaterializedBatch is idempotent once already completed");
    graph.Complete(liveBatchLease,"done",()=>true);
    using(var lockDb=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString()))
    {
        lockDb.Open();
        using var lockTx=lockDb.BeginTransaction();
        using(var c=lockDb.CreateCommand()){c.Transaction=lockTx;c.CommandText="INSERT INTO work_profile_cursor(profile,path) VALUES('lock-probe','a') ON CONFLICT(profile) DO UPDATE SET path=excluded.path";c.ExecuteNonQuery();}
        var rel=Task.Run(()=>{Thread.Sleep(200);lockTx.Commit();});
        graph.Cursor("profile","cursor-after-busy");
        await rel;
    }
    Check(graph.Cursor("profile")=="cursor-after-busy","graph.Cursor succeeds cleanly under transient writer contention");
    await HeartbeatChecks.Run(folder,Check);
    await SessionOwnerChecks.Run(Check);
    JobReceiptChecks.Run(folder,Check);
    await IntegrityAndMoveChecks.RunAsync(folder,Check);
    Console.WriteLine($"{checks} recovery checks passed");
}
finally{SqliteConnection.ClearAllPools();Directory.Delete(folder,true);}
sealed class Store:IWorkRecoveryStore
{
    public Dictionary<string,MaterializationState> States=new();public List<string> Seen=new();public List<string> Profiles=new();public string Stage="media";public bool Fail;
    public bool IsCurrent(WorkBinding b)=>true;
    public MaterializationEvidence Inspect(WorkBinding b,CancellationToken token){if(Fail)throw new IOException("fixture");Seen.Add(b.Source);Profiles.Add(b.Profile);return new(States[b.Source],Stage);}
}
