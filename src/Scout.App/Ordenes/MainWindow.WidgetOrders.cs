using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;

/// <summary>What the widgets and the music do, asked for in the bar or said. Both ways end in the same place.</summary>
public partial class MainWindow
{
    /// <summary>What was asked for, when it can be done now; the other orders and the search go on without it.</summary>
    WidgetOrders.Asked? AskedWidget(string text)=>AskedPlan(text)??AskedOne(text);

    WidgetOrders.Asked? AskedOne(string text)
    {
        if((WidgetOrders.Of(text)??WidgetOrders.Parse(text)) is not {} asked)return null;
        return asked.Order switch
        {
            WidgetOrder.Play when NothingToResume(text)=>null,
            _ when WidgetOrders.IsTimer(asked.Order)=>countdown.Active?asked:null,
            _ when WidgetOrders.IsAssistant(asked.Order)=>AskedAssistant(asked),
            WidgetOrder.TurnOffCancel=>countdown.TurnsOff?asked:null,
            WidgetOrder.Close or WidgetOrder.Switch=>AskedApplication(asked),
            WidgetOrder.Arrange=>AskedArrangement(asked),
            WidgetOrder.Copied=>WidgetOn(ScoutSettings.CopiedWidget)?asked:null,
            WidgetOrder.Reading=>WidgetOn("reading")?asked:null,
            WidgetOrder.Machine=>WidgetOn("machine")?asked:null,
            WidgetOrder.Tasks=>WidgetOn("tasks")?asked:null,
            // Without the appointments of Scout, the calendar is the page that is on.
            WidgetOrder.Agenda=>AgendaOn?asked:WebWidgetCatalog.ResolveEnabled(settings.EnabledWebWidgets).FirstOrDefault(page=>page.Id is "google-calendar" or "outlook-calendar") is {} calendarPage?new(WidgetOrder.Page,calendarPage):null,
            // «paus» is only the music while there is some to pause; otherwise it is the beginning of another word.
            _ when WidgetOrders.IsMusic(asked.Order)&&!asked.Whole=>mediaWidgetService?.CurrentSnapshot is {IsAvailable:true} track&&(asked.Order switch{WidgetOrder.Pause=>track.IsPlaying,WidgetOrder.Play=>!track.IsPlaying,_=>true})?asked:null,
            _=>asked
        };
    }

    bool PageOn(WebWidgetDescriptor page)=>settings.EnabledWebWidgets.Contains(page.Id,StringComparer.OrdinalIgnoreCase);

    /// <summary>The tall first row that does it, or null when the text is a search.</summary>
    /// <param name="guessed">It is not what was written, but what it seems to ask for.</param>
    ResultItem? CreateWidgetOrderItem(string text,bool guessed=false)
    {
        if(mode!=SearchModes.All||AskedWidget(text) is not {} asked)return null;
        bool english=EnglishLevels,sure=asked.Whole;
        var track=mediaWidgetService?.CurrentSnapshot;
        string title,detail,icon;
        switch(asked.Order)
        {
            case WidgetOrder.Widgets:(title,detail,icon)=("Widgets",english?"Timer, what you are reading, this computer and your pages":"Temporizador, lo que lees, tu equipo y tus páginas","WidgetDrawerIcon");break;
            case WidgetOrder.Page:
                var page=asked.Page!;
                bool on=PageOn(page);
                // Off and with its application installed, the application is what was asked for.
                if(!on&&apps.Any(app=>WidgetOrders.Parse(app.Title) is {Whole:true} same&&same.Page?.Id==page.Id))return null;
                sure&=on;
                (title,detail,icon)=(page.Title,on?(english?"Open beside the bar":"Abrir junto a la barra"):(english?"It is off. Turn it on in Settings, Widgets":"Está apagado. Enciéndelo en Ajustes, Widgets"),UiIcons.PreferredKey(page.IconKey));
                break;
            case WidgetOrder.Copied:(title,detail,icon)=(english?"What you copied last":"Lo último que copiaste",english?"In the widgets":"En los widgets","ClipboardMaterialIcon");break;
            case WidgetOrder.Reading:(title,detail,icon)=(english?"Keep reading":"Seguir leyendo",english?"Go back to the page you were on":"Vuelve a la página en la que te quedaste","DescriptionMaterialIcon");break;
            case WidgetOrder.Agenda:(title,detail,icon)=(english?"Appointments":"Agenda",english?"In the widgets":"En los widgets","ListMaterialIcon");break;
            case WidgetOrder.Machine:(title,detail,icon)=(english?"This computer":"Estado del equipo",english?"Drive and battery, in the widgets":"Disco y batería, en los widgets","HardDriveMaterialIcon");break;
            case WidgetOrder.Tasks:(title,detail,icon)=(english?"What Scout is doing":"Lo que Scout está haciendo",english?"In the widgets":"En los widgets","CpuMaterialIcon");break;
            case WidgetOrder.TimerPause:case WidgetOrder.TimerResume:case WidgetOrder.TimerRestart:case WidgetOrder.TimerRemove:
                (title,icon)=asked.Order switch
                {
                    WidgetOrder.TimerPause=>(english?"Pause the timer":"Pausar el temporizador","PauseMaterialIcon"),
                    WidgetOrder.TimerResume=>(english?"Resume the timer":"Reanudar el temporizador","PlayMaterialIcon"),
                    WidgetOrder.TimerRestart=>(english?"Start the timer again":"Volver a empezar el temporizador","RefreshMaterialIcon"),
                    _=>(english?"Remove the timer":"Quitar el temporizador","CloseMaterialIcon")
                };
                detail=(countdown.Name is {Length:>0} name?name+" · ":"")+TimerWords.Length(countdown.Total,english);
                break;
            case var _ when WidgetOrders.IsCommand(asked.Order):
                if(DescribeCommand(asked,track) is not {} usual)return null;
                (title,detail,icon,sure)=usual;
                sure&=asked.Firm;
                break;
            default:
                (title,icon)=asked.Order switch
                {
                    WidgetOrder.Pause=>(english?"Pause the music":"Pausar la música","PauseMaterialIcon"),
                    WidgetOrder.Play=>(english?"Resume the music":"Reanudar la música","PlayMaterialIcon"),
                    WidgetOrder.Next=>(english?"Next song":"Siguiente canción","SkipNextMaterialIcon"),
                    _=>(english?"Previous song":"Canción anterior","SkipPreviousMaterialIcon")
                };
                bool there=track is {IsAvailable:true};
                // With nothing to pause, a file or an application with that name is more likely.
                sure&=there;
                detail=!there?UiText.Get(UiStrings.VoiceNothingPlaying):string.Join(" · ",new[]{track!.Title,track.Artist}.Where(part=>part.Length>0));
                break;
        }
        if(guessed)
        {
            sure=false;
            detail=english?"I think you asked for this":"Creo que me pides esto";
        }
        string id=WidgetOrders.Command(asked,sure);
        var item=new ResultItem(new(title,"cmd:"+id,CommandCategories.Utilities,detail,HitKinds.Command),ResultGroups.BestMatch,new CommandSpec(id,title,CommandCategories.Utilities,icon,detail));
        item.SetFeedback(detail);
        if(asked.Order==WidgetOrder.Latest)TellLatest(item,asked.Value!).Observe("latest-row");
        if(asked.Order==WidgetOrder.Memory)TellMemory(item).Observe("memory-row");
        if(asked.Page is {} shown){pageIcons.Load([shown]);if(pageIcons.Find(shown) is {} picture)item.ShowIcon(picture);}
        return item;
    }

    async Task<bool> TryWidgetOrder(ResultItem item)
    {
        if(PlaybackCommand(item.Command?.Id) is {} music){await RunVoiceOrder(music);Remember(item);return true;}
        if(WidgetOrders.Of(item.Command?.Id) is not {} asked)return false;
        if(asked.Order==WidgetOrder.Song&&NowSounding() is {} song)await CopyWithUndo(song,UiStrings.ResultCopied);
        else if(asked.Order==WidgetOrder.Answer)await CopyWithUndo(item.Hit.Title,UiStrings.ResultCopied);
        else await RunWidgetOrder(asked);
        return true;
    }

    /// <summary>The same, said. False when it is another thing, and then it may be another order.</summary>
    internal bool TryWidgetOrder(string utterance)
    {
        saidAloud=true;
        try{return TryGuessAnswer(utterance)||TryRest(utterance)||TrySaidOrder(utterance);}
        finally{saidAloud=false;}
    }
    bool TrySaidOrder(string utterance)
    {
        if(TrySaidSum(utterance))return true;
        if(!exiting&&WidgetOrders.NamesApplication(utterance) is {} missing&&AskedWidget(utterance) is null)
        {
            // Said and with nothing of that name, any other reading of it would do what was not asked for.
            Notify(EnglishLevels?$"I can't find “{missing}” open":$"No encuentro «{missing}» abierta");
            return true;
        }
        if(!exiting&&AskedPlan(utterance) is null&&TrySaidSearch(utterance))return true;
        if(exiting||AskedWidget(utterance) is not {Whole:true} asked||asked.Page is {} page&&!PageOn(page))return false;
        RunWidgetOrder(asked).Observe("widget-order");
        return true;
    }

    async Task RunWidgetOrder(WidgetOrders.Asked asked)
    {
        switch(asked.Order)
        {
            case WidgetOrder.Pause:await RunVoiceOrder(Music(VoiceActionKind.MediaPlayPause,"pause"));return;
            case WidgetOrder.Play:await RunVoiceOrder(Music(VoiceActionKind.MediaPlayPause,"play"));return;
            case WidgetOrder.Next:await RunVoiceOrder(Music(VoiceActionKind.MediaNext));return;
            case WidgetOrder.Previous:await RunVoiceOrder(Music(VoiceActionKind.MediaPrevious));return;
        }
        if(asked.Order is WidgetOrder.Seek or WidgetOrder.Page or WidgetOrder.Folder||asked.Order==WidgetOrder.Command&&!WidgetOrders.Delicate(asked))lastOrder=(DateTime.UtcNow,()=>RunWidgetOrder(asked));
        if(WidgetOrders.IsCommand(asked.Order)){await RunCommandOrder(asked);return;}
        QueryBox.Clear();
        // Asked for with the capsule, what opens does it beside the bar, as always.
        if(!IsVisible&&asked.Order is not (WidgetOrder.TimerPause or WidgetOrder.TimerResume or WidgetOrder.TimerRestart or WidgetOrder.TimerRemove))ShowScout();
        switch(asked.Order)
        {
            case WidgetOrder.Page when asked.Page is {} page:
                if(PageOn(page))await OpenWebWindow(page);else OpenPreferences(PreferenceSection.Widgets);
                return;
            case WidgetOrder.Reading:
                var positions=settings.PdfPositions.ToArray();
                if(await Task.Run(()=>LastRead(positions)) is {} reading)await OpenReading(reading);
                else Notify(EnglishLevels?"There is nothing half read":"No hay ninguna lectura a medias");
                return;
            case WidgetOrder.TimerPause:case WidgetOrder.TimerResume:case WidgetOrder.TimerRestart:case WidgetOrder.TimerRemove:
                // It may have ended since the row was drawn.
                if(!countdown.Active)return;
                if(asked.Order==WidgetOrder.TimerPause)countdown.Pause();
                else if(asked.Order==WidgetOrder.TimerResume)countdown.Resume();
                else if(asked.Order==WidgetOrder.TimerRestart){countdownNotice?.Leave();countdown.Restart();WatchCountdown();}
                else{countdownNotice?.Leave();countdown.Clear();}
                widgetsPanel?.Refresh();
                NotifyDone(asked.Order switch
                {
                    WidgetOrder.TimerPause=>EnglishLevels?"Timer paused":"Temporizador en pausa",
                    WidgetOrder.TimerRemove=>EnglishLevels?"Timer removed":"Temporizador quitado",
                    _=>EnglishLevels?"Timer running":"Temporizador en marcha"
                });
                return;
            default:
                if(!IsVisible)ShowScout();
                if(widgetsPanel is null)await ToggleWidgets();
                return;
        }

        static VoiceIntentResult Music(VoiceActionKind action,string? value=null)=>new(action,null,value,1,VoiceIntentLevel.Rule,false);
    }

    static ReadingItem? LastRead(System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<string,PdfViewPosition>> positions)=>OwnWidgets.KeepReading(positions,path=>
    {
        try{return File.Exists(path)?File.GetLastWriteTimeUtc(path).Ticks:null;}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){return null;}
    });
}
