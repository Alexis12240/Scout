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
        return windowsKey is not null?$"Principal: Windows (activo)\nAlternativo: {fallback} ({state})":$"Principal: {fallback} ({state})\nWindows sola: desactivada / no disponible";
    }
    void ShowDiagnostics()
    {
        var panel=new DockPanel{Margin=new Thickness(10)};
        var summary=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,14),Foreground=System.Windows.Media.Brushes.LightSteelBlue};DockPanel.SetDock(summary,Dock.Top);panel.Children.Add(summary);
        var progress=new ProgressBar{Height=5,Minimum=0,Maximum=100,Margin=new Thickness(0,0,0,14)};DockPanel.SetDock(progress,Dock.Top);panel.Children.Add(progress);
        var buttons=new WrapPanel{Margin=new Thickness(0,12,0,0)};DockPanel.SetDock(buttons,Dock.Bottom);panel.Children.Add(buttons);
        var detail=new TextBox{IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,FontSize=12,Background=System.Windows.Media.Brushes.Transparent};panel.Children.Add(detail);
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
        string Report()=>"Scout 0.11.1 · candidata local 1\n"+StartupReport()+"\n"+local+"\n"+stored+"\nEntradas en índice local: "+indexCount+"\nEstado de archivos: "+indexPhase+"\nÚltima búsqueda hasta asignar lista ("+searchTimingScope+"): primeros resultados "+SearchDuration(searchFirstMs)+" · completa "+SearchDuration(searchCompleteMs)+"\n"+ShortcutReport()+"\nAplicaciones detectadas: "+apps.Count+"\nÚltima revisión de apps: "+lastAppScan.ToLocalTime().ToString("T")+"\nError de apps: "+appDiscoveryError+"\nCristal: "+backdropStatus+"\nIdentidad de Windows: "+shellIdentityStatus+"\n\n"+SemanticDetails(treePid==semanticWorker?.ProcessId?treeMemory:"Actualizando muestra…")+"\n\n"+gpu+"\n\n"+(treePid==semanticWorker?.ProcessId?tree:"Actualizando muestra de procesos…");
        Add("Copiar diagnóstico",()=>{try{Clipboard.SetText(Report());}catch(Exception ex){Notify(ex.Message);}});
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
        void Refresh()
        {
            Sample();var report=Report();
            if(detail.Text!=report){var selection=detail.SelectionStart;var length=detail.SelectionLength;var scroll=detail.VerticalOffset;detail.Text=report;detail.Select(Math.Min(selection,detail.Text.Length),Math.Min(length,Math.Max(0,detail.Text.Length-selection)));detail.ScrollToVerticalOffset(scroll);}
            summary.Text=(queryBusy?"Consulta activa":semanticBusy?(semanticPaused?"Indexación pausada":"Indexación activa"):semanticError.Length>0?"La última tarea terminó con un error; puedes reintentar":"Sin tarea activa · el índice guardado sigue disponible")+"\n"+stored;
            progress.Visibility=semanticBusy||queryBusy?Visibility.Visible:Visibility.Collapsed;progress.IsIndeterminate=queryBusy||semanticBusy&&fragmentTotal==0;progress.Value=fragmentTotal>0?100.0*fragmentDone/fragmentTotal:0;
            pause.IsEnabled=stop.IsEnabled=semanticBusy;pause.Content=semanticPaused?"Reanudar":"Pausar";cancel.IsEnabled=queryBusy;retry.IsEnabled=settings.SemanticEnabled&&!semanticBusy&&!indexingBusy&&!queryBusy;
        }
        timer.Tick+=(_,_)=>Refresh();Refresh();timer.Start();ShowInternalPage("Estado de Scout",panel,()=>{closed=true;timer.Stop();});
    }
}
