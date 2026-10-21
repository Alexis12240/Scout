using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;
public partial class MainWindow
{
    static string TimelineContract(MediaOptions options)=>TimelineProcessor+(options.AsrEnabled&&options.AllowExternalProcesses&&options.Whisper.IsConfigured?"|whisper-window-v1|"+options.Whisper.Sha256+"|"+options.WhisperModel.Sha256+"|"+options.AsrLanguage:"|asr-off");
    const string TimelineProcessor="timeline-v2-trim-edges-100ms";
    async Task<bool> IndexTimedMedia(IndexedDocument doc,string profile,NativeMediaTools tools,MediaOptions options,MultimodalStore sidecar,SemanticJobLease lease,CancellationToken token,Action? graphCheckpoint=null)
    {
        await using var speech=await WhisperWindowSession.CreateAsync(options,token);
        var transcripts=speech is null?null:new TranscriptStore(System.IO.Path.Combine(ScoutSettings.DataDirectory,"transcripts.sqlite"));
        string processor=TimelineProcessor+(speech is null?"|asr-off":"|"+speech.Profile);
        var progress=await Task.Run(()=>sidecar.TimelineProgress(doc,profile,processor),token);
        var reader=new NativeMediaReader(options,Environment.ProcessPath!,tools.Ffmpeg,tools.Ffprobe,tools.Pdf);var units=new List<MediaVectorUnit>();
        await foreach(var piece in reader.Read(doc,token,firstSeconds:progress.Completed,continueTimeline:true))
        {
            await WaitForIndexTurn(token,()=>{semanticJobs!.Renew(lease);graphCheckpoint?.Invoke();});if(!await Task.Run(()=>store.IsMediaCurrent(doc),token))throw new System.IO.IOException("Medio cambiado durante el intervalo.");
            semanticStatus=$"Multimedia · {doc.Title} · {piece.Start:F1} s · {piece.Channel}";UpdateStatus();
            if(speech is not null&&piece.Kind==NativeMediaKind.Audio&&piece.Start is double start&&piece.End is double end&&
                !transcripts!.Contains(doc,speech.Profile,start))
            {
                var transcript=await speech.TranscribeAsync(piece.Bytes,start,end-start,token);
                await Task.Run(()=>transcripts.Put(doc,speech.Profile,start,end,transcript,()=>store.IsMediaCurrent(doc)),token);
            }
            string key=Convert.ToHexString(SHA256.HashData(piece.Bytes));var vector=await Task.Run(()=>sidecar.CachedPublished(key,profile,doc),token);
            if(vector is null)
            {
                await CheckResourceBudget(token);var session=await ReadyWorker(token);var result=await session.EmbedMedia(piece.Bytes,piece.Kind,token);await CheckResourceBudget(token);
                if(profile!=result.ProfileId+"|"+NativeMediaReader.Contract(options,tools.Ffmpeg,tools.Ffprobe))throw new System.IO.InvalidDataException("Perfil temporal incompatible.");vector=result.Vectors[0];mediaEmbedMilliseconds+=result.Metrics.Request.TotalMilliseconds;pdfEncoded++;
            }
            else pdfReused++;
            var saved=vector;await Task.Run(()=>semanticJobs!.Checkpoint(lease,units.Count,()=>store.IsMediaCurrent(doc),()=>sidecar.Cache(key,profile,saved)),token);
            units.Add(new(key,piece.Channel,null,piece.Start,piece.End,vector));semanticLastUse=DateTime.UtcNow;
        }
        bool complete=reader.CompletedSeconds>=reader.Duration;
        var state=new MediaDocumentState(doc.Path,doc.Title,doc.Root,doc.Stamp,doc.Bytes,profile,reader.Coverage,$"Línea temporal guardada: {reader.CompletedSeconds:F1}/{reader.Duration:F1} s · "+reader.Detail,doc.RevisionEpoch);
        await Task.Run(()=>semanticJobs!.Checkpoint(lease,(int)Math.Ceiling(reader.CompletedSeconds),()=>store.IsMediaCurrent(doc),()=>sidecar.PublishTimeline(state,progress.Completed,reader.CompletedSeconds,reader.Duration,units,()=>store.IsMediaCurrent(doc),processor),commit:complete),token);
        if(!complete){semanticJobs!.Yield(lease);RequestAutomaticSemantics();}
        semanticStatus=$"Multimedia · {doc.Title} · {100*reader.CompletedSeconds/reader.Duration:F1}% · {reader.CompletedSeconds:F1}/{reader.Duration:F1} s guardados";UpdateStatus();return complete;
    }
}
