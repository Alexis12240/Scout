using System;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
namespace Scout;

/// <summary>
/// One checkpoint writer can overlap the next inference. The caller must check
/// its document signature inside save, immediately before starting the write.
/// Always flush or asynchronously dispose, including exceptional/cancelled paths.
/// </summary>
internal sealed class SemanticBatchPipeline : IAsyncDisposable
{
    readonly SemaphoreSlim gate=new(1);
    readonly object lifecycle=new();
    Task? pending,disposal;
    ExceptionDispatchInfo? failure;
    bool closed;

    internal Task QueueSaveAsync(Func<CancellationToken,Task> save,CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(save);
        return QueueCore(()=>save,token);
    }
    // Optional budget/snapshot overload. Only the single writer owns a copy;
    // the caller must retain the input unchanged until QueueSaveAsync returns.
    internal Task QueueSaveAsync(float[][] vectors,Func<float[][],CancellationToken,Task> save,CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(save);Validate(vectors);
        return QueueCore(()=>
        {
            Validate(vectors);var snapshot=vectors.Select(v=>v.ToArray()).ToArray();Validate(snapshot);
            return cancellation=>save(snapshot,cancellation);
        },token);
    }
    static void Validate(float[][] vectors)
    {
        if(vectors is null||vectors.Length is <1 or >8||vectors.Any(v=>v is null||v.Length!=256||v.Any(n=>!float.IsFinite(n))))
            throw new ArgumentException("El checkpoint admite de uno a ocho vectores finitos de 256 dimensiones.",nameof(vectors));
    }
    async Task QueueCore(Func<Func<CancellationToken,Task>> makeSave,CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref closed),this);
        // Do not abandon a previous write merely because the next request was
        // cancelled. Its completion/failure must be observed before returning.
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await DrainPending().ConfigureAwait(false);
            ObjectDisposedException.ThrowIf(Volatile.Read(ref closed),this);
            failure?.Throw();token.ThrowIfCancellationRequested();
            var save=makeSave();
            pending=Task.Run(async()=>
            {
                token.ThrowIfCancellationRequested();
                await save(token).ConfigureAwait(false);
            },CancellationToken.None);
        }
        finally{gate.Release();}
    }
    // Call at safe inference boundaries. Only completed tasks are inspected;
    // this never synchronously waits for an in-flight checkpoint.
    internal void ThrowIfFailed()
    {
        Volatile.Read(ref failure)?.Throw();
        var saving=Volatile.Read(ref pending);
        if(saving is {IsCompleted:true})saving.GetAwaiter().GetResult();
    }
    internal async Task FlushAsync()
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try{await DrainPending().ConfigureAwait(false);}
        finally{gate.Release();}
    }
    async Task DrainPending()
    {
        var saving=pending;if(saving is null)return;
        try{await saving.ConfigureAwait(false);}
        catch(Exception error){failure??=ExceptionDispatchInfo.Capture(error);throw;}
        finally{pending=null;}
    }
    public ValueTask DisposeAsync()
    {
        lock(lifecycle)
        {
            if(disposal is null){Volatile.Write(ref closed,true);disposal=FlushAsync();}
            return new ValueTask(disposal);
        }
    }
    // Alternative to await using when retaining both an inference exception
    // and a simultaneous checkpoint exception is important to the host.
    internal static async Task RunAsync(Func<SemanticBatchPipeline,Task> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);var pipeline=new SemanticBatchPipeline();
        Exception? processing=null,saving=null;
        try{await operation(pipeline).ConfigureAwait(false);}catch(Exception error){processing=error;}
        try{await pipeline.DisposeAsync().ConfigureAwait(false);}catch(Exception error){saving=error;}
        if(processing is not null&&saving is not null&&!ReferenceEquals(processing,saving))
            throw new AggregateException("Fallaron el procesamiento y el guardado del checkpoint.",processing,saving);
        if(processing is not null)ExceptionDispatchInfo.Capture(processing).Throw();
        if(saving is not null)ExceptionDispatchInfo.Capture(saving).Throw();
    }
}
