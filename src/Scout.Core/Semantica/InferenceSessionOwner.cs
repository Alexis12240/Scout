namespace Scout.Core;

public sealed record InferenceSessionActivity(TimeSpan Idle,bool Indexing,bool Paused,bool Querying)
{
    public TimeSpan? IdleTimeoutOverride { get; init; }
}

public static class WorkerIdlePolicy
{
    public static readonly TimeSpan InteractiveGrace = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan BackgroundOrConstrainedGrace = TimeSpan.FromSeconds(90);
    public static readonly TimeSpan CriticalOrPausedGrace = TimeSpan.Zero;

    public static TimeSpan ComputeTimeout(bool recentInteractiveQuery, bool onBattery, bool highMemoryPressure)
    {
        if (highMemoryPressure)
        {
            return CriticalOrPausedGrace;
        }
        if (onBattery || !recentInteractiveQuery)
        {
            return BackgroundOrConstrainedGrace;
        }
        return InteractiveGrace;
    }
}

/// <summary>With Scout hidden nobody is waiting for a new file to be found by its meaning. One file every
/// few minutes used to load the model again each time, so it was never really gone: the work is
/// gathered and the model loads once for all of it.</summary>
public static class HiddenEngineRest
{
    public static readonly TimeSpan PluggedIn = TimeSpan.FromMinutes(5), OnBattery = TimeSpan.FromMinutes(15);

    /// <param name="sincePass">Since the last pass that used the model and left nothing to read.</param>
    public static bool Rests(bool visible, bool engineLoaded, bool battery, TimeSpan sincePass)
        => !visible && !engineLoaded && sincePass >= TimeSpan.Zero && sincePass < (battery ? OnBattery : PluggedIn);

    /// <summary>A finished pass gives the model back at once when Scout is hidden, unless somebody searched
    /// a moment ago and may come back.</summary>
    public static bool LeavesAfterPass(bool visible, TimeSpan sinceSearch)
        => !visible && sinceSearch > WorkerIdlePolicy.InteractiveGrace;
}

public sealed record InferenceSessionOwnerSnapshot(bool Loaded,bool Closing,int Waiting,long Created,long Retired,long Failed)
{
    public bool Retiring {get;init;}
    public string? LastFailureClass {get;init;}
}

/// <summary>Owns replacement and physical retirement of model sessions independently
/// of presentation. Configuration is captured per acquisition; a replacement never
/// overlaps retirement. Cancelling a waiter cannot cancel someone else's retirement.</summary>
public sealed class InferenceSessionOwner<TOptions,TSession> : IAsyncDisposable where TSession:class,IAsyncDisposable
{
    readonly object state=new();
    readonly SemaphoreSlim transition=new(1);
    readonly Func<TOptions,TSession> create;
    readonly Func<TOptions,string> key;
    readonly int capacity;
    readonly TimeProvider clock;
    long lastAcquired;
    string? failureClass;
    TSession? current;
    string? currentKey;
    Task retirement=Task.CompletedTask;
    bool closing, closeFinished, transitionDisposed;
    int waiting, transitionUsers;
    long created,retired,failed;
    Task? close;
    public InferenceSessionOwner(Func<TOptions,TSession> create,Func<TOptions,string> key,int capacity=32,TimeProvider? clock=null,CoordinatorHealthSupervisor? health=null)
    {
        Health=health??new();
        ArgumentNullException.ThrowIfNull(create);ArgumentNullException.ThrowIfNull(key);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity,1);this.create=create;this.key=key;this.capacity=capacity;this.clock=clock??TimeProvider.System;
    }
    public CoordinatorHealthSupervisor Health {get;}
    public TSession? Current {get{lock(state)return current;}}
    public InferenceSessionOwnerSnapshot Snapshot {get{lock(state)return new(current is not null,closing,waiting,created,retired,failed){Retiring=!retirement.IsCompleted,LastFailureClass=failureClass};}}
    public Task Retirement {get{lock(state)return retirement;}}
    void TryDisposeTransition()
    {
        bool dispose = false;
        lock (state)
        {
            if (closing && closeFinished && transitionUsers == 0 && !transitionDisposed)
            {
                transitionDisposed = true;
                dispose = true;
            }
        }
        if (dispose)
            transition.Dispose();
    }
    public async Task<TSession> GetAsync(TOptions options,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();var requested=key(options);
        lock(state)
        {
            ObjectDisposedException.ThrowIf(closing,this);
            if(waiting>=capacity)throw new InvalidOperationException("La cola de sesiones del modelo está llena.");
            waiting++;
            transitionUsers++;
        }
        bool entered=false;
        try
        {
            await transition.WaitAsync(token).ConfigureAwait(false);entered=true;
            lock(state)ObjectDisposedException.ThrowIf(closing,this);
            TSession? previous;lock(state)previous=currentKey==requested?null:current;
            if(previous is not null)await RetireCurrentAsync().ConfigureAwait(false);
            // Preserve a failed retirement fence so unknown native teardown never
            // allows silent model replacement (see SessionOwnerChecks / InferenceChecks).
            await Retirement.WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            lock(state)
            {
                ObjectDisposedException.ThrowIf(closing,this);
                if(current is null)
                {
                    // Factory constructs the facade only; model loading belongs to
                    // the inference runtime's asynchronous, supervised operations.
                    using var health=Health.Begin(ScoutComponent.ModelCreation);
                    try{current=create(options)??throw new InvalidOperationException("La fábrica no devolvió una sesión.");health.Succeed();}
                    catch(Exception error){health.Fail(error);failed++;failureClass=error.GetType().Name;throw;}
                    currentKey=requested;created++;
                }
                lastAcquired=clock.GetTimestamp();
                return current;
            }
        }
        finally
        {
            if (entered)
                transition.Release();
            lock (state)
            {
                waiting--;
                transitionUsers--;
            }
            TryDisposeTransition();
        }
    }
    async Task RetireCurrentAsync()
    {
        TSession? previous;TaskCompletionSource? completion=null;
        lock(state)
        {
            previous=current;current=null;currentKey=null;
            if(previous is not null)
            {completion=new(TaskCreationOptions.RunContinuationsAsynchronously);retirement=completion.Task;}
        }
        if(previous is null){await Retirement.ConfigureAwait(false);return;}
        using var health=Health.Begin(ScoutComponent.ModelRetirement);
        try{await previous.DisposeAsync().ConfigureAwait(false);health.Succeed();lock(state)retired++;completion!.TrySetResult();}
        catch(Exception error){health.Fail(error);lock(state){failed++;failureClass=error.GetType().Name;}completion!.TrySetException(error);throw;}
    }
    public async Task RetireAsync()
    {
        lock (state)
        {
            if (transitionDisposed)
            {
                return;
            }
            transitionUsers++;
        }
        bool entered = false;
        try
        {
            await transition.WaitAsync().ConfigureAwait(false);
            entered = true;
            await RetireCurrentAsync().ConfigureAwait(false);
        }
        finally
        {
            if (entered)
                transition.Release();
            lock (state)
                transitionUsers--;
            TryDisposeTransition();
        }
    }
    public async Task<bool> RetireIfIdleAsync(InferenceSessionActivity activity,Func<TSession,bool> busy)
    {
        ArgumentNullException.ThrowIfNull(busy);
        TSession? expected;long acquisition;
        lock(state)
        {
            if(closing||transitionDisposed)return false;
            expected=current;acquisition=lastAcquired;
        }
        var timeout = activity.IdleTimeoutOverride ?? TimeSpan.FromSeconds(activity.Paused ? 30 : 60);
        if(expected is null||activity.Querying||activity.Indexing&&!activity.Paused
            ||activity.Idle<=timeout)return false;
        lock (state)
        {
            if (closing || transitionDisposed || !ReferenceEquals(current, expected) || acquisition != lastAcquired)
                return false;
            transitionUsers++;
        }
        bool entered = false;
        try
        {
            await transition.WaitAsync().ConfigureAwait(false);
            entered = true;
            lock(state)if(closing||!ReferenceEquals(current,expected)||acquisition!=lastAcquired
                ||clock.GetElapsedTime(lastAcquired)<=timeout)return false;
            if(busy(expected))return false;
            await RetireCurrentAsync().ConfigureAwait(false);return true;
        }
        finally
        {
            if (entered)
                transition.Release();
            lock (state)
                transitionUsers--;
            TryDisposeTransition();
        }
    }
    public Task CloseAsync()
    {
        TaskCompletionSource completion;
        lock(state)
        {
            if(close is not null)return close;
            closing=true;completion=new(TaskCreationOptions.RunContinuationsAsynchronously);close=completion.Task;
        }
        _=FinishCloseAsync(completion);
        return completion.Task;
    }
    async Task FinishCloseAsync(TaskCompletionSource completion)
    {
        try
        {
            await RetireAsync().ConfigureAwait(false);
            completion.TrySetResult();
        }
        catch(Exception error)
        {
            completion.TrySetException(error);
        }
        finally
        {
            lock (state)
                closeFinished = true;
            TryDisposeTransition();
        }
    }
    public ValueTask DisposeAsync()=>new(CloseAsync());
}
