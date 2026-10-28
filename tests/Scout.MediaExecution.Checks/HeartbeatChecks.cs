using Scout.Core;

static class HeartbeatChecks
{
    static TaskCompletionSource Signal()=>new(TaskCreationOptions.RunContinuationsAsynchronously);
    public static async Task Run(string root,Action<bool,string> check)
    {
        var clock=new Clock();using var f=await Fixture.Create(root,"heartbeat",clock:clock,leaseDuration:TimeSpan.FromSeconds(40));
        var entered=Signal();var release=Signal();
        f.Run=async(_,lease,checkpoint,ct)=>{entered.TrySetResult();await release.Task;checkpoint();await f.Process(lease,checkpoint,ct);return true;};
        var running=f.Execute();await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        check(clock.Active==2,"core lifecycle owns both job and graph heartbeat timers during slow runtime work");
        clock.Advance(TimeSpan.FromSeconds(60));release.TrySetResult();
        var result=await running.WaitAsync(TimeSpan.FromSeconds(10));
        check(result.PublishedNow&&f.JobState()=="committed","independent heartbeat keeps a slow runtime job alive past its original lease deadline");
        check(clock.Active==0,"job and graph timers drain before the media unit returns");
        clock.Advance(TimeSpan.FromMinutes(5));check(f.JobState()=="committed","retired heartbeat callbacks cannot alter a completed media job");
    }
    sealed class Clock:TimeProvider
    {
        readonly DateTimeOffset origin=DateTimeOffset.UtcNow;readonly List<Timer> timers=[];long elapsed;
        public int Active=>timers.Count(t=>!t.Disposed);
        public override DateTimeOffset GetUtcNow()=>origin.AddMilliseconds(elapsed);
        public override ITimer CreateTimer(TimerCallback callback,object? state,TimeSpan dueTime,TimeSpan period)
        {var timer=new Timer(this,callback,state,dueTime,period);timers.Add(timer);return timer;}
        public void Advance(TimeSpan amount)
        {
            long target=elapsed+(long)amount.TotalMilliseconds;
            while(elapsed<target){elapsed=Math.Min(target,elapsed+1000);foreach(var timer in timers.ToArray())if(!timer.Disposed&&timer.Next<=elapsed)timer.Tick();}
        }
        sealed class Timer:ITimer
        {
            readonly Clock owner;readonly TimerCallback callback;readonly object? state;long period;public long Next;public bool Disposed;
            public Timer(Clock owner,TimerCallback callback,object? state,TimeSpan due,TimeSpan period){this.owner=owner;this.callback=callback;this.state=state;Change(due,period);}
            public bool Change(TimeSpan dueTime,TimeSpan period)
            {if(Disposed)return false;Next=dueTime==Timeout.InfiniteTimeSpan?long.MaxValue:owner.elapsed+(long)dueTime.TotalMilliseconds;this.period=period==Timeout.InfiniteTimeSpan?long.MaxValue:(long)period.TotalMilliseconds;return true;}
            public void Tick(){Next=period==long.MaxValue?long.MaxValue:owner.elapsed+period;callback(state);}
            public void Dispose()=>Disposed=true;
            public ValueTask DisposeAsync(){Dispose();return ValueTask.CompletedTask;}
        }
    }
}
