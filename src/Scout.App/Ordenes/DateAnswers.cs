using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Scout.Core;
namespace Scout;

/// <summary>«¿Cuántos días faltan para el 15 de enero?», «¿qué día cae Navidad?», «¿qué hora es en Tokio?». Answered without the internet,
/// with the clock and the time zones of this computer. No WPF, so it can be checked anywhere.</summary>
internal static partial class DateAnswers
{
    /// <param name="Title">The answer, which is also what gets copied.</param>
    internal sealed record Answer(string Title,string Detail);

    const RegexOptions Plain=RegexOptions.CultureInvariant;
    [GeneratedRegex(@"^(?:dime )?(?:cuant[oa]s? )?(?:dias |semanas |tiempo )?(?:me |nos )?(?:falta|faltan|quedan?) (?:para|a|hasta) (?<day>.+)$|^how (?:many days|long) (?:until|till|to|are left until|is it until|before) (?<day>.+)$|^days until (?<day>.+)$",Plain)]
    private static partial Regex Until();
    [GeneratedRegex(@"^(?:dime )?(?:cuantos dias|cuanto(?: tiempo)?) (?:han pasado|ha pasado|pasaron|hace|van|llevamos|hay) desde (?<day>.+)$|^how (?:many days|long)(?: has it been| have passed)? since (?<day>.+)$|^days since (?<day>.+)$",Plain)]
    private static partial Regex Since();
    [GeneratedRegex(@"^(?:dime )?(?:(?:que|cual) (?:dia|fecha)(?: de la semana)? es(?: hoy)?|que dia es hoy|(?:a|en) que (?:dia|fecha) estamos(?: hoy)?|a cuanto estamos(?: hoy)?|cual es la fecha(?: de hoy)?|(?:la )?fecha de hoy|what day is (?:it|today)|what(?: s| is) (?:the date(?: today)?|today s date)|today s date)$",Plain)]
    private static partial Regex Today();
    [GeneratedRegex(@"^(?:dime )?(?:en |a )?que (?:dia|fecha)(?: de la semana)? (?:es|cae|sera|fue|era|cayo) (?:en )?(?<day>.+)$|^(?:cuando (?:es|cae)|when is) (?<day>.+)$|^what day(?: of the week)? (?:is|was|does) (?<day>.+?)(?: fall)?(?: on)?$",Plain)]
    private static partial Regex Which();
    [GeneratedRegex(@"^(?:dime )?(?:(?:que|la) hora (?:es|son|tienen|sera)?(?: ahora| ahorita)?|a que hora estan|hora(?: actual)?|what time is it(?: now)?|what(?: s| is) the time|time) (?:en|de|in) (?<place>.+?)(?: (?:ahora|ahorita|now|right now))?$",Plain)]
    private static partial Regex Hour();

    /// <summary>Null when it is not a question about days or hours, or when the day or the place is not known.</summary>
    /// <param name="text">Without marks or capitals.</param>
    internal static Answer? To(string text,DateTimeOffset now,bool english)
    {
        var today=now.Date;
        var culture=CultureInfo.GetCultureInfo(english?"en-US":"es-MX");
        if(Until().Match(text) is {Success:true} until)
        {
            if(ReminderText.Day(until.Groups["day"].Value,today) is not {} day)return null;
            int left=(day-today).Days;
            return left<0?Past(day,-left):new(left switch
            {
                0=>english?"It is today":"Es hoy",1=>english?"1 day left":"Falta 1 día",
                _=>(english?$"{left:N0} days left":string.Create(culture,$"Faltan {left:N0} días"))+Weeks(left)
            },Whole(day));
        }
        if(Since().Match(text) is {Success:true} since)
        {
            if(ReminderText.Day(since.Groups["day"].Value,today,past:true) is not {} day||day>today)return null;
            return Past(day,(today-day).Days);
        }
        if(Today().IsMatch(text))return new(Whole(today),english?"Today":"Hoy");
        if(Hour().Match(text) is {Success:true} hour)return Time(hour.Groups["place"].Value,now,english,culture);
        if(Which().Match(text) is {Success:true} which&&which.Groups["day"].Value is var named)
        {
            if(ReminderText.Day(named,today,past:text.Contains(" fue ")||text.Contains(" cayo ")||text.Contains(" was ")) is not {} day)return null;
            int away=(day-today).Days;
            return new(Whole(day),away switch
            {
                0=>english?"Today":"Hoy",1=>english?"Tomorrow":"Mañana",-1=>english?"Yesterday":"Ayer",
                >0=>english?$"In {away:N0} days":string.Create(culture,$"En {away:N0} días"),_=>english?$"{-away:N0} days ago":string.Create(culture,$"Hace {-away:N0} días")
            });
        }
        return null;

        string Whole(DateTime day)
        {
            string written=day.ToString(english?"dddd, MMMM d, yyyy":"dddd d 'de' MMMM 'de' yyyy",culture);
            return char.ToUpper(written[0],culture)+written[1..];
        }
        Answer Past(DateTime day,int gone)=>new(gone switch
        {
            0=>english?"It is today":"Es hoy",1=>english?"1 day ago":"Hace 1 día",
            _=>english?$"{gone:N0} days ago":string.Create(culture,$"Hace {gone:N0} días")
        },Whole(day));
        string Weeks(int days)=>days<14||days%7!=0?"":english?$" ({days/7} weeks)":$" ({days/7} semanas)";
    }

    static Answer? Time(string place,DateTimeOffset now,bool english,CultureInfo culture)
    {
        place=Lead().Replace(place,"");
        if(Places.FirstOrDefault(one=>one.Names.Contains(place)) is not {Zone:not null} found)return null;
        TimeZoneInfo zone;
        try{zone=TimeZoneInfo.FindSystemTimeZoneById(found.Zone);}
        catch(Exception error) when(error is TimeZoneNotFoundException or InvalidTimeZoneException or System.Security.SecurityException){return null;}
        var there=TimeZoneInfo.ConvertTime(now,zone);
        var apart=there.Offset-now.Offset;
        double hours=Math.Abs(apart.TotalHours);
        string far=hours==0?english?"Same time as here":"La misma hora que aquí"
            :hours.ToString("0.##",culture)+(hours==1?english?" hour ":" hora ":english?" hours ":" horas ")+(apart>TimeSpan.Zero?english?"ahead of here":"más que aquí":english?"behind here":"menos que aquí");
        int days=(there.Date-now.Date).Days;
        string day=days>0?english?"Tomorrow · ":"Mañana · ":days<0?english?"Yesterday · ":"Ayer · ":"";
        return new(there.ToString("t",culture)+(english?" in ":" en ")+(english?found.English:found.Spanish),day+far);
    }

    [GeneratedRegex(@"^(?:la ciudad de |el |la |los |las |the )(?!(?:angeles|vegas|paz|habana)\b)",Plain)]
    private static partial Regex Lead();

    // A country with several hours has the one of its capital.
    static readonly (string Zone,string Spanish,string English,string[] Names)[] Places=
    [
        ("America/Mexico_City","Ciudad de México","Mexico City",["mexico","ciudad de mexico","cdmx","guadalajara","mexico city","puebla"]),("America/Monterrey","Monterrey","Monterrey",["monterrey"]),
        ("America/Tijuana","Tijuana","Tijuana",["tijuana","mexicali"]),("America/Cancun","Cancún","Cancún",["cancun","quintana roo"]),("America/Hermosillo","Hermosillo","Hermosillo",["hermosillo","sonora"]),
        ("America/Mazatlan","Mazatlán","Mazatlán",["mazatlan","culiacan","la paz baja california"]),("America/Chihuahua","Chihuahua","Chihuahua",["chihuahua"]),("America/Merida","Mérida","Mérida",["merida"]),
        ("America/New_York","Nueva York","New York",["nueva york","new york","miami","washington","boston","atlanta","orlando","florida","estados unidos","united states","filadelfia"]),
        ("America/Chicago","Chicago","Chicago",["chicago"]),("America/Chicago","Texas","Texas",["texas","houston","dallas","san antonio","austin"]),("America/Denver","Denver","Denver",["denver"]),("America/Phoenix","Phoenix","Phoenix",["phoenix","arizona"]),
        ("America/Los_Angeles","Los Ángeles","Los Angeles",["los angeles","california","san francisco","las vegas","seattle","san diego","angeles"]),("Pacific/Honolulu","Hawái","Hawaii",["hawai","hawaii","honolulu"]),
        ("America/Toronto","Toronto","Toronto",["toronto","montreal","ottawa","canada"]),("America/Vancouver","Vancouver","Vancouver",["vancouver"]),
        ("America/Guatemala","Guatemala","Guatemala",["guatemala"]),("America/El_Salvador","El Salvador","El Salvador",["salvador","san salvador","el salvador"]),("America/Tegucigalpa","Honduras","Honduras",["honduras","tegucigalpa"]),
        ("America/Managua","Nicaragua","Nicaragua",["nicaragua","managua"]),("America/Costa_Rica","Costa Rica","Costa Rica",["costa rica"]),("America/Panama","Panamá","Panama",["panama"]),
        ("America/Havana","Cuba","Cuba",["cuba","la habana","havana","habana"]),("America/Santo_Domingo","República Dominicana","Dominican Republic",["republica dominicana","santo domingo","dominican republic"]),("America/Puerto_Rico","Puerto Rico","Puerto Rico",["puerto rico"]),
        ("America/Bogota","Bogotá","Bogotá",["bogota","colombia","medellin","cali"]),("America/Lima","Lima","Lima",["lima","peru"]),("America/Guayaquil","Ecuador","Ecuador",["ecuador","quito","guayaquil"]),
        ("America/Caracas","Caracas","Caracas",["caracas","venezuela"]),("America/La_Paz","Bolivia","Bolivia",["bolivia","la paz"]),("America/Santiago","Santiago de Chile","Santiago",["chile","santiago","santiago de chile"]),
        ("America/Argentina/Buenos_Aires","Buenos Aires","Buenos Aires",["buenos aires","argentina"]),("America/Montevideo","Montevideo","Montevideo",["montevideo","uruguay"]),("America/Asuncion","Paraguay","Paraguay",["paraguay","asuncion"]),
        ("America/Sao_Paulo","Brasil","Brazil",["brasil","brazil","sao paulo","rio de janeiro","rio","brasilia"]),
        ("Europe/Madrid","Madrid","Madrid",["madrid","espana","barcelona","spain","sevilla","valencia"]),("Atlantic/Canary","Canarias","the Canary Islands",["canarias","islas canarias","canary islands"]),("Europe/Lisbon","Lisboa","Lisbon",["lisboa","portugal","lisbon"]),
        ("Europe/London","Londres","London",["londres","london","inglaterra","reino unido","england","uk"]),("Europe/Dublin","Irlanda","Ireland",["irlanda","dublin","ireland"]),("Europe/Paris","París","Paris",["paris","francia","france"]),
        ("Europe/Berlin","Berlín","Berlin",["berlin","alemania","germany","munich"]),("Europe/Rome","Roma","Rome",["roma","italia","rome","italy","milan"]),("Europe/Amsterdam","Ámsterdam","Amsterdam",["amsterdam","holanda","paises bajos","netherlands"]),
        ("Europe/Brussels","Bruselas","Brussels",["bruselas","belgica","brussels","belgium"]),("Europe/Zurich","Suiza","Switzerland",["suiza","zurich","ginebra","switzerland"]),("Europe/Stockholm","Suecia","Sweden",["suecia","estocolmo","sweden","stockholm"]),
        ("Europe/Warsaw","Polonia","Poland",["polonia","varsovia","poland","warsaw"]),("Europe/Athens","Atenas","Athens",["atenas","grecia","athens","greece"]),("Europe/Istanbul","Estambul","Istanbul",["estambul","turquia","istanbul","turkey"]),
        ("Europe/Moscow","Moscú","Moscow",["moscu","rusia","moscow","russia"]),("Europe/Kyiv","Ucrania","Ukraine",["ucrania","kiev","kyiv","ukraine"]),("Africa/Cairo","El Cairo","Cairo",["cairo","el cairo","egipto","egypt"]),
        ("Africa/Johannesburg","Sudáfrica","South Africa",["sudafrica","johannesburgo","south africa","ciudad del cabo"]),("Asia/Dubai","Dubái","Dubai",["dubai","emiratos arabes"]),("Asia/Jerusalem","Israel","Israel",["israel","jerusalen","jerusalem"]),
        ("Asia/Kolkata","India","India",["india","nueva delhi","mumbai","delhi"]),("Asia/Bangkok","Tailandia","Thailand",["tailandia","bangkok","thailand"]),("Asia/Singapore","Singapur","Singapore",["singapur","singapore"]),
        ("Asia/Shanghai","China","China",["china","pekin","beijing","shanghai","shanghai"]),("Asia/Hong_Kong","Hong Kong","Hong Kong",["hong kong"]),("Asia/Taipei","Taiwán","Taiwan",["taiwan","taipei"]),
        ("Asia/Tokyo","Tokio","Tokyo",["tokio","japon","tokyo","japan","osaka"]),("Asia/Seoul","Seúl","Seoul",["seul","corea","corea del sur","seoul","south korea","korea"]),("Asia/Manila","Filipinas","the Philippines",["filipinas","manila","philippines"]),
        ("Australia/Sydney","Sídney","Sydney",["sidney","sydney","australia","melbourne"]),("Pacific/Auckland","Nueva Zelanda","New Zealand",["nueva zelanda","new zealand","auckland"])
    ];
}
