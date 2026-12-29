using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Scout.Core;
namespace Scout;

/// <summary>Understands «recuérdame a las 5 llamar al doctor», «pon una alarma a las 7» and «despiértame mañana a las 6 y media».
/// Whoever asks sees the day and the hour before accepting. No WPF, so it can be checked anywhere.</summary>
internal static partial class ReminderText
{
    /// <param name="At">In the time of this computer; null when it was not said, and then it is asked.</param>
    /// <param name="What">As it was written; empty for an alarm without a name.</param>
    internal sealed record Asked(DateTime? At,string What,bool Alarm);

    const RegexOptions Loose=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
    [GeneratedRegex(@"^[\s¿¡]*(?:(?:oye|hey|ok|scout|por favor|please|puedes|podr[ií]as|quiero que|necesito que|can you)[\s,]+)*(?:(?<tell>recu[eé]rda(?:me(?:lo)?)?|recordarme|me recuerdas?|recu[eé]rdes|av[ií]same|remind me)|(?:crea|pon|ponme|poner|haz|hazme|agrega|a[ñn]ade|programa|set|create|add)(?:me)?\s+(?:un |una |an? )?(?:nuev[oa] )?(?:(?<tell>recordatorio|reminder)|(?<ring>alarma|alarm))|(?<bare>recordatorio|reminder|alarma|alarm)|(?<wake>despi[eé]rtame|wake me(?: up)?))(?![\p{L}\d])[\s,:]*(?<rest>.*?)(?:[\s,]+(?:por favor|please|gracias))?[\s.!?]*$",Loose)]
    private static partial Regex Called();

    /// <summary>Null when it is not a reminder. «Avísame en 20 minutos» is a timer, and stays one.</summary>
    internal static Asked? Parse(string text,DateTime now)
    {
        if(Called().Match(text) is not {Success:true} called||TimerText.Ordered(text) is not null)return null;
        bool bare=called.Groups["bare"].Success,wake=called.Groups["wake"].Success;
        string head=Word(bare?called.Groups["bare"].Value:called.Groups["tell"].Value);
        bool alarm=wake||called.Groups["ring"].Success||bare&&head.StartsWith("alarm",StringComparison.Ordinal);
        string[] words=called.Groups["rest"].Value.Split(' ',StringSplitOptions.RemoveEmptyEntries),plain=[..words.Select(Word)];
        var when=new Said();
        int from=0,to=words.Length;
        while(from<to&&Take(plain.AsSpan(from,to-from),when,start:true,alarm) is >0 and var taken)from+=taken;
        // At the end, only when it reaches the very end: «llamar a las 5 empresas» says no hour.
        for(int at=from;at<to;at++)
        {
            var end=when.Copy();int next=at;
            while(next<to&&Take(plain.AsSpan(next,to-next),end,start:false,alarm) is >0 and var more)next+=more;
            if(next<to||end.Same(when))continue;
            when=end;to=at;
            break;
        }
        while(from<to&&(plain[from] is "que" or "de" or "to" or "that" or "para" or "for"||plain[from]=="a"&&from+1<to&&plain[from+1].EndsWith('r')))from++;
        string what=string.Join(' ',words[from..to]).Trim(' ',',','.',':',';');
        var moment=when.On(now,alarm,wake);
        // Alone they are a name, of a song too; and «avísame cuando llegue» cannot be done.
        if(moment is null&&(bare||what.Length==0&&!alarm&&!called.Value.Contains(' ')||head is "avisame" or "remind me"||wake))return null;
        return new(moment,what.Length==0?"":char.ToUpper(what[0],CultureInfo.CurrentCulture)+what[1..],alarm);
    }

    /// <summary>«En un minuto», «a las 7» at one end of a sentence, and the rest of it. A day alone says no moment.</summary>
    /// <param name="First">It was at the beginning.</param>
    internal static (DateTime At,string Order,bool First)? Moment(string text,DateTime now)
    {
        string[] words=text.Split(' ',StringSplitOptions.RemoveEmptyEntries),plain=[..words.Select(Word)];
        var when=new Said();
        int from=0;
        while(from<words.Length&&Take(plain.AsSpan(from),when,start:true,alarm:false) is >0 and var taken)from+=taken;
        if(from>0)return from<words.Length&&(when.After is not null||when.Hour is not null)&&when.On(now,alarm:false,wake:false) is {} first?(first,string.Join(' ',words[from..]),true):null;
        for(int at=1;at<words.Length;at++)
        {
            when=new();int next=at;
            while(next<words.Length&&Take(plain.AsSpan(next),when,start:false,alarm:false) is >0 and var more)next+=more;
            if(next==words.Length)return (when.After is not null||when.Hour is not null)&&when.On(now,alarm:false,wake:false) is {} last?(last,string.Join(' ',words[..at]),false):null;
        }
        return null;
    }

    /// <summary>A text that only says when. With only a day, at the hour of <paramref name="before"/>.</summary>
    internal static DateTime? When(string text,DateTime before,DateTime now)
    {
        string[] plain=[..text.Split(' ',StringSplitOptions.RemoveEmptyEntries).Select(Word)];
        var when=new Said();
        int at=0;
        while(at<plain.Length&&Take(plain.AsSpan(at),when,start:true,alarm:false) is >0 and var taken)at+=taken;
        if(at==0||at<plain.Length)return null;
        return when.After is null&&when.Hour is null&&when.Part.Length==0?when.Day?.Invoke(now.Date)+before.TimeOfDay:when.On(now,alarm:false,wake:false);
    }

    /// <summary>The day that a text names, whole: «15 de enero», «viernes», «mañana», «Navidad».</summary>
    /// <param name="past">The last time it came instead of the next one.</param>
    internal static DateTime? Day(string text,DateTime today,bool past=false)
    {
        string[] plain=[..text.Split(' ',StringSplitOptions.RemoveEmptyEntries).Select(Word)];
        if(Feasts.TryGetValue(string.Join(' ',plain),out var feast))return Near(feast.Month,feast.Day,null,today,past);
        var when=new Said{Past=past};
        return plain.Length>0&&Dated(plain,when,today:today)==plain.Length&&when.Day is {} day?day(today):null;
    }

    static readonly Dictionary<string,(int Month,int Day)> Feasts=new(StringComparer.Ordinal)
    {
        ["navidad"]=(12,25),["christmas"]=(12,25),["nochebuena"]=(12,24),["christmas eve"]=(12,24),["ano nuevo"]=(1,1),["new year"]=(1,1),["new years"]=(1,1),["fin de ano"]=(12,31),["nochevieja"]=(12,31),
        ["dia de reyes"]=(1,6),["reyes"]=(1,6),["san valentin"]=(2,14),["dia del amor"]=(2,14),["valentines day"]=(2,14),["dia de muertos"]=(11,2),["halloween"]=(10,31)
    };

    // --- When

    sealed class Said
    {
        internal Func<DateTime,DateTime>? Day;
        internal TimeSpan? After;
        internal int? Hour;
        internal int Minute;
        internal string Part="";
        internal bool Past,Written;
        internal Said Copy()=>(Said)MemberwiseClone();
        internal bool Same(Said other)=>Day==other.Day&&After==other.After&&Hour==other.Hour&&Part==other.Part;

        internal DateTime? On(DateTime now,bool alarm,bool wake)
        {
            if(After is {} span)return now+span;
            var day=Day?.Invoke(now.Date);
            if(Hour is not {} hour)
            {
                int usual=Part switch{"morning" or "dawn"=>9,"afternoon"=>16,"night"=>20,_=>-1};
                if(usual<0)return day is {} whole&&whole>now.Date&&!alarm?whole.AddHours(9):null;
                var then=(day??now.Date).AddHours(usual);
                return then>now?then:day is null?then.AddDays(1):null;
            }
            bool sure=Written||hour is 0 or >12||Part.Length>0;
            int late=0;
            if(Part is "afternoon"&&hour<12)hour+=12;
            else if(Part is "night"){if(hour==12){hour=0;late=1;}else if(hour is >=5 and <12)hour+=12;else if(hour<5)late=1;}
            else if(Part is "dawn"&&hour==12)hour=0;
            if(hour==24){hour=0;late=1;}
            // The minute that is running still counts: «a las 8:23» finishes being said at 8:23.
            DateTime At(DateTime on,int h)=>on.Date.AddHours(h).AddMinutes(Minute) is var that&&Minute>0&&that<=now&&now-that<TimeSpan.FromMinutes(1)?now.AddSeconds(1):that;
            if(sure)
            {
                var exact=At((day??now.Date).AddDays(late),hour);
                return exact>now?exact:day is null?exact.AddDays(1):null;
            }
            // «A las 5» is the afternoon for almost anything, unless it is to wake up.
            int likely=alarm?hour is >=4 and <=12?hour:hour+12:hour is >=7 and <=12?hour:hour+12;
            if(day is {} on2&&on2>now.Date)return At(on2,likely);
            foreach(int h in wake?[likely]:new[]{hour,hour%12+12}.Where(h=>alarm||h>=7).Order().ToArray())
                if(At(now,h)>now)return At(now,h);
            return day is null?At(now.Date.AddDays(1),likely):null;
        }
    }

    static readonly string[] Weekdays=["domingo","lunes","martes","miercoles","jueves","viernes","sabado"],WeekdaysEnglish=["sunday","monday","tuesday","wednesday","thursday","friday","saturday"],
        Months=["enero","febrero","marzo","abril","mayo","junio","julio","agosto","septiembre","octubre","noviembre","diciembre"],
        MonthsEnglish=["january","february","march","april","may","june","july","august","september","october","november","december"];

    /// <summary>How many words say when, from the first one; 0 when they say something else.</summary>
    static int Take(ReadOnlySpan<string> words,Said when,bool start,bool alarm)
    {
        if(when.After is not null)return 0;
        int lead=words[0] is "para" or "for"&&(start||alarm)?1:0;
        if(lead==words.Length)return 0;
        var rest=words[lead..];
        int taken=Span(rest,when);
        if(taken==0&&when.Hour is null)taken=Clock(rest,when);
        if(taken==0&&when.Part.Length==0)taken=PartOfDay(rest,when);
        if(taken==0&&when.Day is null)taken=Dated(rest,when);
        return taken==0?0:taken+lead;
    }

    /// <summary>«En 20 minutos», «dentro de una hora y media», «en 3 días».</summary>
    static int Span(ReadOnlySpan<string> words,Said when)
    {
        int at=words[0] is "en" or "in"?1:words.Length>1&&words[0]=="dentro"&&words[1]=="de"?2:0;
        if(at==0||at>=words.Length||when.Hour is not null||when.Day is not null)return 0;
        decimal value;int taken;
        if(words[at] is "media" or "half"){value=0.5m;taken=words[at]=="half"&&at+1<words.Length&&words[at+1]=="an"?2:1;}
        else if(words[at] is "a" or "an"){value=1;taken=1;}
        else (value,taken)=SpokenSum.Number(words[at..]);
        if(taken==0||value<=0||at+taken>=words.Length)return 0;
        string unit=words[at+taken];at+=taken+1;
        bool half=at+1<words.Length&&words[at]=="y"&&words[at+1]=="media";
        if(unit is "dia" or "dias" or "day" or "days" or "semana" or "semanas" or "week" or "weeks")
        {
            if(value!=(int)value||value>366)return 0;
            int days=(int)value*(unit is ['s' or 'w',..]?7:1);
            when.Day=today=>today.AddDays(days);
            return at;
        }
        double minutes=unit switch{"minuto" or "minutos" or "min" or "mins" or "minute" or "minutes"=>1,"hora" or "horas" or "hour" or "hours" or "h"=>60,_=>0};
        if(minutes==0||value>10000)return 0;
        when.After=TimeSpan.FromMinutes(minutes*((double)value+(half?0.5:0)));
        return half?at+2:at;
    }

    /// <summary>«A las 5 y media de la tarde», «a la una», «17:30», «7 am», «al mediodía», «a cuarto para las 8».</summary>
    static int Clock(ReadOnlySpan<string> words,Said when)
    {
        int at=0;
        bool named=false,prep=words[0] is "a" or "al" or "at" or "tipo" or "como";
        if(prep)at++;
        if(at<words.Length&&words[at] is "mediodia" or "noon"){when.Hour=12;when.Written=true;return at+1;}
        if(at+1<words.Length&&words[at]=="medio"&&words[at+1]=="dia"){when.Hour=12;when.Written=true;return at+2;}
        if(at<words.Length&&words[at] is "medianoche" or "midnight"){when.Hour=24;when.Written=true;return at+1;}
        if(at+1<words.Length&&words[at]=="media"&&words[at+1]=="noche"){when.Hour=24;when.Written=true;return at+2;}
        int before=0;
        // «Cuarto para las 8», «10 para las 5»
        int quarter=at<words.Length&&words[at] is "un" or "al"?at+1:at;
        if(quarter+3<words.Length||quarter+2<words.Length)
        {
            var (less,much)=words[quarter]=="cuarto"?(15m,1):SpokenSum.Number(words[quarter..]);
            if(much>0&&less is >0 and <60&&quarter+much+2<words.Length&&words[quarter+much]=="para"&&words[quarter+much+1] is "las" or "la"){before=(int)less;at=quarter+much+1;}
        }
        if(at<words.Length&&words[at] is "las" or "la"){named=true;at++;}
        if(at>=words.Length)return 0;
        int hour,minute=0;bool written=false,suffix=false;
        if(Digits().Match(words[at]) is {Success:true} digits)
        {
            hour=int.Parse(digits.Groups["h"].ValueSpan,CultureInfo.InvariantCulture);
            if(digits.Groups["m"].Success){minute=int.Parse(digits.Groups["m"].ValueSpan,CultureInfo.InvariantCulture);named=true;written=digits.Groups["h"].Value.StartsWith('0');}
            suffix=Half(digits.Groups["s"].Value,when);
            at++;
        }
        else
        {
            var (value,taken)=SpokenSum.Number(words[at..]);
            if(taken!=1||value!=(int)value)return 0;
            hour=(int)value;at++;
        }
        if(hour>24||minute>59)return 0;
        if(minute==0&&at+1<words.Length&&words[at] is "y" or "menos")
        {
            var (more,taken)=words[at+1] is "media"?(30m,1):words[at+1]=="cuarto"?(15m,1):SpokenSum.Number(words[(at+1)..]);
            if(taken>0&&more is >0 and <60&&more==(int)more){if(words[at]=="menos")before+=(int)more;else minute=(int)more;at+=1+taken;}
        }
        else if(minute==0&&named&&at<words.Length&&Minutes(words[at..]) is {Words:>0} loose){minute=loose.Value;at+=loose.Words;}
        if(at<words.Length&&words[at] is "horas" or "hrs" or "hora" or "o'clock" or "oclock"){at++;}
        if(at+1<words.Length&&words[at]=="en"&&words[at+1]=="punto")at+=2;
        if(at<words.Length&&Half(words[at],when)){suffix=true;at++;}
        else if(at+1<words.Length&&Half(words[at]+words[at+1],when)){suffix=true;at+=2;}
        if(!named&&!suffix&&words[0]!="at")return 0;
        if(before>0){minute-=before;if(minute<0){minute+=60;hour=hour==1?12:hour-1;}}
        when.Hour=hour;when.Minute=minute;when.Written=written;
        if(at<words.Length&&when.Part.Length==0)at+=PartOfDay(words[at..],when);
        return at;
    }

    /// <summary>«Las ocho veintitrés», «las ocho cero cinco»: minutes when nothing follows, or what follows cannot be what is being counted.
    /// «A las 8 20 correos» are twenty of them.</summary>
    static (int Value,int Words) Minutes(ReadOnlySpan<string> words)
    {
        int zero=words[0] is "cero" or "oh"&&words.Length>1?1:0;
        var (value,taken)=SpokenSum.Number(words[zero..]);
        if(taken==0||value!=(int)value||value is <0 or >59)return default;
        // A lone digit is not said like that: «ocho cero cinco», «8 05».
        if(zero>0?value is 0 or >9:value<10&&words[0] is not ['0',_])return default;
        taken+=zero;
        if(taken<words.Length&&words[taken] is "minutos" or "minutes")taken++;
        if(taken==words.Length)return ((int)value,taken);
        string next=words[taken];
        return next is "ir" or "de" or "del" or "que" or "para" or "to" or "en" or "por" or "am" or "pm" or "a.m" or "p.m" or "a" or "p" or "hoy" or "manana" or "today" or "tomorrow" or "el" or "la" or "horas" or "hrs"
            ||Doing().IsMatch(next)?((int)value,taken):default;
    }
    [GeneratedRegex(@"^\p{L}+[aei]r(?:me|te|se|nos|l[aeo]s?|mel[ao]s?)?$",Loose)]
    private static partial Regex Doing();

    static bool Half(string word,Said when)
    {
        switch(word.Replace(".",""))
        {
            case "am":when.Part="dawn";return true;
            case "pm":when.Part="afternoon";return true;
            default:return false;
        }
    }

    /// <summary>«De la tarde», «en la noche», «esta noche», «tonight».</summary>
    static int PartOfDay(ReadOnlySpan<string> words,Said when)
    {
        int at=0;
        if(words[0]=="tonight"){when.Part="night";when.Day??=today=>today;return 1;}
        if(words.Length>1&&words[0] is "esta" or "this"&&words[1] is not ("semana" or "week"))
        {
            if(Named(words[1]) is not {Length:>0} part)return 0;
            when.Part=part;when.Day??=today=>today;
            return 2;
        }
        if(words.Length>1&&words[0]=="at"&&words[1]=="night"){when.Part="night";return 2;}
        if(words.Length>2&&words[0] is "de" or "en" or "por" or "in"&&words[1] is "la" or "the")at=2;
        if(at==0||Named(words[at]) is not {Length:>0} named)return 0;
        when.Part=named;
        return at+1;

        static string Named(string word)=>word switch{"manana" or "morning"=>"morning","madrugada"=>"dawn","tarde" or "afternoon"=>"afternoon","noche" or "evening" or "night"=>"night",_=>""};
    }

    /// <summary>«Mañana», «el viernes», «el 15 de enero», «January 15».</summary>
    static int Dated(ReadOnlySpan<string> words,Said when,DateTime? today=null)
    {
        bool past=when.Past;
        int at=0;
        if(words.Length>1&&words[0]=="pasado"&&words[1]=="manana"){when.Day=day=>day.AddDays(2);return 2;}
        switch(words[0])
        {
            case "hoy" or "today":when.Day=day=>day;return 1;
            case "manana" or "tomorrow":when.Day=day=>day.AddDays(1);return 1;
            case "ayer" or "yesterday" when past:when.Day=day=>day.AddDays(-1);return 1;
        }
        bool article=words[0] is "el" or "on" or "this" or "next" or "the" or "este" or "proximo";
        if(article)at++;
        if(at<words.Length&&words[at] is "proximo" or "dia" or "the" or "pasado")at++;
        if(at>=words.Length)return 0;
        int weekday=Math.Max(Array.IndexOf(Weekdays,words[at]),Array.IndexOf(WeekdaysEnglish,words[at]));
        if(weekday>=0)
        {
            at++;
            // «El viernes 15 de enero»: the number decides.
            if(at+2<words.Length&&int.TryParse(words[at],out _)&&words[at+1]=="de"&&Month(words[at+2])>0)return at+Dated(words[at..],when);
            if(at+1<words.Length&&words[at]=="que"&&words[at+1]=="viene")at+=2;else if(at<words.Length&&words[at] is "siguiente" or "proximo" or "pasado")at++;
            when.Day=day=>day.AddDays(past?-(((int)day.DayOfWeek-weekday+6)%7+1):(weekday-(int)day.DayOfWeek+6)%7+1);
            return at;
        }
        // «January 15»
        if(Month(words[at]) is >0 and var english&&at+1<words.Length&&Ordinal().Match(words[at+1]) is {Success:true} nth)
            return Set(english,int.Parse(nth.Groups["n"].ValueSpan,CultureInfo.InvariantCulture),at+2,words,when);
        int number;
        if(Ordinal().Match(words[at]) is {Success:true} figure){number=int.Parse(figure.Groups["n"].ValueSpan,CultureInfo.InvariantCulture);at++;}
        else if(words[at] is "primero"){number=1;at++;}
        else{var (value,taken)=SpokenSum.Number(words[at..]);if(taken==0||value!=(int)value)return 0;number=(int)value;at+=taken;}
        if(number is <1 or >31)return 0;
        if(at+1<words.Length&&words[at] is "de" or "of"&&Month(words[at+1]) is >0 and var month)return Set(month,number,at+2,words,when);
        // Only the number is a day when it is called one.
        if(!article||at<words.Length&&words[at] is "de" or "por")return 0;
        when.Day=day=>
        {
            for(int ahead=0;ahead<12;ahead++)
            {
                var first=new DateTime(day.Year,day.Month,1).AddMonths(past?-ahead:ahead);
                if(number<=DateTime.DaysInMonth(first.Year,first.Month)&&first.AddDays(number-1) is var one&&(past?one<day:one>=day))return one;
            }
            return day;
        };
        return at;
    }

    static int Set(int month,int number,int at,ReadOnlySpan<string> words,Said when)
    {
        if(number<1||number>DateTime.DaysInMonth(2028,month))return 0;
        int? year=null;
        int next=at<words.Length&&words[at] is "de" or "del"?at+1:at;
        if(next<words.Length&&words[next].Length==4&&int.TryParse(words[next],NumberStyles.None,CultureInfo.InvariantCulture,out int said)&&said is >1900 and <2200){year=said;at=next+1;}
        bool past=when.Past;
        when.Day=day=>Near(month,number,year,day,past);
        return at;
    }

    static DateTime Near(int month,int number,int? year,DateTime today,bool past)
    {
        DateTime On(int y)=>new(y,month,Math.Min(number,DateTime.DaysInMonth(y,month)));
        if(year is {} said)return On(said);
        var one=On(today.Year);
        return past?one<today?one:On(today.Year-1):one>=today.Date?one:On(today.Year+1);
    }

    static int Month(string word)=>word=="setiembre"?9:Math.Max(Array.IndexOf(Months,word),Array.IndexOf(MonthsEnglish,word))+1;
    [GeneratedRegex(@"^(?<n>\d{1,2})(?:st|nd|rd|th|º|°)?$",Loose)]
    private static partial Regex Ordinal();
    [GeneratedRegex(@"^(?<h>\d{1,2})(?:[:.](?<m>\d{2}))?(?<s>[ap]\.?m\.?|h|hrs?)?$",Loose)]
    private static partial Regex Digits();
    static string Word(string word)=>Ranking.Normalize(word.Trim(' ',',','.',';','!','?','¡','¿','"','«','»','“','”',':'));
}
