using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
namespace Scout.Core;

public sealed record SemanticBatchEncoding(float[][] Vectors,int CacheHits,int DuplicateHits,int EncodedInputs);

public static class SemanticBatchEncoder
{
    public const int MaximumBatchSize = 32;
    // Full prepared strings participate in equality; a digest is not sufficient.
    readonly record struct Key(string Scope,string Profile,int Dimension,string Input);
    sealed class Batch
    {
        public readonly CancellationTokenSource Cancellation=new();
        public readonly TaskCompletionSource Completed=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Consumers;
        public bool Finished;
    }
    sealed class Flight(Batch batch)
    {
        public readonly Batch Batch=batch;
        public readonly TaskCompletionSource<float[]> Completion=new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    static readonly object Gate=new();
    static readonly Dictionary<Key,Flight> Flights=[];
    public static int InFlightConsumers { get { lock(Gate)return Flights.Values.Select(f=>f.Batch).Distinct().Sum(b=>b.Consumers); } }

    // The existing checkpoint writer still owns persistence. This registry
    // coordinates active requests only; it is neither a cache nor a durable lease.
    public static async Task<SemanticBatchEncoding> EncodeAsync(SemanticEmbeddingCache cache,string profile,int dimension,string[] inputs,
        Func<string[],CancellationToken,Task<float[][]>> encode,CancellationToken token,Func<IDisposable>? enterExternalWait=null)
    {
        if(inputs is null || inputs.Length is <1 or >MaximumBatchSize)throw new ArgumentException($"El lote debe contener entre uno y {MaximumBatchSize} textos.");
        var snapshot=inputs.ToArray();
        var cached=await Task.Run(()=>cache.Find(profile,dimension,snapshot,token),token).ConfigureAwait(false);
        var output=new float[snapshot.Length][];
        var missing=new Dictionary<string,Flight>(StringComparer.Ordinal);
        var owned=new List<(Key Key,Flight Flight)>();
        var foreign=new List<Flight>();
        token.ThrowIfCancellationRequested();
        var batch=new Batch();int duplicates=0;
        bool started=false;
        try
        {
            lock(Gate)
            {
                token.ThrowIfCancellationRequested();
                for(int i=0;i<snapshot.Length;i++)
                {
                    if(cached.TryGetValue(i,out var vector)){output[i]=vector;continue;}
                    if(missing.ContainsKey(snapshot[i])){duplicates++;continue;}
                    var key=new Key(cache.ScopeIdentity,profile,dimension,snapshot[i]);
                    if(!Flights.TryGetValue(key,out var flight))
                    {flight=new(batch);Flights.Add(key,flight);owned.Add((key,flight));}
                    else {duplicates++;foreign.Add(flight);}
                    flight.Batch.Consumers++;missing.Add(snapshot[i],flight);
                }
            }
            // Preserve the existing backend's batch boundaries and original order.
            if(owned.Count>0)
            {
                started=true;
                _=RunAsync(batch,owned,dimension,encode);
            }
            else
            {
                batch.Cancellation.Dispose();
                batch.Completed.TrySetResult();
            }
            if(owned.Count==0&&foreign.Count>0)
            {
                using var externalWait=enterExternalWait?.Invoke();
                await Task.WhenAll(foreign.Select(f=>f.Completion.Task)).WaitAsync(token).ConfigureAwait(false);
            }
            else if(owned.Count>0&&foreign.Count>0)
            {
                await Task.WhenAll(owned.Select(o=>o.Flight.Completion.Task)).WaitAsync(token).ConfigureAwait(false);
                using var externalWait=enterExternalWait?.Invoke();
                await Task.WhenAll(foreign.Select(f=>f.Completion.Task)).WaitAsync(token).ConfigureAwait(false);
            }
            else if(missing.Count>0)
            {
                await Task.WhenAll(missing.Values.Select(f=>f.Completion.Task)).WaitAsync(token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            for(int i=0;i<snapshot.Length;i++)if(output[i] is null)output[i]=(float[])missing[snapshot[i]].Completion.Task.Result.Clone();
            return new(output,cached.Count,duplicates,owned.Count);
        }
        finally
        {
            if(!started && owned.Count>0)
            {
                batch.Cancellation.Dispose();
                batch.Completed.TrySetResult();
            }
            var cancel=new HashSet<Batch>();
            lock(Gate)
            {
                foreach(var flight in missing.Values)
                    if(--flight.Batch.Consumers==0&&!flight.Batch.Finished)cancel.Add(flight.Batch);
                // New requests must not join a batch whose final waiter left.
                foreach(var key in Flights.Where(p=>cancel.Contains(p.Value.Batch)).Select(p=>p.Key).ToArray())Flights.Remove(key);
            }
            foreach(var pending in cancel)
                try{pending.Cancellation.Cancel();}catch(ObjectDisposedException){/* Runner completed concurrently. */}
            // When the final consumer departs, drain the cooperative backend runner cleanly
            // before returning cancellation to the caller.
            foreach(var pending in cancel)
                await pending.Completed.Task.ConfigureAwait(false);
        }
    }

    static async Task RunAsync(Batch batch,List<(Key Key,Flight Flight)> owned,int dimension,Func<string[],CancellationToken,Task<float[][]>> encode)
    {
        try
        {
            var vectors=await encode(owned.Select(p=>p.Key.Input).ToArray(),batch.Cancellation.Token).ConfigureAwait(false);
            batch.Cancellation.Token.ThrowIfCancellationRequested();
            if(vectors is null||vectors.Length!=owned.Count||vectors.Any(v=>v is null||v.Length!=dimension||v.Any(n=>!float.IsFinite(n))||v.All(n=>n==0)))
                throw new InvalidOperationException("El motor devolvió un lote incompleto o vectores inválidos.");
            // Each consumer clones its own copy when assembling output; avoid cloning twice.
            for(int i=0;i<owned.Count;i++)owned[i].Flight.Completion.TrySetResult(vectors[i]);
        }
        catch(OperationCanceledException){foreach(var item in owned)item.Flight.Completion.TrySetCanceled();}
        catch(Exception error)
        {
            foreach(var item in owned)
            {item.Flight.Completion.TrySetException(error);_=item.Flight.Completion.Task.Exception;}
        }
        finally
        {
            lock(Gate)
            {
                batch.Finished=true;
                foreach(var item in owned)if(Flights.TryGetValue(item.Key,out var current)&&ReferenceEquals(current,item.Flight))Flights.Remove(item.Key);
            }
            batch.Cancellation.Dispose();
            batch.Completed.TrySetResult();
        }
    }
}
