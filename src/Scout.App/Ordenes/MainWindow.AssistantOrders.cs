using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;

/// <summary>Reminders and alarms, notes, days and hours, and what is looked for on the internet, asked for.</summary>
public partial class MainWindow
{
    static readonly TimeSpan ReminderMore=TimeSpan.FromMinutes(5),ReminderLate=TimeSpan.FromMinutes(2);
    static string AssistantMark=>Path.Combine(ScoutSettings.DataDirectory,"assistant.bin");
    readonly AssistantList assistant=new(()=>AssistantFile.Read(AssistantMark),kept=>AssistantFile.Write(AssistantMark,kept));
    /// <summary>The one that is being said now.</summary>
    Reminder? reminderSaid;

    static CultureInfo Words=>CultureInfo.GetCultureInfo(UiText.Language);
    string Quoted(string text)=>EnglishLevels?$"“{text}”":$"«{text}»";
    static string At(Reminder one)=>ReminderWords.When(one.At.ToLocalTime(),DateTime.Now,Words);

    /// <summary>With nothing to cancel or to clear, those words are a search.</summary>
    WidgetOrders.Asked? AskedAssistant(WidgetOrders.Asked asked)
    {
        try
        {
            return asked.Order switch
            {
                WidgetOrder.RemindCancel=>assistant.Of(asked.Value!).Count>0?asked:null,
                WidgetOrder.NotesClear=>assistant.Notes.Count>0?asked:null,
                _=>asked
            };
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){return null;}
    }

    (string Title,string Detail,string Icon,bool Sure)? DescribeAssistant(WidgetOrders.Asked asked)
    {
        if(asked.Order>=WidgetOrder.Plan)return DescribePlan(asked);
        bool english=EnglishLevels;
        const string bell="BellMaterialIcon",note="DescriptionMaterialIcon";
        string inWidgets=english?"In the widgets":"En los widgets";
        switch(asked.Order)
        {
            case WidgetOrder.Remind:
                return WidgetOrders.Reminds(asked) is {} one?(Offer(one.What,one.Alarm),At(one),bell,true):null;
            case WidgetOrder.RemindWhen:
                return ReminderText.Parse(asked.Value!,DateTime.Now) is {} open?(Offer(open.What,open.Alarm),english?"At what time? For example, “at 5”":"¿A qué hora? Por ejemplo, «a las 5»",bell,true):null;
            case WidgetOrder.Reminders:
                return (english?"Reminders and alarms":"Recordatorios y alarmas",assistant.Reminders.Count>0?ReminderWords.Name(assistant.Reminders[0],english)+" · "+At(assistant.Reminders[0]):english?"There are none":"No hay ninguno",bell,true);
            case WidgetOrder.RemindCancel:
                var gone=assistant.Of(asked.Value!);
                if(gone.Count==0)return null;
                bool alarm=gone[0].Alarm;
                if(gone[0].Does is not null)return (english?"Cancel what was left for later":"Cancelar lo que estaba programado",string.Join(" · ",gone.Take(3).Select(r=>r.What+", "+At(r).ToLower(Words))),"CloseMaterialIcon",true);
                return gone.Count>1?(english?$"Remove {gone.Count} {(alarm?"alarms":"reminders")}":$"Quitar {gone.Count} {(alarm?"alarmas":"recordatorios")}",string.Join(" · ",gone.Take(3).Select(r=>ReminderWords.Name(r,english))),"CloseMaterialIcon",true)
                    :(alarm?english?"Remove the alarm":"Quitar la alarma":english?"Remove the reminder":"Quitar el recordatorio",(gone[0].What.Length>0?gone[0].What+" · ":"")+At(gone[0]),"CloseMaterialIcon",true);
            case WidgetOrder.Web:
                var (name,_,what)=WidgetOrders.Online(asked);
                return (english?$"Search {name} for {Quoted(what)}":$"Buscar {Quoted(what)} en {name}",english?"In Scout’s browser":"En el navegador de Scout","SearchMaterialIcon",true);
            case WidgetOrder.Answer:
                return DateAnswers.To(asked.Value!,DateTimeOffset.Now,english) is {} answer?(answer.Title,answer.Detail,"CalendarMaterialIcon",true):null;
            case WidgetOrder.Note:
                return (english?$"Write down {Quoted(asked.Value!)}":$"Apuntar {Quoted(asked.Value!)}",english?"In your notes, in the widgets":"En tus notas, en los widgets",note,true);
            case WidgetOrder.Notes:
                return (english?"Your notes":"Tus notas",assistant.Notes.Count>0?assistant.Notes[0]:english?"There are none":"No hay ninguna",note,true);
            default:
                int count=assistant.Notes.Count;
                return (english?"Delete your notes":"Borrar tus notas",english?$"{count:N0} in all. It asks first":$"{count:N0} en total. Antes te pregunta","TrashMaterialIcon",true);
        }

        string Offer(string what,bool alarm)=>alarm?(english?"Set an alarm":"Poner una alarma")+(what.Length>0?" · "+what:""):what.Length>0?english?"Remind me: "+what:"Recordarme: "+what:english?"Set a reminder":"Poner un recordatorio";
    }

    async Task RunAssistantOrder(WidgetOrders.Asked asked)
    {
        if(asked.Order>=WidgetOrder.Plan){await RunPlanOrder(asked);return;}
        bool english=EnglishLevels;
        switch(asked.Order)
        {
            case WidgetOrder.Remind when WidgetOrders.Reminds(asked) is {} one:
                if(!assistant.Add(one)){NotifyFailure(english?"There are too many reminders. Remove some in the widgets.":"Ya hay demasiados recordatorios. Quita alguno en los widgets.");return;}
                lastReminder=(DateTime.UtcNow,one);
                QueryBox.Clear();
                string when=At(one);
                NotifyDone((one.Alarm?english?"Alarm set: ":"Alarma puesta: ":english?"I will remind you: ":"Te lo recuerdo: ")+char.ToLower(when[0],Words)+when[1..]+(one.What.Length>0?" · "+one.What:""),()=>{assistant.Remove([one]);Correct(one.Alarm?null:(english?"remind me to ":"recuérdame ")+one.What);});
                return;
            case WidgetOrder.RemindWhen:
                if(!IsVisible)ShowScout();
                QueryBox.Text=asked.Value+(english?" at ":" a las ");QueryBox.CaretIndex=QueryBox.Text.Length;QueryBox.Focus();
                Notify(english?"At what time?":"¿A qué hora?");
                return;
            case WidgetOrder.RemindCancel:
                var gone=assistant.Of(asked.Value!);
                if(gone.Count==0)return;
                assistant.Remove(gone);
                QueryBox.Clear();
                NotifyDone(gone[0].Does is not null?english?"Canceled: it will not be done":"Cancelado: ya no se hará":gone.Count>1?english?$"{gone.Count} removed":$"{gone.Count} quitados":gone[0].Alarm?english?"Alarm removed":"Alarma quitada":english?"Reminder removed":"Recordatorio quitado",()=>{foreach(var one in gone)assistant.Add(one);});
                return;
            case WidgetOrder.Web:
                if(!IsVisible)ShowScout();
                await Navigate(WidgetOrders.Online(asked).Address);
                return;
            case WidgetOrder.Answer:
                if(DateAnswers.To(asked.Value!,DateTimeOffset.Now,english) is {} answer)Notify(answer.Title+" · "+answer.Detail);
                return;
            case WidgetOrder.Note:
                if(!assistant.Add(asked.Value!)){NotifyFailure(english?"There are too many notes. Remove some in the widgets.":"Ya hay demasiadas notas. Quita alguna en los widgets.");return;}
                QueryBox.Clear();
                NotifyDone((english?"Written down: ":"Apuntado: ")+Quoted(asked.Value!),()=>{assistant.Remove(asked.Value!);Correct((english?"note: ":"apunta ")+asked.Value);});
                return;
            case WidgetOrder.NotesClear:
                if(!IsVisible)ShowScout(); // The question needs a window behind it.
                int count=assistant.Notes.Count;
                if(count==0||!ConfirmDialog.Ask(this,new Question(english?"Delete all your notes?":"¿Borrar todas tus notas?",english?$"There are {count:N0}. They cannot be brought back.":$"Son {count:N0}. No se pueden recuperar.",english?"Delete":"Borrar",Destroys:true)))return;
                assistant.ClearNotes();
                QueryBox.Clear();
                NotifyDone(english?"Notes deleted":"Notas borradas");
                return;
            default:
                bool notes=asked.Order==WidgetOrder.Notes;
                QueryBox.Clear();
                if(notes?assistant.Notes.Count==0:assistant.Reminders.Count==0)
                {
                    Notify(notes?english?"You have no notes. Say “note: buy milk”":"No tienes notas. Escribe o di «apunta comprar leche»":english?"You have no reminders. Say “remind me at 5 to call”":"No tienes recordatorios. Escribe o di «recuérdame a las 5 llamar»");
                    return;
                }
                if(!IsVisible)ShowScout();
                if(widgetsPanel is null)await ToggleWidgets();
                return;
        }
    }

    /// <summary>What was heard may have a wrong word: undone, it goes back to the bar to be corrected.</summary>
    void Correct(string? words)
    {
        if(words is null||!IsVisible||QueryBox.Text.Length>0)return;
        QueryBox.Text=words;QueryBox.CaretIndex=words.Length;QueryBox.Focus();
    }

    // --- In the widgets

    void ShowAssistant(WidgetsContent widgets)
    {
        try{widgets.ShowNotes(assistant.Reminders,assistant.Notes,DateTime.Now);}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){widgets.ShowNotes([],[],DateTime.Now);}
    }

    void ConnectAssistant(WidgetsContent widgets)
    {
        ShowAssistant(widgets);
        widgets.ReminderRemoved+=one=>Change(()=>{assistant.Remove([one]);NotifyDone(one.Alarm?EnglishLevels?"Alarm removed":"Alarma quitada":EnglishLevels?"Reminder removed":"Recordatorio quitado",()=>Change(()=>assistant.Add(one)));});
        widgets.NoteRemoved+=note=>Change(()=>
        {
            int at=assistant.Remove(note);
            if(at>=0)NotifyDone(EnglishLevels?"Note removed":"Nota quitada",()=>Change(()=>assistant.Add(note,at)));
        });
    }

    void Change(Action change)
    {
        try{change();}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException){NotifyFailure(PlainError.Text(error,UiText.Language));}
    }

    // --- When their time comes

    void WatchAssistant()
    {
        PreferencesWindow.CanOpen=name=>VoiceOrders.Application(name,apps) is not null;
        assistant.Changed+=AssistantChanged;
        assistant.Changed+=KeepAwake;countdown.Changed+=KeepAwake;
        Closed+=(_,_)=>remindersWake?.Finish(TimeSpan.FromSeconds(3));
    }

    // --- With Scout closed, Windows opens it at that hour

    /// <summary>Null when this is not Scout itself: a check of the interface has nothing for Windows to open.</summary>
    ReminderWake? remindersWake;
    void KeepAwake()
    {
        if(remindersWake is null)
        {
            if(!string.Equals(Path.GetFileName(Environment.ProcessPath),"Scout.exe",StringComparison.OrdinalIgnoreCase))return;
            string scout=Environment.ProcessPath!;string? profile=ScoutSettings.UsesCustomDataDirectory?ScoutSettings.DataDirectory:null;
            remindersWake=new((next,alarm)=>Scout.Shell.ScoutReminderTask.Apply(next,alarm,scout,profile),error=>
            {
                FailureLog.RecordTolerated(error,"reminder-task");
                Dispatcher.BeginInvoke(()=>NotifyFailure(EnglishLevels?"Windows did not let Scout keep the hour: reminders only sound while Scout is open":"Windows no dejó apartar la hora: los recordatorios solo suenan con Scout abierto"));
            });
        }
        remindersWake.Update(assistant.Reminders,Tells("timer")&&countdown.Keep() is {Held:null} timer?timer.Ends:null,DateTime.UtcNow);
    }
    void AssistantChanged()
    {
        // Removed while it was ringing: it was answered there.
        ownNotices.RemoveAll(one=>one.For is {} gone&&!assistant.Reminders.Contains(gone));
        if(reminderSaid is {} said&&!assistant.Reminders.Contains(said)){reminderSaid=null;ownNotice?.Leave();bell.Stop();}
        if(widgetsPanel is {} panel)ShowAssistant(panel.Widgets);
    }

    /// <summary>Also with a film or a game in front: it was asked for that moment.</summary>
    void CheckReminders()
    {
        Reminder? due;
        // Read again in a moment.
        try{due=assistant.Due(DateTime.UtcNow);KeepAwake();}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){return;}
        if(due is null)return;
        bool english=EnglishLevels,late=DateTime.UtcNow-due.At>ReminderLate;
        string detail=late?(english?"It was for: ":"Era para: ")+At(due):due.What.Length==0?due.At.ToLocalTime().ToString("t",Words):(due.Alarm?english?"Alarm":"Alarma":english?"Reminder":"Recordatorio")+" · "+due.At.ToLocalTime().ToString("t",Words);
        if(due.Does is not null){DoKept(due,late);return;}
        // What was on screen can be said again another time.
        if(reminderSaid is null)ownNotice?.Leave();
        ownNotices.Add(new(new("BellGlyph",ReminderWords.Name(due,english),detail,english?"5 more":"5 más",Stays:true),()=>Change(()=>assistant.Answer(due,DateTime.UtcNow+ReminderMore)),DateTime.UtcNow,Waits:false,For:due));
        // One from long ago does not call for a minute.
        (late?bell.Try(settings.TimerTone,settings.TimerToneFile):bell.Ring(settings.TimerTone,settings.TimerToneFile)).Observe("reminder-bell");
    }
}
