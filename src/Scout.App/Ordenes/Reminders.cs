using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
namespace Scout;

/// <param name="At">In universal time, so a change of hour does not move it.</param>
/// <param name="What">Empty for an alarm without a name.</param>
/// <param name="Does">Orders that Scout carries out then, one on each line; null when it only tells.</param>
/// <param name="Again">When it comes back; null for once.</param>
internal sealed record Reminder(DateTime At,string What,bool Alarm,string? Does=null,Repeat? Again=null);

/// <summary>Every so many minutes, or at the same hour of the clock on some days of the week.</summary>
/// <param name="Days">One bit for each, from Sunday; 0 when it goes by minutes.</param>
internal sealed record Repeat(int Days,int Minutes)
{
    bool On(DateTime day)=>(Days&1<<(int)day.DayOfWeek)!=0;
    /// <summary>The first time that hour comes on one of its days, in the time of this computer.</summary>
    internal DateTime First(TimeSpan hour,DateTime now)
    {
        for(int ahead=0;ahead<=7;ahead++)
            if(now.Date.AddDays(ahead) is var day&&On(day)&&day+hour is var at&&at>now)return at;
        return now.Date.AddDays(1)+hour;
    }
    /// <summary>The next one after a moment. All in universal time.</summary>
    internal DateTime Next(DateTime at,DateTime after)
    {
        if(after<at)return at;
        if(Minutes>0)return at.AddMinutes(Minutes*(Math.Floor((after-at).TotalMinutes/Minutes)+1));
        var hour=at.ToLocalTime().TimeOfDay;var day=after.ToLocalTime().Date;
        for(int ahead=0;ahead<=8;ahead++)
            if(On(day.AddDays(ahead))&&Universal(day.AddDays(ahead)+hour) is var next&&next>after)return next;
        return after.AddDays(1);
    }
    /// <summary>The last one that already came; <paramref name="at"/> when no other has.</summary>
    internal DateTime Last(DateTime at,DateTime now)
    {
        if(now<=at)return at;
        if(Minutes>0)return at.AddMinutes(Minutes*Math.Floor((now-at).TotalMinutes/Minutes));
        // A week back is enough: some day of the seven is one of its own.
        var last=at;
        for(var next=Next(at,now.AddDays(-8)>at?now.AddDays(-8):at);next<=now;next=Next(at,next))last=next;
        return last;
    }
    /// <summary>The hour that the clock skips once a year is the one after.</summary>
    static DateTime Universal(DateTime local)
    {
        local=DateTime.SpecifyKind(local,DateTimeKind.Unspecified);
        return TimeZoneInfo.ConvertTimeToUtc(TimeZoneInfo.Local.IsInvalidTime(local)?local.AddHours(1):local);
    }

    /// <summary>«Todos los días», «los lunes y jueves», «cada 8 horas».</summary>
    internal string Say(CultureInfo culture)
    {
        bool english=culture.TwoLetterISOLanguageName=="en";
        if(Minutes>0)
        {
            var (count,one,many)=Minutes%10080==0?(Minutes/10080,english?"week":"semana",english?"weeks":"semanas"):Minutes%1440==0?(Minutes/1440,english?"day":"día",english?"days":"días")
                :Minutes%60==0?(Minutes/60,english?"hour":"hora",english?"hours":"horas"):(Minutes,english?"minute":"minuto",english?"minutes":"minutos");
            return (english?"every ":"cada ")+(count==1?one:count+" "+many);
        }
        switch(Days){case 127:return english?"every day":"todos los días";case 62:return english?"Monday to Friday":"de lunes a viernes";case 65:return english?"on weekends":"los fines de semana";}
        string[] names=[..Enumerable.Range(1,7).Select(day=>day%7).Where(day=>(Days&1<<day)!=0).Select(day=>culture.DateTimeFormat.GetDayName((DayOfWeek)day)).Select(name=>name.EndsWith('s')?name:name+"s")];
        return (english?"on ":"los ")+(names.Length==1?names[0]:string.Join(", ",names[..^1])+(english?" and ":" y ")+names[^1]);
    }
    internal string Write()=>Days+"."+Minutes;
    internal static Repeat? Read(string text)=>text.Split('.') is [var days,var minutes]&&int.TryParse(days,NumberStyles.None,CultureInfo.InvariantCulture,out int d)&&int.TryParse(minutes,NumberStyles.None,CultureInfo.InvariantCulture,out int m)?new(d,m):null;
}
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
    /// <summary>The next one of that kind, or all of them. After a bar, the one meant: «reminder|las 5», «reminder|llamar».</summary>
    internal IReadOnlyList<Reminder> Of(string kind)
    {
        string? which=null;
        if(kind.IndexOf('|') is >0 and var bar)(kind,which)=(kind[..bar],kind[(bar+1)..]);
        var those=Kept.Reminders.Where(one=>kind==Plans?one.Does is not null:one.Does is null&&one.Alarm==kind.StartsWith("alarm",StringComparison.Ordinal));
        if(which is not null)those=those.Where(one=>ReminderText.Is(which,one.At.ToLocalTime(),DateTime.Now)??Core.Ranking.Normalize(one.What).Contains(Core.Ranking.Normalize(which),StringComparison.Ordinal));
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
    internal Reminder? Due(DateTime now)
    {
        foreach(var one in Kept.Reminders)
        {
            if(one.At>now)break;
            // One that comes back and was not answered, or missed several times: only the last one counts, and it calls again.
            if(one.Again?.Last(one.At,now) is {} last&&last>one.At)
            {
                var latest=one with{At=last};
                Set(Kept with{Reminders=[..Kept.Reminders.Where(other=>other!=one&&other!=latest).Append(latest).OrderBy(r=>r.At)]});
                ringing.Remove(one);ringing.Add(latest);
                return latest;
            }
            if(ringing.Add(one))return one;
        }
        return null;
    }
    /// <param name="again">Once more at that hour. One that comes back does so apart from it.</param>
    internal void Answer(Reminder one,DateTime? again=null,DateTime? now=null)
    {
        Reminder[] left=[..Kept.Reminders.Where(other=>other!=one),..again is {} at?[one with{At=at,Again=null}]:Array.Empty<Reminder>(),..one.Again is {} back?[one with{At=back.Next(one.At,now??DateTime.UtcNow)}]:Array.Empty<Reminder>()];
        Set(Kept with{Reminders=[..left.OrderBy(r=>r.At)]});
        ringing.Remove(one);
    }
    /// <summary>One in the place of another, at once: when it cannot be written, the first one stays.</summary>
    internal void Swap(Reminder old,Reminder fresh)
    {
        Set(Kept with{Reminders=[..Kept.Reminders.Where(other=>other!=old&&other!=fresh).Append(fresh).OrderBy(r=>r.At)]});
        ringing.Remove(old);
    }

    void Set(KeptThings next){keep(next);kept=next;Changed?.Invoke();}
}

internal static class ReminderWords
{
    internal static string Name(Reminder one,bool english)=>one.What.Length>0?one.What:one.Alarm?english?"Alarm":"Alarma":english?"Reminder":"Recordatorio";

    /// <summary>The words that set it again as it is, to change them in the bar.</summary>
    internal static string Phrase(Reminder one,DateTime now,CultureInfo culture)
    {
        bool english=culture.TwoLetterISOLanguageName=="en";
        var at=one.At.ToLocalTime();int days=(at.Date-now.Date).Days;
        string hour=(english?"at ":at.Hour==1?"a la ":"a las ")+at.ToString("HH:mm",CultureInfo.InvariantCulture);
        string day=one.Again is {Minutes:0} again?again.Say(culture):days==0?english?"today":"hoy":days==1?english?"tomorrow":"mañana":at.ToString(english?"MMMM d":"'el' d 'de' MMMM",culture)+(at.Year==now.Year?"":(english?" ":" de ")+at.Year.ToString(CultureInfo.InvariantCulture));
        if(one.Again is {Minutes:>0} every)day=every.Say(culture)+(english?" from":" desde");
        string head=one.Alarm?english?"set an alarm ":"pon una alarma ":english?"remind me ":"recuérdame ";
        return head+(one.Again is {Minutes:>0}?day+hour[(hour.StartsWith("a ",StringComparison.Ordinal)?1:2)..]:day+" "+hour)+" "+(one.What.Length>0?(one.Alarm?one.What:char.ToLower(one.What[0],culture)+one.What[1..]):"");
    }

    /// <summary>With what it repeats: «Mañana, 8:00 · todos los días».</summary>
    internal static string When(Reminder one,DateTime now,CultureInfo culture)=>When(one.At.ToLocalTime(),now,culture)+(one.Again is {} again?" · "+again.Say(culture):"");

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
