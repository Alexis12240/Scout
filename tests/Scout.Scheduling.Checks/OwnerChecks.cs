using Microsoft.Data.Sqlite;
using Scout.Core;

static class OwnerChecks
{
    public static async Task Run(Action<bool,string> check)
    {
        string folder=Path.Combine(Path.GetTempPath(),"Scout-owners-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"graph.sqlite");var time=new Clock();
        long Count(string where="")
        {using var db=new SqliteConnection("Data Source="+path);db.Open();using var c=db.CreateCommand();c.CommandText="SELECT count(*) FROM work_owner "+where;return Convert.ToInt64(c.ExecuteScalar());}
        try
        {
            var graph=new DurableWorkGraph(path,time);
            for(int i=0;i<100;i++)_ = new DurableWorkGraph(path,time);
            check(Count()==0,"opening idle graphs never accumulates process owners");
            string a=graph.Enqueue("a","unit"),b=graph.Enqueue("b","unit");
            check(graph.Claim("missing")==null&&Count()==0,"planning and failed claims do not create owner records");
            var first=graph.Claim(a)!;var second=graph.Claim(b)!;
            check(Count()==1&&first.Owner==second.Owner,"one graph owner covers all its live claims");
            check(Count("WHERE pid="+Environment.ProcessId+" AND started>0")==1,"successful claim persists actual PID and process start identity");
            graph.Complete(first,"stored",()=>true);_ = new DurableWorkGraph(path,time);
            check(Count()==1,"completion and pruning retain an owner still running another stage");
            graph.Checkpoint(second,9);graph.Yield(second,"checkpoint",TimeSpan.Zero);
            check(Count()==0,"last released lease retires its owner record immediately");
            var reused=graph.Claim(b)!;check(reused.Owner==second.Owner&&Count()==1,"same graph instance can claim again after its owner was retired");
            bool rejected=false;try{graph.Complete(reused,"obsolete",()=>false);}catch(SemanticSourceChangedException){rejected=true;}
            check(rejected&&Count()==0&&!graph.Completed(b),"obsolete publication releases its owner without accepting a receipt");
            string c=graph.Enqueue("c","unit");var expired=graph.Claim(c)!;time.Advance(601000);
            var nextGraph=new DurableWorkGraph(path,time);
            check(Count()==1,"pruning never deletes identity still referenced by an expired running lease");
            var takeover=nextGraph.Claim(c)!;
            check(takeover.Fence>expired.Fence&&Count()==1,"expired takeover atomically records new owner and prunes unused old identity");
            rejected=false;try{graph.Checkpoint(expired,100);}catch(SemanticSourceChangedException){rejected=true;}
            check(rejected&&Count()==1,"stale owner cannot renew or retire the replacement lease");nextGraph.Yield(takeover,"done",TimeSpan.Zero);
            using(var db=new SqliteConnection("Data Source="+path))
            {
                db.Open();using var command=db.CreateCommand();command.CommandText="WITH RECURSIVE n(x) AS (SELECT 1 UNION ALL SELECT x+1 FROM n WHERE x<300) INSERT INTO work_owner SELECT 'legacy-'||x,1,1 FROM n";command.ExecuteNonQuery();
            }
            _ = new DurableWorkGraph(path,time);check(Count()==172,"legacy unused-owner cleanup removes at most 128 rows per opening");
            _ = new DurableWorkGraph(path,time);_ = new DurableWorkGraph(path,time);check(Count()==0,"bounded legacy cleanup eventually drains the old unused registry");
            string crash=graph.Enqueue("crash","unit");var dead=graph.Claim(crash)!;
            using(var db=new SqliteConnection("Data Source="+path))
            {db.Open();using var command=db.CreateCommand();command.CommandText="UPDATE work_owner SET started=0 WHERE owner=$o";command.Parameters.AddWithValue("$o",dead.Owner);command.ExecuteNonQuery();}
            var recovered=new DurableWorkGraph(path,time);var recoveredLease=recovered.Claim(crash);
            check(recoveredLease is not null&&recoveredLease.Fence>dead.Fence,"PID reuse or dead process identity recovers without waiting for lease expiry");
            recovered.Complete(recoveredLease!,"recovered",()=>true);
            var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);int active=0;
            var tasks=Enumerable.Range(0,16).Select(i=>Task.Run(async()=>
            {
                var worker=new DurableWorkGraph(path,time);var id=worker.Enqueue("parallel-"+i,"unit");var lease=worker.Claim(id)!;
                if(Interlocked.Increment(ref active)==16)entered.SetResult();await release.Task;worker.Complete(lease,"stored",()=>true);
            })).ToArray();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
            _ = new DurableWorkGraph(path,time);check(Count()==16,"concurrent graph openings preserve every independently active owner");
            release.SetResult();await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(20));
            check(Count()==0,"concurrent completion retires all owners without leaking records");
        }
        finally{SqliteConnection.ClearAllPools();Directory.Delete(folder,true);}
    }
    sealed class Clock:TimeProvider
    {
        DateTimeOffset now=DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow()=>now;
        public void Advance(int ms)=>now=now.AddMilliseconds(ms);
    }
}
