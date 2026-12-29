using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Scout.Core;
namespace Scout;

public partial class MainWindow
{
    static readonly TimeSpan TasksLook=TimeSpan.FromSeconds(5),BatteryEvery=TimeSpan.FromMinutes(1),DriveEvery=TimeSpan.FromHours(1),FirstDriveLook=TimeSpan.FromMinutes(2),StaysNews=TimeSpan.FromMinutes(10);
    /// <param name="Waits">Nothing urgent: with Scout hidden it waits for it, and it leaves with it.</param>
    /// <param name="For">A reminder: it goes first, nothing holds it back and it stays until it is answered.</param>
    sealed record OwnNotice(Notice Said,Action Act,DateTime At,bool Waits,Reminder? For=null);
    readonly List<OwnNotice> ownNotices=[];
    bool ownWaits;
    readonly TaskWatch taskWatch=new(()=>DateTime.UtcNow);
    readonly LowAlert lowBattery=new(OwnWidgets.BatteryWarns,OwnWidgets.BatteryClears),lowDrive=new(OwnWidgets.DriveWarns,OwnWidgets.DriveClears);
    readonly Dictionary<string,CancellationTokenSource> downloadsSeen=[];
    NoticeWindow? ownNotice;
    int filesBefore=-1;
    static string DriveMark=>Path.Combine(ScoutSettings.DataDirectory,"drive-low");

    bool WidgetOn(string widget)=>settings.EnabledOwnWidgets.Contains(widget);
    bool Tells(string widget)=>WidgetOn(widget)&&!settings.QuietWidgets.Contains(widget);

    void WatchOwn()
    {
        var clock=new DispatcherTimer(DispatcherPriority.Background){Interval=TasksLook};
        DateTime started=DateTime.UtcNow,battery=default,drive=started-DriveEvery+FirstDriveLook;
        // Low from another day: it was already said.
        try{if(File.Exists(DriveMark))lowDrive.Update(0);}catch(Exception error) when(error is IOException or UnauthorizedAccessException){}
        clock.Tick+=(_,_)=>
        {
            if(exiting){clock.Stop();return;}
            WatchTasks();
            CheckReminders();
            var now=DateTime.UtcNow;
            if(now-battery>=BatteryEvery){battery=now;CheckBattery();}
            if(now-drive>=DriveEvery){drive=now;CheckDrive().Observe("widgets-drive");}
            SayNext();
        };
        clock.Start();
        WatchAssistant();
        WatchNotices();
        IsVisibleChanged+=(_,_)=>
        {
            if(IsVisible)return;
            // Without the bar they would be in the way of what the user went to do. The bell keeps the news.
            newsNotice?.Leave();
            if(ownWaits)ownNotice?.Leave();
        };
        Closed+=(_,_)=>{clock.Stop();ownNotices.Clear();ownNotice?.Leave(atOnce:true);};
    }

    // --- One capsule for what Scout itself has to say; the rest wait for their turn

    void Say(Notice said,Action act,bool waits=false)
    {
        ownNotices.Add(new(said,act,DateTime.UtcNow,waits));
        SayNext();
    }

    void SayNext()
    {
        ownNotices.RemoveAll(old=>old.For is null&&DateTime.UtcNow-old.At>StaysNews);
        if(exiting||ownNotice is not null)return;
        var next=ownNotices.Find(one=>one.For is not null)??ownNotices.Find(one=>IsVisible||!one.Waits);
        if(next is null||next.For is null&&!Interruptible())return;
        ownNotices.Remove(next);ownWaits=next.Waits;reminderSaid=next.For;
        var window=new NoticeWindow(next.Said,scale=>NoticePlace(scale,CountdownRows+(newsNotice is null?0:1)));
        ownNotice=window;
        window.Dropped+=AskTimerRoom;
        window.Landing=(dropped,thrown)=>LandNotice(window,dropped,thrown);
        window.Finished+=()=>{if(ReferenceEquals(ownNotice,window))ownNotice=null;RefreshSmallGlass();};
        window.Said.Dismissed+=()=>{window.Leave();if(next.For is {} answered){reminderSaid=null;bell.Stop();Change(()=>assistant.Answer(answered));}};
        window.Said.Acted+=()=>{window.Leave();next.Act();};
        var (live,material,edge)=SmallGlass(window);
        window.Open(live,material,edge);
        RefreshSmallGlass();
    }

    // --- What took a while and ended

    void WatchTasks()
    {
        var running=new List<string>();
        if(semanticBusy)running.Add(TaskWatch.Meaning);
        if(indexingBusy){running.Add(TaskWatch.Files);if(filesBefore<0)filesBefore=indexCount;}
        foreach(var (id,job) in modelDownloads){running.Add(id);downloadsSeen[id]=job.Cancel;}
        foreach(string ended in taskWatch.Look(running))
            if(Ended(ended) is {} news&&Tells("tasks")&&widgetsPanel is null)Say(news.Said,news.Act,waits:!news.Said.Warns);
        if(!indexingBusy)filesBefore=-1;
        foreach(string id in downloadsSeen.Keys.Where(id=>!modelDownloads.ContainsKey(id)).ToArray())downloadsSeen.Remove(id);
    }

    /// <summary>What to say of a task that ended, or null when the user stopped it or it was only the usual look at the files.</summary>
    (Notice Said,Action Act)? Ended(string task)
    {
        bool english=EnglishLevels;
        string see=english?"See":"Ver",search=english?"Search":"Buscar",retry=english?"Retry":"Reintentar";
        switch(task)
        {
            case TaskWatch.Meaning:
                string meaning=english?"Semantic analysis":"Análisis semántico";
                if(semanticPassFailed)return Failed(meaning,()=>IndexSemantic().Observe("notice-semantic"));
                if(semanticTotal<=0||semanticDone<semanticTotal)return null;
                return (new("CheckGlyph",english?"Semantic analysis done":"Análisis semántico listo",english?$"{semanticTotal:N0} documents":$"{semanticTotal:N0} documentos",search,Whole:true),SearchNow);
            case TaskWatch.Files:
                if(ReferenceEquals(indexPhase.Text,UiStrings.CouldNotCheckIndex))return Failed(english?"File index":"Índice de archivos",()=>IndexNow().Observe("notice-index"));
                if(filesBefore!=0||indexCount<=0)return null;
                return (new("CheckGlyph",english?"File index done":"Índice de archivos listo",english?$"{indexCount:N0} items":$"{indexCount:N0} elementos",search,Whole:true),SearchNow);
            default:
                if(ModelCatalog.Find(task) is not {} model||downloadsSeen.TryGetValue(task,out var cancel)&&cancel.IsCancellationRequested)return null;
                if(!new ModelStore(ScoutSettings.ModelsDirectory).Installed(model))return Failed(model.Name,()=>DownloadModelAsync(model,()=>{}).Observe("notice-download"));
                return (new("CheckGlyph",english?"Download done":"Descarga lista",model.Name,see,Whole:true),()=>{ShowScout();ShowModelsSettings();});
        }
        (Notice,Action) Failed(string title,Action again)=>(new("WarningGlyph",title,english?"It did not finish":"No terminó",retry,Warns:true,Whole:true),again);
    }

    /// <summary>Scout in front with its bar, looking again for what was written, now with what has just been read.</summary>
    void SearchNow()
    {
        if(internalPageOpen)CloseInternalPage();
        ShowScout();
        if(QueryBox.Text.Length>0)RefreshResults().Observe("notice-search");
    }

    void ShowSettings(PreferenceSection section){if(!IsVisible)ShowScout();OpenPreferences(section);}

    // --- The computer

    readonly SteadyTime batteryTime=new();
    void HearBattery()
    {
        var power=System.Windows.Forms.SystemInformation.PowerStatus;
        batteryTime.Hear(power.PowerLineStatus!=System.Windows.Forms.PowerLineStatus.Online&&power.BatteryLifeRemaining>0?TimeSpan.FromSeconds(power.BatteryLifeRemaining):null,DateTime.UtcNow);
    }

    void CheckBattery()
    {
        HearBattery();
        var power=System.Windows.Forms.SystemInformation.PowerStatus;
        if((power.BatteryChargeStatus&System.Windows.Forms.BatteryChargeStatus.NoSystemBattery)!=0||power.BatteryLifePercent>1)return;
        double share=power.BatteryLifePercent;
        // Plugged in it is on its way up.
        if(power.PowerLineStatus==System.Windows.Forms.PowerLineStatus.Online&&share<OwnWidgets.BatteryClears)return;
        if(!lowBattery.Update(share)||!Tells("machine"))return;
        bool english=EnglishLevels;
        string left=batteryTime.Left(DateTime.UtcNow) is {} time?OwnWidgets.About(time,english):english?"Plug it in soon":"Conéctala pronto";
        Say(new("WarningGlyph",english?$"{share*100:0} % battery left":$"Queda {share*100:0} % de batería",left,english?"Settings":"Ajustes",Warns:true,Whole:true),()=>OpenWindowsSettings("ms-settings:batterysaver"));
    }

    async Task CheckDrive()
    {
        if(await Task.Run(ReadMachine) is not {Total:>0} state||exiting)return;
        double free=(double)state.Free/state.Total;
        bool tell=lowDrive.Update(free);
        await Task.Run(()=>
        {
            try{if(tell)File.WriteAllBytes(DriveMark,[]);else if(free>=OwnWidgets.DriveClears)File.Delete(DriveMark);}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){}
        });
        if(!tell||!Tells("machine"))return;
        bool english=EnglishLevels;
        Say(new("WarningGlyph",english?$"Drive {state.Drive} is almost full":$"El disco {state.Drive} está casi lleno",OwnWidgets.Free(state.Free,english),english?"Settings":"Ajustes",Warns:true,Whole:true),()=>OpenWindowsSettings("ms-settings:storagesense"));
    }

    void OpenWindowsSettings(string page)
    {
        OffWindow.OpenAside(()=>Launcher.Open(page),"windows-settings",()=>NotifyFailure(EnglishLevels?"Windows Settings did not open":"No se abrió la Configuración de Windows",()=>OpenWindowsSettings(page)));
    }
}
