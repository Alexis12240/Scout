using System;
using System.Linq;
using System.Text.RegularExpressions;
namespace Scout;

/// <summary>Where a window goes, said in any of the ways it is said: «ponlo a la derecha», «Chrome del lado derecho», «pon a la izquierda Word»,
/// «quiero que lo pongas en la mitad derecha». Without a name it is the window that was in front.</summary>
internal static partial class WidgetOrders
{
    const string Lead=@"^(?:(?:ahora|mejor|y|pues|entonces|luego|bueno|a ver|tambien|(?:me )?(?:puedes|podrias|quieres)|(?:quiero|quisiera|necesito|me gustaria|te pido)(?: que)?|que|me|no mejor|no(?= (?:pon|mueve|manda|pasa)l[oa]\b)) )+(?=\w)",
        // «Lo pongas a la derecha», «lo puedes mover»: it is said before the verb.
        Before=@"^(?:(?:me|te|se) )?l[oa]s? (?:(?:puedes|podrias|quiero|vas a) )?(?<verb>"+Moving+")(?= )",
        Moving=@"(?:pon(?:er|gas?|es)?|mand(?:a|ar|as|es?)|muev(?:e|es|as?)|mover|pas(?:a|ar|as|es?)|llev(?:a|ar|as|es?)|acomod(?:a|ar|as|es?)|coloc(?:a|ar|as)|coloques?|dej(?:a|ar|as|es?)|peg(?:a|ar|as)|pegues?|acopl(?:a|ar|as|es?)|ajust(?:a|ar|as|es?)|arrastr(?:a|ar|as|es?)|recorr(?:e|er|es|as?)|put|move|snap|send)",
        // These say it only with «lo» or with a name behind.
        Also=@"(?:abr(?:e|ir|es|as?)|inici(?:a|ar|as|es?)|ejecut(?:a|ar|as|es?)|lanz(?:a|ar|as)|lances?|tra(?:e|er|es|igas?)|muestra|mostrar|muestres?|ensen(?:a|ar|es?)|launch|start|run|show|bring|haz|hacer|hagas|cambi(?:a|ar|as|es?)|open)",
        Way=@"(?:a|al|en|hacia|para|to|on)(?: (?:el|la|mi|the))?",Part=@"(?:mitad|lado|parte|costado|orilla|mano|half|side)(?: (?:de|a|hacia|of))?(?: (?:la|el|the))?",
        Left=@"(?:(?:[ie][zsc]|y|is) ?quierd(?:[ao]s?|ita)|left)",Right=@"(?:derr?ech(?:[aoe]s?|ita)|right)",
        // As the dictation writes them; only after «a la», because «de hecho» is another thing.
        RightHeard=@"(?:derr?ech(?:[aoe]s?|ita)|de ?[hr]?ech[ao]|right)",
        Rest=@"(?: (?:half|side|(?:de|en) (?:la|mi|toda la) pantalla|del? (?:mi )?(?:monitor|escritorio)|of the screen))?",
        Here=@"(?:(?:aqui|ahi|alla|mas|todo|toda|pegad[oa]) )?",
        OnLeft=Here+"(?:"+Way+" (?:"+Part+" )?|del? (?:la )?"+Part+" )"+Left+Rest,OnRight=Here+"(?:"+Way+" (?:"+Part+" )?|del? (?:la )?"+Part+" )"+RightHeard+Rest,
        // «Pon Chrome derecha»: the dictation leaves out the short words.
        BareLeft="(?:"+OnLeft+"|(?:(?:la|el) )?(?:"+Part+" )?"+Left+Rest+")",BareRight="(?:"+OnRight+"|(?:(?:la|el) )?(?:"+Part+" )?"+Right+Rest+")",
        It=@"(?:"+Moving+"(?:me)? l[oae]s?|(?:"+Moving+"|"+Also+@")(?:me)?(?:l[oae]s?| (?:it|this|that|esto|eso|este|esta))|(?:"+Moving+@"(?:me)? )?(?:(?:la|esta|mi|the|this) (?:ventana|window|pantalla|aplicacion|app)|este programa)(?: (?:activa|actual|de atras|anterior|de enfrente|que (?:tengo|esta) (?:abierta|enfrente|activa)))?)",
        Whole=@"(?:(?:en |a |in )?(?:(?:la )?pantalla completa|full ?screen)|(?:en |mas )?grande|maximizad[oa]|bigger)",
        Thing=@"(?:(?:la ventana|la pantalla|la pestana|la aplicacion|la app|el programa|the window|the app) (?:(?:de|of) )?)?(?:(?:a|al|el|la|mi|the) )?(?<app>.+?)";

    static readonly Regex Leads=new(Lead,Plain),PronounFirst=new(Before,Plain),MovesOne=new("^(?:"+Moving+"|"+Also+@")(?:me)? (?!l[oae]s? )",Plain),
        MayMove=new("^"+Moving+@"(?:me)? \w",Plain);

    /// <summary>The window in front: «ponlo a la derecha», «maximízala».</summary>
    static readonly (string Command,Regex Says)[] InFront=
    [
        ("window-snap-left",new($"^(?:{It} {BareLeft}|{Moving} {OnLeft})$",Plain)),("window-snap-right",new($"^(?:{It} {BareRight}|{Moving} {OnRight})$",Plain)),
        ("window-maximize",new($@"^(?:(?:{Maximize}) ?l[oa]|agrandal[oa]|{It} {Whole})$",Plain)),("window-minimize",new($"^(?:(?:{Minimize}) ?l[oa]|{It} minimizad[oa])$",Plain)),("window-restore",new($"^(?:{Restore}) ?l[oa]$",Plain)),
        ("",new($"^{It} {ToOther}$",Plain))
    ];
    /// <summary>With the name anywhere in the sentence, and with no verb at all: «Chrome a la derecha».</summary>
    static readonly (string How,Regex Says)[] Places=
    [
        ("left",new($"^(?:{Moving}|{Also})(?:me)? {Thing} {BareLeft}$",Plain)),("right",new($"^(?:{Moving}|{Also})(?:me)? {Thing} {BareRight}$",Plain)),
        ("left",new($"^(?:{Moving}|{Also})(?:me)? {OnLeft} (?:a )?{Thing}$",Plain)),("right",new($"^(?:{Moving}|{Also})(?:me)? {OnRight} (?:a )?{Thing}$",Plain)),
        ("maximize",new($"^(?:{Moving}|{Also})(?:me)? {Thing} {Whole}$",Plain)),("maximize",new($"^(?:{Moving}|haz|hacer)(?:me)? {Whole} (?:a )?{Thing}$",Plain)),("other",new($"^(?:{Moving}|{Also})(?:me)? {Thing} {ToOther}$",Plain)),("other",new($"^(?:{Moving}|{Also})(?:me)? {ToOther} (?:a )?{Thing}$",Plain)),("minimize",new($"^{Moving}(?:me)? {Thing} minimizad[oa]$",Plain)),
        ("left",new($"^{Thing} {OnLeft}$",Plain)),("right",new($"^{Thing} {OnRight}$",Plain)),("other",new($"^{Thing} {ToOther}$",Plain))
    ];

    /// <summary>How the dictation hears the first word. It only counts with a side at the end.</summary>
    static readonly (Regex Heard,string Meant)[] MovingSlips=
    [
        (new($"^(?:con ?l[oa]|por ?l[oa]|bon ?l[oa]|polo|pollo|pon ?(?:no|los)|pong[ao]n?l[oa]|pongol[oa]|ponerl[oa]) (?={OnLeft}$|{OnRight}$)",Plain),"ponlo "),
        (new($"^(?:(?:nueve|muebe|muevo|mueva|mueven) ?l[oa]|mueble|muevelos) (?={OnLeft}$|{OnRight}$)",Plain),"muevelo "),
        (new($"^(?:mandad[oa]|mandato|andal[oa]|mandol[oa]|mandarl[oa]) (?={OnLeft}$|{OnRight}$)",Plain),"mandalo "),
        (new($"^(?:con|bon|pom|por|pun|puna|pona|pone|ponen|pongo|una?) (?=.+ (?:{OnLeft}|{OnRight})$)",Plain),"pon "),
        (new($"^(?:abren|abe|abri|abry|hable|habre|habra|aura|aure|pobre|cabe) (?=.+ (?:{OnLeft}|{OnRight}|{ToOther})$)",Plain),"abre "),
        (new($"^(?:nueve|muebe|muevo|mueven|mueble) (?=.+ (?:{OnLeft}|{OnRight})$)",Plain),"mueve ")
    ];

    static string Moved(string said)
    {
        said=PronounFirst.Replace(Leads.Replace(said,""),"${verb}lo");
        foreach(var (heard,meant) in MovingSlips)said=heard.Replace(said,meant,1);
        return said;
    }

    static Asked? ParseInFront(string said)
    {
        said=Moved(said);
        foreach(var (command,says) in InFront)if(says.IsMatch(said))return command.Length==0?new(WidgetOrder.OtherScreen):new(WidgetOrder.Command,Value:command);
        return null;
    }

    static Asked? ParsePlace(string said)
    {
        said=Moved(said);
        foreach(var (how,says) in Places)
            if(says.Match(said) is {Success:true} place&&place.Groups["app"].Value is var named&&!NotAnApplication.Contains(named)&&!Aside().IsMatch(named))return new(WidgetOrder.Arrange,Value:how+"|"+named);
        return null;
    }
    /// <summary>A second side inside the name: they were two orders, or none.</summary>
    [GeneratedRegex(@"\b(?:"+Left+"|"+Right+@")\b|^(?:de|del|que|y|no) ",Plain)]
    private static partial Regex Aside();

    /// <summary>«Pon Chrome a la derecha» can only be about a window; «Chrome a la derecha», only if there is one.</summary>
    static bool SaysMoving(string text)=>MovesOne.IsMatch(Moved(Spoken(text)));
    /// <summary>The side may still be to come: «pon Chrome…», «pon a la derecha…».</summary>
    internal static bool MayGoOn(string text)=>MayMove.IsMatch(Moved(Spoken(text)));

    /// <summary>«Abre Chrome y ponlo a la derecha»: the second is about what the first one opened. Null when it says its own window.</summary>
    internal static string? About(string step,string named)
    {
        if(ParseInFront(Spoken(step)) is not {} one||OwnWindow().IsMatch(Spoken(step)))return null;
        return one.Order==WidgetOrder.OtherScreen?$"pasa {named} a la otra pantalla":one.Value switch
        {
            "window-snap-left"=>$"pon {named} a la izquierda",
            "window-snap-right"=>$"pon {named} a la derecha",
            "window-maximize"=>"maximiza "+named,
            "window-minimize"=>"minimiza "+named,
            _=>"restaura "+named
        };
    }
    [GeneratedRegex(@"\b(?:ventana|window|pantalla actual)\b",Plain)]
    private static partial Regex OwnWindow();
}
