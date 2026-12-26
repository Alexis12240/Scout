using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
namespace Scout;

/// <summary>Which appointment is next and when to say so. No WPF, so it can be checked anywhere.</summary>
internal sealed class AgendaReminder
{
    internal static readonly TimeSpan Ahead=TimeSpan.FromMinutes(10),Again=TimeSpan.FromMinutes(5),Late=TimeSpan.FromMinutes(10);
    // After a sleep it may already have started; then it is only said if there is still time to arrive.
    static readonly TimeSpan StillWorthIt=TimeSpan.FromMinutes(5);
    readonly Dictionary<string,DateTimeOffset> postponed=[];
    readonly HashSet<string> said=[];

    /// <summary>The next one of today or tomorrow; one that has just started stays a while.</summary>
    internal static Appointment? Next(IEnumerable<Appointment> agenda,DateTimeOffset now)
    {
        var last=now.LocalDateTime.Date.AddDays(1);
        return agenda.Where(a=>a.Start>now-Late&&a.Start.LocalDateTime.Date<=last).MinBy(a=>a.Start);
    }

    internal DateTimeOffset NoticeAt(Appointment one)=>postponed.TryGetValue(one.Id,out var at)?at:one.Start-Ahead;

    /// <summary>The one to announce now, once.</summary>
    internal Appointment? Due(IEnumerable<Appointment> agenda,DateTimeOffset now)
    {
        foreach(var one in agenda)
            if(now>=NoticeAt(one)&&now<=one.Start+StillWorthIt&&said.Add(one.Id))return one;
        return null;
    }

    /// <summary>Another five minutes, as long as that is not after it starts.</summary>
    internal bool CanPostpone(Appointment one,DateTimeOffset now)=>Later(one,now)<=one.Start;
    internal void Postpone(Appointment one,DateTimeOffset now)
    {
        if(!CanPostpone(one,now))return;
        postponed[one.Id]=Later(one,now);
        said.Remove(one.Id);
    }
    internal bool Postponed(Appointment one)=>postponed.ContainsKey(one.Id)&&!said.Contains(one.Id);
    DateTimeOffset Later(Appointment one,DateTimeOffset now){var at=NoticeAt(one);return (at>now?at:now)+Again;}
}

internal static class AgendaWords
{
    internal static string Title(Appointment one,bool english)=>one.Title.Length>0?one.Title:english?"Untitled appointment":"Cita sin título";

    /// <summary>«11:30, en 25 minutos · Sala 4» or «mañana, 11:30 · Sala 4».</summary>
    internal static string Detail(Appointment one,DateTimeOffset now,CultureInfo culture)
    {
        bool english=culture.TwoLetterISOLanguageName=="en";
        string hour=one.Start.LocalDateTime.ToString("t",culture);
        bool today=one.Start.LocalDateTime.Date<=now.LocalDateTime.Date;
        return Place(today?hour+", "+Left(one,now,english):(english?"tomorrow, ":"mañana, ")+hour,one);
    }

    internal static string Notice(Appointment one,DateTimeOffset now,bool english)=>Place(Left(one,now,english),one);

    internal static string Left(Appointment one,DateTimeOffset now,bool english)
    {
        int minutes=(int)Math.Ceiling((one.Start-now).TotalMinutes);
        if(minutes<0){int ago=-minutes;return english?$"started {Minutes(ago)} ago":$"empezó hace {Minutes(ago)}";}
        if(minutes==0)return english?"now":"ahora";
        if(minutes<60)return (english?"in ":"en ")+Minutes(minutes);
        return (english?"in ":"en ")+(minutes%60==0?$"{minutes/60} h":$"{minutes/60} h {minutes%60} min");
        string Minutes(int n)=>n+(english?" minute":" minuto")+(n==1?"":"s");
    }

    internal static string Action(Appointment one,bool english)=>one.Call is not null?english?"Join":"Entrar":one.Place.Length>0?english?"See map":"Ver mapa":"";

    /// <summary>Where the button goes: the call, or the place in a map.</summary>
    internal static string? Address(Appointment one)=>one.Call??(one.Place.Length>0?"https://www.google.com/maps/search/?api=1&query="+Uri.EscapeDataString(one.Place):null);

    static string Place(string text,Appointment one)=>one.Place.Length>0&&one.Call is null?text+" · "+one.Place:text;
}
