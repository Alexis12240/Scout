using Scout.Core;
static class SessionOwnerChecks
{
    public static async Task Run(Action<bool,string> check)
    {
        var sessions=new List<Session>();
        var owner=new InferenceSessionOwner<string,Session>(key=>{var s=new Session(key);sessions.Add(s);return s;},key=>key);
        var first=await owner.GetAsync("a");
        check(ReferenceEquals(first,await owner.GetAsync("a"))&&sessions.Count==1,"same configuration reuses the owned model session");
        var retire=owner.RetireAsync();await first.Started.Task;
        check(owner.Current is null&&!retire.IsCompleted&&owner.Snapshot.Retiring,"retirement detaches session but waits for physical runtime drain");
        var replacement=owner.GetAsync("b");
        using(var cancel=new CancellationTokenSource())
        {
            var waiter=owner.GetAsync("cancelled",cancel.Token);cancel.Cancel();bool rejected=false;
            try{await waiter;}catch(OperationCanceledException){rejected=true;}
            check(rejected&&!retire.IsCompleted&&sessions.Count==1,"cancelling a queued acquisition cannot cancel another session's retirement");
        }
        first.Finish.TrySetResult();await retire;var second=await replacement;
        check(second.Key=="b"&&sessions.Count==2&&first.Disposed,"replacement starts only after the prior runtime physically retires");
        var same=await owner.GetAsync("b");check(ReferenceEquals(second,same),"replacement session becomes the shared current owner");
        var close=owner.CloseAsync();await second.Started.Task;
        bool closed=false;try{await owner.GetAsync("c");}catch(ObjectDisposedException){closed=true;}
        check(closed&&!close.IsCompleted,"shutdown rejects admission while still awaiting active retirement");
        second.Finish.TrySetResult();await close;
        check(owner.Snapshot is {Loaded:false,Closing:true,Created:2,Retired:2,Waiting:0},"shutdown drains all model lifetimes and reports stable ownership counters");
        await owner.DisposeAsync();check(sessions.Count==2,"repeated owner disposal cannot create or retire another model");
        var idleClock=new Clock();
        var idleSession=new Session("idle");idleSession.Finish.TrySetResult();
        await using(var idleOwner=new InferenceSessionOwner<string,Session>(_=>idleSession,key=>key,clock:idleClock))
        {
            await idleOwner.GetAsync("idle");
            check(!await idleOwner.RetireIfIdleAsync(new(TimeSpan.FromMinutes(5),false,false,false),_=>false),"stale host idle snapshot cannot retire a newly acquired model");
            idleClock.Advance(120);
            check(!await idleOwner.RetireIfIdleAsync(new(TimeSpan.FromMinutes(2),true,false,false),_=>false),"idle policy preserves an active indexing session");
            check(!await idleOwner.RetireIfIdleAsync(new(TimeSpan.FromMinutes(2),false,false,true),_=>false),"idle policy preserves a query session");
            check(!await idleOwner.RetireIfIdleAsync(new(TimeSpan.FromMinutes(2),false,false,false),_=>true),"idle policy cannot retire a runtime with an admitted request");
            await idleOwner.GetAsync("idle");idleClock.Advance(20);
            check(!await idleOwner.RetireIfIdleAsync(new(TimeSpan.FromSeconds(20),true,true,false),_=>false),"pause retains its idle grace period");
            idleClock.Advance(11);
            check(await idleOwner.RetireIfIdleAsync(new(TimeSpan.FromSeconds(31),true,true,false),_=>false)&&idleSession.Disposed,"paused idle model retires under domain policy after its grace period");
        }
        check(WorkerIdlePolicy.ComputeTimeout(recentInteractiveQuery:true,onBattery:false,highMemoryPressure:false)==WorkerIdlePolicy.InteractiveGrace
            &&WorkerIdlePolicy.ComputeTimeout(recentInteractiveQuery:false,onBattery:false,highMemoryPressure:false)==WorkerIdlePolicy.BackgroundOrConstrainedGrace
            &&WorkerIdlePolicy.ComputeTimeout(recentInteractiveQuery:true,onBattery:true,highMemoryPressure:false)==WorkerIdlePolicy.BackgroundOrConstrainedGrace
            &&WorkerIdlePolicy.ComputeTimeout(recentInteractiveQuery:true,onBattery:false,highMemoryPressure:true)==WorkerIdlePolicy.CriticalOrPausedGrace,
            "smart worker idle policy keeps warm interactive grace on AC/healthy RAM, tightens grace for background/battery, and retires immediately on critical memory pressure");
        check(HiddenEngineRest.Rests(false,false,true,TimeSpan.FromMinutes(14))&&!HiddenEngineRest.Rests(false,false,true,TimeSpan.FromMinutes(15))
            &&!HiddenEngineRest.Rests(false,false,false,TimeSpan.FromMinutes(5))&&!HiddenEngineRest.Rests(true,false,true,TimeSpan.Zero)&&!HiddenEngineRest.Rests(false,true,true,TimeSpan.Zero),
            "hidden, an unloaded model gathers new files for five minutes, fifteen on battery; opening Scout or a loaded model never waits");
        // An hour on battery with one new file every two minutes: how often is the model loaded?
        int loadsInAnHour=0;var lastPass=TimeSpan.FromHours(-1);
        for(var at=TimeSpan.Zero;at<TimeSpan.FromHours(1);at+=TimeSpan.FromMinutes(2))
            if(!HiddenEngineRest.Rests(false,false,true,at-lastPass)){loadsInAnHour++;lastPass=at;}
        check(loadsInAnHour==4,$"thirty new files in an hour load the model four times, not thirty ({loadsInAnHour})");
        var adaptiveClock=new Clock();var adaptiveSession=new Session("adaptive");adaptiveSession.Finish.TrySetResult();
        await using(var adaptiveOwner=new InferenceSessionOwner<string,Session>(_=>adaptiveSession,key=>key,clock:adaptiveClock))
        {
            await adaptiveOwner.GetAsync("adaptive");
            adaptiveClock.Advance(91);
            check(await adaptiveOwner.RetireIfIdleAsync(new(TimeSpan.FromSeconds(91),false,false,false){IdleTimeoutOverride=WorkerIdlePolicy.BackgroundOrConstrainedGrace},_=>false)&&adaptiveSession.Disposed,
                "adaptive idle override retires constrained/background worker after 90 s");
        }
        var pressureClock=new Clock();var pressureSession=new Session("pressure");pressureSession.Finish.TrySetResult();
        await using(var pressureOwner=new InferenceSessionOwner<string,Session>(_=>pressureSession,key=>key,clock:pressureClock))
        {
            await pressureOwner.GetAsync("pressure");
            pressureClock.Advance(1);
            check(await pressureOwner.RetireIfIdleAsync(new(TimeSpan.FromSeconds(1),false,false,false){IdleTimeoutOverride=WorkerIdlePolicy.CriticalOrPausedGrace},_=>false)&&pressureSession.Disposed,
                "critical memory pressure or pause retires idle worker immediately");
        }
        var choices=new Dictionary<string,Session>();
        await using(var configured=new InferenceSessionOwner<string,Session>(key=>{var s=new Session(key);s.Finish.TrySetResult();choices[key]=s;return s;},key=>key))
        {
            await configured.GetAsync("first-profile");var next=await configured.GetAsync("second-profile");
            check(choices["first-profile"].Disposed&&next.Key=="second-profile"&&configured.Snapshot.Retired==1,"configuration changes retire the previous profile before replacement");
        }
        var queuedSession=new Session("queued");
        await using(var bounded=new InferenceSessionOwner<string,Session>(key=>key=="queued"?queuedSession:new Session(key),key=>key,1))
        {
            await bounded.GetAsync("queued");var pendingRetirement=bounded.RetireAsync();await queuedSession.Started.Task;
            var admitted=bounded.GetAsync("next");bool rejected=false;
            try{await bounded.GetAsync("overflow");}catch(InvalidOperationException){rejected=true;}
            check(rejected&&bounded.Snapshot.Waiting==1,"session acquisition queue remains bounded during a slow retirement");
            queuedSession.Finish.TrySetResult();await pendingRetirement;var ready=await admitted;ready.Finish.TrySetResult();
        }
        int attempts=0;var createdAfterFailure=new Session("recovered");createdAfterFailure.Finish.TrySetResult();
        await using(var factoryOwner=new InferenceSessionOwner<string,Session>(_=>++attempts==1?throw new IOException("private fixture content"):createdAfterFailure,key=>key))
        {
            bool rejected=false;try{await factoryOwner.GetAsync("config");}catch(IOException){rejected=true;}
            check(rejected&&factoryOwner.Snapshot is {Failed:1,Created:0,Loaded:false,LastFailureClass:"IOException"},"creation failures retain only an error class and leave no phantom loaded session");
            check(ReferenceEquals(createdAfterFailure,await factoryOwner.GetAsync("config")),"a failed facade construction can retry without bypassing a runtime retirement failure");
        }
        var broken=new Session("broken"){Fail=true};var failureOwner=new InferenceSessionOwner<string,Session>(_=>broken,key=>key);
        await failureOwner.GetAsync("broken");broken.Finish.TrySetResult();bool failed=false;
        try{await failureOwner.GetAsync("next");}catch(IOException){failed=true;}
        check(failed&&failureOwner.Snapshot.Created==1&&failureOwner.Snapshot.Failed==1,"failed retirement prevents unsafe replacement and records the failure");
        failed=false;try{await failureOwner.GetAsync("next");}catch(IOException){failed=true;}
        check(failed&&failureOwner.Current is null,"unknown runtime shutdown state remains fenced on subsequent acquisitions");
        try{await failureOwner.DisposeAsync();}catch(IOException){}
    }
    sealed class Clock:TimeProvider
    {
        long now;public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>now;
        public void Advance(int seconds)=>now+=seconds*1000L;
    }
    sealed class Session(string key):IAsyncDisposable
    {
        public string Key=key;public bool Disposed,Fail;
        public TaskCompletionSource Started=new(TaskCreationOptions.RunContinuationsAsynchronously),Finish=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async ValueTask DisposeAsync(){Started.TrySetResult();await Finish.Task;if(Fail)throw new IOException("fixture");Disposed=true;}
    }
}
