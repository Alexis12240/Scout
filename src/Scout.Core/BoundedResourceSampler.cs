namespace Scout.Core;

public sealed record ResourceSampleResult<T>(bool Available,T Value,string? Error);

/// <summary>A slow non-cancellable system counter can occupy at most one worker.
/// Callers retain a deadline; a timeout does not start another counter query.</summary>
public sealed class BoundedResourceSampler<T>
{
    readonly object gate=new();Task<T>? pending;
    public async Task<ResourceSampleResult<T>> SampleAsync(Func<T> read,TimeSpan timeout,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(read);if(timeout<=TimeSpan.Zero)throw new ArgumentOutOfRangeException(nameof(timeout));
        token.ThrowIfCancellationRequested();Task<T> sample;
        lock(gate)
        {
            if(pending is null)
            {
                pending=Task.Run(read);
                _=pending.ContinueWith(t=>{_=t.Exception;},CancellationToken.None,TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            }
            sample=pending;
        }
        try{return new(true,await sample.WaitAsync(timeout,token).ConfigureAwait(false),null);}
        catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
        catch(TimeoutException){return new(false,default!,"El contador no respondió dentro del plazo; muestra no disponible.");}
        catch(Exception error){return new(false,default!,error.Message);}
        finally{if(sample.IsCompleted)lock(gate){if(ReferenceEquals(pending,sample))pending=null;}}
    }
}
