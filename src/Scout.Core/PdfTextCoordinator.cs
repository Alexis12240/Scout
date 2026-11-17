using System.Threading.Channels;

namespace Scout.Core;

public interface IPdfTextBatchReader
{
    Task<PdfTextBatch> ReadAsync(PdfPageTextWorker.Request request,CancellationToken token);
}
public sealed record PdfTextCoordinatorSnapshot(int Active,int Waiting,long Completed,long Cancelled,long Failed,long Rejected,bool Closing,string? LastFailureClass);
public sealed record PdfTextBatchResult(string State,IndexedDocument? Document,PdfTextProgress Progress)
{
    public bool MoreCandidates {get;init;}
}

/// <summary>Serial, bounded owner of PDF text batches and their revision-fenced
/// page/FTS commits. Queue entries contain metadata only. Background callers join
/// ordering before submission; a foreground media caller already owns its turn.
/// Never acquire another shared turn while this mailbox holds an admitted request.</summary>
public sealed class PdfTextCoordinator:IAsyncDisposable
{
    readonly object gate=new();readonly IndexStore store;readonly Lazy<PdfPageTextStore> pageStore;
    PdfPageTextStore pages=>pageStore.Value;readonly IPdfTextBatchReader reader;
    readonly Channel<Request> requests;readonly int capacity;readonly CancellationTokenSource lifetime=new();
    readonly TaskCompletionSource cancellationSent=new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly Task loop;readonly string mediaDatabase;int pending,active;long completed,cancelled,failed,rejected;bool closing;string? lastFailure;
    // A complete continuation sweep that published nothing rests for QuietSweep
    // before the next sweep. Each sweep re-runs proof-gated relocation over every
    // candidate; without this, "more candidates" kept the maintenance probe
    // permanently awake and restarted the sweep every few seconds. Only the
    // serial RunAsync loop touches these fields.
    public static readonly TimeSpan QuietSweep=TimeSpan.FromSeconds(60);
    readonly TimeProvider clock;
    bool sweepPublished;DateTimeOffset quietUntil=DateTimeOffset.MinValue;
    public PdfTextCoordinator(IndexStore store,IPdfTextBatchReader reader,int capacity=16,string? mediaDatabase=null,TimeProvider? clock=null)
    {
        ArgumentNullException.ThrowIfNull(store);ArgumentNullException.ThrowIfNull(reader);ArgumentOutOfRangeException.ThrowIfLessThan(capacity,1);
        this.store=store;this.reader=reader;this.capacity=capacity;this.clock=clock??TimeProvider.System;pageStore=new(()=>new PdfPageTextStore(store.PdfTextPath),LazyThreadSafetyMode.PublicationOnly);
        this.mediaDatabase=mediaDatabase??Path.Combine(Path.GetDirectoryName(store.PdfTextPath)!,"semantic-multimodal.sqlite");
        requests=Channel.CreateBounded<Request>(new BoundedChannelOptions(capacity){SingleReader=true,SingleWriter=false,FullMode=BoundedChannelFullMode.Wait,AllowSynchronousContinuations=false});
        loop=Task.Run(RunAsync);
    }
    public PdfTextCoordinatorSnapshot Snapshot{get{lock(gate)return new(active,pending-active,completed,cancelled,failed,rejected,closing,lastFailure);}}
    public (long Pages,long Total,long Pending,long Unknown) Coverage()=>pages.State();
    public async Task<PdfTextProgress> ExtractAsync(IndexedDocument document,int count,CancellationToken token=default)
        =>(await Submit(document,Math.Clamp(count,1,100),token).ConfigureAwait(false)).Progress;
    public Task<PdfTextBatchResult> ContinueAsync(CancellationToken token=default)=>Submit(null,20,token);
    Task<PdfTextBatchResult> Submit(IndexedDocument? doc,int count,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();lock(gate)
        {
            ObjectDisposedException.ThrowIf(closing,this);
            if(pending>=capacity){rejected++;throw new InvalidOperationException("La cola de texto PDF está llena; el checkpoint queda pendiente.");}
            var request=new Request(doc,count,token);
            if(!requests.Writer.TryWrite(request))throw new InvalidOperationException("Texto PDF no admite más trabajo.");
            pending++;return request.Result.Task;
        }
    }
    async Task RunAsync()
    {
        await foreach(var request in requests.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            lock(gate)active++;
            using var linked=CancellationTokenSource.CreateLinkedTokenSource(request.Token,lifetime.Token);
            bool moreCandidates=false;
            var token=linked.Token;IndexedDocument? doc=request.Document;bool continuation=doc is null;PdfTextBatchResult? result=null;Exception? error=null;bool stopped=false;
            try
            {
                token.ThrowIfCancellationRequested();
                if(doc is null&&clock.GetUtcNow()>=quietUntil)
                {
                    // Preserve the existing proof-gated relocation before deciding
                    // to reread a renamed PDF, including sessions without a model.
                    var candidates=store.PdfTextCandidates(pages.ContinuationCursor(),128,token);
                    DerivedMediaRelocation.Relocate(store,mediaDatabase,candidates,token);
                    moreCandidates=candidates.Count==128;
                    doc=pages.Next(candidates.Where(store.IsMediaCurrent).ToArray(),preferUnseen:false);
                    // Only advance past this page when no candidate on it can be worked;
                    // a multi-batch PDF (>20 pages) keeps the cursor before it until finished.
                    if(doc is null)
                    {
                        if(moreCandidates)pages.ContinuationCursor(candidates[^1].Path);
                        else
                        {
                            // Catalog end: wrap now, and rest if this sweep published nothing.
                            pages.ContinuationCursor("");
                            if(!sweepPublished)quietUntil=clock.GetUtcNow()+QuietSweep;
                            sweepPublished=false;
                        }
                    }
                }
                if(doc is null)result=new("idle",null,new(0,0)){MoreCandidates=moreCandidates};
                else
                {
                    void Current(){token.ThrowIfCancellationRequested();if(!store.IsMediaCurrent(doc))throw new SemanticSourceChangedException("El PDF cambió o quedó fuera del alcance autorizado.");}
                    Current();var progress=pages.Progress(doc);
                    if(progress.Total>0&&progress.Completed>=progress.Total)
                    {
                        if(continuation)
                        {
                            pages.ContinuationCursor(doc.Path);
                        }
                        result=new("current",doc,progress);
                    }
                    else
                    {
                        var batch=await reader.ReadAsync(new(doc.Path,doc.Stamp,doc.Bytes,progress.Completed+1,request.Count),token).ConfigureAwait(false);
                        Current();
                        if(batch.TotalPages<1||batch.Pages.Count is <1 or >100||batch.Pages.Count>request.Count||
                            batch.Pages.Any(p=>p.Text is null||p.Text.Length>4_000_000)||batch.Pages.Sum(p=>(long)p.Text.Length)>4_000_000)
                            throw new InvalidDataException("Lote de texto PDF fuera de presupuesto.");
                        var proof=pages.PrepareSourceProof(doc,token);Current();
                        pages.Commit(doc,progress.Completed,batch,()=>!token.IsCancellationRequested&&store.IsMediaCurrent(doc),proof);
                        var nextProgress=new PdfTextProgress(progress.Completed+batch.Pages.Count,batch.TotalPages);
                        if(continuation&&nextProgress.Completed>=nextProgress.Total)
                        {
                            pages.ContinuationCursor(doc.Path);
                        }
                        result=new("published",doc,nextProgress);
                        sweepPublished=true;quietUntil=DateTimeOffset.MinValue;
                    }
                }
            }
            catch(OperationCanceledException e) when(token.IsCancellationRequested){error=e;stopped=true;}
            catch(Exception e) when(token.IsCancellationRequested&&e is IOException or SemanticSourceChangedException){error=e;stopped=true;}
            catch(Exception e)
            {
                error=e;
                // A superseded/offline source preserves existing pages. Only a
                // current failed batch receives the durable retry deadline.
                if(doc is not null&&e is not SemanticSourceChangedException&&(e is IOException or InvalidDataException or InvalidOperationException or TimeoutException or System.Text.Json.JsonException))
                    try{if(store.IsMediaCurrent(doc))pages.Fail(doc,e.GetType().Name);}catch(Exception save){error=save;}
            }
            finally
            {
                lock(gate)
                {
                    active--;pending--;if(stopped)cancelled++;else if(error is not null){failed++;lastFailure=error.GetType().Name;}else completed++;
                }
                if(stopped)request.Result.TrySetCanceled(request.Token.IsCancellationRequested?request.Token:new CancellationToken(true));
                else if(error is not null)request.Result.TrySetException(error);
                else request.Result.TrySetResult(result!);
            }
        }
        await cancellationSent.Task.ConfigureAwait(false);lifetime.Dispose();
    }
    public ValueTask DisposeAsync()
    {
        bool stop;lock(gate){stop=!closing;closing=true;if(stop)requests.Writer.TryComplete();}
        if(stop)
        {
            try{lifetime.Cancel();}catch(AggregateException e){lock(gate){failed++;lastFailure=e.GetType().Name;}}
            finally{cancellationSent.TrySetResult();}
        }
        return new(loop);
    }
    sealed record Request(IndexedDocument? Document,int Count,CancellationToken Token)
    {internal TaskCompletionSource<PdfTextBatchResult> Result{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);}
}
