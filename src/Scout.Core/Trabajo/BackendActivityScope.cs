namespace Scout.Core;

/// <summary>Tracks admitted host operations until their async cleanup completes.
/// Shutdown rejects new work, then drains without blocking the dispatcher.</summary>
public sealed class BackendActivityScope
{
    readonly object gate=new();
    readonly TaskCompletionSource drained=new(TaskCreationOptions.RunContinuationsAsynchronously);
    int active;bool closing;
    public int Active {get{lock(gate)return active;}}
    public bool Closing {get{lock(gate)return closing;}}
    bool Enter(){lock(gate){if(closing)return false;active++;return true;}}
    void Leave(){lock(gate){active--;if(closing&&active==0)drained.TrySetResult();}}
    public Task RunAsync(Func<Task> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);return Enter()?Execute(operation):Task.CompletedTask;
    }
    async Task Execute(Func<Task> operation){try{await operation();}finally{Leave();}}
    public Task<T> RunAsync<T>(Func<Task<T>> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);return Enter()?Execute(operation):Task.FromCanceled<T>(new CancellationToken(true));
    }
    async Task<T> Execute<T>(Func<Task<T>> operation){try{return await operation();}finally{Leave();}}
    public Task DrainAsync()
    {
        lock(gate){closing=true;if(active==0)drained.TrySetResult();return drained.Task;}
    }
}
