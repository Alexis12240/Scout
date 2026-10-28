using Microsoft.Data.Sqlite;
using Scout.Core;

static class JobReceiptChecks
{
    public static void Run(string folder,Action<bool,string> check)
    {
        string path=Path.Combine(folder,"job-receipts.sqlite");var now=DateTimeOffset.UtcNow;
        var doc=new IndexedDocument("receipt.txt","receipt",folder,1,8,10);
        long Value(string key,string column)
        {using var db=new SqliteConnection("Data Source="+path);db.Open();using var c=db.CreateCommand();c.CommandText="SELECT "+column+" FROM semantic_job WHERE key=$k";c.Parameters.AddWithValue("$k",key);return Convert.ToInt64(c.ExecuteScalar());}
        using(var jobs=new SemanticJobStore(path,()=>now,TimeSpan.FromSeconds(20)))
        {
            check(!jobs.ReconcilePublished(doc,"p",()=>true),"materialized output without a queued job does not manufacture work or counters");
            string key=jobs.Enqueue(doc,"p");var lease=jobs.Claim(key)!;
            jobs.Checkpoint(lease,7,()=>true,()=>{});jobs.Retry(lease,"crash after sidecar commit",TimeSpan.FromMinutes(30));
            check(!jobs.ReconcilePublished(doc,"p",()=>false)&&Value(key,"checkpoint")==7,"absent output cannot confirm a queue receipt");
            check(!jobs.ReconcilePublished(doc with{RevisionEpoch=1},"p",()=>true)&&!jobs.ReconcilePublished(doc,"wrong-profile",()=>true),"receipt recovery cannot cross source epochs or model profiles");
            int calls=0;
            check(!jobs.ReconcilePublished(doc,"p",()=>++calls<3)&&jobs.Stages(key).Any(s=>s.State!="completed"),"output loss after receipt update rolls back job and stage completion atomically");
            check(Value(key,"retry_ms")>0&&Value(key,"checkpoint")==7,"failed recovery retains retry deadline and previous progress");
            using(var stop=new CancellationTokenSource())
            {
                calls=0;bool cancelled=false;
                try{jobs.ReconcilePublished(doc,"p",()=>{if(++calls==2)stop.Cancel();return true;},stop.Token);}catch(OperationCanceledException){cancelled=true;}
                check(cancelled&&Value(key,"retry_ms")>0,"cancellation before recovery commit cannot leave a false receipt");
            }
            jobs.Paused=true;
            check(jobs.ReconcilePublished(doc,"p",()=>true)&&jobs.Paused,"receipt recovery can confirm existing output while keeping scheduling paused");
            check(Value(key,"retry_ms")==0&&Value(key,"checkpoint")==7&&Value(key,"attempts")==1,"publication recovery clears retry without inventing attempts or encoded progress");
            check(jobs.Stages(key).All(s=>s.State=="completed"&&s.Error is null),"recovered job and every existing stage agree on committed publication");
            check(jobs.ReconcilePublished(doc,"p",()=>true),"receipt replay is idempotent");
            jobs.Paused=false;key=jobs.Enqueue(doc,"p",rebuildMissing:true);lease=jobs.Claim(key)!;
            check(!jobs.ReconcilePublished(doc,"p",()=>true),"recovery never replaces a live job token even when output is already present");
            jobs.Renew(lease);check(Value(key,"until_ms")>now.ToUnixTimeMilliseconds(),"live owner can still renew after a rejected recovery attempt");
            now=now.AddSeconds(21);
            check(jobs.ReconcilePublished(doc,"p",()=>true),"expired job can be reconciled from verified output");
            bool fenced=false;try{jobs.Checkpoint(lease,99,()=>true,()=>{});}catch(InvalidOperationException){fenced=true;}
            check(fenced&&Value(key,"checkpoint")==7,"expired token cannot overwrite a recovered publication");
        }
        using(var reopened=new SemanticJobStore(path))
        {check(reopened.Report().Contains("committed: 1")&&reopened.ReconcilePublished(doc,"p",()=>true),"publication receipt survives closing and reopening the actual job database");}
    }
}
