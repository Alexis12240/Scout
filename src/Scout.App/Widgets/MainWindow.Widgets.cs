using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Scout.Core;
using Scout.Glass;
namespace Scout;

public partial class MainWindow
{
    static readonly TimeSpan WidgetsReadLimit=TimeSpan.FromMilliseconds(250),MachineReadEvery=TimeSpan.FromSeconds(30);
    WidgetsPanel? widgetsPanel;
    bool widgetsOpening;

    /// <summary>The widgets have no player: the strip under the bar is the only one.</summary>
    internal bool WidgetsShowPlayer=>false;
    /// <summary>The glass of the bar, from the corner of the window.</summary>
    internal Rect BarBounds=>BarIsland.TransformToAncestor(this).TransformBounds(new Rect(BarIsland.RenderSize));

    void Widgets_Click(object sender,RoutedEventArgs e)=>ToggleWidgets().Observe("widgets-open");

    /// <summary>Opens the widgets beside the bar, or closes them (Ctrl G, unless the user chose other keys).</summary>
    async Task ToggleWidgets()
    {
        if(widgetsPanel is {} open){open.Leave();return;}
        if(widgetsOpening||exiting)return;
        widgetsOpening=true;
        bool used=focusTarget>0;
        // Both go beside the bar.
        if(webWidget is {Pinned:false} page)page.Leave(atOnce:true);
        try
        {
            var panel=new WidgetsPanel(this,()=>WidgetOn("tasks")?CurrentTask():null,countdown,()=>WidgetOn("timer"));
            var widgets=panel.Widgets;
            var pages=WebWidgetCatalog.ResolveEnabled(settings.EnabledWebWidgets);
            pageIcons.Load(pages);
            AskPageIcons().Observe("web-widget-icons");
            widgets.ShowShortcuts(pages,pageIcons.Find);
            ShowNews(widgets);
            widgets.WebOpened+=page=>{OpenWebWindow(page).Observe("web-widget");};
            widgets.AddRequested+=()=>{panel.Leave();OpenPreferences(PreferenceSection.Widgets);};
            widgets.ReadingOpened+=item=>{panel.Leave();OpenReading(item).Observe("widgets-reading");};
            widgets.TaskAction+=task=>{RunTaskAction(task);panel.Refresh();};
            widgets.TimerStartRequested+=time=>{if(StartCountdown(time,null))panel.Refresh();};
            widgets.TimerPauseRequested+=()=>{if(countdown.Paused)countdown.Resume();else countdown.Pause();panel.Refresh();};
            widgets.TimerRestartRequested+=()=>{countdownNotice?.Leave();countdown.Restart();WatchCountdown();panel.Refresh();};
            ShowCopied(widgets);ConnectAssistant(widgets);
            widgets.Slides=ScoutMotion.Enabled;
            widgets.ShowOrder(settings.WidgetOrder,id=>id is "open" or "notes" or ScoutSettings.CopiedWidget||WidgetOn(id));
            widgets.Arranged+=KeepWidgetOrder;
            widgets.CalendarRequested+=()=>{panel.Leave();OpenPreferences(PreferenceSection.Widgets);};
            widgets.AppointmentOpened+=OpenAppointment;
            widgets.AppointmentPostponed+=PostponeAppointment;
            widgets.TimerRemoveRequested+=()=>{countdownNotice?.Leave();countdown.Clear();panel.Refresh();};
            // Read before it opens, so it does not grow in front of the user; a drive that has to wake up does not hold it back.
            var reading=ShowReading(widgets);var machine=ShowMachine(widgets);var agenda=ShowSavedAgenda(widgets);
            await Task.WhenAny(Task.WhenAll(reading,machine,agenda),Task.Delay(WidgetsReadLimit));
            reading.Observe("widgets-reading");machine.Observe("widgets-machine");agenda.Observe("widgets-agenda");
            if(exiting||!IsVisible||widgetsPanel is not null||used&&focusTarget==0)return;
            widgetsPanel=panel;panel.Unsettled+=StartLegibility;
            var machineTimer=new DispatcherTimer(DispatcherPriority.Background){Interval=MachineReadEvery};
            machineTimer.Tick+=(_,_)=>{ShowMachine(widgets).Observe("widgets-machine");ShowAgenda(widgets);};
            panel.Finished+=()=>
            {
                if(!ReferenceEquals(widgetsPanel,panel))return;
                widgetsPanel=null;
                machineTimer.Stop();
                RefreshSmallGlass();
            };
            var (tint,frosted,edge)=WidgetsGlass();
            panel.Open(glassLive?liquidBackdrop:null,tint,frosted,edge);
            RefreshSmallGlass();
            machineTimer.Start();
        }
        finally{widgetsOpening=false;}
    }

    /// <summary>The bar stays behind the application that is used now, but the widgets are in front of everything: they do not stay
    /// there alone. Only a picture of Scout (F8) needs them while another application has the focus.</summary>
    void PutWidgetsAway(){if(liquidBackdrop is not {SuspendReason:"snipping"})widgetsPanel?.Leave();}

    void KeepWidgetOrder(IReadOnlyList<string> order)
    {
        settings.WidgetOrder=[..order];
        try{settings.Save();}
        catch(Exception error){NotifyFailure(PlainError.Text(error,UiText.Language));}
    }

    (Brush Tint,bool Frosted,double Edge) WidgetsGlass()
    {
        bool contrast=SystemParameters.HighContrast,frosted=!contrast&&!glassLive;
        return (frosted?LiquidBrushes.CreateFrost(true):LiquidBrushes.CreateWidgetsGlass(LiquidBrushes.ActiveBackdropTint),frosted,contrast?0:BarRim.Opacity);
    }

    void RefreshWidgetsGlass()
    {
        RefreshSmallGlass();
        if(widgetsPanel is not {} panel)return;
        var (tint,frosted,edge)=WidgetsGlass();
        panel.ShowGlass(glassLive?liquidBackdrop:null,tint,frosted,edge);
    }

    // --- Keep reading

    async Task ShowReading(WidgetsContent widgets)
    {
        if(!WidgetOn("reading")){widgets.ShowReading(null,DateTime.Now);return;}
        var positions=settings.PdfPositions.ToArray();
        var item=await Task.Run(()=>LastRead(positions));
        widgets.ShowReading(item,DateTime.Now,hint:true);
    }

    /// <summary>The reader goes to the saved page by itself.</summary>
    async Task OpenReading(ReadingItem item)
    {
        if(!await EnsureIndexReady()||!await Task.Run(()=>store.CanAccessPath(item.Path))){NotifyFailure(UiText.Get(UiStrings.FileNoLongerAvailable));return;}
        if(exiting||!IsVisible)return;
        if(internalPageOpen)CloseInternalPage();
        if(webVisible)ReturnToLauncher();
        if(previewOpen)ClosePreview();
        EnsureMediaExtractionConfigured();
        await OpenPreview(new Hit(item.Name,item.Path,"","",HitKinds.File),"reading\n"+item.Path);
    }

    /// <summary>What was kept of the calendar, and then what it says now.</summary>
    async Task ShowSavedAgenda(WidgetsContent widgets)
    {
        await LoadCalendar();
        ShowAgenda(widgets);
        if(calendar.Connected&&AgendaOn&&DateTime.UtcNow-agendaAsked>TimeSpan.FromMinutes(2))ReadCalendar().Observe("agenda");
    }

    // --- What Scout is doing

    ScoutTask? CurrentTask()
    {
        var tasks=new List<ScoutTask>();
        foreach(var (id,job) in modelDownloads)
            if(ModelCatalog.Find(id) is {} model)
                tasks.Add(new(ScoutTaskKind.Download,model.Name,EnglishLevels?$"{Size(job.Done)} of {Size(model.TotalBytes)}":$"{Size(job.Done)} de {Size(model.TotalBytes)}",Known(job.Done,model.TotalBytes)));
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

    async Task ShowMachine(WidgetsContent widgets){HearBattery();widgets.ShowMachine(WidgetOn("machine")?await Task.Run(ReadMachine):null);}

    MachineState? ReadMachine()
    {
        string root=Path.GetPathRoot(Environment.SystemDirectory)??"C:\\";
        long free=0,total=0;
        try{var drive=new DriveInfo(root);free=drive.AvailableFreeSpace;total=drive.TotalSize;}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){}
        var power=System.Windows.Forms.SystemInformation.PowerStatus;
        bool battery=(power.BatteryChargeStatus&System.Windows.Forms.BatteryChargeStatus.NoSystemBattery)==0&&power.BatteryLifePercent<=1;
        return new(root[..1],free,total,battery?power.BatteryLifePercent:null,
            batteryTime.Left(DateTime.UtcNow),
            power.PowerLineStatus==System.Windows.Forms.PowerLineStatus.Online);
    }
}
