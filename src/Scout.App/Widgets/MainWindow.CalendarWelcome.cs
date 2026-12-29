using System;
using System.Globalization;
using System.Threading.Tasks;
using Scout.Core;
using Scout.Glass;
namespace Scout;

public partial class MainWindow
{
    bool calendarSought;
    Task? calendarLook;

    void WelcomeCalendar(WebWidgetWindow window)
    {
        if(CalendarPlaces.NewEvent(window.Page) is null)return;
        window.UseCalendarWelcome(()=>GlanceAt(window.Page.Id),LookAtCalendar,()=>{window.Leave();ShowSettings(PreferenceSection.Widgets);});
        void Again()=>Dispatcher.BeginInvoke(window.Glance);
        calendar.Changed+=Again;
        window.Finished+=()=>calendar.Changed-=Again;
    }

    /// <summary>The same reading as the widget of the agenda, at most every quarter of an hour between the two.</summary>
    void LookAtCalendar()
    {
        if(exiting||calendarLook is {IsCompleted:false}||calendarSought&&(!calendar.Connected||DateTime.UtcNow-agendaAsked<=CalendarFeed.Every))return;
        calendarLook=Look();
        calendarLook.Observe("calendar-welcome");

        async Task Look()
        {
            if(!calendar.Connected)await calendar.Load();
            bool first=!calendarSought;
            calendarSought=true;
            if(calendar.Connected&&DateTime.UtcNow-agendaAsked>CalendarFeed.Every)await ReadCalendar();
            // Without a link the feed has nothing to say, and the welcome was still waiting.
            else if(first)foreach(var window in webWidgets.Values)window.Glance();
        }
    }

    CalendarGlance GlanceAt(string page)
    {
        if(!calendar.Connected)return calendarSought
            ?new([],EnglishLevels?"Connect the link of this calendar and your next events will be here.":"Conecta el enlace de este calendario y aquí saldrán tus próximos eventos.",Connect:true)
            :new([],EnglishLevels?"Reading your calendar…":"Leyendo tu calendario…");
        // Events of one service under the name of another would deceive.
        if(calendar.Keeper!=page)return new([],EnglishLevels?"Scout reads one calendar at a time, and now it reads another. If you connect this one, it takes its place.":"Scout lee un calendario a la vez y ahora lee otro. Si conectas este, toma su lugar.",Connect:true);
        if(calendar.Problem==CalendarProblem.Refused)return new([],CalendarTrouble(CalendarProblem.Refused),Connect:true);
        var next=CalendarPlaces.Next(calendar.Agenda,DateTimeOffset.Now);
        if(next.Count>0)return new(next,Note:calendar.Stale?(EnglishLevels?"No connection. Read ":"Sin conexión. Leído ")+OwnWidgets.When(calendar.ReadAt!.Value.ToLocalTime(),DateTime.Now,CultureInfo.GetCultureInfo(UiText.Language)):"");
        if(calendar.ReadAt is null&&calendar.Problem==CalendarProblem.None)return new([],EnglishLevels?"Reading your calendar…":"Leyendo tu calendario…");
        // An old reading cannot promise free days.
        if(calendar.Problem!=CalendarProblem.None&&(calendar.Stale||calendar.ReadAt is null))return new([],CalendarTrouble(calendar.Problem));
        return new([],EnglishLevels?"Nothing with a time in the next seven days. All-day events are in the calendar.":"Nada con hora en los próximos siete días. Los eventos de todo el día están en el calendario.");
    }
}
