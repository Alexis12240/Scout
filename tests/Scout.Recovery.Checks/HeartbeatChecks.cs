using Scout.Core;
static class HeartbeatChecks
{
    public static async Task Run(string folder,Action<bool,string> check)
    {
        var clock=new Clock();var graph=new DurableWorkGraph(Path.Combine(folder,"heartbeat.sqlite"),clock);
        string id=graph.Enqueue("long-model","embedding");var lease=graph.Claim(id)!;
        await using(var heartbeat=new WorkLeaseHeartbeat(graph,lease,clock:clock))
        {
            for(int n=0;n<40;n++)clock.Tick();
            check(graph.Claim(id) is null&&!heartbeat.Token.IsCancellationRequested,"independent renewal preserves graph ownership beyond ten minutes without progress callbacks");
            heartbeat.Complete("vectors",()=>true);clock.Tick();
            check(graph.Completed(id)&&!heartbeat.Token.IsCancellationRequested,"completion stops renewal before the owner is released");
        }
        id=graph.Enqueue("lost-owner","embedding");lease=graph.Claim(id)!;
        await using(var heartbeat=new WorkLeaseHeartbeat(graph,lease,clock:clock))
        {
            graph.Yield(lease,"fixture",TimeSpan.Zero);var replacement=graph.Claim(id)!;clock.Tick();
            bool rejected=false;try{heartbeat.Check();}catch(SemanticSourceChangedException){rejected=true;}
            check(rejected&&heartbeat.Token.IsCancellationRequested,"lost graph ownership cancels the long unit instead of silently continuing");
            graph.Complete(replacement,"new owner",()=>true);
            check(graph.Completed(id),"failed old renewal cannot release another owner's claim");
        }
        id=graph.Enqueue("caller-cancel","embedding");lease=graph.Claim(id)!;
        using var stop=new CancellationTokenSource();
        await using(var heartbeat=new WorkLeaseHeartbeat(graph,lease,stop.Token,clock))
        {
            stop.Cancel();check(heartbeat.Token.IsCancellationRequested,"caller cancellation reaches the long operation");
        }
        graph.Yield(lease,"disposed",TimeSpan.Zero);clock.Tick();
        check(graph.Claim(id) is not null,"disposed renewal cannot reclaim or mutate yielded work");
    }
    sealed class Clock:TimeProvider
    {
        DateTimeOffset now=DateTimeOffset.UtcNow;readonly List<Timer> timers=new();
        public override DateTimeOffset GetUtcNow()=>now;
        public override ITimer CreateTimer(TimerCallback callback,object? state,TimeSpan dueTime,TimeSpan period){var timer=new Timer(callback,state);timers.Add(timer);return timer;}
        public void Tick(){now+=TimeSpan.FromSeconds(20);foreach(var timer in timers.ToArray())timer.Fire();}
        sealed class Timer(TimerCallback callback,object? state):ITimer
        {
            bool disposed;public void Fire(){if(!disposed)callback(state);}
            public bool Change(TimeSpan dueTime,TimeSpan period)=>!disposed;
            public void Dispose()=>disposed=true;
            public ValueTask DisposeAsync(){Dispose();return ValueTask.CompletedTask;}
        }
    }
}
