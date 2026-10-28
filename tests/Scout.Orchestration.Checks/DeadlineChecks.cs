using Scout.Core;
static class DeadlineChecks
{
    public static async Task Run(Action<bool,string> check)
    {
        var clock=new Clock();var governor=new ResourceGovernor(()=>new(1,1,1024,1024,40,"fixture"),()=>new(1,100,100,100,100));
        using var root=new BackendOrchestrator(governor:governor,clock:clock,refresh:TimeSpan.FromMilliseconds(250));
        var request=root.AcquireAsync(BackendWorkKind.Extraction);
        check(clock.Due==40,"admission timer targets the 40ms resource deadline instead of rounding it to 250ms");
        clock.Advance(39);check(!request.IsCompleted,"deadline scheduling never grants work before its resource delay");
        clock.Advance(1);using var admission=await request.WaitAsync(TimeSpan.FromSeconds(1));
        check(root.Snapshot.Active==1&&clock.Due is null,"due admission runs and disarms the idle timer without a polling loop");
        admission.Dispose();int callbacks=clock.Callbacks;
        clock.Advance(86400000);
        check(clock.Callbacks==callbacks&&clock.Due is null,"24 hours of idle admission time do not invoke the orchestrator timer");
        check(root.Snapshot is {Active:0,Waiting:0}&&root.Snapshot.Reservations.MemoryBytes==0,"idle orchestrator retains no work reservations after physical release");
    }
    sealed class Clock:TimeProvider
    {
        long stamp;Timer? timer;
        public long? Due=>timer?.Due;
        public int Callbacks;
        public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>stamp;
        public override ITimer CreateTimer(TimerCallback callback,object? state,TimeSpan dueTime,TimeSpan period)
        {timer=new(this,callback,state);timer.Change(dueTime,period);return timer;}
        public void Advance(long milliseconds){stamp+=milliseconds;timer?.Fire();}
        sealed class Timer(Clock clock,TimerCallback callback,object? state):ITimer
        {
            long? next;bool disposed;
            public long? Due=>next is {} time?Math.Max(0,time-clock.stamp):null;
            public bool Change(TimeSpan dueTime,TimeSpan period){next=dueTime==Timeout.InfiniteTimeSpan?null:clock.stamp+(long)dueTime.TotalMilliseconds;return !disposed;}
            public void Fire(){if(!disposed&&next is {} time&&time<=clock.stamp){next=null;clock.Callbacks++;callback(state);}}
            public void Dispose(){disposed=true;next=null;}
            public ValueTask DisposeAsync(){Dispose();return ValueTask.CompletedTask;}
        }
    }
}
