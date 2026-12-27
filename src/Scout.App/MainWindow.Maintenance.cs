using Scout.Core;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Threading;
using System;

namespace Scout;

public partial class MainWindow
{
    readonly BackgroundMaintenanceSupervisor backgroundMaintenance=new();
    void RetryBackgroundMaintenance()
    {foreach(var kind in System.Enum.GetValues<BackgroundMaintenanceKind>())backgroundMaintenance.Retry(kind);semanticRefreshPoll.Retry();}
    BackgroundMaintenanceContext CaptureMaintenanceContext()=>new(indexReady,paused,queryBusy||ForegroundRecentlyActive,
        indexingBusy,applyingFileChanges,catalogConfigurationChanging,exiting,ManualInitialization);
}

public partial class MainWindow
{
    Task RunContentHashMaintenance()=>backendActivities.RunAsync(RunContentHashMaintenanceCore);
    async Task RunContentHashMaintenanceCore()
    {
        try
        {
            await backgroundMaintenance.RunAsync(BackgroundMaintenanceKind.ContentHash,CaptureMaintenanceContext(),ct=>Catalog.ContinueContentHashAsync(settings.Roots.ToArray(),ct),ntfsAccessLifetime.Token);
        }
        catch(BackgroundMaintenanceScopeChangedException){}
        catch(OperationCanceledException) when(ntfsAccessLifetime.IsCancellationRequested||catalogConfigurationChanging){}
        catch(Exception){ /* The supervisor retains the fault class and retry deadline. */ }
    }
}

public partial class MainWindow
{
    string mftContinuationError="";
    Task RunMftContinuation()=>backendActivities.RunAsync(RunMftContinuationCore);
    async Task RunMftContinuationCore()
    {
        try
        {
            var result=await backgroundMaintenance.RunAsync(BackgroundMaintenanceKind.MftDiscovery,CaptureMaintenanceContext(),ct=>Catalog.ContinueMftAsync(settings.Roots.ToArray(),ct),ntfsAccessLifetime.Token);
            if(result!=MaintenancePollResult.Skipped)mftContinuationError="";
        }
        catch(BackgroundMaintenanceScopeChangedException){}
        catch(OperationCanceledException) when(ntfsAccessLifetime.IsCancellationRequested||catalogConfigurationChanging){}
        catch(Exception error){mftContinuationError="MFT pendiente: "+error.GetType().Name;}
    }
}

public partial class MainWindow
{
    MediaRelocationMaintenance? mediaRelocationMaintenance;
    Task RunMediaRelocationMaintenance()=>backendActivities.RunAsync(RunMediaRelocationMaintenanceCore);
    async Task RunMediaRelocationMaintenanceCore()
    {
        try
        {
            if(indexReady&&mediaRepairVersion!=semanticRefreshNotifiedVersion)
            {
                semanticRefreshNotifiedVersion=mediaRepairVersion;
                backgroundMaintenance.Wake(BackgroundMaintenanceKind.MediaRelocation);semanticRefreshPoll.Wake();
            }
            bool repaired=false;
            await backgroundMaintenance.RunAsync(BackgroundMaintenanceKind.MediaRelocation,CaptureMaintenanceContext(),async ct=>
            {
                var maintenance=mediaRelocationMaintenance??=new(store,NativeMediaStorePath);
                long before=maintenance.Snapshot.Relocated;bool advanced=await maintenance.ContinueAsync(ct);
                repaired=maintenance.Snapshot.Relocated>before;
                if(repaired)semanticRefreshPoll.Wake();
                await RefreshSemanticViewAfterRepair(ct);return advanced;
            },ntfsAccessLifetime.Token);
            if(repaired&&!exiting){await RefreshIndexedResults();UpdateStatus();}
        }
        catch(BackgroundMaintenanceScopeChangedException){}
        catch(OperationCanceledException)when(ntfsAccessLifetime.IsCancellationRequested||catalogConfigurationChanging){}
        catch(Exception){ /* Health and retry deadline belong to the maintenance supervisor. */ }
    }
}

/// <summary>Synchronous filesystem scans on their dedicated worker only.
/// Never changes the launcher process or UI priority.</summary>
internal sealed class StorageScanPriority:IDisposable
{
    readonly bool entered;
    internal bool Active=>entered;
    internal StorageScanPriority(){entered=SetThreadPriority(GetCurrentThread(),0x10000);}
    public void Dispose(){if(entered)SetThreadPriority(GetCurrentThread(),0x20000);}
    [DllImport("kernel32.dll")]static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll")][return:MarshalAs(UnmanagedType.Bool)]static extern bool SetThreadPriority(IntPtr thread,int priority);
}

public partial class MainWindow
{
    async Task ApplyExplicitRetention()
    {
        var paths=await store.RemoveExcludedDerivativesAsync();
        if(paths.Count==0)return;
        await Task.Run(()=>
        {
            foreach(var database in Directory.EnumerateFiles(ScoutSettings.DataDirectory,"*.sqlite")
                .Where(p=>Path.GetFileName(p) is "semantic.sqlite" or "semantic-jobs.sqlite" or "semantic-multimodal.sqlite" || p.Equals(store.PdfTextPath,StringComparison.OrdinalIgnoreCase) || p.Equals(store.WorkGraphPath,StringComparison.OrdinalIgnoreCase) || Path.GetFileName(p).StartsWith("semantic-native-",StringComparison.Ordinal)))
                DerivedRetention.RemoveDocumentLinks(database,paths);
            store.WorkGraph.RemoveDocumentLinks(paths);
        });
        recentQueryVectors.Clear();var cached=semanticStore;
        if(cached is not null)await Task.Run(cached.ClearSearchCache);
    }
}

public partial class MainWindow
{
    static string TimelineContract(MediaOptions options)=>MediaTimelineProcessor.Contract(options);
    async Task<bool> IndexTimedMedia(IndexedDocument doc,string profile,NativeMediaTools tools,MediaOptions options,MultimodalStore sidecar,SemanticJobLease? lease,CancellationToken token,Action? graphCheckpoint=null)
    {
        var reader=new NativeMediaReader(options,Environment.ProcessPath!,tools.Ffmpeg,tools.Ffprobe,tools.Pdf);
        var transcripts=new TranscriptStore(store.ResolveTranscriptPath(),coordinatorHealth);
        var processor=new MediaTimelineProcessor(sidecar,jobs:null,transcripts,store.IsMediaCurrent);
        async IAsyncEnumerable<TimelinePiece> Read(double first,[System.Runtime.CompilerServices.EnumeratorCancellation]CancellationToken ct)
        {
            await foreach(var piece in reader.Read(doc,ct,firstSeconds:first,continueTimeline:true))
                yield return new(piece.Bytes,piece.Kind==NativeMediaKind.Audio?InferenceMediaKind.Audio:InferenceMediaKind.Image,
                    piece.Channel,piece.Start??throw new InvalidDataException("Falta inicio temporal."),piece.End??throw new InvalidDataException("Falta final temporal."));
        }
        var result=await processor.RunAsync(doc,profile,options,lease,new TimelineExecution
        {
            Read=Read,State=()=>new(reader.CompletedSeconds,reader.Duration,reader.Coverage,reader.Detail),
            Wait=WaitForMediaTurn,CheckBudget=CheckResourceBudget,GraphCheckpoint=graphCheckpoint,
            Encode=async(piece,ct)=>
            {
                var session=await ReadyWorker(ct).ConfigureAwait(false);
                var batch=await session.EmbedMedia(piece.Bytes,piece.Kind==InferenceMediaKind.Audio?NativeMediaKind.Audio:NativeMediaKind.Image,ct).ConfigureAwait(false);
                if(batch.Vectors.Length!=1)throw new InvalidDataException("Cantidad de vectores temporal incompatible.");
                return new(batch.ProfileId+"|"+NativeMediaReader.Contract(options,tools.Ffmpeg,tools.Ffprobe),batch.Vectors[0],batch.Metrics.Request.TotalMilliseconds);
            },
            EncodeText=async(input,ct)=>
            {
                var session=await ReadyWorker(ct).ConfigureAwait(false);
                var watch=System.Diagnostics.Stopwatch.StartNew();
                var vectors=await session.Embed([input],"document",ct).ConfigureAwait(false);
                if(vectors.Length!=1)throw new InvalidDataException("Cantidad de vectores de transcripción incompatible.");
                return new(profile,vectors[0],watch.Elapsed.TotalMilliseconds);
            },
            Progress=activity=>RecordSemanticProgressAndStatus(()=>
            {
                pdfEncoded+=activity.Encoded;pdfReused+=activity.Reused;mediaEmbedMilliseconds+=activity.EmbedMilliseconds;
                if(activity.Encoded+activity.Reused>0)semanticLastUse=DateTime.UtcNow;
                semanticStatus=UiText.Get(UiStrings.MediaProgress,doc.Title,activity.Start,activity.Channel);
            })
        },token).ConfigureAwait(false);

        RecordSemanticProgressAndStatus(()=>{semanticStatus=UiText.Get(UiStrings.MediaProgressSaved,doc.Title,100*result.Completed/result.Duration,result.Completed,result.Duration);});return result.Complete;
    }
}
