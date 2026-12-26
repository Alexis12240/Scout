using System;
using System.Globalization;
using System.Text.RegularExpressions;
namespace Scout;

/// <summary>Understands a time typed in the bar: «25 min», «1 h 30», «90 s», «25 min estudio».</summary>
internal static partial class TimerText
{
    /// <summary>Command of the row that offers to start one.</summary>
    internal const string Command="scout.timer";

    [GeneratedRegex(@"^\s*(?:(?<h>\d{1,2})\s*(?<u>h(?:oras?|ours?|rs?)?)(?!\p{L})\s*(?:(?:y|and)\s+(?=\d|media\b))?(?:(?<half>media)\b)?\s*)?(?:(?<m>\d{1,3})\s*(?:(?<u>m(?:in(?:ut(?:o|e)?s?)?)?)(?!\p{L})|(?(h)(?=\s*$|\s+(?!seg|sec)\p{L}{3})|(?!))))?\s*(?:(?<s>\d{1,3})\s*(?<u>s(?:eg(?:undos?)?|ec(?:onds?)?)?)\b)?\s*(?:(?:de|para|for)\s+)?(?<n>\p{L}.*)?$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)]
    private static partial Regex Shape();

    /// <summary>Null when it does not look like a timer. A number alone, like «25», is not one either.</summary>
    internal static (TimeSpan Time,string? Name)? Parse(string text)
    {
        if(Shape().Match(text) is not {Success:true} match||!match.Groups["u"].Success)return null;
        int Get(string group)=>match.Groups[group].Success?int.Parse(match.Groups[group].ValueSpan,NumberStyles.None,CultureInfo.InvariantCulture):0;
        var time=new TimeSpan(Get("h"),Get("m")+(match.Groups["half"].Success?30:0),Get("s"));
        if(time<=TimeSpan.Zero||time>TimeSpan.FromHours(24))return null;
        string name=match.Groups["n"].Value.Trim();
        return (time,name.Length>0?name:null);
    }
}

/// <summary>One countdown. It keeps the hour it ends and not the seconds left, so a computer that sleeps does not stop it.</summary>
internal sealed class ScoutTimer(Func<DateTime> utcNow)
{
    DateTime ends;
    TimeSpan held;

    internal TimeSpan Total{get;private set;}
    internal string? Name{get;private set;}
    internal bool Active{get;private set;}
    internal bool Paused{get;private set;}
    internal TimeSpan Left=>!Active?TimeSpan.Zero:Paused?held:ends>utcNow()?ends-utcNow():TimeSpan.Zero;
    internal bool Due=>Active&&!Paused&&Left==TimeSpan.Zero;
    /// <summary>How long ago it ended; more than a moment when the computer was asleep.</summary>
    internal TimeSpan Late=>Due?utcNow()-ends:TimeSpan.Zero;

    internal void Start(TimeSpan time,string? name){Total=time;Name=name;Active=true;Paused=false;ends=utcNow()+time;}
    internal void Restart(){if(Active)Start(Total,Name);}
    internal void Pause(){if(!Active||Paused||Due)return;held=Left;Paused=true;}
    internal void Resume(){if(!Active||!Paused)return;Paused=false;ends=utcNow()+held;}
    internal void Clear(){Active=Paused=false;Total=held=TimeSpan.Zero;Name=null;}
}

/// <summary>What the timer says.</summary>
internal static class TimerWords
{
    /// <summary>«18:24» or «1:05:00». The last second counts whole, so 0:00 only shows when it is over.</summary>
    internal static string Clock(TimeSpan left)
    {
        var whole=TimeSpan.FromSeconds(Math.Ceiling(Math.Max(0,left.TotalSeconds)));
        return whole.TotalHours>=1?$"{(int)whole.TotalHours}:{whole.Minutes:00}:{whole.Seconds:00}":$"{whole.Minutes}:{whole.Seconds:00}";
    }

    /// <summary>«25 minutos», «1 hora y 30 minutos», «90 segundos».</summary>
    internal static string Length(TimeSpan time,bool english)
    {
        if(time<TimeSpan.FromMinutes(2)&&time.Seconds>0)return Count((int)time.TotalSeconds,"segundo","second");
        int hours=(int)time.TotalHours;
        string text=hours>0?Count(hours,"hora","hour"):"";
        Join(time.Minutes,"minuto","minute");Join(time.Seconds,"segundo","second");
        return text;
        string Count(int n,string spanish,string word)=>$"{n} {(english?word:spanish)}{(n==1?"":"s")}";
        void Join(int n,string spanish,string word){if(n>0)text+=(text.Length>0?english?" and ":" y ":"")+Count(n,spanish,word);}
    }

    internal static string Detail(ScoutTimer timer,bool english)
        =>(timer.Paused?english?"Paused, of ":"En pausa, de ":english?"Left of ":"Quedan de ")+Length(timer.Total,english)+(timer.Name is {} name?" · "+Capital(name):"");

    internal static string Offer(TimeSpan time,bool english)=>(english?"Timer of ":"Temporizador de ")+Length(time,english);
    internal static string OfferDetail(string? name,DateTime end,CultureInfo culture)
    {
        bool english=culture.TwoLetterISOLanguageName=="en";
        string hour=end.ToString("t",culture);
        string when=english?"ends at "+hour:(end.Hour%12==1?"termina a la ":"termina a las ")+hour;
        return name is null?char.ToUpper(when[0],culture)+when[1..]:name+" · "+when;
    }

    internal static string Over(ScoutTimer timer,bool english)
    {
        // How long ago goes before the name: a long name may be cut.
        string late=timer.Late<TimeSpan.FromMinutes(1)?"":english?$", {OwnWidgets.Span(timer.Late)} ago":$", hace {OwnWidgets.Span(timer.Late)}";
        return Length(timer.Total,english)+late+(timer.Name is {} name?" · "+name:"");
    }

    static string Capital(string name)=>char.ToUpper(name[0],CultureInfo.CurrentCulture)+name[1..];
}
