using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
namespace Scout;

/// <param name="At">In universal time, so a change of hour does not move it.</param>
/// <param name="What">Empty for an alarm without a name.</param>
/// <param name="Does">Orders that Scout carries out then, one on each line; null when it only tells.</param>
internal sealed record Reminder(DateTime At,string What,bool Alarm,string? Does=null);
/// <summary>As it is written on the disk.</summary>
internal sealed record KeptThings(Reminder[] Reminders,string[] Notes);

/// <summary>The reminders and the notes. No WPF, so it can be checked anywhere.</summary>
/// <param name="keep">Writes them; when it cannot, nothing changes and whoever asked is told.</param>
internal sealed class AssistantList(Func<KeptThings?> read,Action<KeptThings> keep)
{
    /// <summary>Enough for a person, and the card stays short.</summary>
    internal const int Most=100;
    internal const string Plans="plans";
    KeptThings? kept;
    KeptThings Kept=>kept??=read()??new([],[]);
    /// <summary>What is ringing now, until it is answered.</summary>
    readonly HashSet<Reminder> ringing=[];

    internal event Action? Changed;
    /// <summary>The next one first.</summary>
    internal IReadOnlyList<Reminder> Reminders=>Kept.Reminders;
    /// <summary>The last one first.</summary>
    internal IReadOnlyList<string> Notes=>Kept.Notes;
    internal bool Empty=>Kept is {Reminders.Length:0,Notes.Length:0};

    internal bool Add(Reminder one)
    {
        if(Kept.Reminders.Contains(one))return true;
        if(Kept.Reminders.Length>=Most)return false;
        Set(Kept with{Reminders=[..Kept.Reminders.Append(one).OrderBy(r=>r.At)]});
        return true;
    }
    internal void Remove(IReadOnlyCollection<Reminder> gone)
    {
        Set(Kept with{Reminders=[..Kept.Reminders.Where(one=>!gone.Contains(one))]});
        foreach(var one in gone)ringing.Remove(one);
    }
    /// <summary>The next one of that kind, or all of them.</summary>
    internal IReadOnlyList<Reminder> Of(string kind)
    {
        var those=Kept.Reminders.Where(one=>kind==Plans?one.Does is not null:one.Does is null&&one.Alarm==kind.StartsWith("alarm",StringComparison.Ordinal));
        return [..kind.EndsWith('s')?those:those.Take(1)];
    }

    internal bool Add(string note,int at=0)
    {
        if(Kept.Notes.Contains(note))return true;
        if(Kept.Notes.Length>=Most)return false;
        var notes=Kept.Notes.ToList();notes.Insert(Math.Min(at,notes.Count),note);
        Set(Kept with{Notes=[..notes]});
        return true;
    }
    /// <summary>Where it was, so it can go back; -1 when it was not there.</summary>
    internal int Remove(string note)
    {
        int at=Array.IndexOf(Kept.Notes,note);
        if(at>=0)Set(Kept with{Notes=[..Kept.Notes.Where(one=>one!=note)]});
        return at;
    }
    internal void ClearNotes()=>Set(Kept with{Notes=[]});

    /// <summary>One whose time has come, once. It stays in the list until it is answered: closing Scout does not answer it.</summary>
    internal Reminder? Due(DateTime now)=>Kept.Reminders.FirstOrDefault(one=>one.At<=now&&!ringing.Contains(one)) is {} due&&ringing.Add(due)?due:null;
    internal void Answer(Reminder one,DateTime? again=null)
    {
        ringing.Remove(one);
        Set(Kept with{Reminders=[..Kept.Reminders.Where(other=>other!=one).Concat(again is {} at?[one with{At=at}]:[]).OrderBy(r=>r.At)]});
    }

    void Set(KeptThings next){keep(next);kept=next;Changed?.Invoke();}
}

internal static class ReminderWords
{
    internal static string Name(Reminder one,bool english)=>one.What.Length>0?one.What:one.Alarm?english?"Alarm":"Alarma":english?"Reminder":"Recordatorio";

    /// <summary>«Hoy, 17:00», «mañana, 7:00», «viernes 15 de enero, 9:00».</summary>
    internal static string When(DateTime at,DateTime now,CultureInfo culture)
    {
        bool english=culture.TwoLetterISOLanguageName=="en";
        int days=(at.Date-now.Date).Days;
        string day=days switch
        {
            0=>english?"Today":"Hoy",1=>english?"Tomorrow":"Mañana",-1=>english?"Yesterday":"Ayer",
            >1 and <7=>at.ToString(english?"dddd":"dddd",culture),
            _=>at.ToString(english?"dddd, MMMM d":"dddd d 'de' MMMM",culture)+(at.Year==now.Year?"":(english?", ":" de ")+at.Year.ToString(CultureInfo.InvariantCulture))
        };
        return char.ToUpper(day[0],culture)+day[1..]+", "+at.ToString("t",culture);
    }
}
