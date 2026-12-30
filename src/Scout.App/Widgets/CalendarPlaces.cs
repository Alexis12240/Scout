using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Scout.Core;
namespace Scout;

/// <summary>What the welcome of a calendar needs to know: where a new event is written, whose calendar is the one Scout reads and
/// what comes next in it. No WPF, so it can be checked anywhere.</summary>
internal static class CalendarPlaces
{
    internal const int Most=3;
    const string Google="google-calendar",Outlook="outlook-calendar";

    /// <summary>The page of the service where an event is written, or null for a page that is not a calendar.</summary>
    internal static string? NewEvent(WebWidgetDescriptor page)=>page.Id switch
    {
        Google=>"https://calendar.google.com/calendar/render?action=TEMPLATE",
        Outlook=>"https://outlook.live.com/calendar/0/deeplink/compose",
        _=>null
    };

    /// <summary>The page a private link belongs to, or null when it is of another service. The link itself goes nowhere.</summary>
    internal static string? Keeper(string link)
    {
        if(!Uri.TryCreate(link,UriKind.Absolute,out var uri))return null;
        return uri.Host.ToLowerInvariant() switch
        {
            "calendar.google.com"=>Google,
            "outlook.live.com" or "outlook.office365.com" or "outlook.office.com"=>Outlook,
            _=>null
        };
    }

    /// <summary>The next ones; one that has just started stays a while, as in the widgets.</summary>
    internal static IReadOnlyList<Appointment> Next(IEnumerable<Appointment> agenda,DateTimeOffset now)
        =>[..agenda.Where(one=>one.Start>now-AgendaReminder.Late).OrderBy(one=>one.Start).Take(Most)];

    /// <summary>«En 25 minutos · 11:30», «Hoy · 17:00», «Mañana · 9:00» or «Martes 29 · 9:00».</summary>
    internal static string When(Appointment one,DateTimeOffset now,CultureInfo culture)
    {
        bool english=culture.TwoLetterISOLanguageName=="en";
        var start=one.Start.LocalDateTime;
        int days=(start.Date-now.LocalDateTime.Date).Days;
        string day=one.Start-now<TimeSpan.FromHours(1)?AgendaWords.Left(one,now,english)
            :days<=0?english?"today":"hoy"
            :days==1?english?"tomorrow":"mañana"
            :start.ToString("dddd d",culture);
        return char.ToUpper(day[0],culture)+day[1..]+" · "+start.ToString("t",culture);
    }
}
