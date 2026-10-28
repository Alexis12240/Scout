using Scout.Core;

static class PollChecks
{
    public static async Task Run(Action<bool,string> check)
    {
        var clock=new Clock();var poll=new MaintenancePollPolicy(clock);int calls=0;
        Task<bool> Idle(CancellationToken _){calls++;return Task.FromResult(false);}
        for(int i=0;i<86400;i++){await poll.RunAsync(Idle);clock.Advance(1);}
        check(calls<1450&&calls>1400,"24 simulated idle hours cap physical probes at about one per minute instead of 86400");
        check(poll.Snapshot is {Active:false,Failed:0}&&poll.Snapshot.Skipped>84000,"idle ticks skip callbacks without holding active work");
        poll.Wake();check(await poll.RunAsync(Idle)==MaintenancePollResult.Idle,"new catalog revision immediately wakes a sleeping probe");
        check(await poll.RunAsync(Idle)==MaintenancePollResult.Skipped,"empty result starts a new cooldown");
        poll.Wake();int advanced=0;
        Task<bool> Progress(CancellationToken _){advanced++;return Task.FromResult(true);}
        for(int i=0;i<10;i++)await poll.RunAsync(Progress);
        check(advanced==10,"active backlog retains throughput without idle backoff");
        await poll.RunAsync(Idle);
        check(poll.Snapshot.NextAttempt==clock.GetUtcNow().AddSeconds(2),"real progress resets the empty streak");
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        poll.Wake();var slow=poll.RunAsync(async _=>{entered.SetResult();await release.Task;return false;});
        await entered.Task;
        poll.Wake();
        var duplicates=await Task.WhenAll(Enumerable.Range(0,50).Select(_=>poll.RunAsync(Idle)));
        check(duplicates.All(r=>r==MaintenancePollResult.Skipped)&&poll.Snapshot.Active,"concurrent ticks never overlap a physically active probe");
        release.SetResult();await slow;
        check(await poll.RunAsync(Idle)==MaintenancePollResult.Idle,"wake received during an old empty probe is not lost at completion");
        poll.Wake();bool failed=false;
        try{await poll.RunAsync(_=>throw new IOException("fixture"));}catch(IOException){failed=true;}
        check(failed&&poll.Snapshot is {Active:false,Failed:1},"probe exception propagates and releases active ownership");
        check(await poll.RunAsync(Idle)==MaintenancePollResult.Skipped,"failing probe does not repeat at the next timer tick");
        clock.Advance(30);check(await poll.RunAsync(Idle)==MaintenancePollResult.Idle,"failed probe retries after its bounded delay");
        using var stop=new CancellationTokenSource();poll.Wake();entered=new(TaskCreationOptions.RunContinuationsAsynchronously);release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        slow=poll.RunAsync(async ct=>{entered.SetResult();await release.Task;ct.ThrowIfCancellationRequested();return false;},stop.Token);
        await entered.Task;stop.Cancel();
        check(poll.Snapshot.Active&&await poll.RunAsync(Idle)==MaintenancePollResult.Skipped,"cancel-insensitive callback retains ownership until it physically returns");
        release.SetResult();bool cancelled=false;try{await slow;}catch(OperationCanceledException){cancelled=true;}
        check(cancelled&&!poll.Snapshot.Active&&poll.Snapshot.Failed==1,"caller cancellation drains without inventing a maintenance failure");
        check(await poll.RunAsync(Idle)==MaintenancePollResult.Idle,"resumed scope is not delayed by its predecessor cancellation");
        var other=new MaintenancePollPolicy(clock);
        check(await other.RunAsync(Progress)==MaintenancePollResult.Advanced,"PDF hash and MFT lanes keep independent cooldowns");
        var before=poll.Snapshot.Started;using var preCancelled=new CancellationTokenSource();preCancelled.Cancel();
        try{await poll.RunAsync(Idle,preCancelled.Token);}catch(OperationCanceledException){}
        check(poll.Snapshot.Started==before,"pre-cancelled ticks never invoke maintenance");
    }
    sealed class Clock:TimeProvider
    {
        DateTimeOffset now=DateTimeOffset.FromUnixTimeSeconds(100000);
        public override DateTimeOffset GetUtcNow()=>now;
        public void Advance(int seconds)=>now=now.AddSeconds(seconds);
    }
}
