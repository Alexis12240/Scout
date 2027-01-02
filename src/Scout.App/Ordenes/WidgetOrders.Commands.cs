using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Scout.Core;
namespace Scout;

/// <summary>What Scout and Windows already did, asked for as a person says it: «toma una captura», «vacía la papelera», «adelanta 30 segundos»,
/// «¿qué canción es esta?». As with the widgets, only when the whole text says it.</summary>
internal static partial class WidgetOrders
{
    const string One=@"(?:(?:el|la|los|las|un|una|mi|mis|este|esta|the|a|this|my) )?",See=@"(?:(?:abre(?:me)?|abrir|ver|ve a|ir a|muestra(?:me)?|mostrar|ensena(?:me)?|cuales son|quiero ver|open|show(?: me)?|go to) )?";

    // «Maximisa» and «masimiza» are how they are written in a hurry.
    const string Maximize=@"(?:ma(?:x|ks?|c?s)imi[zscx](?:a|ar|ame|as|e|es)|maximi[zs]e|agranda(?:r|me)?)",Minimize=@"(?:minimi[zscx](?:a|ar|ame|as|e|es)|minimi[zs]e|esconde(?:r|me)?|oculta(?:r|me)?|hide)",Restore=@"(?:restaura(?:r|me)?|restore|desminimiza(?:r)?|desmaximiza(?:r)?)",
        Put=@"(?:pon(?:er|me)?|manda(?:r|me)?|mueve(?:me)?|mover|pasa(?:r|me)?|lleva(?:r|me)?|acomoda(?:r|me)?|coloca(?:r|me)?|deja(?:r|me)?|put|move|snap)",
        ThisWindow=@"(?:la|esta|the|this) (?:ventana|window)(?: (?:activa|actual|de atras|anterior))?",
        ToLeft=@"(?:a|al|en|hacia|to|on) (?:(?:la|el|the) )?(?:(?:mitad|lado|half|side) (?:de la )?)?(?:izquierd[ao]|left)(?: (?:half|side|de la pantalla))?",ToRight=@"(?:a|al|en|hacia|to|on) (?:(?:la|el|the) )?(?:(?:mitad|lado|half|side) (?:de la )?)?(?:derech[ao]|right)(?: (?:half|side|de la pantalla))?",
        ToOther=@"(?:a|al|en|hacia|to|on) (?:(?:la|el|the) )?(?:(?:otra|segunda|other|second) (?:pantalla|screen)|(?:otro|segundo|other|second) monitor)",
        Whose=@"(?:(?:la ventana|las ventanas|la aplicacion|la app|el programa|the window|the app) (?:(?:de|of) )?)?(?:(?:a|al|el|la|the) )?(?<app>.+?)";
    static readonly (string How,Regex Says)[] Arrangements=
    [
        ("maximize",new($"^{Maximize} {Whose}$",Plain)),("maximize",new($"^(?:{Put}|haz|hacer|make) {Whose} (?:en |a |in )?(?:(?:la )?pantalla completa|(?:mas )?grande|full ?screen|bigger)$",Plain)),
        ("minimize",new($"^{Minimize} {Whose}$",Plain)),("restore",new($"^{Restore} {Whose}$",Plain)),("restore",new($"^(?:quita(?:r|le)?|saca(?:r)?) (?:de )?(?:la )?pantalla completa (?:a|al|de|del) {Whose}$",Plain)),
        ("left",new($"^{Put} {Whose} {ToLeft}$",Plain)),("right",new($"^{Put} {Whose} {ToRight}$",Plain)),("other",new($"^{Put} {Whose} {ToOther}$",Plain))
    ];
    /// <summary>What is done with the window, and the application as it was named.</summary>
    internal static (string How,string Named) Arranged(Asked asked)=>asked.Value!.Split('|',2) is [var how,var named]?(how,named):("","");

    /// <summary>How the dictation hears some of these. Each one counts only because the rest of the sentence is whole.</summary>
    static readonly (Regex Heard,string Meant)[] Slips=
    [
        (new(@"^(?:hacia|asia) (?=(?:la )?papelera\b)",Plain),"vacia "),(new(@"^cierrar (?=la |esta )",Plain),"cierra "),
        (new(@"^(?:para|paga|papa|pagala|apagala|apague|pagar?|apago) (?=(?:(?:la|el|mi) )?(?:comp[uo](?:tadora)?|laptop|pc|equipo) (?:en|dentro de) )",Plain),"apaga "),(new(@"(?<=^apaga (?:la |mi )?)compo\b",Plain),"compu"),
        (new(@"^(?:para|paga|papa|pagala|apague|apago|apaga) (?:al? |el |de |del )?(?=micro(?:fono)?$)",Plain),"apaga el "),(new(@"^silenci[oae] (?:al? |el |de |del )?(?=micro(?:fono)?$)",Plain),"silencia el "),
        (new(@"^(?:tierra|sierra) (?=\w)",Plain),"cierra "),(new(@"^(?:vea|va) a? ?(?=\w)",Plain),"ve a "),
        (new(@"^(?:sac[oe]|sacame|hago) (?=una? (?:captura|pantallazo)\b)",Plain),"saca "),(new(@"^(?:tomale|toman|tomo) (?=una captura\b)",Plain),"toma "),(new(@"^(?:capture|capturo) (?=la pantalla$)",Plain),"captura "),
        (new(@"^adelant(?:e|o|as|es)(?: a)? (?=.+(?:segundos?|minutos?)\b)",Plain),"adelanta "),(new(@"^adelanta a (?=(?:la cancion |medio |un |\d).*(?:segundos?|minutos?)\b)",Plain),"adelanta "),
        (new(@"^(?:atras|tras|detras)(?: a)? (?=.+(?:segundos?|minutos?)$)",Plain),"atrasa "),(new(@"^que canciones (?=esta$)",Plain),"que cancion es "),(new(@"^vuestr[oa] (?=el escritorio$)",Plain),"muestra "),
        (new(@"(?<=(?:ocupa|ajustes de|de nuevo en) )(?:scoutch|scoute|scote|scode|scow|scope|scalp|stout)$",Plain),"scout")
    ];
    static string Misheard(string said)
    {
        foreach(var (heard,meant) in Slips)said=heard.Replace(said,meant,1);
        return said;
    }

    static readonly (string Command,Regex Says)[] Commands=
    [
        ("screenshot",new($@"^(?!captura$)(?:(?:(?:me )?(?:toma|tomar|tomas|tome|tomes|tomame|haz|hacer|haces|hazme|saca|sacar|sacas|sacame|captura|capturar|take|grab) {One})?(?:captura(?: (?:de|a) (?:la |mi )?pantalla)?|pantallazo|foto (?:de|a) (?:la |mi )?pantalla|recorte de (?:la )?pantalla|screenshot|screen shot)|captura(?:r|me)? {One}pantalla)$",Plain)),
        ("desktop",new(@"^(?:minimiza(?:r|me)? (?:todo(?: lo demas)?|todas(?: (?:las|mis) ventanas)?)|(?:muestra(?:me)?|mostrar|ver|ve al|ir al|show)(?: (?:el|mi|the))? (?:escritorio|desktop)|minimize (?:all|everything)(?: windows)?)$",Plain)),
        ("window-maximize",new($@"^(?:{Maximize} {ThisWindow}|pon(?:er|me)? {ThisWindow} en pantalla completa)$",Plain)),("window-minimize",new($"^{Minimize} {ThisWindow}$",Plain)),("window-restore",new($"^{Restore} {ThisWindow}$",Plain)),
        ("window-snap-left",new($"^{Put} {ThisWindow} {ToLeft}$",Plain)),("window-snap-right",new($"^{Put} {ThisWindow} {ToRight}$",Plain)),
        ("recycle-empty",new(@"^(?:(?:vacia(?:r|me)?|limpia(?:r)?) (?:(?:la|mi) )?papelera(?: de reciclaje)?|empty (?:the )?(?:recycle bin|trash|bin))$",Plain)),
        ("close-active",new(@"^(?:cierra(?:me)?|cerrar|close) (?:la|esta|the|this) (?:ventana|window)(?: (?:activa|actual|de atras))?$",Plain)),
        ("scout-index",new(@"^(?:(?:actualiza(?:r)?|refresca(?:r)?|revisa(?:r)?) (?:el |mi )?indice(?: de scout)?|vuelve a (?:indexar|revisar mis archivos)|(?:update|refresh) (?:the )?index)$",Plain)),
        ("scout-pause",new(@"^(?:(?:pausa(?:r)?|deten(?:er)?|para(?:r)?) (?:el indice|la indexacion)(?: de scout)?|pause (?:the )?index(?:ing)?)$",Plain)),
        ("scout-resume",new(@"^(?:(?:reanuda(?:r)?|continua(?:r)?|sigue con) (?:el indice|la indexacion)(?: de scout)?|resume (?:the )?index(?:ing)?)$",Plain)),
        ("scout-news",new(@"^(?:(?:ver )?(?:que hay de nuevo|que tiene de nuevo|(?:las )?novedades)(?: (?:en|de) scout)?|que cambio en scout|what s new(?: in scout)?|whats new(?: in scout)?)$",Plain)),
        ("scout-storage",new(@"^(?:cuanto (?:espacio|pesa|ocupa)(?: ocupa| usa)? scout|(?:espacio|almacenamiento) (?:de|que ocupa|que usa) scout|how much space does scout (?:use|take))$",Plain)),
        ("scout-preferences",new($@"^{See}{One}(?:ajustes|opciones|preferencias|configuracion|settings) de scout$|^{See}scout (?:settings|preferences)$",Plain)),
        ("scout-identity",new($@"^(?:cambia(?:r|me)?|elige|elegir|change) {One}(?:color(?: de acento)?(?: de scout)?|accent color)$",Plain)),
        ("disk-cleanup",new(@"^(?:libera(?:r|me)?|haz|hacer|gana(?:r)?) espacio(?: en (?:el )?disco)?$|^free up (?:disk )?space$",Plain)),
        ("win:airplane",new(@"^(?:(?:activa(?:r)?|desactiva(?:r)?|pon(?:er)?|quita(?:r)?|enciende|prende|apaga(?:r)?|abre|turn (?:on|off)) (?:el )?)?(?:modo avion|airplane mode)$",Plain)),
        ("win:energysaver",new(@"^(?:(?:activa(?:r)?|desactiva(?:r)?|pon(?:er)?|quita(?:r)?|enciende|prende|apaga(?:r)?|abre|turn (?:on|off)) (?:el )?)?(?:modo )?(?:ahorro de (?:bateria|energia)|ahorrador de (?:bateria|energia)|battery saver|energy saver)$",Plain)),
        ("downloads",new($@"^{See}{One}(?:carpeta (?:de )?(?:mis |las )?descargas|downloads folder)$",Plain)),
        ("documents",new($@"^{See}{One}(?:carpeta (?:de )?(?:mis |los )?documentos|documents folder)$",Plain)),
        ("desktop-folder",new($@"^{See}{One}(?:carpeta (?:de |del )?(?:mi |el )?escritorio|desktop folder)$",Plain))
    ];

    static readonly (Environment.SpecialFolder Folder,Regex Says)[] Folders=
    [
        (Environment.SpecialFolder.MyPictures,new($@"^{See}{One}(?:carpeta (?:de )?(?:mis |las )?(?:imagenes|fotos)|pictures folder)$",Plain)),
        (Environment.SpecialFolder.MyMusic,new($@"^{See}{One}(?:carpeta (?:de )?(?:mi |la )?musica|music folder)$",Plain)),
        (Environment.SpecialFolder.MyVideos,new($@"^{See}{One}(?:carpeta (?:de )?(?:mis |los )?videos|videos folder)$",Plain))
    ];

    static readonly Regex Shortcuts=new($@"^{See}{One}(?:atajos(?: de(?:l)? teclado| de scout)?|(?:keyboard )?shortcuts)$",Plain),
        Sounding=new(@"^(?:(?:dime )?(?:que|cual|como se llama)(?: es)?(?: (?:esta|esa|la))? (?:cancion|musica|rola)(?: (?:es(?: esta| esa)?|suena|esta sonando|que (?:suena|esta sonando)|se escucha|se esta escuchando))?|(?:dime )?(?:que|quien) (?:suena|esta sonando|esta tocando|canta|canta esta(?: cancion)?|canta esto)|what song is (?:this|playing)|what s playing|whats playing)$",Plain),
        Moves=new(@"^(?<way>adelanta(?:r|le|la)?|avanza(?:r|le)?|atrasa(?:r|le|la)?|retrocede(?:r)?|regresa(?:r|le|la)?|skip(?: forward)?|forward|rewind|go back)(?: (?:la |el |en |de |the )?(?:cancion|musica|video|song|music))?(?: (?:unos|como|by))? (?<much>.+?) (?<unit>segundos?|minutos?|seconds?|minutes?)(?: (?:la |el |en |de |a |the )+(?:cancion|musica|video|song|music))?$",Plain);

    const string Mic=@"(?:micro(?:fono)?|mic(?:rophone)?)",Computer=@"(?:compu(?:tadora|tador)?|pc|laptop|equipo|ordenador|maquina|computer)";
    static readonly (WidgetOrder Order,Regex Says)[] Machine=
    [
        (WidgetOrder.OtherScreen,new(@"^(?:mueve(?:r|me)?|mover|pasa(?:r|me)?|manda(?:r|me)?|lleva(?:r|me)?|cambia(?:r)?|pon(?:er)?|move) (?:(?:la|esta|the|this) (?:ventana|window) )?(?:a|al|en|de|del|hacia|to) (?:la |el |the )?(?:(?:otra|segunda|other|second) (?:pantalla|screen)|(?:otro|segundo|other|second) monitor|(?:pantalla|monitor) (?:de al lado|externa|externo))$",Plain)),
        (WidgetOrder.MicOff,new($"^(?:silencia(?:r|me)?|apaga(?:r|me)?|desactiva(?:r)?|calla(?:r)?|cierra|mutea(?:r)?|mute|turn off) {One}{Mic}$",Plain)),
        (WidgetOrder.MicOn,new($"^(?:(?:activa(?:r)?|enciende|encender|prende(?:r)?|abre|reactiva(?:r)?|desmutea(?:r)?|unmute|turn on) {One}{Mic}|quita(?:r|le)? el silencio (?:del|al) {Mic})$",Plain)),
        (WidgetOrder.TurnOffCancel,new($"^(?:(?:cancela(?:r)?|quita(?:r)?|deten(?:er)?|para(?:r)?) (?:el )?apagado(?: (?:de la|del) {Computer})?|(?:ya )?no apagues (?:la |el |mi )?{Computer}|cancel (?:the )?shutdown)$",Plain)),
        (WidgetOrder.Memory,new($"^(?:(?:dime )?que (?:me )?(?:(?:se )?esta (?:usando|comiendo|ocupando|consumiendo|gastando)|usa|consume|ocupa|gasta)(?: (?:mas|tanta|toda))?(?: la| mi)? (?:memoria|ram)(?: ram)?|que (?:aplicaciones|programas|apps) (?:usan|consumen|gastan) mas (?:memoria|ram)|what(?: s| is) using (?:my |the )?(?:memory|ram))$",Plain))
    ];
    static readonly Regex Later=new($"^(?:apaga(?:r|me)?|turn off|shut down) (?:la |el |mi |the |my )?{Computer} (?:en|dentro de|in) (?<when>.+)$",Plain),
        Closing=new(@"^(?:cierra(?:me)?|cerrar|close|quit) (?:(?:todas las ventanas|la aplicacion|la app|el programa) (?:de )?)?(?:el |la |the )?(?<app>.+)$",Plain),
        Changing=new(@"^(?:cambia(?:r|me)? a|pasa(?:r|me)? a|ve a|ir a|vuelve a|volver a|regresa a|switch to|go to) (?:la aplicacion |la app |el programa )?(?:de )?(?:el |la |the )?(?<app>.+)$",Plain);

    /// <summary>These are closed in their own way: the session of Windows, Scout itself, the windows all together.</summary>
    static readonly string[] NotAnApplication=["sesion","scout","ventana","ventanas","todo","todas","todas las ventanas","las ventanas","session","window","windows","everything","aplicacion","app","programa","pantalla","it","esto","eso","esta","este","lo","la","le"];

    [GeneratedRegex(@"^(?:cierra|cambia(?:r|me)? a|vuelve a|regresa a|maximiza(?:r|me)?|minimiza(?:r|me)?|maximi[zs]e|minimi[zs]e|close|switch to) (?:(?:la aplicacion|la app|el programa) (?:de )?)?(?:el |la |the )?(?<app>.+)$",Plain)]
    private static partial Regex Surely();
    /// <summary>What was named, when the words can only be about an application that is open.</summary>
    internal static string? NamesApplication(string text)
        =>Parse(text) is {Order:WidgetOrder.Close or WidgetOrder.Switch or WidgetOrder.Arrange,Value:{} named} asked&&(Surely().IsMatch(Spoken(text))||asked.Order==WidgetOrder.Arrange&&Arranged(asked).How is "left" or "right" or "other"&&SaysMoving(text))?asked.Order==WidgetOrder.Arrange?Arranged(asked).Named:named:null;

    /// <summary>The name as it was said. Whether something is open with it is looked at afterwards; if not, it is a search.</summary>
    static Asked? ParseApplication(string said)
    {
        foreach(var (how,says) in Arrangements)
            if(says.Match(said) is {Success:true} arranged&&arranged.Groups["app"].Value is var named&&!NotAnApplication.Contains(named))return new(WidgetOrder.Arrange,Value:how+"|"+named);
        if(ParsePlace(said) is {} place)return place;
        if(Closing.Match(said) is {Success:true} closing&&closing.Groups["app"].Value is var gone&&!NotAnApplication.Contains(gone))return new(WidgetOrder.Close,Value:gone);
        return Changing.Match(said) is {Success:true} changing&&changing.Groups["app"].Value is var next&&!NotAnApplication.Contains(next)&&!WebWidgetCatalog.Presets.Any(page=>Names(page.Id).Contains(next))?new(WidgetOrder.Switch,Value:next):null;
    }

    /// <summary>The longest jump that makes sense inside a song or a long recording.</summary>
    const int LongestJump=3600;

    /// <summary>«Almacenamiento», «muéstrame los modelos», «tus ajustes»: something of Scout by its name, or the page of Windows when «de Windows» is said.</summary>
    static Asked? ParsePlaceOfScout(string text)=>ScoutPlaces.Find(text) switch
    {
        null=>null,
        {Command:ScoutPlaces.Widgets}=>new(WidgetOrder.Widgets),
        {Command:var command,Firm:var firm}=>new(WidgetOrder.Command,Value:command,Firm:firm)
    };

    static Asked? ParseCommand(string said)
    {
        foreach(var (command,says) in Commands)if(says.IsMatch(said))return new(WidgetOrder.Command,Value:command);
        if(ParseInFront(said) is {} front)return front;
        foreach(var (folder,says) in Folders)if(says.IsMatch(said))return new(WidgetOrder.Folder,Value:folder.ToString());
        if(Shortcuts.IsMatch(said))return new(WidgetOrder.Shortcuts);
        if(Sounding.IsMatch(said))return new(WidgetOrder.Song);
        foreach(var (order,says) in Machine)if(says.IsMatch(said))return new(order);
        if(Later.Match(said) is {Success:true} later)
            return TimerText.Ordered("temporizador de "+later.Groups["when"].Value) is {Name:null} time?new(WidgetOrder.TurnOffLater,Value:((int)time.Time.TotalSeconds).ToString(CultureInfo.InvariantCulture)):null;
        if(Moves.Match(said) is not {Success:true} move)return null;
        string much=move.Groups["much"].Value;
        string[] words=much.Split(' ');
        var (value,taken)=much is "medio" or "half a"?(0.5m,words.Length):much=="a"?(1m,1):SpokenSum.Number(words);
        if(taken==0||taken!=words.Length)return null;
        decimal seconds=move.Groups["unit"].Value[0]=='m'?value*60:value;
        if(seconds is <1 or >LongestJump)return null;
        bool back=move.Groups["way"].Value is var way&&(way.StartsWith("atras",StringComparison.Ordinal)||way.StartsWith("retro",StringComparison.Ordinal)||way.StartsWith("regresa",StringComparison.Ordinal)||way is "rewind" or "go back");
        return new(WidgetOrder.Seek,Value:(back?"-":"+")+((int)seconds).ToString(CultureInfo.InvariantCulture));
    }

    internal static bool IsCommand(WidgetOrder order)=>order is WidgetOrder.Command or WidgetOrder.Folder or WidgetOrder.Shortcuts or WidgetOrder.Seek or WidgetOrder.Song||order>=WidgetOrder.Close;

    /// <summary>What it empties or closes is asked first, and that question needs the bar behind it.</summary>
    internal static bool Delicate(Asked asked)=>asked.Order is WidgetOrder.Close or WidgetOrder.NotesClear||asked.Value is "recycle-empty" or "close-active";
}
