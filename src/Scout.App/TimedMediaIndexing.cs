using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;
public partial class MainWindow
{
    static string TimelineContract(MediaOptions options)=>MediaTimelineProcessor.Contract(options);
    async Task<bool> IndexTimedMedia(IndexedDocument doc,string profile,NativeMediaTools tools,MediaOptions options,MultimodalStore sidecar,SemanticJobLease lease,CancellationToken token,Action? graphCheckpoint=null)
    {
        var reader=new NativeMediaReader(options,Environment.ProcessPath!,tools.Ffmpeg,tools.Ffprobe,tools.Pdf);
        var transcripts=new TranscriptStore(Path.Combine(ScoutSettings.DataDirectory,"transcripts.sqlite"),coordinatorHealth);
        var processor=new MediaTimelineProcessor(sidecar,semanticJobs!,transcripts,store.IsMediaCurrent);
        async IAsyncEnumerable<TimelinePiece> Read(double first,[System.Runtime.CompilerServices.EnumeratorCancellation]CancellationToken ct)
        {
            await foreach(var piece in reader.Read(doc,ct,firstSeconds:first,continueTimeline:true))
                yield return new(piece.Bytes,piece.Kind==NativeMediaKind.Audio?InferenceMediaKind.Audio:InferenceMediaKind.Image,
                    piece.Channel,piece.Start??throw new InvalidDataException("Falta inicio temporal."),piece.End??throw new InvalidDataException("Falta final temporal."));
        }
        var result=await processor.RunAsync(doc,profile,options,lease,new TimelineExecution
        {
            Read=Read,State=()=>new(reader.CompletedSeconds,reader.Duration,reader.Coverage,reader.Detail),
            Wait=WaitForMediaTurn,CheckBudget=ct=>SemanticUiAsync(()=>CheckResourceBudget(ct)),GraphCheckpoint=graphCheckpoint,
            Encode=async(piece,ct)=>
            {
                var session=await SemanticUiAsync(()=>ReadyWorker(ct));
                var batch=await session.EmbedMedia(piece.Bytes,piece.Kind==InferenceMediaKind.Audio?NativeMediaKind.Audio:NativeMediaKind.Image,ct);
                if(batch.Vectors.Length!=1)throw new InvalidDataException("Cantidad de vectores temporal incompatible.");
                return new(batch.ProfileId+"|"+NativeMediaReader.Contract(options,tools.Ffmpeg,tools.Ffprobe),batch.Vectors[0],batch.Metrics.Request.TotalMilliseconds);
            },
            Progress=activity=>SemanticUi(()=>
            {
                pdfEncoded+=activity.Encoded;pdfReused+=activity.Reused;mediaEmbedMilliseconds+=activity.EmbedMilliseconds;
                if(activity.Encoded+activity.Reused>0)semanticLastUse=DateTime.UtcNow;
                semanticStatus=UiText.Format($"Multimedia · {doc.Title} · {activity.Start:F1} s · {activity.Channel}");UpdateStatus();
            })
        },token);

        SemanticUi(()=>{semanticStatus=UiText.Format($"Multimedia · {doc.Title} · {100*result.Completed/result.Duration:F1}% · {result.Completed:F1}/{result.Duration:F1} s guardados");
        UpdateStatus();});return result.Complete;
    }
}
