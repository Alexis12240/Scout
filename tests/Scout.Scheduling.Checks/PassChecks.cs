using Scout.Core;
using Microsoft.Data.Sqlite;

static class PassChecks
{
    static TaskCompletionSource Signal()=>new(TaskCreationOptions.RunContinuationsAsynchronously);
    static async Task Until(Func<bool> ready){using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(10));while(!ready())await Task.Delay(5,limit.Token);}
    public static async Task Run(Action<bool,string> check)
    {
        string folder=Path.Combine(Path.GetTempPath(),"Scout-passes-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        try
        {
            var idle=new Fixture(folder,"idle");int executed=0;
            var result=await idle.Pass.RunAsync(WorkPassOptions.Automatic,idle.Host((_,_)=>{executed++;return new(WorkUnitState.Committed);}));
            check(result.Stop==WorkPassStop.Drained&&executed==0&&!idle.Wake.Requested,"empty global pass returns idle without executing or scheduling more work");
            var limited=new Fixture(folder,"limit");limited.Add("a");limited.Add("b");limited.Add("c");
            result=await limited.Pass.RunAsync(new(2,TimeSpan.FromSeconds(30)),limited.Host(limited.Commit));
            check(result is {Stop:WorkPassStop.UnitLimit,Selections:2,Finished:2}&&limited.Wake.Requested,"unit cap schedules one continuation for executable remaining work");
            limited.Wake.TryStart(true);
            result=await limited.Pass.RunAsync(WorkPassOptions.Manual,limited.Host(limited.Commit));limited.Wake.Complete();
            check(result is {Stop:WorkPassStop.Drained,Finished:1}&&limited.Wake.State==AutomaticWorkState.Idle,"following pass drains the remaining unit without a redundant continuation");
            var timed=new Fixture(folder,"time");timed.Add("a");timed.Add("b");
            result=await timed.Pass.RunAsync(WorkPassOptions.Automatic,timed.Host((work,continuing)=>{timed.Clock.Advance((int)WorkPassOptions.Automatic.TimeLimit.TotalMilliseconds+1000);return timed.Commit(work,continuing);}));
            check(result is {Stop:WorkPassStop.TimeLimit,Selections:1}&&timed.Wake.Requested,"monotonic automatic time bound stops between quanta rather than interrupting publication");
            var delayed=new Fixture(folder,"delayed");var node=delayed.Add("retry");var owner=delayed.Graph.Claim(node)!;delayed.Graph.Yield(owner,"deadline",TimeSpan.FromMinutes(30));
            result=await delayed.Pass.RunAsync(WorkPassOptions.Automatic,delayed.Host(delayed.Commit));
            check(result is {Stop:WorkPassStop.Blocked,Selections:0,Blocked:1}&&delayed.Wake.State==AutomaticWorkState.WaitingRetry,"unclaimable durable work remains blocked and uses backoff without invoking executors");
            var failures=new Fixture(folder,"failure");failures.Add("bad");failures.Add("good");
            result=await failures.Pass.RunAsync(WorkPassOptions.Manual,failures.Host((work,continuing)=>work.Work.Source=="bad"?new(WorkUnitState.Failed):failures.Commit(work,continuing)));
            check(result is {Stop:WorkPassStop.Blocked,Finished:2,Failed:1}&&failures.Graph.Completed("good/unit"),"failed source is deferred while independent work completes in the same pass");
            check(failures.Wake.NextAttempt==failures.Clock.GetUtcNow().AddMinutes(30),"isolated failure schedules a delayed retry instead of a hot planning loop");
            var partial=new Fixture(folder,"partial");partial.Add("a");partial.Add("b",WorkDispatchRoute.Media);
            var order=new List<string>();var continuation=new List<bool>();int pendingText=0;
            var partialHost=partial.Host((work,continuing)=>
            {
                order.Add(work.Work.Source);continuation.Add(continuing);
                if(order.Count==1){var lease=partial.Graph.Claim(work.Work.Id)!;partial.Graph.Checkpoint(lease,3);partial.Graph.Yield(lease,"quantum",TimeSpan.Zero);return new(WorkUnitState.Partial);}
                return partial.Commit(work,continuing);
            },p=>pendingText=Math.Max(pendingText,p.TextContinuing));
            result=await partial.Pass.RunAsync(WorkPassOptions.Manual,partialHost);
            check(order.SequenceEqual(new[]{"a","b","a"})&&continuation.SequenceEqual(new[]{false,false,true})&&pendingText==1,"partial text rotates behind media and resumes with its continuing flag");
            check(result.Selections==3&&!partial.Wake.Requested,"finishing partial work in the same pass leaves no unnecessary next pass");
            var replace=new Fixture(folder,"replace");replace.Add("old");int generation=0;
            result=await replace.Pass.RunAsync(new(3,Timeout.InfiniteTimeSpan),replace.Host((_,_)=>{string source="revision-"+(++generation);replace.Add(source,register:false);return new(WorkUnitState.Replaced,source);}));
            check(result is {Stop:WorkPassStop.UnitLimit,Selections:3,Finished:0}&&generation==3,"replanning consumes the pass budget so changing source digests cannot create an unlimited loop");
            var slow=new Fixture(folder,"slow");slow.Add("a");slow.Add("b");var entered=Signal();var release=Signal();
            var running=slow.Pass.RunAsync(WorkPassOptions.Automatic,new()
            {
                Wait=_=>Task.CompletedTask,
                Execute=async(work,continuing,_)=>{entered.SetResult();slow.Clock.Advance((int)WorkPassOptions.Automatic.TimeLimit.TotalMilliseconds+30000);await release.Task;return slow.Commit(work,continuing);}
            });
            await entered.Task;
            check(!running.IsCompleted&&CrossDomainDispatcher.ForGraph(slow.Graph).Snapshot.Active==1,"elapsed pass limit retains ordering until slow physical execution returns");
            bool duplicate=false;try{await slow.Pass.RunAsync(WorkPassOptions.Automatic,slow.Host(slow.Commit));}catch(InvalidOperationException){duplicate=true;}
            check(duplicate,"one coordinator rejects overlapping pass execution");release.SetResult();
            result=await running;check(result.Stop==WorkPassStop.TimeLimit&&CrossDomainDispatcher.ForGraph(slow.Graph).Snapshot.Active==0,"time-limited pass drains and releases its one ordering turn");
            var cancellation=new Fixture(folder,"cancel");cancellation.Add("a");entered=Signal();release=Signal();using var stop=new CancellationTokenSource();
            running=cancellation.Pass.RunAsync(WorkPassOptions.Manual,new()
            {
                Wait=_=>Task.CompletedTask,
                Execute=async(_,_,ct)=>{entered.SetResult();await release.Task;ct.ThrowIfCancellationRequested();return new(WorkUnitState.Committed);}
            },stop.Token);
            await entered.Task;stop.Cancel();
            check(!running.IsCompleted&&CrossDomainDispatcher.ForGraph(cancellation.Graph).Snapshot.Active==1,"caller cancellation cannot release a cancellation-insensitive executor before physical return");release.SetResult();
            bool cancelled=false;try{await running;}catch(OperationCanceledException){cancelled=true;}
            check(cancelled&&CrossDomainDispatcher.ForGraph(cancellation.Graph).Snapshot.Active==0,"cancelled pass propagates cancellation after draining its ordering scope");
            check((await cancellation.Pass.RunAsync(WorkPassOptions.Manual,cancellation.Host(cancellation.Commit))).Finished==1,"coordinator can resume preserved work after a cancelled run");
            await QueryPriority(folder,check);
            await PauseWhileQueued(folder,check);
            var invalid=new Fixture(folder,"invalid");bool badLimit=false;
            try{await invalid.Pass.RunAsync(new(0,TimeSpan.FromSeconds(1)),invalid.Host(invalid.Commit));}catch(ArgumentOutOfRangeException){badLimit=true;}
            check(badLimit,"invalid pass limits reject before any work admission");
        }
        finally{SqliteConnection.ClearAllPools();Directory.Delete(folder,true);}
    }
    static async Task QueryPriority(string folder,Action<bool,string> check)
    {
        var f=new Fixture(folder,"query");f.Add("a");f.Add("b");var entered=Signal();var release=Signal();var queryDone=Signal();bool queryPending=false;int executed=0;
        using var root=new BackendOrchestrator(governor:new ResourceGovernor(()=>new(1,1,1024,1024,0,"fixture"),()=>new(1,1024,1024,1024,1024)));
        var running=f.Pass.RunAsync(WorkPassOptions.Manual,new()
        {
            Wait=async ct=>{if(queryPending)await queryDone.Task.WaitAsync(ct);},
            Execute=async(work,continuing,ct)=>
            {
                using var admission=await root.AcquireAsync(BackendWorkKind.Text,ct);executed++;
                if(executed==1){entered.SetResult();await release.Task;}
                return f.Commit(work,continuing);
            }
        });
        await entered.Task;queryPending=true;var request=root.AcquireAsync(BackendWorkKind.Query);release.SetResult();
        using var query=await request.WaitAsync(TimeSpan.FromSeconds(10));await Until(()=>CrossDomainDispatcher.ForGraph(f.Graph).Snapshot.Active==0);
        check(executed==1&&!running.IsCompleted&&root.Snapshot is {Active:1,Waiting:0},"query uses actual admission between global quanta while background waits without holding an ordering turn");
        query.Dispose();queryPending=false;queryDone.SetResult();await running;
        check(executed==2&&root.Snapshot.Active==0&&root.Snapshot.Reservations.MemoryBytes==0,"background resumes after query and returns every physical reservation");
    }
    static async Task PauseWhileQueued(string folder,Action<bool,string> check)
    {
        var f=new Fixture(folder,"pause");f.Add("a");var ordering=CrossDomainDispatcher.ForGraph(f.Graph);
        var selected=f.Dispatcher.NextForDispatch(f.Budget)!;using var blocker=await ordering.EnterAsync(selected);
        bool paused=false;int executed=0;var waiting=Signal();var resume=Signal();
        var running=f.Pass.RunAsync(WorkPassOptions.Manual,new()
        {
            Wait=async ct=>{if(paused){waiting.TrySetResult();await resume.Task.WaitAsync(ct);}},CanExecute=()=>!paused,
            Execute=(work,continuing,_)=>{executed++;return Task.FromResult(f.Commit(work,continuing));}
        });
        await Until(()=>ordering.Snapshot.Waiting==1);paused=true;blocker.Dispose();await waiting.Task.WaitAsync(TimeSpan.FromSeconds(10));
        check(executed==0&&ordering.Snapshot.Active==0,"pause arriving during ordering wait releases the granted turn before parking the pass");
        paused=false;resume.SetResult();await running;check(executed==1,"paused pass resumes the same pending source without losing its plan");
    }
    sealed class Fixture
    {
        public readonly Clock Clock=new();public readonly DurableWorkGraph Graph;public readonly DurableWorkDispatcher Dispatcher;public readonly AutomaticWorkPolicy Wake;public readonly WorkPassCoordinator Pass;
        public WorkBudget Budget {get;}=new(1,1024,1024,1024,1024);
        public Fixture(string folder,string name)
        {Graph=new(Path.Combine(folder,name+".sqlite"),Clock);Dispatcher=new(Graph);Wake=new(Clock);Pass=new(Graph,Dispatcher,Wake,Clock,()=>Budget);}
        public string Add(string name,WorkDispatchRoute route=WorkDispatchRoute.Text,bool register=true)
        {Graph.Bind(name,new(name+".txt",name,"fixture",1,1),"profile");string id=Graph.Enqueue(name,"unit");Graph.Schedule(id,new("unit",10,new(MemoryBytes:1)));if(register)Dispatcher.Register(name,route);return id;}
        public WorkUnitOutcome Commit(WorkDispatch work,bool continuing)
        {var lease=Graph.ClaimScheduled(work.Work.Id,Budget)??throw new Exception("No actual graph lease");Graph.Complete(lease,"fixture-output",()=>true);return new(WorkUnitState.Committed);}
        public WorkPassHost Host(Func<WorkDispatch,bool,WorkUnitOutcome> execute,Action<WorkPassProgress>? progress=null)=>new()
        {Wait=_=>Task.CompletedTask,Execute=(work,continuing,_)=>Task.FromResult(execute(work,continuing)),Progress=progress};
    }
    sealed class Clock:TimeProvider
    {
        long stamp;public override long TimestampFrequency=>1000;public override long GetTimestamp()=>stamp;
        public override DateTimeOffset GetUtcNow()=>DateTimeOffset.FromUnixTimeMilliseconds(100000000+stamp);
        public void Advance(int milliseconds)=>stamp+=milliseconds;
    }
}
