using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;

/// <summary>The windows and the computer, asked for: closing an application or going to it, the other screen, the microphone,
/// turning off in a while and what uses the memory.</summary>
public partial class MainWindow
{
    const int HeaviestShown=5,HeaviestSaid=3;
    static readonly TimeSpan CloseLook=TimeSpan.FromMilliseconds(80),CloseLimit=TimeSpan.FromSeconds(2),TurnOffWarning=TimeSpan.FromMinutes(1);
    static readonly ConcurrentDictionary<string,string> programNames=new(StringComparer.OrdinalIgnoreCase);
    bool turnOffWarned;
    /// <summary>The checks put another thing in its place.</summary>
    internal Func<Task> TurnOffNow=SystemActions.TurnOff;

    sealed record NamedApplication(string Name,IReadOnlyList<WindowTarget> Windows,Hit? Installed);

    static string ProgramName(string exe)=>programNames.GetOrAdd(exe,static path=>
    {
        try{return FileVersionInfo.GetVersionInfo(path).FileDescription is {Length:>0} said?said.Trim():Path.GetFileNameWithoutExtension(path);}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException){return Path.GetFileNameWithoutExtension(path);}
    });

    /// <summary>As it was written and, when nothing is called that, the one that sounds the same: the dictation writes «Rome» for Chrome.</summary>
    NamedApplication FindApplication(string named)
    {
        var found=FindExactly(named);
        if(found.Windows.Count>0||found.Installed is not null)return found;
        string[] names=[..apps.Select(app=>app.Title),..Native.AppWindows().Select(window=>RunningApps.TryReadExecutablePath(window.ProcessId)).OfType<string>().Select(ProgramName).Distinct()];
        string meant=DictationText.FixAppNames("abre "+named,names);
        return meant.StartsWith("Abre ",StringComparison.OrdinalIgnoreCase)&&meant[5..]!=named?FindExactly(meant[5..]):found;
    }

    NamedApplication FindExactly(string named)
    {
        var installed=VoiceOrders.Application(named,apps);
        string? exe=installed is null?null:LauncherSelection.NormalizeExecutablePath(ShortcutMetadata.CachedTarget(installed.Path));
        var windows=Native.AppWindows();
        var known=windows.Select(window=>LauncherSelection.NormalizeExecutablePath(RunningApps.TryReadExecutablePath(window.ProcessId))??"").Select((path,index)=>new OpenApps.Open(windows[index].Title,path,path.Length==0?"":ProgramName(path))).ToArray();
        var found=OpenApps.Find(named,known,exe);
        string name=installed?.Title??(found.Count==0?named:known[found[0]] is var one&&WidgetSays(one.Name)?one.Name:OpenApps.Ending(known[found[0]].Title));
        return new(name,[..found.Select(index=>windows[index])],installed);

        bool WidgetSays(string program)=>Ranking.Normalize(program).Contains(Ranking.Normalize(named).Trim(),StringComparison.Ordinal);
    }

    /// <summary>The window of a page of Scout with that name, when it is out.</summary>
    WebWidgetWindow? OpenPage(string named)=>WidgetOrders.Parse(named) is {Order:WidgetOrder.Page,Page:{} page}&&webWidgets.TryGetValue(page.Id,out var window)&&window is {IsVisible:true,Leaving:false}?window:null;

    /// <summary>Only what is open can be closed, and only what is open or installed can be gone to. With another name it is a search.</summary>
    WidgetOrders.Asked? AskedApplication(WidgetOrders.Asked asked)
    {
        if(asked.Value is not {} named)return null;
        if(OpenPage(named) is not null)return asked;
        var found=FindApplication(named);
        return found.Windows.Count>0||asked.Order==WidgetOrder.Switch&&found.Installed is not null?asked:null;
    }

    (string Title,string Detail,string Icon,bool Sure)? DescribeMachine(WidgetOrders.Asked asked)
    {
        bool english=EnglishLevels;
        switch(asked.Order)
        {
            case WidgetOrder.Close:case WidgetOrder.Switch:
                bool close=asked.Order==WidgetOrder.Close;
                string icon=close?"CloseMaterialIcon":"ExternalMaterialIcon";
                if(OpenPage(asked.Value!) is {} page)return ((close?english?"Close ":"Cerrar ":english?"Go to ":"Ir a ")+page.Page.Title,english?"Its small window":"Su ventanita",icon,true);
                var found=FindApplication(asked.Value!);
                if(found.Windows.Count==0)return ((english?"Open ":"Abrir ")+found.Name,english?"It is not open yet":"Todavía no está abierta","AppsMaterialIcon",true);
                return ((close?english?"Close ":"Cerrar ":english?"Go to ":"Ir a ")+found.Name,close&&found.Windows.Count>1?english?$"{found.Windows.Count} windows":$"{found.Windows.Count} ventanas":found.Windows[0].Title,icon,true);
            case WidgetOrder.Arrange:return DescribeArrangement(asked);
            case WidgetOrder.OtherScreen:
                bool several=System.Windows.Forms.Screen.AllScreens.Length>1;
                return (english?"Move to the other screen":"Pasar a la otra pantalla",!several?english?"Only one screen is connected":"Solo hay una pantalla conectada":Native.ValidExternal(previous)?previous.Title:UiText.Get(UiStrings.NoValidPreviousWindow),"MonitorMaterialIcon",several);
            case WidgetOrder.MicOff:return (english?"Silence the microphone":"Silenciar el micrófono",english?"For every application, Scout too":"Para todas las aplicaciones, también Scout","MicMaterialIcon",true);
            case WidgetOrder.MicOn:return (english?"Turn on the microphone":"Activar el micrófono",english?"For every application":"Para todas las aplicaciones","MicMaterialIcon",true);
            case WidgetOrder.TurnOffLater:
                var time=TimeSpan.FromSeconds(Jump(asked));
                string hour=(DateTime.Now+time).ToString("t",CultureInfo.GetCultureInfo(UiText.Language));
                return ((english?"Turn off in ":"Apagar en ")+TimerWords.Length(time,english),english?$"At {hour}. You can cancel it until then":$"A las {hour}. Puedes cancelarlo hasta entonces","PowerMaterialIcon",true);
            case WidgetOrder.TurnOffCancel:return (english?"Do not turn off":"Cancelar el apagado",(english?"Left: ":"Faltan ")+TimerWords.Clock(countdown.Left),"CloseMaterialIcon",true);
            default:return (english?"What uses the memory":"Lo que más memoria usa",english?"Looking…":"Mirando…","MemoryMaterialIcon",true);
        }
    }

    async Task RunMachineOrder(WidgetOrders.Asked asked)
    {
        bool english=EnglishLevels;
        switch(asked.Order)
        {
            case WidgetOrder.Arrange:await Arrange(asked);return;
            case WidgetOrder.Close:await CloseApplication(asked.Value!);return;
            case WidgetOrder.Switch:
                if(OpenPage(asked.Value!) is {} page){QueryBox.Clear();Hide();page.Activate();return;}
                var found=FindApplication(asked.Value!);
                if(found.Windows.Count>0&&RunningApps.Activate(found.Windows[0])){QueryBox.Clear();Hide();return;}
                if(found.Installed is {} app){TalkOpens(app.Title);await ExecuteItem(new ResultItem(app,ResultGroups.Applications));}
                return;
            case WidgetOrder.OtherScreen:
                QueryBox.Clear();
                if(System.Windows.Forms.Screen.AllScreens.Length<2){Notify(english?"Only one screen is connected":"Solo hay una pantalla conectada");return;}
                var window=previous;
                if(!await Task.Run(()=>Native.MoveToOtherScreen(window))){NotifyFailure(UiText.Get(Native.ValidExternal(window)?UiStrings.CouldNotExecuteAction:UiStrings.NoValidPreviousWindow));return;}
                Hide();
                return;
            case WidgetOrder.MicOff:case WidgetOrder.MicOn:await SetMicrophone(asked.Order==WidgetOrder.MicOff);return;
            case WidgetOrder.TurnOffLater:
                QueryBox.Clear();
                var time=TimeSpan.FromSeconds(Jump(asked));
                if(!StartCountdown(time,english?"Turn off":"Apagar",turnsOff:true))return;
                NotifyDone((english?"The computer turns off in ":"La computadora se apaga en ")+TimerWords.Length(time,english),CancelTurnOff);
                return;
            case WidgetOrder.TurnOffCancel:QueryBox.Clear();CancelTurnOff();return;
            case WidgetOrder.Memory:
                if(Talking){Notify(MemoryText(await Task.Run(MeasureMemory),HeaviestSaid));return;}
                if(CommandCatalog.All.FirstOrDefault(command=>command.Id=="taskmgr") is {} manager)await RunUsualCommand(manager,false);
                return;
        }
    }

    async Task CloseApplication(string named)
    {
        if(OpenPage(named) is {} page){QueryBox.Clear();page.Leave();return;}
        var found=FindApplication(named);
        bool english=EnglishLevels;
        if(found.Windows.Count==0){Notify(english?$"{found.Name} is not open":$"{found.Name} no está abierta");return;}
        if(!IsVisible)ShowScout(); // The question needs a window behind it.
        string after=UiText.Get(UiStrings.AskCloseOneAfter);
        if(found.Windows.Count>1)after=(english?$"It has {found.Windows.Count} windows open. ":$"Tiene {found.Windows.Count} ventanas abiertas. ")+after;
        if(!ConfirmDialog.Ask(this,new Question(UiText.Get(UiStrings.AskCloseOne,found.Name),after,english?"Close":"Cerrar")))return;
        QueryBox.Clear();
        if(found.Windows.Count(Native.RequestClose)==0){NotifyFailure(UiText.Get(UiStrings.WindowsDidNotAccept));return;}
        for(var end=DateTime.UtcNow+CloseLimit;found.Windows.Any(Open)&&DateTime.UtcNow<end;)await Task.Delay(CloseLook);
        // One that is still there is asking something, or stays on purpose.
        if(found.Windows.Any(Open))Notify(english?$"{found.Name} is still open: it may be asking whether to save":$"{found.Name} sigue abierta: puede estar preguntando si guardas los cambios");
        else NotifyDone(english?$"{found.Name} closed":$"{found.Name} se cerró");

        static bool Open(WindowTarget window)=>Native.IsWindow(window.Handle)&&Native.IsWindowVisible(window.Handle);
    }

    async Task SetMicrophone(bool silent)
    {
        bool english=EnglishLevels;
        QueryBox.Clear();
        if(await Task.Run(()=>MicrophoneSwitch.Set(silent)) is not {} before){NotifyFailure(english?"There is no microphone that can be changed":"No hay un micrófono que se pueda cambiar",null);return;}
        NotifyDone(silent?english?"Microphone silenced. Scout cannot hear you either":"Micrófono en silencio. Scout tampoco te oye":english?"Microphone on":"Micrófono activado",before==silent?null:()=>SetMicrophone(before).Observe("microphone-undo"));
    }

    // --- Turning off in a while

    void CancelTurnOff()
    {
        if(!countdown.TurnsOff)return;
        countdownNotice?.Leave();countdown.Clear();widgetsPanel?.Refresh();
        NotifyDone(EnglishLevels?"The computer will not turn off":"La computadora ya no se apaga");
    }

    /// <summary>Once a second. A minute before, it is said where it can be seen; an end that passed with the computer asleep no longer counts.</summary>
    void CheckTurnOff()
    {
        bool english=EnglishLevels;
        if(countdown.Due)
        {
            bool slept=countdown.Late>TurnOffWarning;
            countdownNotice?.Leave();countdown.Clear();widgetsPanel?.Refresh();
            if(slept)return;
            TurnOff().Observe("turn-off");
            return;
        }
        if(countdown.Paused||countdown.Left>TurnOffWarning)return;
        var said=new Notice("TimerGlyph",english?"The computer is about to turn off":"La computadora se va a apagar",(english?"In ":"En ")+TimerWords.Length(TimeSpan.FromSeconds(Math.Ceiling(countdown.Left.TotalSeconds)),english),english?"Cancel":"Cancelar",Stays:true);
        if(countdownNotice is {} shown){shown.Update(said);return;}
        if(turnOffWarned)return;
        turnOffWarned=true;
        OpenCountdownNotice(said,CancelTurnOff,()=>{});

        async Task TurnOff()
        {
            try{await TurnOffNow();}
            catch(Exception error){FailureLog.RecordTolerated(error,"turn-off");NotifyFailure(PlainError.Text(error,UiText.Language));}
        }
    }

    // --- The memory

    async Task TellMemory(ResultItem row)=>row.SetFeedback(MemoryText(await Task.Run(MeasureMemory),HeaviestShown));

    static string MemoryText(IReadOnlyList<(string Name,long Bytes)> programs,int most)
        =>string.Join(" · ",programs.Take(most).Select(one=>one.Name.Replace("Microsoft ","").Replace("Google ","")+" "+ByteText(one.Bytes)));

    static string ByteText(long bytes)=>bytes>=1L<<30?(bytes/(double)(1L<<30)).ToString("0.0",CultureInfo.CurrentCulture)+" GB":(bytes>>20)+" MB";

    /// <summary>The programs of the user; the ones of Windows itself cannot be closed anyway.</summary>
    internal static IReadOnlyList<(string Name,long Bytes)> MeasureMemory()
    {
        string windows=Environment.GetFolderPath(Environment.SpecialFolder.Windows)+Path.DirectorySeparatorChar;
        var found=new List<(string,long)>();
        foreach(var process in Process.GetProcesses())
        using(process)
        {
            try
            {
                if(RunningApps.TryReadExecutablePath((uint)process.Id) is not {} exe||exe.StartsWith(windows,StringComparison.OrdinalIgnoreCase))continue;
                // What is shared with the others would be counted once for each process.
                found.Add((ProgramName(exe),Math.Min(process.WorkingSet64,process.PrivateMemorySize64)));
            }
            catch(Exception error) when(error is Win32Exception or InvalidOperationException or NotSupportedException){}
        }
        return OpenApps.Heaviest(found,HeaviestShown);
    }
}
