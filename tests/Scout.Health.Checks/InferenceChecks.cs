using Scout.Core;
static class InferenceChecks
{
    public static async Task Run(Action<bool,string> check)
    {
        var health=new CoordinatorHealthSupervisor();var runtime=new Runtime();await using var inference=new InferenceCoordinator(runtime,2,health:health);
        ComponentHealthSnapshot Read(ScoutComponent kind)=>health.Snapshot.Components.Single(c=>c.Component==kind);
        runtime.Fail=true;try{await inference.TextAsync(["private text"],InferenceTextKind.Query);}catch(IOException){}
        await inference.ProfileAsync();
        check(Read(ScoutComponent.InferenceText).State==ComponentHealthState.Degraded&&Read(ScoutComponent.InferenceProfile).State==ComponentHealthState.Healthy,"profile verification cannot erase an inference-text failure");
        runtime.Fail=false;runtime.Block=true;using var stop=new CancellationTokenSource();
        var pending=inference.TextAsync(["cancelled text"],InferenceTextKind.Query,stop.Token);await runtime.Entered.Task;stop.Cancel();
        check(Read(ScoutComponent.InferenceText).Active==1,"health retains active ownership while a native-like call ignores cancellation");
        runtime.Release.SetResult();try{await pending;}catch(OperationCanceledException){}
        check(Read(ScoutComponent.InferenceText) is {Cancelled:1,Failed:1,State:ComponentHealthState.Degraded},"cancelled inference cannot clear its previous failure even if the runtime returns vectors");
        runtime.Block=false;await inference.TextAsync(["valid text"],InferenceTextKind.Query);
        check(Read(ScoutComponent.InferenceText) is {State:ComponentHealthState.Healthy,Recovered:1,Active:0},"valid supervised vectors recover inference without retiring the live runtime");
        runtime.Invalid=true;try{await inference.TextAsync(["invalid vector"],InferenceTextKind.Query);}catch(InvalidDataException){}
        check(Read(ScoutComponent.InferenceText).CurrentFailureClass==nameof(InvalidDataException),"successful runtime transport with invalid vectors still degrades inference health at the contract boundary");
        runtime.Invalid=false;await inference.TextAsync(["valid vector"],InferenceTextKind.Query);
        check(Read(ScoutComponent.InferenceText).Recovered==2,"only validated replacement vectors recover a malformed-output failure");
        bool failCreation=true;var owner=new InferenceSessionOwner<string,Session>(_=>failCreation?throw new IOException("private model path"):new Session(),x=>x,health:health);
        try{await owner.GetAsync("model");}catch(IOException){}
        check(Read(ScoutComponent.ModelCreation).State==ComponentHealthState.Degraded,"failed model facade construction remains visible when no model session exists");
        failCreation=false;var session=await owner.GetAsync("model");
        check(Read(ScoutComponent.ModelCreation).Recovered==1,"successful replacement model creation recovers the construction component only");
        session.FailRetirement=true;try{await owner.RetireAsync();}catch(IOException){}
        check(Read(ScoutComponent.ModelRetirement).CurrentFailureClass==nameof(IOException)&&owner.Current is null,"retirement failure remains visible after the current session reference is removed");
        try{await owner.GetAsync("replacement");}catch(IOException){}
        check(Read(ScoutComponent.ModelRetirement).State==ComponentHealthState.Degraded,"failed retirement fence cannot be relabeled healthy by requesting a replacement");
        // The existing owner deliberately preserves the failed retirement task. Observe
        // its closing failure here instead of weakening that production safety fence.
        try{await owner.CloseAsync();}catch(IOException){}
    }
    sealed class Runtime:IInferenceRuntime
    {
        public bool Fail,Block,Invalid;public readonly TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously),Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<InferenceProfile> ProfileAsync(CancellationToken token)=>Task.FromResult(new InferenceProfile("synthetic",2));
        public async Task<float[][]> TextAsync(string[] texts,InferenceTextKind kind,CancellationToken token)
        {if(Fail)throw new IOException("private input");if(Block){Entered.TrySetResult();await Release.Task;}return texts.Select(_=>new float[]{Invalid?0:1,0}).ToArray();}
        public Task<InferenceMediaBatch> MediaAsync(byte[] bytes,InferenceMediaKind kind,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
    }
    sealed class Session:IAsyncDisposable
    {public bool FailRetirement;public ValueTask DisposeAsync()=>FailRetirement?ValueTask.FromException(new IOException("private teardown")):ValueTask.CompletedTask;}
}
