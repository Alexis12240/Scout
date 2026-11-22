using System.Diagnostics;
namespace Scout.Core;

public sealed record TextUnitOutcome(WorkUnitOutcome Outcome,SemanticDocumentResult? Result,double ReadMilliseconds,Exception? Failure=null);

/// <summary>Revision snapshot, digest replacement and per-source failure boundary.
/// Caller already owns global ordering; processor owns actual stages and commits.</summary>
public sealed class TextUnitExecutor(IndexStore store,SemanticDocumentProcessor processor,DurableWorkGraph graph)
{
    public async Task<TextUnitOutcome> RunAsync(WorkDispatch selected,bool continuing,SemanticDocumentOptions options,SemanticDocumentHost host,CancellationToken token)
    {
        if(selected.Route!=WorkDispatchRoute.Text||selected.Work.Binding is null)throw new ArgumentException("Fuente textual requerida.",nameof(selected));
        var doc=selected.Work.Binding.Document;double readMs=0;
        try
        {
            token.ThrowIfCancellationRequested();
            if(!store.IsCurrent(doc))return new(new(WorkUnitState.Changed),null,readMs);
            var read=Stopwatch.StartNew();string? body=await Task.Run(()=>store.DocumentBodySnapshot(doc),token);readMs=read.Elapsed.TotalMilliseconds;
            if(body is not null)host.ObserveBody?.Invoke(body);
            var preparedTask=Task.Run(()=>processor.PreparePlanDetails(doc,body,options,host.Budget,graph),token);
            var chunkTask=!string.IsNullOrWhiteSpace(body)?Task.Run(()=>processor.PrepareChunks(doc,body),token):null;
            var prepared=await preparedTask.ConfigureAwait(false);
            if(prepared.Group!=selected.Work.Source)
            {
                if(chunkTask is not null)_=chunkTask.ContinueWith(static t=>_=t.Exception,TaskContinuationOptions.OnlyOnFaulted);
                return new(new(WorkUnitState.Replaced,prepared.Group),null,readMs);
            }
            IReadOnlyList<string>? precomputedChunks=chunkTask is not null?await chunkTask.ConfigureAwait(false):null;
            var result=await processor.ProcessAsync(doc,body,options with{Continuing=continuing},host,prepared with{PrecomputedChunks=precomputedChunks},token);
            return new(new(result.State switch
            {
                SemanticDocumentState.Committed=>WorkUnitState.Committed,SemanticDocumentState.Partial=>WorkUnitState.Partial,
                SemanticDocumentState.Changed=>WorkUnitState.Changed,_=>WorkUnitState.Deferred
            }),result,readMs);
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){throw;}
        catch(MediaResourceBudgetException){throw;}
        catch(BackendResourceBudgetException){return new(new(WorkUnitState.Deferred),null,readMs);}
        catch(SemanticSourceChangedException){return new(new(WorkUnitState.Changed),null,readMs);}
        catch(Exception error)when(error is IOException or InvalidDataException or InvalidOperationException or TimeoutException or System.Net.Http.HttpRequestException or OperationCanceledException)
        {return new(new(WorkUnitState.Failed),null,readMs,error);}
    }
}
