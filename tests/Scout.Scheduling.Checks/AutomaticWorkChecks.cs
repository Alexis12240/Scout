using Scout.Core;
using Microsoft.Data.Sqlite;

static class AutomaticWorkChecks
{
    public static void Run(Action<bool,string> check)
    {
        var scan=new CatalogWorkChanges();
        check(!scan.Observe(new(100,0,0,"Listo",100,100)),"unchanged successful catalog sweep does not wake model planning");
        check(!scan.Observe(new(100,0,0,"Nombres disponibles")),"discovery without new metadata leaves semantic work asleep");
        check(scan.Observe(new(100,1,0,"Descubrimiento")),"new catalog revision wakes derived work before sweep completion");
        check(!scan.Observe(new(100,1,0,"Listo")),"same cumulative updates do not request a redundant final pass");
        check(scan.Observe(new(100,1,0,"Actualizando contenido · 25/25",25,25)),"body extraction wakes semantic work even without new metadata");
        check(scan.Complete(100,99)&&!scan.Complete(100,100),"catalog removals wake reconciliation while unchanged totals do not");
        var clock=new WorkTime();var policy=new AutomaticWorkPolicy(clock);
        int passes=0;
        for(int i=0;i<86400;i++){if(policy.TryStart(true)){passes++;policy.Complete();}clock.Advance(1);}
        check(passes==0&&policy.State==AutomaticWorkState.Idle,"24 hours of idle ticks do not start model planning");
        policy.Request();check(!policy.TryStart(false)&&policy.Requested,"foreground query or pause preserves pending work without admission");
        check(policy.TryStart(true),"available lane admits a requested pass");
        Parallel.For(0,100,_=>policy.Request());
        check(!policy.TryStart(true),"requests during an active pass cannot create overlapping passes");
        policy.Complete();clock.Advance(10);
        check(policy.TryStart(true),"concurrent catalog changes during a pass retain one follow-up");policy.Complete();clock.Advance(10);
        check(!policy.TryStart(true)&&policy.State==AutomaticWorkState.Idle,"one follow-up consumes duplicate wakeups and returns to idle");
        policy.Retry(TimeSpan.FromMinutes(30));
        check(policy.State==AutomaticWorkState.WaitingRetry&&!policy.TryStart(true),"source failures sleep until a retry rather than every tick");
        clock.Advance(1799);check(!policy.TryStart(true),"failed source does not restart before its deadline");
        clock.Advance(1);check(policy.TryStart(true),"failed source becomes eligible at the deadline");policy.Complete();
        policy.Retry(TimeSpan.FromMinutes(30));policy.Request();clock.Advance(10);
        check(policy.TryStart(true),"new file change wakes an earlier delayed pass");
        policy.Blocked();var first=policy.NextAttempt;
        for(int i=0;i<100;i++)policy.Blocked();
        check(policy.NextAttempt==first,"many blocked sources coalesce a single delayed pass");
        policy.Complete();clock.Advance(29);check(!policy.TryStart(true),"blocked queue avoids ten-second re-planning");
        clock.Advance(1);check(policy.TryStart(true),"blocked queue eventually rechecks eligibility");
        policy.Blocked();check(policy.NextAttempt==clock.GetUtcNow().AddSeconds(60),"consecutive blocked passes back off progressively");policy.Complete();
        for(int i=0;i<8;i++){clock.Advance(300);policy.TryStart(true);policy.Blocked();policy.Complete();}
        check(policy.NextAttempt==clock.GetUtcNow().AddSeconds(300),"blocked backoff is bounded so budget and owner recovery can resume");
        policy.Complete();policy.Stop();policy.ResourceStopped();
        check(policy.State==AutomaticWorkState.WaitingRetry&&!policy.TryStart(true),"a pass stopped by a resource budget waits instead of retrying every tick");
        clock.Advance((int)AutomaticWorkPolicy.ResourceStopRetry.TotalSeconds-1);check(!policy.TryStart(true),"a resource stop is not retried before its pause");
        clock.Advance(1);check(policy.TryStart(true),"a resource stop resumes on its own after its pause, without the user");policy.Complete();
        // A failed pass (an engine deadline, a busy database) used to switch automatic
        // indexing off until the user pressed resume: observed on 0.13.34, nothing was
        // indexed for two hours after one failure. It now retries on its own with growing
        // waits, and only a failure that keeps repeating stops it.
        policy.Stop();
        check(policy.PassFailed()&&policy.State==AutomaticWorkState.WaitingRetry,"a failed pass schedules its own retry instead of stopping automatic work");
        clock.Advance(59);check(!policy.TryStart(true),"a failed pass is not retried before its wait");
        clock.Advance(1);check(policy.TryStart(true),"a failed pass is retried after one minute without the user");policy.Complete();
        check(policy.PassFailed()&&policy.NextAttempt==clock.GetUtcNow().AddMinutes(2),"consecutive failures wait progressively longer");
        policy.Request();clock.Advance(10);check(!policy.TryStart(true),"a file change cannot bypass the wait after a failure");
        clock.Advance(110);check(policy.TryStart(true),"the retry runs when its wait ends");policy.Complete();policy.PassSucceeded();
        check(policy.PassFailed()&&policy.NextAttempt==clock.GetUtcNow().AddMinutes(1),"a successful pass resets the failure wait");
        for(int i=2;i<AutomaticWorkPolicy.MaxConsecutiveFailures;i++){clock.Advance(3600);policy.TryStart(true);policy.Complete();check(policy.PassFailed(),$"failure {i} still retries on its own");}
        clock.Advance(3600);policy.TryStart(true);policy.Complete();
        check(!policy.PassFailed()&&!policy.Requested,$"{AutomaticWorkPolicy.MaxConsecutiveFailures} consecutive failures stop automatic work for the user to review");
        policy.ClearFailures();policy.Request();clock.Advance(10);check(policy.TryStart(true),"resuming clears the failures and runs at once");policy.Complete();
        policy.Stop();clock.Advance(3600);check(!policy.TryStart(true)&&!policy.Requested,"explicit stop clears scheduled retries");
        bool rejected=false;try{policy.Retry(TimeSpan.FromSeconds(-1));}catch(ArgumentOutOfRangeException){rejected=true;}
        check(rejected&&!policy.Requested,"invalid retry cannot corrupt idle state");

        string folder=Path.Combine(Path.GetTempPath(),"Scout-idle-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        try
        {
            var graph=new DurableWorkGraph(Path.Combine(folder,"graph.sqlite"),clock);
            graph.Bind("source",new("test.txt","test",folder,1,1),"profile");
            string id=graph.Enqueue("source","unit");graph.Schedule(id,new("text"));
            var budget=new WorkBudget(1,1024,1024,1024,1024);
            var dispatcher=new DurableWorkDispatcher(graph);dispatcher.Register("source",WorkDispatchRoute.Text);
            var lease=graph.ClaimScheduled(id,budget)!;graph.Checkpoint(lease,7);graph.Yield(lease,"timeout",TimeSpan.FromMinutes(30));
            policy.Request();check(policy.TryStart(true),"recovery pass may inspect durable pending work");
            check(dispatcher.ActiveCount==1&&dispatcher.NextForDispatch(budget)==null,"durable retry remains pending without being executable");
            policy.Blocked();policy.Complete();int planning=0;
            for(int i=0;i<29;i++){clock.Advance(1);if(policy.TryStart(true)){planning++;policy.Complete();}}
            check(planning==0,"real durable retry does not spin during backoff");
            clock.Advance(1800);
            var reopened=new DurableWorkGraph(graph.DatabasePath,clock);var resumed=new DurableWorkDispatcher(reopened);resumed.Register("source",WorkDispatchRoute.Text);
            check(resumed.NextForDispatch(budget)?.Work.Id==id,"durable retry survives restart independently of in-memory wakeup state");
            var resumedLease=reopened.ClaimScheduled(id,budget)!;
            using var db=new SqliteConnection("Data Source="+graph.DatabasePath);db.Open();using var command=db.CreateCommand();
            command.CommandText="SELECT checkpoint FROM work_node WHERE id=$id";command.Parameters.AddWithValue("$id",id);
            check(Convert.ToInt32(command.ExecuteScalar())==7,"sleep and restart preserve the previous checkpoint");
        }
        finally{SqliteConnection.ClearAllPools();Directory.Delete(folder,true);}
    }
    sealed class WorkTime:TimeProvider
    {
        DateTimeOffset now=DateTimeOffset.FromUnixTimeSeconds(1000000);
        public override DateTimeOffset GetUtcNow()=>now;
        public void Advance(int seconds)=>now=now.AddSeconds(seconds);
    }
}
