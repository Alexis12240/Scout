using System;
using System.IO;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;

public partial class MainWindow
{
    readonly AutomaticWorkPolicy automaticWork=new();
    bool automaticSemanticRequested=>automaticWork.Requested;
    bool automaticSemanticFailed,automaticSemanticRunning;
    string automaticSemanticState="Automático: esperando archivos disponibles";
    double? fileProgressPercent;
    int mediaProcessed,mediaPlanned;
    bool mediaProcessing;
    void RequestAutomaticSemantics()
    {
        automaticWork.Request();WakeBackgroundMaintenance();
    }
    void WakeBackgroundMaintenance()=>backgroundMaintenance.WakeAll();
    void RetryAutomaticSemantics()=>automaticWork.Retry(TimeSpan.FromMinutes(30));
    void StopSemanticIndexing()
    {
        settings.SemanticAutomaticPaused=true;settings.Save();
        automaticWork.Stop();semanticCancellation?.Cancel();if(!semanticBusy&&!queryBusy)ReleaseWorker();
        automaticSemanticState="Automático detenido por ti · usa Indexar / reanudar";
    }
    bool HasLocalSemanticModel()
    {
        if(CurrentEngineOptions.Native)
        {
            var paths=NativeSemanticEngineAdapter.ResolveRuntimePaths(CurrentEngineOptions,AppContext.BaseDirectory);
            return File.Exists(paths.ModelPath)&&File.Exists(Path.Combine(Path.GetDirectoryName(paths.RuntimePath)!,"llama.dll"));
        }
        if(!SemanticEngineSession.ReferenceAvailable)return false;
        string cache=Environment.GetEnvironmentVariable("HF_HUB_CACHE")??Path.Combine(
            Environment.GetEnvironmentVariable("HF_HOME")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".cache","huggingface"),"hub");
        string snapshot=Path.Combine(cache,"models--google--embeddinggemma-2","snapshots",SemanticModelContract.Revision);
        return File.Exists(Path.Combine(ScoutSettings.DataDirectory,"semantic-runtime",".venv","Scripts","python.exe"))&&
            File.Exists(Path.Combine(snapshot,"model.safetensors"))&&File.Exists(Path.Combine(snapshot,"config.json"))&&File.Exists(Path.Combine(snapshot,"tokenizer.json"));
    }
    Task RunAutomaticSemantics()=>backendActivities.RunAsync(RunAutomaticSemanticsCore);
    async Task RunAutomaticSemanticsCore()
    {
        if(exiting||catalogConfigurationChanging||ManualInitialization||!indexReady||!settings.SemanticEnabled||paused||settings.SemanticAutomaticPaused||
            automaticSemanticFailed||automaticSemanticRunning||!automaticSemanticRequested||semanticBusy||queryBusy||ForegroundRecentlyActive||checkingSemanticProfile||automaticWork.State==AutomaticWorkState.WaitingRetry)return;
        try
        {
            if(!CurrentEngineOptions.Native&&!SemanticEngineSession.ReferenceAvailable)
            {automaticSemanticState="Perfil FP32 conservado: elige llama.cpp en Preferencias para usar esta edición, o continúa el índice anterior con la compilación de referencia.";return;}
            if(!HasLocalSemanticModel()){automaticSemanticState="Automático pendiente: instala el modelo y su motor local";return;}
            if(!automaticWork.TryStart(true))return;
            automaticSemanticRunning=true;
            automaticSemanticState="Automático activo · incorpora lotes confirmados sin esperar el barrido";
            await IndexSemantic();
            if(semanticPassFailed){automaticSemanticFailed=true;automaticSemanticState="Automático detenido por error · revisa el diagnóstico y reintenta";}
            else if(!settings.SemanticAutomaticPaused)automaticSemanticState=automaticWork.NextAttempt is {} next&&next>DateTimeOffset.UtcNow?"Automático: avance guardado · esperando reintento":automaticSemanticRequested?"Automático: siguiente lote pendiente":"Automático: en reposo · esperando nuevos cambios";
        }
        catch(Exception ex){automaticSemanticFailed=true;semanticError=ex.Message;automaticSemanticState="Automático detenido por error · revisa el diagnóstico y reintenta";}
        finally{if(automaticSemanticRunning)automaticWork.Complete();automaticSemanticRunning=false;}
    }
    string AutomaticSummary()=>!settings.SemanticEnabled?UiText.Get(UiStrings.AutomaticIndexingDisabledPreferences):settings.SemanticAutomaticPaused?UiText.Get(UiStrings.AutomaticIndexingStoppedYou):UiText.TranslateLabel(automaticSemanticState);
    static string Percentage(int done,int total)=>total<=0?UiText.Get(UiStrings.NoFilesBatch):$"{Math.Clamp(100.0*done/total,0,done<total?99.9:100):F1}% · {done:N0}/{total:N0}";
    static string CoveragePercent(double done,double total)=>total<=0?UiText.Get(UiStrings.TotalStillUnknown):$"{Math.Clamp(100*done/total,0,done<total?99.9:100):F1}%";
    string SemanticPercentages()=>(semanticTotal>mediaPlanned?UiText.Get(UiStrings.TextPrefix)+Percentage(Math.Max(0,semanticDone-mediaProcessed),semanticTotal-mediaPlanned)+UiText.Get(UiStrings.FilesCheckedBatch):UiText.Get(UiStrings.TextNoFilesCurrent))+
        (mediaPlanned>0?UiText.Get(UiStrings.CurrentCatalogMedia)+Percentage(mediaCurrent,mediaPlanned)+UiText.Get(UiStrings.SavedFilesBatchCheck)+Percentage(mediaProcessed,mediaPlanned):"")+
        (mediaEmpty>0?UiText.Get(UiStrings.EmptyZeroByteFiles,mediaEmpty):"")+
        (fragmentTotal>0?UiText.Get(UiStrings.TextFragments)+Percentage(fragmentDone,fragmentTotal):"")+
        UiText.Get(UiStrings.ErrorsBatchDeferredAnother,semanticErrors,semanticDeferred)+
        (indexingBusy?UiText.Get(UiStrings.ScanStillDiscoveringChanges):"");
}
