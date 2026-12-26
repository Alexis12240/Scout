using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Threading;
using Scout.Core;
namespace Scout;

public partial class MainWindow
{
    static readonly TimeSpan AgendaStart=TimeSpan.FromSeconds(20),AgendaLook=TimeSpan.FromSeconds(15);
    readonly CalendarFeed calendar=new(Path.Combine(ScoutSettings.DataDirectory,"calendar"));
    readonly AgendaReminder reminder=new();
    DispatcherTimer? agendaClock;
    DateTime agendaAsked;
    NoticeWindow? agendaNotice;
    bool AgendaOn=>settings.EnabledOwnWidgets.Contains(ScoutSettings.AgendaWidget);

    /// <summary>Scout opens first; then the calendar is read every quarter of an hour, also with Scout hidden.</summary>
    void WatchAgenda()
    {
        bool loaded=false;
        agendaClock=new(DispatcherPriority.Background){Interval=AgendaStart};
        agendaClock.Tick+=async(_,_)=>
        {
            if(exiting){agendaClock.Stop();return;}
            agendaClock.Interval=AgendaLook;
            if(!loaded){loaded=true;await calendar.Load();RefreshAgenda();}
            if(!calendar.Connected||!AgendaOn)return;
            if(DateTime.UtcNow-agendaAsked>CalendarFeed.Every)ReadCalendar().Observe("agenda");
            Announce();
        };
        agendaClock.Start();
        Closed+=(_,_)=>{agendaClock.Stop();agendaNotice?.Leave(atOnce:true);};
    }

    async Task ReadCalendar()
    {
        agendaAsked=DateTime.UtcNow;
        await calendar.Refresh();
        RefreshAgenda();
    }

    void Announce()
    {
        var now=DateTimeOffset.Now;
        // With a presentation or a game in front it waits: there may still be time when it ends.
        if(!Interruptible()||reminder.Due(calendar.Agenda,now) is not {} one)return;
        string action=AgendaWords.Action(one,EnglishLevels);
        var said=new Notice("CalendarGlyph",AgendaWords.Title(one,EnglishLevels),AgendaWords.Notice(one,now,EnglishLevels),action.Length>0?action:EnglishLevels?"Postpone":"Posponer");
        agendaNotice?.Leave(atOnce:true);
        var notice=new NoticeWindow(said,scale=>NoticePlace(scale,(countdownNotice is null?0:1)+(newsNotice is null?0:1)));
        agendaNotice=notice;
        notice.Finished+=()=>{if(ReferenceEquals(agendaNotice,notice))agendaNotice=null;RefreshSmallGlass();};
        notice.Said.Dismissed+=()=>notice.Leave();
        notice.Said.Acted+=()=>{notice.Leave();if(action.Length>0)OpenAppointment(one);else PostponeAppointment(one);};
        var (live,material,edge)=SmallGlass(notice);
        notice.Open(live,material,edge);
        RefreshSmallGlass();
        RefreshAgenda();
    }

    void OpenAppointment(Appointment one)
    {
        if(AgendaWords.Address(one) is not {} address)return;
        widgetsPanel?.Leave();
        try{Process.Start(new ProcessStartInfo(address){UseShellExecute=true})?.Dispose();}
        catch(Exception error) when(error is Win32Exception or InvalidOperationException){Notify(EnglishLevels?"The browser did not open":"No se abrió el navegador");}
    }

    void PostponeAppointment(Appointment one){reminder.Postpone(one,DateTimeOffset.Now);RefreshAgenda();}

    void RefreshAgenda(){if(widgetsPanel is {} panel)ShowAgenda(panel.Widgets);}

    void ShowAgenda(WidgetsContent widgets)
    {
        if(!AgendaOn){widgets.HideAgenda();return;}
        if(!calendar.Connected){widgets.AskForCalendar(EnglishLevels?"Your calendar is not connected yet.":"Falta conectar tu calendario.");return;}
        if(calendar.Problem==CalendarProblem.Refused){widgets.AskForCalendar(CalendarTrouble(CalendarProblem.Refused));return;}
        var now=DateTimeOffset.Now;
        if(AgendaReminder.Next(calendar.Agenda,now) is not {} one){widgets.HideAgenda();return;}
        var culture=CultureInfo.GetCultureInfo(UiText.Language);
        string note=reminder.Postponed(one)?(EnglishLevels?"Next notice at ":"Te aviso a las ")+reminder.NoticeAt(one).LocalDateTime.ToString("t",culture):"";
        if(calendar.Stale)note=(EnglishLevels?"No connection. Read ":"Sin conexión. Leído ")+OwnWidgets.When(calendar.ReadAt!.Value.ToLocalTime(),DateTime.Now,culture);
        widgets.ShowAgenda(one,now,note,reminder.CanPostpone(one,now));
    }

    // --- In Settings

    void ConnectAgenda(PreferencesWindow dialog)
    {
        dialog.CalendarStatus=()=>(calendar.Connected,!calendar.Connected?"":calendar.Problem!=CalendarProblem.None?CalendarTrouble(calendar.Problem)
            :(EnglishLevels?"Connected":"Conectado")+(calendar.ReadAt is {} at?(EnglishLevels?". Read ":". Leído ")+OwnWidgets.When(at.ToLocalTime(),DateTime.Now,CultureInfo.GetCultureInfo(UiText.Language)):""));
        dialog.ConnectCalendar=async link=>
        {
            var problem=await calendar.Connect(link);
            agendaAsked=DateTime.UtcNow;
            RefreshAgenda();
            return problem==CalendarProblem.None?null:CalendarTrouble(problem);
        };
        dialog.ForgetCalendar=async()=>{await calendar.Forget();agendaNotice?.Leave();RefreshAgenda();};
        dialog.RefreshCalendar();
    }

    string CalendarTrouble(CalendarProblem problem)=>problem switch
    {
        CalendarProblem.NotALink=>EnglishLevels?"That is not a link. It starts with https://":"Eso no es un enlace. Empieza con https://",
        CalendarProblem.NotACalendar=>EnglishLevels?"That link opens a page, not a calendar. Copy the secret address in iCal format.":"Ese enlace abre una página, no un calendario. Copia la dirección secreta en formato iCal.",
        CalendarProblem.Refused=>EnglishLevels?"The calendar no longer accepts that link. Copy it again.":"El calendario ya no acepta ese enlace. Cópialo otra vez.",
        _=>EnglishLevels?"The calendar could not be read. Check the connection.":"No se pudo leer el calendario. Revisa la conexión."
    };
}
