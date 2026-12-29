using System;
using System.Globalization;
using System.IO;
using Scout.Core;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace Scout;

/// <summary>Understands a time typed in the bar: «25 min», «1 h 30», «90 s», «25 min estudio», «temporizador de 10».</summary>
internal static partial class TimerText
{
    /// <summary>Command of the row that offers to start one.</summary>
    internal const string Command="scout.timer";

    [GeneratedRegex(@"^\s*(?:(?<h>\d{1,2})\s*(?<u>h(?:oras?|ours?|rs?)?)(?!\p{L})\s*(?:(?:y|and)\s+(?=\d|media\b))?(?:(?<half>media)\b)?\s*)?(?:(?<m>\d{1,3})\s*(?:(?<u>m(?:in(?:ut(?:o|e)?s?)?)?)(?!\p{L})|(?(h)(?=\s*$|\s+(?!seg|sec)\p{L}{3})|(?!))))?\s*(?:(?<s>\d{1,3})\s*(?<u>s(?:eg(?:undos?)?|ec(?:onds?)?)?)\b)?\s*(?:(?:de|para|for|que)\s+)?(?<n>\p{L}.*)?$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)]
    private static partial Regex Shape();

    [GeneratedRegex(@"^[\s¿¡]*(?:(?:(?:pon(?:me|er)?|inici(?:a|ar)|empi?ez(?:a|ar)|set|start)\s+)?(?:(?:un|el|a|the)\s+)?(?:temporizador|timer)|(?<tell>av[ií]same|remind\s+me))\b\s*:?\s*(?:(?:de|a|en|dentro\s+de|of|for|in)(?:\s+|$))?(?<rest>.*)$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)]
    private static partial Regex Called();
    [GeneratedRegex(@"^\d{1,3}$",RegexOptions.CultureInvariant)]
    private static partial Regex Number();

    /// <summary>It asks for a timer without saying how long.</summary>
    internal static bool Asks(string text)=>Called().Match(OrderText.Plain(text)) is {Success:true} called&&Said(called).Length==0&&!called.Groups["tell"].Success;

    /// <summary>The time and the name when it is called a timer, as in an order by voice; «25 min» alone is not one.</summary>
    internal static (TimeSpan Time,string? Name)? Ordered(string text)=>OrderText.Plain(text) is var plain&&Called().IsMatch(plain)?Parse(plain):null;

    // By voice the numbers may come as words, and a sentence ends with a full stop.
    static readonly (string Word,string Number)[] Words=
    [
        ("tres cuartos de hora","45 min"),("un cuarto de hora","15 min"),("cuarto de hora","15 min"),("media hora","30 min"),("hora y media","1 h 30 min"),("half an hour","30 min"),("an hour","1 h"),
        ("cuarenta y cinco","45"),("treinta y cinco","35"),("cincuenta y cinco","55"),("forty five","45"),("forty-five","45"),("twenty five","25"),("twenty-five","25"),
        ("cincuenta","50"),("cuarenta","40"),("treinta","30"),("veinticinco","25"),("veinte","20"),("quince","15"),("doce","12"),("once","11"),("diez","10"),("nueve","9"),("ocho","8"),("siete","7"),("seis","6"),("cinco","5"),("cuatro","4"),("tres","3"),("dos","2"),("una","1"),("un","1"),
        ("fifty","50"),("forty","40"),("thirty","30"),("twenty","20"),("fifteen","15"),("twelve","12"),("eleven","11"),("ten","10"),("nine","9"),("eight","8"),("seven","7"),("six","6"),("five","5"),("four","4"),("three","3"),("two","2"),("one","1")
    ];
    static string Said(Match called)=>called.Groups["rest"].Value.Trim().TrimEnd('.','!','?',',').Trim();
    /// <summary>Only the numbers at the start: the rest may be its name.</summary>
    static string Digits(string said)
    {
        // «una hora y media» is said with the hour first.
        if(said.StartsWith("una hora y media",StringComparison.OrdinalIgnoreCase))return "1 h 30 min"+said["una hora y media".Length..];
        foreach(var (word,number) in Words)
            if(said.StartsWith(word,StringComparison.OrdinalIgnoreCase)&&(said.Length==word.Length||said[word.Length]==' '))return number+said[word.Length..];
        return said;
    }

    /// <summary>Null when it does not look like a timer. A number alone, like «25», is not one either, unless it is called a
    /// timer: then it is minutes.</summary>
    internal static (TimeSpan Time,string? Name)? Parse(string text)
    {
        if(Called().Match(text) is {Success:true} called)
        {
            text=Digits(Said(called));
            if(Number().IsMatch(text))text+=" min";
        }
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
    /// <summary>When it ends, the computer turns off. It is not kept: closing Scout calls it off.</summary>
    internal bool TurnsOff{get;private set;}
    internal TimeSpan Left=>!Active?TimeSpan.Zero:Paused?held:ends>utcNow()?ends-utcNow():TimeSpan.Zero;
    internal bool Due=>Active&&!Paused&&Left==TimeSpan.Zero;
    /// <summary>How long ago it ended; more than a moment when the computer was asleep.</summary>
    internal TimeSpan Late=>Due?utcNow()-ends:TimeSpan.Zero;

    /// <summary>It started, stopped or changed its end; the seconds going by do not count.</summary>
    internal event Action? Changed;

    internal void Start(TimeSpan time,string? name,bool turnsOff=false){TurnsOff=turnsOff;Total=time;Name=name;Active=true;Paused=false;ends=utcNow()+time;Changed?.Invoke();}
    internal void Restart(){if(Active)Start(Total,Name,TurnsOff);}
    internal void Pause(){if(!Active||Paused||Due)return;held=Left;Paused=true;Changed?.Invoke();}
    internal void Resume(){if(!Active||!Paused)return;Paused=false;ends=utcNow()+held;Changed?.Invoke();}
    internal void Clear(){Active=Paused=TurnsOff=false;Total=held=TimeSpan.Zero;Name=null;Changed?.Invoke();}

    /// <summary>What has to stay on disk for the countdown to go on when Scout opens again.</summary>
    internal sealed record Kept(DateTime Ends,TimeSpan Total,TimeSpan? Held,string? Name);
    internal Kept? Keep()=>Active&&!TurnsOff?new(ends,Total,Paused?held:null,Name):null;

    /// <summary>Takes it up where it was. One that ended more than a day ago no longer matters to anyone.</summary>
    internal bool Restore(Kept? kept)
    {
        if(Active||kept is null||kept.Total<=TimeSpan.Zero||kept.Total>TimeSpan.FromHours(24))return false;
        if(kept.Held is {} left?left<=TimeSpan.Zero||left>kept.Total:kept.Ends-utcNow()>kept.Total||utcNow()-kept.Ends>TimeSpan.FromDays(1))return false;
        Total=kept.Total;Name=kept.Name;ends=DateTime.SpecifyKind(kept.Ends,DateTimeKind.Utc);
        Paused=kept.Held is not null;held=kept.Held??TimeSpan.Zero;Active=true;
        return true;
    }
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

/// <summary>The countdown on disk, so closing Scout or restarting Windows does not lose it.</summary>
internal static class TimerFile
{
    internal static ScoutTimer.Kept? Read(string file)
    {
        try{return File.Exists(file)?JsonSerializer.Deserialize<ScoutTimer.Kept>(File.ReadAllText(file)):null;}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException){return null;}
    }

    internal static void Write(string file,ScoutTimer.Kept? kept)
    {
        try
        {
            if(kept is null){File.Delete(file);return;}
            File.WriteAllText(file+".new",JsonSerializer.Serialize(kept));
            File.Move(file+".new",file,overwrite:true);
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){}
    }
}
