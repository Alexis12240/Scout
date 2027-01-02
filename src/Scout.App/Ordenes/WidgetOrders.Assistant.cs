using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Scout.Core;
namespace Scout;

/// <summary>What is asked of an assistant: reminders and alarms, something to look for on the internet, days and hours, and notes.</summary>
internal static partial class WidgetOrders
{
    /// <summary>A note or a reminder is longer than the other orders.</summary>
    internal const int LongestNote=300;
    const string Cancels="cancela(?:r)?|quita(?:r)?|borra(?:r)?|elimina(?:r)?|apaga(?:r)?|desactiva(?:r)?|cancel|remove|delete|turn off",
        Politely=@"^[\s¿¡]*(?:(?:oye|hey|ok|scout|por favor|please|puedes|podr[ií]as|quiero que|quiero|can you)[\s,¿¡]+)*",Thanks=@"(?:[\s,]+(?:por favor|porfa|please|gracias))?[\s.!?]*$";
    const RegexOptions Written=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;

    static readonly Regex TheirReminders=new(@"^(?:(?:abre|abrir|ver|muestra(?:me)?|mostrar|ensena(?:me)?|cuales son|open|show(?: me)?) )?(?:(?:mis|my) (?:recordatorios|alarmas|reminders|alarms)|(?:que|cuales) (?:recordatorios|alarmas) (?:tengo|hay)(?: puestas| pendientes| puestos)?|(?:los|las) (?:recordatorios|alarmas)|(?:a que hora|cuando) (?:es|suena|tengo) (?:mi|la|el) (?:proxim[oa] )?(?:recordatorio|alarma))$",Plain),
        LessReminders=new($@"^(?:{Cancels}) (?:(?:el|la|los|las|mi|mis|todos los|todas las|todos mis|todas mis|the|my|all my) )?(?:(?:proxim[oa]|next) )?(?<what>recordatorio|recordatorios|alarma|alarmas|reminder|reminders|alarm|alarms)(?: (?:de|para|a|que dice|at|for|to|about) (?<which>.+))?$",Plain),
        LessPlans=new($@"^(?:{Cancels}) (?:(?:todo )?lo (?:programado|pendiente|que (?:programe|deje programado|te pedi para (?:luego|despues|mas tarde)))|(?:la orden|las ordenes|mis ordenes) programadas?|(?:the )?scheduled orders?|what i scheduled)$",Plain),
        TheirNotes=new(@"^(?:(?:abre|abrir|ver|muestra(?:me)?|mostrar|ensena(?:me)?|lee(?:me)?|open|show(?: me)?|read) )?(?:mis|my) (?:notas|notes|apuntes)$|^que (?:tengo apuntado|tengo anotado|apunte|anote)$",Plain),
        LessNotes=new(@"^(?:borra(?:r)?|elimina(?:r)?|quita(?:r)?|vacia(?:r)?|delete|clear|remove) (?:todas )?(?:mis|las|my|all my) (?:notas|notes|apuntes)$",Plain);

    [GeneratedRegex(Politely+@"(?:(?:ap[uú]nta(?:me|lo|r)?|a punta|an[oó]ta(?:me|lo|r)?|toma(?:r)? nota|(?:escribe|escribir|crea|crear|haz|hacer|agrega|a[ñn]ade|guarda|pon) una nota|take a note|make a note|write down|jot down)(?:\s*:\s*|\s+(?:a\s+(?=\p{L}+[aeiéí]r(?:l[aeo]s?)?\b)|de\s+que\s+|de\s+|que\s+(?:diga\s+)?|of\s+|that\s+)?)|(?:nota|note)\s*:\s*)(?<note>\S.*?)"+Thanks,Written)]
    private static partial Regex Noting();
    [GeneratedRegex(Politely+@"(?:(?:b[uú]sca(?:me|r)?|encuentra(?:me)?|search(?: for)?|look for|look up|find)\s+(?:(?:en|on)\s+(?<where>you ?tube|google|internet|la web|the web)[\s,:]+(?:for\s+)?(?<what>\S.*?)|(?<what>\S.*?)\s+(?:en|on)\s+(?:the\s+|la\s+)?(?<where>you ?tube|google|internet|web))|googlea(?:me|r)?\s+(?<what>\S.*?)|(?:pon(?:me|er)?|ver|quiero ver|ens[eé][ñn]ame|mu[eé]strame|play|watch|reproduce)\s+(?<what>\S.*?)\s+(?:en|on)\s+(?<where>you ?tube))"+Thanks,Written)]
    private static partial Regex Online();
    [GeneratedRegex(@"[\s,]+a(?: las?)?[\s.?]*$",Written)]
    private static partial Regex Unfinished();

    internal static bool IsAssistant(WidgetOrder order)=>order>=WidgetOrder.Remind;

    /// <summary>How the dictation hears how these begin. Each one counts only because of what follows.</summary>
    static readonly (Regex Heard,string Meant)[] Begins=
    [
        (new(@"^(?:con|como|pongo|pone|por)\s+(?=una?\s+alarma\s+(?:a|al|para|mañana|en)\b)",Written),"pon "),
        (new(@"^(?:(?:a\s*)?punta|punto|junta)\s+(?:a\s+)?(?=\p{L}+[aeiéí]r(?:l[aeo]s?)?\b)",Written),"apunta "),
        (new(@"^(?:se\s+)?nota\s+que\s+",Written),"anota que "),
        (new(@"^(?:recuerdan|recuerda\s+me|recuerdo\s+tambi[eé]n|procu[eé]rame)\s+(?=(?:a\s+las?|al|en|el|ma[ñn]ana|pasado|hoy|esta|dentro|que)\b)",Written),"recuérdame "),
        (new(@"^despierta\s+m[ei]\s+",Written),"despiértame "),(new(@"^(?:dis|y)\s+(?=notas[.\s]*$)",Written),"mis "),(new(@"^([¿\s]*qu[eé])\s+[dg]ora\s+(?=es\s+en\b)",Written),"$1 hora ")
    ];

    static Asked? ParseAssistant(string text,DateTime now)
    {
        if(text.Length>LongestNote)return null;
        foreach(var (heard,meant) in Begins)text=heard.Replace(text,meant,1);
        string said=Spoken(text);
        if(TheirReminders.IsMatch(said))return new(WidgetOrder.Reminders);
        if(LessReminders.Match(said) is {Success:true} less)
            return new(WidgetOrder.RemindCancel,Value:(less.Groups["what"].Value.StartsWith("alarm",StringComparison.Ordinal)?"alarm":"reminder")+(less.Groups["what"].Value.EndsWith('s')?"s":"")+(less.Groups["which"].Success?"|"+less.Groups["which"].Value:""));
        if(LessPlans.IsMatch(said))return new(WidgetOrder.RemindCancel,Value:AssistantList.Plans);
        if(TheirNotes.IsMatch(said))return new(WidgetOrder.Notes);
        if(LessNotes.IsMatch(said))return new(WidgetOrder.NotesClear);
        if(ReminderText.Parse(text,now) is {} remind)
            return remind.At is {} at?new(WidgetOrder.Remind,Value:string.Create(CultureInfo.InvariantCulture,$"{TimeZoneInfo.ConvertTimeToUtc(Real(at)).Ticks}|{(remind.Alarm?'a':'r')}{remind.Again?.Write()}|{remind.What}"))
                :new(WidgetOrder.RemindWhen,Value:Unfinished().Replace(text,"").Trim());
        if(Noting().Match(text) is {Success:true} note&&note.Groups["note"].Value.Any(char.IsLetterOrDigit))return new(WidgetOrder.Note,Value:Capital(note.Groups["note"].Value));
        // «YouTube Music» is of the songs.
        if(Online().Match(text) is {Success:true} online)
            return new(WidgetOrder.Web,Value:(online.Groups["where"].Value.StartsWith("you",StringComparison.OrdinalIgnoreCase)?"youtube|":"google|")+online.Groups["what"].Value);
        return DateAnswers.To(said,now,english:false) is null?null:new(WidgetOrder.Answer,Value:said);
    }

    /// <summary>The hour that the clock skips once a year does not exist; it is the one after.</summary>
    static DateTime Real(DateTime local)
    {
        local=DateTime.SpecifyKind(local,DateTimeKind.Unspecified);
        return TimeZoneInfo.Local.IsInvalidTime(local)?local.AddHours(1):local;
    }

    static string Capital(string text)=>char.ToUpper(text[0],CultureInfo.CurrentCulture)+text[1..];

    /// <summary>The reminder that the row offered, with its moment already fixed.</summary>
    internal static Reminder? Reminds(Asked asked)
        =>asked is {Order:WidgetOrder.Remind,Value:{} value}&&value.Split('|',3) is [var ticks,var kind,var what]&&long.TryParse(ticks,NumberStyles.None,CultureInfo.InvariantCulture,out long at)?new(new DateTime(at,DateTimeKind.Utc),what,kind.StartsWith('a'),Again:Repeat.Read(kind[1..])):null;

    internal static (string Name,string Address,string What) Online(Asked asked)
    {
        string[] parts=asked.Value!.Split('|',2);
        return parts[0]=="youtube"?("YouTube","https://www.youtube.com/results?search_query="+Uri.EscapeDataString(parts[1]),parts[1]):("Google",Queries.Google(parts[1]),parts[1]);
    }
}
