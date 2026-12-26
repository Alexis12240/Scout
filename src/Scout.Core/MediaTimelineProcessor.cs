using System.Security.Cryptography;
using System.Text.Json;

namespace Scout.Core;

public sealed record TimelinePiece(byte[] Bytes,InferenceMediaKind Kind,string Channel,double Start,double End);
public sealed record TimelineReadState(double Completed,double Duration,string Coverage,string Detail);
public sealed record TimelineEncodedVector(string Profile,float[] Vector,double Milliseconds);
public sealed record TimelineActivity(double Start,string Channel,int Encoded=0,int Reused=0,double EmbedMilliseconds=0);
public sealed record TimelineResult(bool Complete,double Completed,double Duration,int Encoded,int Reused);

public interface ITimelineSpeechSession : IAsyncDisposable
{
    string Profile {get;}
    Task<MediaText> TranscribeAsync(byte[] wave,double start,double duration,CancellationToken token);
}

/// <summary>Runtime/presentation adapters. They do not decide checkpoints, cache
/// keys, revision checks, coverage, or transcript publication.</summary>
public sealed class TimelineExecution
{
    public required Func<double,CancellationToken,IAsyncEnumerable<TimelinePiece>> Read {get;init;}
    public required Func<TimelineReadState> State {get;init;}
    public required Func<TimelinePiece,CancellationToken,Task<TimelineEncodedVector>> Encode {get;init;}
    public Func<string,CancellationToken,Task<TimelineEncodedVector>>? EncodeText {get;init;}
    public required Func<CancellationToken,Action,Task> Wait {get;init;}
    public required Func<CancellationToken,Task> CheckBudget {get;init;}
    public Action? GraphCheckpoint {get;init;}
    public Action<TimelineActivity>? Progress {get;init;}
}

/// <summary>Executes one audio/video quantum under the caller's shared media turn
/// and semantic job lease. It never acquires a nested background reservation.
/// Decoder buffers are streamed one at a time; only bounded vectors survive until
/// the revision-fenced timeline commit. Speech sessions drain before returning.</summary>
public sealed class MediaTimelineProcessor
{
    public const string Processor="timeline-v2-trim-edges-100ms";
    const double CompletionToleranceSeconds = 0.5;
    readonly MultimodalStore sidecar;
    readonly SemanticJobStore? jobs;
    readonly TranscriptStore transcripts;
    readonly Func<IndexedDocument,bool> current;
    readonly Func<MediaOptions,CancellationToken,Task<ITimelineSpeechSession?>> speechFactory;

    public MediaTimelineProcessor(MultimodalStore sidecar,SemanticJobStore? jobs,TranscriptStore transcripts,
        Func<IndexedDocument,bool> current,Func<MediaOptions,CancellationToken,Task<ITimelineSpeechSession?>>? speechFactory=null)
    {
        this.sidecar=sidecar;this.jobs=jobs;this.transcripts=transcripts;this.current=current;
        this.speechFactory=speechFactory??CreateSpeech;
    }
    public static string? SpeechContract(MediaOptions options)=>options.AsrEnabled&&options.AllowExternalProcesses&&options.Whisper.IsConfigured&&options.WhisperModel.IsConfigured
        ?WhisperWindowSession.ProfileFor(options):null;
    public static string Contract(MediaOptions options)=>Processor+"|"+(SpeechContract(options)??"asr-off");

    public async Task<TimelineResult> RunAsync(IndexedDocument doc,string profile,MediaOptions options,
        SemanticJobLease? lease,TimelineExecution host,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        // Freeze mutable preferences before the first await, including artifact maps.
        var captured=JsonSerializer.Deserialize<MediaOptions>(JsonSerializer.Serialize(options))!;
        if(!captured.IsValid)throw new InvalidDataException("Opciones multimedia inválidas.");
        bool Current()=>current(doc);
        void Check(){token.ThrowIfCancellationRequested();if(!Current())throw new SemanticSourceChangedException("Medio cambiado durante el intervalo.");}
        void SaveCheckpoint(int completed,Action save,bool commit=false)
        {
            if(jobs is not null&&lease is not null)jobs.Checkpoint(lease,completed,Current,save,commit);
            else{if(!Current())throw new SemanticSourceChangedException("La revisión del documento cambió durante el trabajo.");save();if(!Current())throw new SemanticSourceChangedException("La revisión cambió al publicar; el buscador la excluirá por firma.");host.GraphCheckpoint?.Invoke();}
        }
        Check();
        await using var speech=await speechFactory(captured,token);
        string processor=Processor+(speech is null?"|asr-off":"|"+speech.Profile);
        if(speech is not null&&await Task.Run(()=>transcripts.NeedsLegacyReview(doc,speech.Profile),token))
            await Task.Run(()=>sidecar.RequestLegacyAsrReview(doc,profile,processor,Current,token),token);
        var progress=await Task.Run(()=>sidecar.TimelineProgress(doc,profile,processor),token);
        Check();
        if(progress.Duration>0&&(progress.Completed>=progress.Duration||(progress.Completed>0&&progress.Duration-progress.Completed<CompletionToleranceSeconds)))
        {
            double settled=progress.Duration;
            if(progress.Completed<progress.Duration)
            {
                var proofForSettle=await Task.Run(()=>sidecar.PrepareSourceProof(doc,token),token);
                Check();
                var settledDocument=new MediaDocumentState(doc.Path,doc.Title,doc.Root,doc.Stamp,doc.Bytes,profile,"complete",
                    $"Línea temporal guardada: {settled:F1}/{progress.Duration:F1} s · completado",doc.RevisionEpoch);
                await Task.Run(()=>SaveCheckpoint((int)Math.Ceiling(settled),
                    ()=>sidecar.PublishTimeline(settledDocument,progress.Completed,settled,progress.Duration,[],Current,processor,proofForSettle),commit:true),token);
            }
            else
            {
                await Task.Run(()=>SaveCheckpoint((int)Math.Ceiling(progress.Completed),()=>{},commit:true),token);
            }
            return new(true,settled,progress.Duration,0,0);
        }
        var proof=await Task.Run(()=>sidecar.PrepareSourceProof(doc,token),token);Check();
        double limit=progress.Completed+Math.Min(captured.MaxSeconds,60);
        var units=new List<MediaVectorUnit>();int encoded=0,reused=0;
        using var readAheadCts=CancellationTokenSource.CreateLinkedTokenSource(token);
        await using var pieceReader=host.Read(progress.Completed,readAheadCts.Token).GetAsyncEnumerator(readAheadCts.Token);
        Task<bool>? nextReadTask=null;
        try
        {
            while(await (nextReadTask??pieceReader.MoveNextAsync().AsTask()).ConfigureAwait(false))
            {
                var piece=pieceReader.Current;
                nextReadTask=pieceReader.MoveNextAsync().AsTask();
                await host.Wait(token,()=>{if(jobs is not null&&lease is not null)jobs.Renew(lease);host.GraphCheckpoint?.Invoke();});Check();
                if(units.Count>=256||piece.Bytes is null||piece.Bytes.Length is <1 or >16*1024*1024||
                    !double.IsFinite(piece.Start)||!double.IsFinite(piece.End)||piece.Start<progress.Completed||
                    piece.Start>=limit||piece.End<piece.Start||piece.End>limit+.001||
                    !(piece.Kind==InferenceMediaKind.Audio&&piece.Channel=="audio_native"&&piece.End>piece.Start||
                      piece.Kind==InferenceMediaKind.Image&&piece.Channel=="video_frame"&&piece.End==piece.Start))
                    throw new InvalidDataException("Unidad temporal fuera de su contrato acotado.");
                host.Progress?.Invoke(new(piece.Start,piece.Channel));
                if(speech is not null&&piece.Kind==InferenceMediaKind.Audio&&
                    !await Task.Run(()=>transcripts.Contains(doc,speech.Profile,piece.Start),token))
                {
                    var text=await speech.TranscribeAsync(piece.Bytes,piece.Start,piece.End-piece.Start,token);
                    Check();await Task.Run(()=>transcripts.Put(doc,speech.Profile,piece.Start,piece.End,text,Current,proof),token);
                    if(host.EncodeText is not null&&!string.IsNullOrWhiteSpace(text.Text)&&text.Text.Trim().Length>=12)
                    {
                        string transcriptInput="title: "+doc.Title+" | text: "+text.Text.Trim();
                        string transcriptKey="transcript-text:"+Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(transcriptInput)));
                        var transcriptVector=await Task.Run(()=>sidecar.CachedPublished(transcriptKey,profile,doc),token);
                        bool transcriptFresh=transcriptVector is null;double transcriptMs=0;
                        if(transcriptFresh)
                        {
                            await host.CheckBudget(token);Check();
                            var encodedTranscript=await host.EncodeText(transcriptInput,token);
                            await host.CheckBudget(token);Check();
                            if(encodedTranscript.Profile!=profile)throw new InvalidDataException("Perfil temporal incompatible.");
                            transcriptVector=SemanticMath.Normalize(encodedTranscript.Vector,SemanticModelContract.Dimension);
                            transcriptMs=encodedTranscript.Milliseconds;encoded++;
                        }
                        else reused++;
                        Check();
                        if(transcriptFresh)await Task.Run(()=>SaveCheckpoint(units.Count,()=>sidecar.Cache(transcriptKey,profile,transcriptVector!)),token);
                        units.Add(new(transcriptKey,"transcript_text",null,piece.Start,piece.End,transcriptVector!));
                        host.Progress?.Invoke(new(piece.Start,"transcript_text",transcriptFresh?1:0,transcriptFresh?0:1,transcriptMs));
                    }
                }
                string key=await Task.Run(()=>Convert.ToHexString(SHA256.HashData(piece.Bytes)),token);
                var vector=await Task.Run(()=>sidecar.CachedPublished(key,profile,doc),token);
                bool fresh=vector is null;double milliseconds=0;
                if(fresh)
                {
                    await host.CheckBudget(token);Check();
                    var result=await host.Encode(piece,token);
                    await host.CheckBudget(token);Check();
                    if(result.Profile!=profile)throw new InvalidDataException("Perfil temporal incompatible.");
                    if(!double.IsFinite(result.Milliseconds)||result.Milliseconds<0)throw new InvalidDataException("Métrica de inferencia inválida.");
                    try{vector=SemanticMath.Normalize(result.Vector,SemanticModelContract.Dimension);}
                    catch(ArgumentException error){throw new InvalidDataException("Vector temporal incompatible.",error);}
                    milliseconds=result.Milliseconds;encoded++;
                }
                else reused++;
                Check();var saved=vector!;
                if(fresh)await Task.Run(()=>SaveCheckpoint(units.Count,()=>sidecar.Cache(key,profile,saved)),token);
                units.Add(new(key,piece.Channel,null,piece.Start,piece.End,saved));
                host.Progress?.Invoke(new(piece.Start,piece.Channel,fresh?1:0,fresh?0:1,milliseconds));
            }
            nextReadTask=null;
        }
        finally
        {
            readAheadCts.Cancel();
            if(nextReadTask is not null)
            {
                try{await nextReadTask.ConfigureAwait(false);}
                catch(OperationCanceledException){}
            }
        }
        Check();var state=host.State();
        bool nearEnd=double.IsFinite(state.Completed)&&double.IsFinite(state.Duration)&&state.Duration>0
            &&state.Completed<=state.Duration&&state.Duration-state.Completed<CompletionToleranceSeconds;
        if(!double.IsFinite(state.Completed)||!double.IsFinite(state.Duration)||state.Duration<=0||
            state.Completed<=progress.Completed||state.Completed>int.MaxValue||state.Completed>state.Duration||state.Completed>limit+.001||
            progress.Duration>0&&Math.Abs(progress.Duration-state.Duration)>.001||
            state.Coverage is not ("complete" or "partial" or "empty")||
            state.Coverage=="complete"&&!nearEnd&&state.Completed<state.Duration)
            throw new InvalidDataException("Cobertura temporal inválida o sin progreso.");
        bool complete=nearEnd||state.Completed>=state.Duration;
        double completed=complete?state.Duration:state.Completed;
        string coverage=complete?"complete":state.Coverage;
        var document=new MediaDocumentState(doc.Path,doc.Title,doc.Root,doc.Stamp,doc.Bytes,profile,coverage,
            $"Línea temporal guardada: {completed:F1}/{state.Duration:F1} s · "+state.Detail,doc.RevisionEpoch);
        await Task.Run(()=>SaveCheckpoint((int)Math.Ceiling(completed),
            ()=>sidecar.PublishTimeline(document,progress.Completed,completed,state.Duration,units,Current,processor,proof),commit:complete),token);
        if(!complete&&jobs is not null&&lease is not null)jobs.Yield(lease);
        return new(complete,completed,state.Duration,encoded,reused);
    }
    static async Task<ITimelineSpeechSession?> CreateSpeech(MediaOptions options,CancellationToken token)
    {
        var session=await WhisperWindowSession.CreateAsync(options,token);
        return session is null?null:new SpeechSession(session);
    }
    sealed class SpeechSession(WhisperWindowSession session):ITimelineSpeechSession
    {
        public string Profile=>session.Profile;
        public Task<MediaText> TranscribeAsync(byte[] wave,double start,double duration,CancellationToken token)
            =>session.TranscribeAsync(wave,start,duration,token);
        public ValueTask DisposeAsync()=>session.DisposeAsync();
    }
}
