using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Scout.Core;
namespace Scout;

/// <summary>The PDF to go on with.</summary>
/// <param name="Page">From one, as it is shown.</param>
internal sealed record ReadingItem(string Path,int Page,int Pages,DateTime ReadAt)
{
    internal string Name=>System.IO.Path.GetFileName(Path);
    internal double Share=>Pages>0?Math.Clamp((double)Page/Pages,0,1):0;
}

internal enum ScoutTaskKind{Download,Meaning,Files}
/// <summary>Something Scout is working on.</summary>
/// <param name="Share">From 0 to 1, or null when nobody knows how much is left.</param>
/// <param name="Others">How many more tasks are running besides this one.</param>
internal sealed record ScoutTask(ScoutTaskKind Kind,string Title,string Detail,double? Share,bool Paused=false,bool Failed=false,int Others=0);

/// <param name="Battery">Null in a computer without one.</param>
/// <param name="Left">Only when the estimate of Windows holds; see <see cref="SteadyTime"/>.</param>
internal sealed record MachineState(string Drive,long Free,long Total,double? Battery=null,TimeSpan? Left=null,bool Charging=false)
{
    /// <summary>What is left, like the battery: both bars empty in the same direction.</summary>
    internal double FreeShare=>Total>0?Math.Clamp((double)Free/Total,0,1):0;
}

/// <summary>What the widgets drawn by Scout decide and say. No WPF, so it can be checked anywhere.</summary>
internal static class OwnWidgets
{
    /// <summary>The last PDF left between its second page and the one before the last.</summary>
    /// <param name="stampOf">Last change of the file, or null when it is no longer there. A changed file has lost its place.</param>
    internal static ReadingItem? KeepReading(IEnumerable<KeyValuePair<string,PdfViewPosition>> positions,Func<string,long?> stampOf)
    {
        foreach(var (path,left) in positions.Where(p=>p.Value.ReadAt is not null&&p.Value.Page>0&&p.Value.Page<p.Value.Pages-1).OrderByDescending(p=>p.Value.ReadAt))
            if(stampOf(path)==left.Stamp)return new(path,left.Page+1,left.Pages,left.ReadAt!.Value);
        return null;
    }

    internal static readonly string[] DefaultOrder=["agenda","tasks","timer","notes","reading","copied","machine","open"];

    /// <summary>The order of the cards. One that was not there when it was saved goes after the one it follows by default.</summary>
    internal static IReadOnlyList<string> Order(IEnumerable<string> saved)
    {
        var order=saved.Where(DefaultOrder.Contains).Distinct().ToList();
        for(int at=0;at<DefaultOrder.Length;at++)
            if(!order.Contains(DefaultOrder[at]))order.Insert(at==0?0:order.IndexOf(DefaultOrder[at-1])+1,DefaultOrder[at]);
        return order;
    }

    /// <summary>The ones in sight take their new order in the places they already had; the others do not move.</summary>
    internal static IReadOnlyList<string> Arrange(IReadOnlyList<string> order,IReadOnlyList<string> seen)
    {
        int next=0;
        return [..order.Select(id=>seen.Contains(id)?seen[next++]:id)];
    }

    /// <summary>One task to show, with the number of the others. What failed waits behind what is running.</summary>
    internal static ScoutTask? Foremost(IReadOnlyList<ScoutTask> tasks)
        =>tasks.OrderBy(t=>t.Failed).ThenBy(t=>t.Paused).ThenBy(t=>t.Kind).FirstOrDefault() is {} first?first with{Others=tasks.Count-1}:null;

    internal static string Page(ReadingItem item,bool english)=>english?$"Page {item.Page} of {item.Pages}":$"Página {item.Page} de {item.Pages}";

    /// <summary>«hoy, 9:05», «ayer, 21:40», «martes» or «12 dic».</summary>
    internal static string When(DateTime moment,DateTime now,CultureInfo culture)
    {
        bool english=culture.TwoLetterISOLanguageName=="en";
        int days=(now.Date-moment.Date).Days;
        return days switch
        {
            <=0=>(english?"today, ":"hoy, ")+moment.ToString("t",culture),
            1=>(english?"yesterday, ":"ayer, ")+moment.ToString("t",culture),
            <7=>moment.ToString("dddd",culture),
            _=>moment.ToString(moment.Year==now.Year?"d MMM":"d MMM yyyy",culture)
        };
    }

    // Shares, from 0 to 1. It warns once, and again only after it has recovered.
    internal const double BatteryWarns=0.15,BatteryClears=0.25,DriveWarns=0.10,DriveClears=0.15;

    internal static string About(TimeSpan left,bool english)=>(english?"about ":"unos ")+(left<TimeSpan.FromHours(1)?$"{Math.Max(1,(int)left.TotalMinutes)} {(english?"minutes":"minutos")}":Span(left));

    internal static string Free(long bytes,bool english)
    {
        const double giga=1L<<30;
        double value=bytes/giga;
        string amount=value>=1000?$"{value/1024:0.0} TB":value>=10?$"{value:0} GB":$"{value:0.0} GB";
        return amount+(english?" free":" libres");
    }

    /// <summary>The percentage, and the time left when there is one to trust.</summary>
    internal static string Battery(MachineState state,bool english)
    {
        string percent=$"{Math.Round((state.Battery??0)*100):0} %";
        if(state.Charging)return percent+(english?", charging":", cargando");
        return state.Left is {} left&&left>=TimeSpan.FromMinutes(1)?$"{percent} · {Span(left)}":percent;
    }

    internal static string Span(TimeSpan time)=>time.TotalHours>=1
        ?time.Minutes>0?$"{(int)time.TotalHours} h {time.Minutes} min":$"{(int)time.TotalHours} h"
        :$"{Math.Max(1,(int)Math.Round(time.TotalMinutes))} min";
}

/// <summary>The time Windows gives to the battery jumps from one hour to ten in minutes, as the work of the moment changes. It
/// is only worth saying when it has held for a while.</summary>
internal sealed class SteadyTime
{
    internal static readonly TimeSpan Remembers=TimeSpan.FromMinutes(10),Holds=TimeSpan.FromMinutes(3),Every=TimeSpan.FromSeconds(30);
    const double Spread=1.4;
    readonly List<(DateTime At,TimeSpan Left)> heard=[];

    /// <param name="left">Null without an estimate or plugged in: what was known no longer counts.</param>
    internal void Hear(TimeSpan? left,DateTime now)
    {
        lock(heard)
        {
            if(left is not {} time){heard.Clear();return;}
            // After a sleep or a change of the hour it starts over.
            if(heard.Count>0&&(now<heard[^1].At||now-heard[^1].At>Remembers))heard.Clear();
            heard.RemoveAll(one=>now-one.At>Remembers);
            if(heard.Count==0||now-heard[^1].At>=Every)heard.Add((now,time));
        }
    }

    /// <summary>The middle one of the last readings, to five minutes; null while they do not agree.</summary>
    internal TimeSpan? Left(DateTime now)
    {
        lock(heard)
        {
            if(heard.Count<4||heard[^1].At-heard[0].At<Holds||now-heard[^1].At>Remembers)return null;
            var sorted=heard.Select(one=>one.Left).Order().ToArray();
            if(sorted[^1]>sorted[0]*Spread)return null;
            var middle=sorted[sorted.Length/2];
            return middle<TimeSpan.FromMinutes(10)?middle:TimeSpan.FromMinutes(Math.Round(middle.TotalMinutes/5)*5);
        }
    }
}

/// <summary>Says once that something went low, and is silent until it recovers.</summary>
internal sealed class LowAlert(double warnAt,double clearAt)
{
    bool warned;
    internal bool Update(double share)
    {
        if(share>=clearAt)warned=false;
        if(warned||share>warnAt)return false;
        return warned=true;
    }
}

/// <summary>Knows which tasks ended after running long enough for the user to have gone to do something else.</summary>
internal sealed class TaskWatch(Func<DateTime> utcNow)
{
    internal const string Meaning="meaning",Files="files";
    internal static readonly TimeSpan Long=TimeSpan.FromSeconds(30);
    readonly Dictionary<string,DateTime> since=new(StringComparer.Ordinal);

    internal IReadOnlyList<string> Look(IReadOnlyCollection<string> running)
    {
        var now=utcNow();
        foreach(string task in running)since.TryAdd(task,now);
        var ended=since.Where(task=>!running.Contains(task.Key)).ToArray();
        foreach(var task in ended)since.Remove(task.Key);
        return [..ended.Where(task=>now-task.Value>Long).Select(task=>task.Key)];
    }
}
