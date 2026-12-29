using System;
using System.Windows.Threading;
namespace Scout;

/// <summary>A calendar starts with what comes next, which Scout knows from the link the user connected.</summary>
internal sealed partial class WebWidgetWindow
{
    static readonly TimeSpan GlanceEvery=TimeSpan.FromSeconds(20);
    CalendarWelcome? events;
    Func<CalendarGlance>? glance;
    Action? lookAgain;
    DispatcherTimer? glances;
    /// <summary>The page was taken to a new event; opening the calendar has to take it back.</summary>
    bool writing;

    /// <param name="read">What is known now.</param>
    /// <param name="look">Reads the calendar again if it has been a while; the answer comes through <see cref="Glance"/>.</param>
    internal void UseCalendarWelcome(Func<CalendarGlance> read,Action look,Action connect)
    {
        if(events is not null||CalendarPlaces.NewEvent(Page) is not {} compose)return;
        glance=read;lookAgain=look;
        events=new CalendarWelcome();
        events.OpenRequested+=()=>{string? address=writing?Page.Url:null;writing=false;Enter(address);};
        events.NewRequested+=()=>{writing=true;Enter(compose);};
        events.ConnectRequested+=connect;
        events.Resized+=RefitWelcome;
        glances=new(DispatcherPriority.Background){Interval=GlanceEvery};
        glances.Tick+=(_,_)=>Glance();
        frame.Welcome=events;
        frame.HomeRequested+=ShowWelcome;
        IsVisibleChanged+=(_,_)=>Glance();
    }

    /// <summary>Out of sight nothing is read nor counted.</summary>
    internal void Glance()
    {
        if(events is null||glance is null||glances is null)return;
        if(gone||!welcoming){glances.Stop();return;}
        // Before it is on screen it already has to know how tall it is.
        events.Show(glance(),DateTimeOffset.Now);
        if(!IsVisible){glances.Stop();return;}
        if(!glances.IsEnabled){glances.Start();page?.NewsSeen();}
        lookAgain?.Invoke();
    }
}
