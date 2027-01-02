namespace Scout.Core;

public class MediaQuantumYieldException:Exception;
public class MediaResourceBudgetException(string message):InvalidOperationException(message);
public enum MediaUnitState { Deferred,Changed,Partial,Committed,Failed }
public enum MediaQuantumKind { Image,Pdf,Timeline }
public sealed record MediaUnitResult(MediaUnitState State,bool PublishedNow=false,string? FailureClass=null,string? Reason=null,TimeSpan? RetryAfter=null);
public sealed class MediaUnitExecution
{
    public required Func<CancellationToken,Task> Wait {get;init;}
    public required Func<MediaQuantumKind,SemanticJobLease?,Action,CancellationToken,Task<bool>> Run {get;init;}
    public Action? Preparing {get;init;}
}

/// <summary>Owns a media quantum's job heartbeat, graph lease, retry/yield policy,
/// cursor and recovery receipts. The dispatcher caller already owns ordering.
/// Host work must drain before returning; no child task escapes the lease scopes.</summary>
public sealed class MediaUnitExecutor(IndexStore store,SemanticJobStore? jobs,MultimodalStore sidecar,DurableWorkGraph graph,TimeProvider? clock=null)
{
    public async Task<MediaUnitResult> RunAsync(MediaPlanDefinition definition,IndexedDocument doc,MediaUnitExecution host,CancellationToken token)
    {
        var caller=token;
        try{await host.Wait(token);}catch(MediaQuantumYieldException){return new(MediaUnitState.Partial);}
        token.ThrowIfCancellationRequested();
        if(!await Task.Run(()=>store.IsMediaCurrent(doc),token))return new(MediaUnitState.Changed);
        await Task.Run(()=>LegacyDerivedReview.Review(store,sidecar,doc,definition.Profile,definition.CopyOptions(),()=>store.IsMediaCurrent(doc),token),token);
        if(await Task.Run(()=>sidecar.IsCurrent(doc,definition.Profile,definition.PdfContract,definition.TimelineContract),token))
        {
            jobs?.ReconcilePublished(doc,definition.Profile,()=>store.IsMediaCurrent(doc)&&sidecar.IsCurrent(doc,definition.Profile,definition.PdfContract,definition.TimelineContract),token);
            DerivedWorkSession.ReconcilePublished(store,doc,definition.WorkProfile(doc),graph);return new(MediaUnitState.Committed);
        }
        MediaQuantumKind kind;
        if(MediaFormats.IsAudioVideo(doc.Path))kind=MediaQuantumKind.Timeline;
        else if(Path.GetExtension(doc.Path).Equals(".pdf",StringComparison.OrdinalIgnoreCase))kind=MediaQuantumKind.Pdf;
        else if(MediaFormats.IsImage(doc.Path))kind=MediaQuantumKind.Image;
        else return new(MediaUnitState.Deferred,Reason:"unsupported_format");
        SemanticJobLease? lease=null;
        JobLifetime? job=null;
        if(jobs is not null)
        {
            lease=await Task.Run(()=>jobs.Claim(jobs.Enqueue(doc,definition.Profile,rebuildMissing:true)),token);
            if(lease is null)
            {
                if(kind==MediaQuantumKind.Pdf&&PendingOcrBackoff(doc,definition) is {} ocrDelay)
                {
                    ApplyGraphBackoff(doc,definition,"pdf-ocr-pending",ocrDelay.Delay);
                    return new(MediaUnitState.Deferred,Reason:"OCR PDF pendiente: "+ocrDelay.Reason,RetryAfter:ocrDelay.Delay);
                }
                return new(MediaUnitState.Deferred);
            }
            job=new JobLifetime(jobs,lease,clock??TimeProvider.System);
        }
        TimeSpan? graphBackoff=null;
        string? graphBackoffReason=null;
        MediaUnitResult? outcome=null;
        await using(job)
        {
            DerivedWorkSession? work=null;
            try
            {
                await using var owned=await DerivedWorkSession.BeginAsync(store,doc,definition.WorkProfile(doc),token,definition.Priority,graph,clock);
                work=owned;
                if(work is null)
                {
                    if(kind==MediaQuantumKind.Pdf&&PendingOcrBackoff(doc,definition) is {} ocrDelay)
                    {
                        ApplyGraphBackoff(doc,definition,"pdf-ocr-pending",ocrDelay.Delay);
                        return new(MediaUnitState.Deferred,Reason:"OCR PDF pendiente: "+ocrDelay.Reason,RetryAfter:ocrDelay.Delay);
                    }
                    return new(MediaUnitState.Deferred);
                }
                token=work.Token;host.Preparing?.Invoke();
                void Checkpoint(){job?.Check();work.Checkpoint();}
                bool complete=await host.Run(kind,lease,Checkpoint,token);
                if(complete)
                {
                    // A runtime callback cannot substitute for a materialized output.
                    if(!store.IsMediaCurrent(doc))throw new SemanticSourceChangedException("La fuente cambió antes del recibo multimedia.");
                    if(!sidecar.IsCurrent(doc,definition.Profile,definition.PdfContract,definition.TimelineContract))
                        throw new InvalidDataException("Falta la publicación multimedia que acredita el resultado.");
                    work.Complete();
                    await Task.Run(()=>RecordCursor(definition,doc),token);
                    outcome=new(MediaUnitState.Committed,true);
                }
                else if(kind==MediaQuantumKind.Pdf&&PendingOcrBackoff(doc,definition) is {} ocrDelay)
                {
                    // All PDF pages are examined and only OCR remains on a 30-min backoff:
                    // defer both the pass and DurableWorkGraph so the dispatcher cannot hot-loop.
                    graphBackoff=ocrDelay.Delay;
                    graphBackoffReason="pdf-ocr-pending: "+ocrDelay.Reason;
                    await Task.Run(()=>RecordCursor(definition,doc),token);
                    outcome=new(MediaUnitState.Deferred,false,Reason:"OCR PDF pendiente: "+ocrDelay.Reason,RetryAfter:ocrDelay.Delay);
                }
                else
                {
                    await Task.Run(()=>RecordCursor(definition,doc),token);
                    outcome=new(MediaUnitState.Partial,false);
                }
            }
            catch(MediaQuantumYieldException)
            {if(jobs is not null&&lease is not null)jobs.Yield(lease);outcome=new(MediaUnitState.Partial);}
            catch(Exception error) when(caller.IsCancellationRequested&&error is OperationCanceledException or SemanticSourceChangedException)
            {if(jobs is not null&&lease is not null)jobs.Retry(lease,"Multimedia interrumpida; se conserva caché de unidades.");throw new OperationCanceledException(caller);}
            catch(Exception error) when(error is MediaResourceBudgetException or BackendResourceBudgetException)
            {if(jobs is not null&&lease is not null)jobs.Retry(lease,"Presupuesto multimedia excedido; avance conservado.");throw;}
            catch(SemanticSourceChangedException){outcome=new(MediaUnitState.Changed);}
            catch(Microsoft.Data.Sqlite.SqliteException error) when(DurableWorkGraph.IsTransientBusy(error))
            {
                var retry=TimeSpan.FromSeconds(5);
                if(jobs is not null&&lease is not null)jobs.Retry(lease,doc.Title+" · Base de datos ocupada",retry);
                graphBackoff=retry;
                graphBackoffReason="sqlite-busy";
                outcome=new(MediaUnitState.Deferred,FailureClass:nameof(Microsoft.Data.Sqlite.SqliteException),Reason:"Base de datos ocupada; reintentando.",RetryAfter:retry);
            }
            catch(Exception error) when(error is IOException or InvalidDataException or InvalidOperationException or System.Net.Http.HttpRequestException or TimeoutException or System.Text.Json.JsonException or OperationCanceledException)
            {
                string reason=work?.FailureKind is {} failure?"Se perdió la admisión durable: "+failure:
                    error is OperationCanceledException?"Tiempo máximo por archivo excedido":error.Message;
                var retry=TimeSpan.FromMinutes(30);
                if(jobs is not null&&lease is not null)jobs.Retry(lease,doc.Title+" · "+reason,retry);
                graphBackoff=retry;
                graphBackoffReason=doc.Title+" · "+reason;
                outcome=new(MediaUnitState.Failed,FailureClass:error.GetType().Name,Reason:reason,RetryAfter:retry);
            }
        }
        // DerivedWorkSession.DisposeAsync yields with TimeSpan.Zero; re-align the graph
        // retry deadline immediately afterwards when OCR or failure set a 30-min backoff.
        if(graphBackoff is { } delay&&delay>TimeSpan.Zero)
        {
            ApplyGraphBackoff(doc,definition,graphBackoffReason!,delay);
        }
        return outcome!;
    }
    (TimeSpan Delay,string Reason)? PendingOcrBackoff(IndexedDocument doc,MediaPlanDefinition definition)
    {
        var progress=sidecar.PdfProgress(doc,definition.Profile,definition.PdfContract);
        if(progress.Total<1||progress.Completed<progress.Total)
        {
            return null;
        }
        var pending=sidecar.PendingPdfOcr(doc,definition.Profile,definition.PdfContract);
        if(pending is null)
        {
            return null;
        }
        var delay=pending.RetryAt-(clock??TimeProvider.System).GetUtcNow();
        if(delay<=TimeSpan.Zero)
        {
            return null;
        }
        var max=TimeSpan.FromDays(30);
        return (delay>max?max:delay,pending.Reason);
    }
    void RecordCursor(MediaPlanDefinition definition,IndexedDocument doc)
    {
        try{jobs?.Cursor(definition.Profile,doc.Path);}
        catch(Microsoft.Data.Sqlite.SqliteException error) when(DurableWorkGraph.IsTransientBusy(error)){}
        try{graph.Cursor(definition.Profile,doc.Path);}
        catch(Microsoft.Data.Sqlite.SqliteException error) when(DurableWorkGraph.IsTransientBusy(error)){}
    }
    void ApplyGraphBackoff(IndexedDocument doc,MediaPlanDefinition definition,string reason,TimeSpan delay)
    {
        try
        {
            string node=DurableWorkGraph.Source(doc,definition.WorkProfile(doc))+"/media";
            if(graph.Claim(node) is { } lease)
            {
                try{graph.Yield(lease,reason,delay);}
                catch(SemanticSourceChangedException){}
            }
        }
        catch(Microsoft.Data.Sqlite.SqliteException error) when(DurableWorkGraph.IsTransientBusy(error)){}
    }
    sealed class JobLifetime:IAsyncDisposable
    {
        readonly SemanticJobStore jobs;readonly SemanticJobLease lease;readonly ITimer heartbeat;Exception? failure;
        public JobLifetime(SemanticJobStore jobs,SemanticJobLease lease,TimeProvider clock)
        {this.jobs=jobs;this.lease=lease;heartbeat=clock.CreateTimer(_=>{try{jobs.Renew(lease);}catch(Exception e){Volatile.Write(ref failure,e);}},null,TimeSpan.FromSeconds(30),TimeSpan.FromSeconds(30));}
        public void Check(){if(Volatile.Read(ref failure) is {} error)throw new InvalidOperationException("Se perdió el lease semántico.",error);}
        public async ValueTask DisposeAsync(){await heartbeat.DisposeAsync().ConfigureAwait(false);jobs.Retry(lease);}
    }
}
