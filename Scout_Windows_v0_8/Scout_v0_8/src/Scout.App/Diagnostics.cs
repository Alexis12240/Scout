using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Threading.Tasks;
namespace Scout;
public partial class MainWindow
{
    void ShowDiagnostics()
    {
        var window=new Window{Owner=this,Title="Scout · Progreso y diagnóstico",Width=690,Height=560,WindowStartupLocation=WindowStartupLocation.CenterOwner,Style=(Style)Application.Current.FindResource("ScoutWindow")};
        var panel=new DockPanel{Margin=new Thickness(18)};window.Content=panel;
        var progress=new ProgressBar{Height=6,Minimum=0,Maximum=100,Margin=new Thickness(0,0,0,14)};DockPanel.SetDock(progress,Dock.Top);panel.Children.Add(progress);
        var buttons=new WrapPanel();DockPanel.SetDock(buttons,Dock.Bottom);panel.Children.Add(buttons);
        var detail=new TextBox{IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,FontSize=12,Background=System.Windows.Media.Brushes.Transparent};panel.Children.Add(detail);
        void Add(string label,Action run){var button=new Button{Content=label};button.Click+=(_,_)=>run();buttons.Children.Add(button);}
        Add("Pausar / reanudar",()=>{if(semanticBusy)ToggleSemanticPause();});Add("Detener tarea",()=>semanticCancellation?.Cancel());Add("Cancelar consulta",()=>queryCancellation?.Cancel());
        string gpu="Tarjetas: consultando…";bool gpuRead=false;
        string tree="Árbol de procesos: sin muestra";int? treePid=null;bool sampling=false;DateTime sampleTime=DateTime.MinValue;
        async void Sample(){if(sampling||DateTime.UtcNow-sampleTime<TimeSpan.FromSeconds(5))return;sampling=true;var pid=semanticWorker?.ProcessId;try{if(!gpuRead){gpu=await Task.Run(ProcessDiagnostics.Gpus);gpuRead=true;}tree=pid.HasValue?await Task.Run(()=>ProcessDiagnostics.OwnTree(pid.Value)):"Python semántico no iniciado";treePid=pid;sampleTime=DateTime.UtcNow;}finally{sampling=false;}}
        string Report()=>"Scout 0.8\nArchivos en índice: "+indexCount+"\nAtajo: "+Scout.Core.Hotkeys.Describe(settings.HotkeyModifiers,settings.HotkeyKey)+"\nAplicaciones detectadas: "+apps.Count+"\nÚltima revisión de apps: "+lastAppScan.ToLocalTime().ToString("T")+"\nError de apps: "+appDiscoveryError+"\nCristal: "+backdropStatus+"\n\n"+SemanticDetails()+"\n\n"+gpu+"\n\n"+(treePid==semanticWorker?.ProcessId?tree:"Actualizando muestra de procesos...");
        Add("Copiar diagnóstico",()=>{try{Clipboard.SetText(Report());}catch(Exception ex){Notify(ex.Message);}});
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};void Refresh(){Sample();var selection=detail.SelectionStart;detail.Text=Report();detail.SelectionStart=Math.Min(selection,detail.Text.Length);progress.IsIndeterminate=semanticBusy&&fragmentTotal==0;progress.Value=fragmentTotal>0?100.0*fragmentDone/fragmentTotal:0;}
        timer.Tick+=(_,_)=>Refresh();window.Closed+=(_,_)=>timer.Stop();Refresh();timer.Start();window.Show();
    }
}
