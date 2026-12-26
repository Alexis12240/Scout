using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
namespace Scout;

/// <param name="Id">The same appointment keeps it between readings; each day of one that repeats has its own.</param>
/// <param name="Call">Address of the video call, only from the services Scout knows.</param>
internal sealed record Appointment(string Id,string Title,DateTimeOffset Start,string Place="",string? Call=null);

/// <summary>Reads a calendar in the iCalendar format (RFC 5545), only as far as knowing what comes next: whole days are left
/// out, and so is what repeats by the hour or by the number of the week. No WPF, so it can be checked anywhere.</summary>
internal static class Agenda
{
    const int MostRepeats=100_000;
    static readonly Regex Calls=new(@"https://(?:meet\.google\.com/[a-z][\w-]+|(?:[\w-]+\.)?zoom\.us/[jw]/[^\s""<>\\]+|teams\.microsoft\.com/(?:l/meetup-join|meet)/[^\s""<>\\]+|teams\.live\.com/meet/[^\s""<>\\]+|[\w-]+\.webex\.com/[^\s""<>\\]+)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

    sealed record Field(string Name,Dictionary<string,string> Options,string Value);
    readonly record struct Moment(DateTime Wall,TimeZoneInfo? Zone,bool WholeDay)
    {
        /// <summary>An hour that the clocks skip moves on with them.</summary>
        internal DateTimeOffset At(TimeZoneInfo local)
        {
            var zone=Zone??local;var wall=DateTime.SpecifyKind(Wall,DateTimeKind.Unspecified);
            if(zone.IsInvalidTime(wall))return new(wall,zone.GetUtcOffset(wall.AddHours(-3)));
            return new(wall,zone.IsAmbiguousTime(wall)?zone.GetAmbiguousTimeOffsets(wall).Max():zone.GetUtcOffset(wall));
        }
    }

    internal static bool IsCalendar(string text)=>text.TrimStart('\uFEFF',' ','\r','\n').StartsWith("BEGIN:VCALENDAR",StringComparison.OrdinalIgnoreCase);

    /// <summary>What starts between the two moments, in order.</summary>
    internal static IReadOnlyList<Appointment> Read(string calendar,DateTimeOffset from,DateTimeOffset until,TimeZoneInfo local)
    {
        var found=new List<Appointment>();
        foreach(var series in Events(calendar).GroupBy(e=>Text(e,"UID")??Guid.NewGuid().ToString()))
        {
            // One day of a series that was moved or cancelled comes apart, with the date it had.
            var moved=series.SelectMany(e=>Moments(e,"RECURRENCE-ID")).Select(m=>m.At(local)).ToHashSet();
            foreach(var one in series)
            {
                if(string.Equals(Text(one,"STATUS"),"CANCELLED",StringComparison.OrdinalIgnoreCase)||Moments(one,"DTSTART").Take(1).ToArray() is not [{WholeDay:false} start])continue;
                var starts=one.Any(f=>f.Name=="RECURRENCE-ID")?[start.At(local)]
                    :Repeats(one,start,until,local).Where(at=>!moved.Contains(at));
                foreach(var at in starts.Where(at=>at>=from&&at<=until).Distinct())found.Add(Describe(one,series.Key,at));
            }
        }
        return [..found.OrderBy(a=>a.Start).ThenBy(a=>a.Title,StringComparer.CurrentCulture)];
    }

    static Appointment Describe(Field[] one,string id,DateTimeOffset at)
    {
        string place=Plain(Text(one,"LOCATION")),title=Plain(Text(one,"SUMMARY"));
        string? call=new[]{Text(one,"X-GOOGLE-CONFERENCE"),Text(one,"X-MICROSOFT-SKYPETEAMSMEETINGURL"),Text(one,"URL"),place,Unescape(Text(one,"DESCRIPTION")??"")}
            .Select(text=>Calls.Match(text??"")).FirstOrDefault(match=>match.Success)?.Value;
        // An address of a page is not a place.
        if(place.Contains("://",StringComparison.Ordinal))place="";
        return new(id+"|"+at.UtcDateTime.ToString("yyyyMMddHHmm",CultureInfo.InvariantCulture),title,at,place,call);
    }

    // --- When it repeats

    static IEnumerable<DateTimeOffset> Repeats(Field[] one,Moment start,DateTimeOffset until,TimeZoneInfo local)
    {
        var except=Moments(one,"EXDATE").ToArray();
        var gone=except.Where(m=>!m.WholeDay).Select(m=>m.At(local)).ToHashSet();
        var goneDays=except.Where(m=>m.WholeDay).Select(m=>m.Wall.Date).ToHashSet();
        var extra=Moments(one,"RDATE").Where(m=>!m.WholeDay).Select(m=>m.At(local));
        // Two days of room, since the clock of the series may be of another place.
        var walls=Text(one,"RRULE") is {} rule?Walls(rule,start,until.UtcDateTime.AddDays(2),local):[start.Wall];
        return walls.Where(wall=>!goneDays.Contains(wall.Date)).Select(wall=>(start with{Wall=wall}).At(local)).Concat(extra).Where(at=>!gone.Contains(at));
    }

    static IEnumerable<DateTime> Walls(string rule,Moment start,DateTime last,TimeZoneInfo local)
    {
        var parts=rule.ToUpperInvariant().Split(';',StringSplitOptions.RemoveEmptyEntries).Select(p=>p.Split('=',2)).Where(p=>p.Length==2).GroupBy(p=>p[0].Trim()).ToDictionary(g=>g.Key,g=>g.First()[1].Trim());
        string often=parts.GetValueOrDefault("FREQ","");
        int every=Math.Max(1,Number("INTERVAL")??1),count=Number("COUNT")??int.MaxValue;
        int[] months=Numbers("BYMONTH"),monthDays=Numbers("BYMONTHDAY"),positions=Numbers("BYSETPOS");
        var days=parts.GetValueOrDefault("BYDAY","").Split(',',StringSplitOptions.RemoveEmptyEntries).Select(Day).Where(d=>d is not null).Select(d=>d!.Value).ToArray();
        var week=Day(parts.GetValueOrDefault("WKST","MO"))?.Day??DayOfWeek.Monday;
        bool known=often is "DAILY" or "WEEKLY" or "MONTHLY" or "YEARLY"&&!new[]{"BYHOUR","BYMINUTE","BYSECOND","BYWEEKNO","BYYEARDAY"}.Any(parts.ContainsKey)
            &&!(often=="YEARLY"&&months.Length==0&&days.Any(d=>d.Which!=0));
        if(!known){yield return start.Wall;yield break;}
        DateTimeOffset? end=null;DateTime? endDay=null;
        if(parts.TryGetValue("UNTIL",out var limit)&&Parse(limit,null,start.Zone) is {} to){if(to.WholeDay)endDay=to.Wall.Date;else end=to.At(local);}

        int given=0;
        for(int turn=0;turn<MostRepeats;turn++)
        {
            DateTime opens;IEnumerable<DateTime> dates;
            try
            {
                switch(often)
                {
                    case "DAILY":
                        opens=start.Wall.Date.AddDays((long)turn*every);
                        dates=new[]{opens}.Where(d=>InMonth(d)&&InMonthDays(d)&&(days.Length==0||days.Any(x=>x.Day==d.DayOfWeek)));
                        break;
                    case "WEEKLY":
                        opens=start.Wall.Date.AddDays(-(((int)start.Wall.DayOfWeek-(int)week+7)%7)+(long)turn*every*7);
                        var first=opens;
                        dates=Enumerable.Range(0,7).Select(n=>first.AddDays(n)).Where(d=>InMonth(d)&&(days.Length==0?d.DayOfWeek==start.Wall.DayOfWeek:days.Any(x=>x.Day==d.DayOfWeek)));
                        break;
                    case "MONTHLY":
                        opens=new DateTime(start.Wall.Year,start.Wall.Month,1).AddMonths(turn*every);
                        dates=InMonth(opens)?OfMonth(opens):[];
                        break;
                    default:
                        opens=new DateTime(start.Wall.Year,1,1).AddYears(turn*every);
                        int year=opens.Year;
                        dates=(months.Length>0?months.Where(m=>m is >0 and <13).Order():days.Length>0||monthDays.Length>0?Enumerable.Range(1,12):[start.Wall.Month]).SelectMany(m=>OfMonth(new(year,m,1)));
                        break;
                }
            }
            catch(ArgumentOutOfRangeException){yield break;}
            if(opens>last)yield break;
            var set=dates.Distinct().Order().ToArray();
            if(positions.Length>0)set=[..positions.Select(p=>p>0?p-1:set.Length+p).Where(n=>n>=0&&n<set.Length).Distinct().Order().Select(n=>set[n])];
            foreach(var date in set)
            {
                var wall=date+start.Wall.TimeOfDay;
                if(wall<start.Wall)continue;
                if(wall>last||given++>=count||endDay is {} d&&date>d||end is {} e&&(start with{Wall=wall}).At(local)>e)yield break;
                yield return wall;
            }
        }

        int? Number(string name)=>parts.TryGetValue(name,out var text)&&int.TryParse(text,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int n)?n:null;
        int[] Numbers(string name)=>[..parts.GetValueOrDefault(name,"").Split(',').Select(t=>int.TryParse(t,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int n)?n:0).Where(n=>n!=0)];
        bool InMonth(DateTime d)=>months.Length==0||months.Contains(d.Month);
        bool InMonthDays(DateTime d)=>monthDays.Length==0||monthDays.Contains(d.Day)||monthDays.Contains(d.Day-DateTime.DaysInMonth(d.Year,d.Month)-1);
        IEnumerable<DateTime> OfMonth(DateTime month)
        {
            int length=DateTime.DaysInMonth(month.Year,month.Month);
            var all=Enumerable.Range(0,length).Select(n=>month.AddDays(n));
            if(monthDays.Length==0&&days.Length==0)return all.Where(d=>d.Day==start.Wall.Day);
            // The third Friday is the third counting from the first day; -1 is the last one.
            return all.Where(d=>InMonthDays(d)&&(days.Length==0||days.Any(x=>x.Day==d.DayOfWeek&&(x.Which==0||x.Which==(d.Day-1)/7+1||x.Which==-((length-d.Day)/7+1)))));
        }
    }

    static (int Which,DayOfWeek Day)? Day(string text)
    {
        text=text.Trim();
        if(text.Length<2)return null;
        int day=Array.IndexOf(["SU","MO","TU","WE","TH","FR","SA"],text[^2..]);
        if(day<0)return null;
        return (int.TryParse(text[..^2],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int which)?which:0,(DayOfWeek)day);
    }

    // --- The format

    static IEnumerable<Field[]> Events(string calendar)
    {
        List<Field>? current=null;int inside=0;
        foreach(string line in Lines(calendar))
        {
            if(line.StartsWith("BEGIN:",StringComparison.OrdinalIgnoreCase))
            {
                // An event has alarms inside, with fields of the same names.
                if(current is not null)inside++;
                else if(line.AsSpan(6).Trim().Equals("VEVENT",StringComparison.OrdinalIgnoreCase)){current=[];inside=0;}
            }
            else if(line.StartsWith("END:",StringComparison.OrdinalIgnoreCase))
            {
                if(current is null)continue;
                if(inside>0){inside--;continue;}
                // Cut short before its end, it is not known what is missing.
                if(line.AsSpan(4).Trim().Equals("VEVENT",StringComparison.OrdinalIgnoreCase))yield return [..current];
                current=null;
            }
            else if(current is not null&&inside==0&&Split(line) is {} field)current.Add(field);
        }
    }

    /// <summary>A long line goes on in the next one, which then starts with a blank.</summary>
    static IEnumerable<string> Lines(string calendar)
    {
        var line=new StringBuilder();
        foreach(var piece in calendar.Split('\n'))
        {
            string text=piece.TrimEnd('\r');
            if(text.Length>0&&text[0] is ' ' or '\t'){line.Append(text,1,text.Length-1);continue;}
            if(line.Length>0)yield return line.ToString();
            line.Clear().Append(text);
        }
        if(line.Length>0)yield return line.ToString();
    }

    static Field? Split(string line)
    {
        bool quoted=false;var cuts=new List<int>();
        for(int i=0;i<line.Length;i++)
        {
            char c=line[i];
            if(c=='"')quoted=!quoted;
            else if(quoted)continue;
            else if(c==';')cuts.Add(i);
            else if(c==':')
            {
                cuts.Add(i);
                var options=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                for(int n=0;n+1<cuts.Count;n++)
                    if(line[(cuts[n]+1)..cuts[n+1]].Split('=',2) is [var name,var value])options[name]=value.Trim('"');
                return new(line[..cuts[0]].ToUpperInvariant(),options,line[(i+1)..]);
            }
        }
        return null;
    }

    static string? Text(Field[] one,string name)=>one.FirstOrDefault(f=>f.Name==name)?.Value;

    static IEnumerable<Moment> Moments(Field[] one,string name)
    {
        foreach(var field in one.Where(f=>f.Name==name))
            foreach(string text in field.Value.Split(','))
                if(Parse(text,field.Options.GetValueOrDefault("TZID"),null) is {} moment)yield return moment;
    }

    static Moment? Parse(string text,string? zone,TimeZoneInfo? otherwise)
    {
        text=text.Trim().ToUpperInvariant();
        if(DateTime.TryParseExact(text,"yyyyMMdd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var day))return new(day,otherwise,true);
        bool universal=text.EndsWith('Z');
        if(!DateTime.TryParseExact(universal?text[..^1]:text,"yyyyMMdd'T'HHmmss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var wall))return null;
        // A zone nobody knows counts as the one of this computer.
        return new(wall,universal?TimeZoneInfo.Utc:zone is not null&&TimeZoneInfo.TryFindSystemTimeZoneById(zone,out var known)?known:otherwise,false);
    }

    static string Plain(string? text)=>Regex.Replace(Unescape(text??""),@"\s+"," ").Trim();
    static string Unescape(string text)=>Regex.Replace(text,@"\\(.)",m=>m.Groups[1].Value is "n" or "N"?"\n":m.Groups[1].Value);
}
