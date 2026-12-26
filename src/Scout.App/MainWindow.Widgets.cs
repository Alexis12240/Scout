using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Scout.Core;
using Scout.Glass;
namespace Scout;

public partial class MainWindow
{
    static readonly TimeSpan WidgetsReadLimit=TimeSpan.FromMilliseconds(250),MachineReadEvery=TimeSpan.FromSeconds(30);
    WidgetsPanel? widgetsPanel;
    readonly PageIcons pageIcons=new(Path.Combine(ScoutSettings.DataDirectory,"WebWidgetProfile","icons"));
    CoreWebView2? iconBrowser;
    bool widgetsOpening;

    /// <summary>The widgets have no player: the strip under the bar is the only one.</summary>
    internal bool WidgetsShowPlayer=>false;
    /// <summary>The glass of the bar, from the corner of the window.</summary>
    internal Rect BarBounds=>BarIsland.TransformToAncestor(this).TransformBounds(new Rect(BarIsland.RenderSize));

    /// <summary>Opens the widgets beside the bar, or closes them (Shift+F4).</summary>
    async Task ToggleWidgets()
    {
        if(widgetsPanel is {} open){open.Leave();return;}
        if(widgetsOpening||exiting)return;
        widgetsOpening=true;
        try
        {
            var panel=new WidgetsPanel(this,CurrentTask,countdown);
            var widgets=panel.Widgets;
            var pages=WebWidgetCatalog.ResolveEnabled(settings.EnabledWebWidgets);
            pageIcons.Load(pages);
            widgets.ShowShortcuts(pages,pageIcons.Find);
            widgets.WebOpened+=page=>{panel.Leave();OpenShortcut(page).Observe("web-widget");};
            widgets.AddRequested+=()=>{panel.Leave();OpenPreferences(PreferenceSection.Widgets);};
            widgets.ReadingOpened+=item=>{panel.Leave();OpenReading(item).Observe("widgets-reading");};
            widgets.TaskAction+=task=>{RunTaskAction(task);panel.Refresh();};
            widgets.TimerPauseRequested+=()=>{if(countdown.Paused)countdown.Resume();else countdown.Pause();panel.Refresh();};
            widgets.TimerRestartRequested+=()=>{countdownNotice?.Leave();countdown.Restart();WatchCountdown();panel.Refresh();};
            widgets.TimerRemoveRequested+=()=>{countdownNotice?.Leave();countdown.Clear();panel.Refresh();};
            // Read before it opens, so it does not grow in front of the user; a drive that has to wake up does not hold it back.
            var reading=ShowReading(widgets);var machine=ShowMachine(widgets);
            await Task.WhenAny(Task.WhenAll(reading,machine),Task.Delay(WidgetsReadLimit));
            reading.Observe("widgets-reading");machine.Observe("widgets-machine");
            if(exiting||!IsVisible||widgetsPanel is not null)return;
            widgetsPanel=panel;
            RefreshCountdownGlass();
            var machineTimer=new DispatcherTimer(DispatcherPriority.Background){Interval=MachineReadEvery};
            machineTimer.Tick+=(_,_)=>ShowMachine(widgets).Observe("widgets-machine");
            panel.Finished+=()=>
            {
                if(!ReferenceEquals(widgetsPanel,panel))return;
                widgetsPanel=null;
                machineTimer.Stop();
                if(liquidBackdrop is not null)liquidBackdrop.Companion=IntPtr.Zero;
                RefreshCountdownGlass();
            };
            var (tint,frosted,edge)=WidgetsGlass();
            panel.Open(glassLive?liquidBackdrop:null,tint,frosted,edge);
            if(liquidBackdrop is not null){liquidBackdrop.Companion=panel.Handle;liquidBackdrop.RequestImmediateCapture();}
            machineTimer.Start();
        }
        finally{widgetsOpening=false;}
    }

    (Brush Tint,bool Frosted,double Edge) WidgetsGlass()
    {
        bool contrast=SystemParameters.HighContrast,frosted=!contrast&&!glassLive;
        return (frosted?LiquidBrushes.CreateFrost(true):LiquidBrushes.CreateWidgetsGlass(LiquidBrushes.ActiveBackdropTint),frosted,contrast?0:BarRim.Opacity);
    }

    void RefreshWidgetsGlass()
    {
        RefreshCountdownGlass();
        if(widgetsPanel is not {} panel)return;
        var (tint,frosted,edge)=WidgetsGlass();
        panel.ShowGlass(glassLive?liquidBackdrop:null,tint,frosted,edge);
    }

    // --- Web pages

    async Task OpenShortcut(WebWidgetDescriptor page)
    {
        await OpenWebWidgetAsync(page);
        if(exiting||browser?.CoreWebView2 is not {} core)return;
        if(!ReferenceEquals(iconBrowser,core))
        {
            iconBrowser=core;
            core.FaviconChanged+=(_,_)=>KeepPageIcon(core).Observe("web-widget-icon");
        }
        // The page may already have been there, with nothing left to announce.
        await KeepPageIcon(core);
    }

    async Task KeepPageIcon(CoreWebView2 core)
    {
        try
        {
            string address=core.Source;
            if(PageIcons.Owner(address) is not {} page||string.IsNullOrEmpty(core.FaviconUri)||PageIcons.HasCount(core.DocumentTitle))return;
            using var stream=await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
            if(stream is null)return;
            using var copy=new MemoryStream();
            await stream.CopyToAsync(copy);
            // It may have moved on while the icon was on its way.
            if(core.Source==address&&!PageIcons.HasCount(core.DocumentTitle))pageIcons.Keep(page,copy.ToArray());
        }
        // The page was closed meanwhile, or its icon cannot be read: the shortcut stays as it was.
        catch(Exception error) when(error is COMException or ObjectDisposedException or InvalidOperationException or IOException or ArgumentException){}
    }

    // --- Keep reading

    async Task ShowReading(WidgetsContent widgets)
    {
        var positions=settings.PdfPositions.ToArray();
        var item=await Task.Run(()=>OwnWidgets.KeepReading(positions,path=>
        {
            try{return File.Exists(path)?File.GetLastWriteTimeUtc(path).Ticks:null;}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){return null;}
        }));
        widgets.ShowReading(item,DateTime.Now);
    }

    /// <summary>The reader goes to the saved page by itself.</summary>
    async Task OpenReading(ReadingItem item)
    {
        if(!await EnsureIndexReady()||!await Task.Run(()=>store.CanAccessPath(item.Path))){Notify(UiText.Get(UiStrings.FileNoLongerAvailable));return;}
        if(exiting||!IsVisible)return;
        if(internalPageOpen)CloseInternalPage();
        if(webVisible)ReturnToLauncher();
        if(previewOpen)ClosePreview();
        EnsureMediaExtractionConfigured();
        await OpenPreview(new Hit(item.Name,item.Path,"","",HitKinds.File),"reading\n"+item.Path);
    }

    // --- What Scout is doing

    ScoutTask? CurrentTask()
    {
        var tasks=new List<ScoutTask>();
        foreach(var (id,job) in modelDownloads)
            if(ModelCatalog.Find(id) is {} model)
                tasks.Add(new(ScoutTaskKind.Download,model.Name,EnglishLevels?$"{Size(job.Done)} of {Size(model.Bytes)}":$"{Size(job.Done)} de {Size(model.Bytes)}",Known(job.Done,model.Bytes)));
        string meaning=EnglishLevels?"Semantic analysis":"Análisis semántico";
        if(semanticBusy)
        {
            int total=semanticTotal,done=Math.Min(semanticDone,total);
            string detail=total<=0?(EnglishLevels?"Preparing":"Preparando"):EnglishLevels?$"{done:N0} of {total:N0} documents":$"{done:N0} de {total:N0} documentos";
            tasks.Add(new(ScoutTaskKind.Meaning,meaning,detail,Known(done,total),Paused:semanticPaused));
        }
        else if(semanticPassFailed&&settings.SemanticEnabled)
            tasks.Add(new(ScoutTaskKind.Meaning,meaning,EnglishLevels?"It did not finish":"No terminó",null,Failed:true));
        string files=EnglishLevels?"File index":"Índice de archivos";
        if(indexingBusy)tasks.Add(new(ScoutTaskKind.Files,files,EnglishLevels?"Looking for changes":"Buscando cambios",fileProgressPercent/100));
        else if(paused)tasks.Add(new(ScoutTaskKind.Files,files,EnglishLevels?"Paused":"En pausa",fileProgressPercent/100,Paused:true));
        return OwnWidgets.Foremost(tasks);

        static double? Known(double done,double total)=>total>0?Math.Clamp(done/total,0,1):null;
    }

    void RunTaskAction(ScoutTask task)
    {
        switch(task.Kind)
        {
            // What was already downloaded stays, and the download goes on from there.
            case ScoutTaskKind.Download:
                foreach(var (id,job) in modelDownloads)if(ModelCatalog.Find(id)?.Name==task.Title)job.Cancel.Cancel();
                break;
            case ScoutTaskKind.Meaning:
                if(semanticBusy)ToggleSemanticPause();else IndexSemantic().Observe("widgets-semantic");
                break;
            case ScoutTaskKind.Files:
                if(paused){paused=false;IndexNow().Observe("widgets-index");}
                else{paused=true;indexing?.Cancel();UpdateStatus();}
                break;
        }
    }

    // --- The computer

    static async Task ShowMachine(WidgetsContent widgets)=>widgets.ShowMachine(await Task.Run(ReadMachine));

    static MachineState? ReadMachine()
    {
        string root=Path.GetPathRoot(Environment.SystemDirectory)??"C:\\";
        long free=0,total=0;
        try{var drive=new DriveInfo(root);free=drive.AvailableFreeSpace;total=drive.TotalSize;}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){}
        var power=System.Windows.Forms.SystemInformation.PowerStatus;
        bool battery=(power.BatteryChargeStatus&System.Windows.Forms.BatteryChargeStatus.NoSystemBattery)==0&&power.BatteryLifePercent<=1;
        return new(root[..1],free,total,battery?power.BatteryLifePercent:null,
            power.BatteryLifeRemaining>0?TimeSpan.FromSeconds(power.BatteryLifeRemaining):null,
            power.PowerLineStatus==System.Windows.Forms.PowerLineStatus.Online);
    }
}
