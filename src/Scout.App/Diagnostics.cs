using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Threading.Tasks;
namespace Scout;
public partial class MainWindow
{
    static string SearchDuration(double? milliseconds)=>milliseconds.HasValue?milliseconds.Value.ToString("F1")+" ms":"pendiente / no medida";
    string ShortcutReport()
    {
        var fallback=Scout.Core.Hotkeys.Describe(settings.HotkeyModifiers,settings.HotkeyKey);
        var state=hotkeyAvailable?"activo":"no disponible";
        return windowsKey?.IsRunning==true?$"Principal: Windows (hilo dedicado activo)\nAlternativo: {fallback} ({state})":$"Principal: {fallback} ({state})\nWindows sola: desactivada / no disponible";
    }
    void ShowDiagnostics()
    {
        var panel=new StatusView();
        var summary=panel.Phase;var progress=panel.Progress;var buttons=panel.Actions;var detail=panel.Technical;
        Button Add(string label,Action run){var button=new Button{Content=label};button.Click+=(_,_)=>run();buttons.Children.Add(button);return button;}
        var pause=Add("Pausar",()=>{if(semanticBusy)ToggleSemanticPause();});var stop=Add("Detener tarea",()=>semanticCancellation?.Cancel());var cancel=Add("Cancelar consulta",()=>queryCancellation?.Cancel());
        var retry=Add("Indexar / reanudar",async()=>await IndexSemantic());
        string gpu="Tarjetas: consultando…",local="Índice local: consultando…",stored="Índice semántico: consultando…";bool gpuRead=false,closed=false;
        string tree="Árbol de procesos: sin muestra",treeMemory="Pendiente de muestreo";int? treePid=null;bool sampling=false;DateTime sampleTime=DateTime.MinValue;
        async void Sample()
        {
            if(sampling||closed||DateTime.UtcNow-sampleTime<TimeSpan.FromSeconds(5))return;sampling=true;var pid=semanticWorker?.ProcessId;
            try
            {
                if(!gpuRead){gpu=await Task.Run(ProcessDiagnostics.Gpus);gpuRead=true;}
                if(!await EnsureIndexReady())return;
                var names=await Task.Run(store.State);local=$"Índice local: {names.Names:N0} nombres · {names.ContentReady:N0} archivos comprobados para contenido · {names.Pending:N0} pendientes de extraer/comprobar";
                var state=await Task.Run(()=>Vectors.State());stored=$"Índice guardado: {state.Documents:N0} documentos · {state.Chunks:N0} fragmentos completos · {state.Pending:N0} fragmentos reanudables";
                if(pid.HasValue)
                {
                    var sample=await Task.Run(()=>ProcessDiagnostics.OwnTree(pid.Value));tree=sample.Details;
                    treeMemory=sample.MemoryBytes.HasValue?$"{sample.MemoryBytes.Value/1048576.0:F0} MB ({(sample.Complete?"muestra puntual":"muestra parcial")}, {DateTime.Now:T})":"No disponible";
                }
                else{tree="Worker descargado: no hay proceso de modelo activo";treeMemory="Sin proceso activo";}
                treePid=pid;sampleTime=DateTime.UtcNow;
            }
            catch(Exception ex){stored="No se pudo leer el estado persistente: "+ex.Message;}
            finally{sampling=false;}
        }
        string Report()=>"Scout 0.11.1 · candidata local 7\n"+StartupReport()+"\n"+local+"\n"+stored+"\nEntradas en índice local: "+indexCount+"\nEstado de archivos: "+indexPhase+"\nÚltima búsqueda hasta asignar lista ("+searchTimingScope+"): primeros resultados "+SearchDuration(searchFirstMs)+" · completa "+SearchDuration(searchCompleteMs)+"\n"+ShortcutReport()+"\nAplicaciones detectadas: "+apps.Count+"\nÚltima revisión de apps: "+lastAppScan.ToLocalTime().ToString("T")+"\nError de apps: "+appDiscoveryError+"\nUI: "+resultPublications+" publicaciones · "+resultChanges+" con cambios · "+previewCardBuilds+" fichas construidas · "+backdropApplications+" aplicaciones del fondo"+"\nCristal: "+backdropStatus+"\nIdentidad de Windows: "+shellIdentityStatus+"\n\n"+SemanticDetails(treePid==semanticWorker?.ProcessId?treeMemory:"Actualizando muestra…")+"\n\n"+gpu+"\n\n"+(treePid==semanticWorker?.ProcessId?tree:"Actualizando muestra de procesos…");
        Add("Copiar diagnóstico",()=>{try{Clipboard.SetText(Report());}catch(Exception ex){Notify(ex.Message);}});
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
        void Refresh()
        {
            Sample();var report=Report();
            if(detail.Text!=report){var selection=detail.SelectionStart;var length=detail.SelectionLength;var scroll=detail.VerticalOffset;detail.Text=report;detail.Select(Math.Min(selection,detail.Text.Length),Math.Min(length,Math.Max(0,detail.Text.Length-selection)));detail.ScrollToVerticalOffset(scroll);}
            summary.Text=(queryBusy?"Consulta activa":semanticBusy?(semanticPaused?"Indexación pausada":"Indexación activa"):semanticError.Length>0?"La última tarea terminó con un error; puedes reintentar":"Sin tarea activa · el índice guardado sigue disponible");
            panel.FileState.Text=local.Replace("Índice local: ","")+"\n"+indexPhase;
            panel.SemanticState.Text=stored.Replace("Índice guardado: ","")+"\n"+(semanticBusy?semanticStatus:"Sin tarea en curso");
            panel.EngineState.Text=(semanticWorker?.DeviceDescription??"Motor descargado")+"\nModo: "+settings.SemanticMode+"\nRAM del árbol: "+(treePid==semanticWorker?.ProcessId?treeMemory:"Actualizando…");
            panel.Timing.Text="Transcurrido: "+Scout.Core.Personalization.Duration(semanticElapsed.Elapsed.TotalSeconds)+"\nRestante: "+(semanticBusy&&!semanticPaused&&secondsPerFragment>0?Scout.Core.Personalization.Duration(Math.Max(0,fragmentTotal-fragmentDone)*secondsPerFragment):"Calculando / no disponible")+"\nVelocidad: "+(secondsPerFragment>0?(1/secondsPerFragment).ToString("F2")+" fragmentos/s":"Sin muestra");
            panel.Issue.Text=semanticError.Length>0?semanticError:semanticWorker?.DeviceDescription.StartsWith("cpu",StringComparison.OrdinalIgnoreCase)==true?"Motor en CPU · dispositivo elegido: "+settings.SemanticDevice+". Máximo rendimiento no fuerza el uso de CUDA.":"";
            panel.Issue.Visibility=panel.Issue.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
            progress.Visibility=semanticBusy||queryBusy?Visibility.Visible:Visibility.Collapsed;progress.IsIndeterminate=queryBusy||semanticBusy&&fragmentTotal==0;progress.Value=fragmentTotal>0?100.0*fragmentDone/fragmentTotal:0;
            pause.Visibility=stop.Visibility=semanticBusy?Visibility.Visible:Visibility.Collapsed;cancel.Visibility=queryBusy?Visibility.Visible:Visibility.Collapsed;retry.Visibility=settings.SemanticEnabled&&!semanticBusy&&!queryBusy?Visibility.Visible:Visibility.Collapsed;pause.IsEnabled=stop.IsEnabled=semanticBusy;pause.Content=semanticPaused?"Reanudar":"Pausar";cancel.IsEnabled=queryBusy;retry.IsEnabled=settings.SemanticEnabled&&!semanticBusy&&!indexingBusy&&!queryBusy;
        }
        timer.Tick+=(_,_)=>Refresh();Refresh();timer.Start();ShowInternalPage("Estado de Scout",panel,()=>{closed=true;timer.Stop();});
    }
}
