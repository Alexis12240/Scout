using System;
using System.IO;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;

public partial class MainWindow
{
    bool automaticSemanticRequested,automaticSemanticFailed,automaticSemanticRunning;
    DateTime automaticSemanticStarted=DateTime.MinValue;
    string automaticSemanticState="Automático: esperando archivos disponibles";
    double? fileProgressPercent;
    int mediaProcessed,mediaPlanned;
    bool mediaProcessing;
    void RequestAutomaticSemantics()=>automaticSemanticRequested=true;
    void StopSemanticIndexing()
    {
        settings.SemanticAutomaticPaused=true;settings.Save();
        automaticSemanticRequested=false;semanticCancellation?.Cancel();if(!semanticBusy&&!queryBusy)ReleaseWorker();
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
        if(exiting||ManualInitialization||!indexReady||!settings.SemanticEnabled||paused||settings.SemanticAutomaticPaused||
            automaticSemanticFailed||automaticSemanticRunning||!automaticSemanticRequested||semanticBusy||queryBusy||checkingSemanticProfile||
            DateTime.UtcNow-automaticSemanticStarted<TimeSpan.FromSeconds(10))return;
        try
        {
            if(!CurrentEngineOptions.Native&&!SemanticEngineSession.ReferenceAvailable)
            {automaticSemanticState="Perfil FP32 conservado: elige llama.cpp en Preferencias para usar esta edición, o continúa el índice anterior con la compilación de referencia.";return;}
            if(!HasLocalSemanticModel()){automaticSemanticState="Automático pendiente: instala el modelo y su motor local";return;}
            automaticSemanticRequested=false;automaticSemanticRunning=true;automaticSemanticStarted=DateTime.UtcNow;
            automaticSemanticState="Automático activo · incorpora lotes confirmados sin esperar el barrido";
            await IndexSemantic();
            if(semanticPassFailed){automaticSemanticFailed=true;automaticSemanticState="Automático detenido por error · revisa el diagnóstico y reintenta";}
            else if(!settings.SemanticAutomaticPaused)automaticSemanticState=automaticSemanticRequested?"Automático: siguiente lote pendiente":"Automático: esperando nuevos cambios";
        }
        catch(Exception ex){automaticSemanticFailed=true;semanticError=ex.Message;automaticSemanticState="Automático detenido por error · revisa el diagnóstico y reintenta";}
        finally{automaticSemanticRunning=false;}
    }
    string AutomaticSummary()=>!settings.SemanticEnabled?"Automático desactivado en Preferencias":settings.SemanticAutomaticPaused?"Automático detenido por ti · usa Indexar / reanudar":automaticSemanticState;
    static string Percentage(int done,int total)=>total<=0?"sin archivos en este lote":$"{Math.Clamp(100.0*done/total,0,done<total?99.9:100):F1}% · {done:N0}/{total:N0}";
    static string CoveragePercent(double done,double total)=>total<=0?"total aún desconocido":$"{Math.Clamp(100*done/total,0,done<total?99.9:100):F1}%";
    string SemanticPercentages()=>(semanticTotal>mediaPlanned?"Texto: "+Percentage(Math.Max(0,semanticDone-mediaProcessed),semanticTotal-mediaPlanned)+" archivos revisados del lote":"Texto: sin archivos en el lote actual")+
        (mediaPlanned>0?"\nMultimedia vigente del catálogo: "+Percentage(mediaCurrent,mediaPlanned)+" archivos guardados · revisión del lote: "+Percentage(mediaProcessed,mediaPlanned):"")+
        (mediaEmpty>0?$"\nSin contenido: {mediaEmpty:N0} archivos de 0 bytes · fuera de la cola hasta que cambien":"")+
        (fragmentTotal>0?"\nFragmentos de texto: "+Percentage(fragmentDone,fragmentTotal):"")+
        $"\nCon error en este lote: {semanticErrors:N0} · aplazados para otra pasada: {semanticDeferred:N0}"+
        (indexingBusy?"\nEl barrido sigue descubriendo cambios; los siguientes lotes se incorporan automáticamente.":"");
}
