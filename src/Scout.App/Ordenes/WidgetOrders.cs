using System;
using System.Linq;
using System.Text.RegularExpressions;
using Scout.Core;
namespace Scout;

internal enum WidgetOrder{Widgets,Pause,Play,Next,Previous,Page,TimerPause,TimerResume,TimerRestart,TimerRemove,Copied,Reading,Agenda,Machine,Tasks,Command,Folder,Shortcuts,Seek,Song,Close,Switch,OtherScreen,MicOff,MicOn,TurnOffLater,TurnOffCancel,Memory,Arrange,Latest,Captures,NewFolder,Remind,RemindWhen,Reminders,RemindCancel,Web,Answer,Note,Notes,NotesClear,Plan,Follow,Mode}

/// <summary>Understands what the widgets and the music already do, asked for in the bar or said: «pausa», «siguiente canción»,
/// «abre WhatsApp», «mis widgets», «cancela el temporizador». Only when the whole text says it: with another word it is a search.
/// No WPF, so it can be checked anywhere.</summary>
internal static partial class WidgetOrders
{
    /// <summary>First part of the command of their rows. The second kind gives way to something that has exactly that name.</summary>
    internal const string Sure="scout.order:",Unsure="scout.maybe:";
    /// <summary>Letters needed before the beginning of a name offers its page.</summary>
    const int Beginning=4;

    /// <param name="Whole">False while only the beginning of a name has been written.</param>
    /// <param name="Firm">False when it is only the name of something of Scout, which may also be a file.</param>
    /// <param name="Value">The command, the folder, the application or the seconds, with their sign.</param>
    internal sealed record Asked(WidgetOrder Order,WebWidgetDescriptor? Page=null,bool Whole=true,string? Value=null,bool Firm=true);

    const string Open=@"(?:(?:abre(?:me)?|abrir|abras|ens[e]na(?:me)?|muestra(?:me)?|mostrar|mu[e]strame|ver|ve a|ir a|entra(?:r)? a|quiero ver|open|show(?: me)?|go to) )?",
        Mine=@"(?:(?:el|la|los|las|mi|mis|the|my) )?",Song=@"(?:cancion|musica|pista|rola|tema|song|track|music)",
        Clock=@"(?:temporizador|cuenta regresiva|cuenta atras|timer|countdown)";
    const RegexOptions Plain=RegexOptions.CultureInvariant;

    [GeneratedRegex(@"^(?:(?:oye|hey|ok) )?(?:scout )?(?:(?:por favor|porfa|please|puedes|podrias|quiero que|can you) )*|(?: (?:por favor|porfa|please))+$",Plain)]
    private static partial Regex Manners();
    [GeneratedRegex(@"[\s¿?¡!.,;:«»""]+",Plain)]
    private static partial Regex Marks();

    static readonly (WidgetOrder Order,Regex Says)[] Phrases=
    [
        (WidgetOrder.Widgets,new("^"+Open+Mine+@"(?:widgets?|panel de(?: los)? widgets|ventana de(?: los)? widgets|widgets panel)$",Plain)),
        (WidgetOrder.TimerPause,new($"^(?:pausa(?:r)?|pon(?:le)? (?:en )?pausa a?l?|deten(?:er)?|para(?:r)?|pause|stop) {Mine}{Clock}$",Plain)),
        (WidgetOrder.TimerResume,new($"^(?:reanuda(?:r)?|continua(?:r)?|sigue(?: con)?|resume|continue) {Mine}{Clock}$",Plain)),
        (WidgetOrder.TimerRestart,new($"^(?:reinicia(?:r)?|vuelve a empezar|restart|reset) {Mine}{Clock}$",Plain)),
        (WidgetOrder.TimerRemove,new($"^(?:quita(?:r)?|cancela(?:r)?|borra(?:r)?|elimina(?:r)?|apaga(?:r)?|cancel|remove|delete|turn off) {Mine}{Clock}$",Plain)),
        // «posa la canción» is how the dictation sometimes hears it.
        (WidgetOrder.Pause,new($"^(?:(?:pausa(?:r|la)?|pon(?:le|er|la)?(?: en)? pausa|pause)(?: (?:a )?{Mine}(?:{Song}|reproduccion))?|(?:para(?:r)?|deten(?:er)?|stop|posa) {Mine}(?:{Song}|reproduccion))$",Plain)),
        (WidgetOrder.Play,new($"^(?:(?:reanuda(?:r|la)?|resume|play|dale play|pon(?:le|er)? play|unpause|quita(?:r)? la pausa)(?: (?:a )?{Mine}(?:{Song}|reproduccion))?|(?:continua(?:r)?|sigue(?: con)?) {Mine}(?:{Song}|reproduccion)|reproducir(?: {Mine}musica)?|(?:pon(?:er|me)?|reproduce(?:me)?|reproducir|toca(?:r|me)?|(?:quiero )?(?:escuchar|oir)|play) (?:(?:algo|un poco) de |some )?(?:musica|music))$",Plain)),
        (WidgetOrder.Next,new($"^(?:{Mine}siguiente(?: {Song})?|{Mine}proxima {Song}|(?:pon(?:er|me)?|pasa(?:r)? a) {Mine}siguiente(?: {Song})?|(?:pasa|salta|cambia|adelanta|quita)(?:r|la)?(?: (?:de )?{Mine}{Song})|pasala|saltala|(?:otra|cambiar) {Song}|{Mine}next(?: {Song})?|skip(?: {Mine}{Song})?|play next)$",Plain)),
        (WidgetOrder.Previous,new($"^(?:{Mine}anterior(?: {Song})?|{Mine}{Song} (?:anterior|pasada)|(?:pon(?:er|me)?|regresa(?:r)?(?: a)?|vuelve a|volver a) {Mine}(?:anterior(?: {Song})?|{Song}(?: anterior)?)|{Mine}previous(?: {Song})?)$",Plain)),
        (WidgetOrder.Next,new($"^{Mine}{Song} (?:siguiente|que sigue)$",Plain)),
        (WidgetOrder.Copied,new($"^{Open}{Mine}(?:(?:lo )?(?:ultimo )?(?:que )?(?:copie|he copiado|copiado)|textos? copiados?|cosas copiadas|portapapeles|historial (?:del portapapeles|de lo copiado)|clipboard(?: history)?|copied(?: texts?)?|what i copied)$",Plain)),
        (WidgetOrder.Reading,new($"^(?:(?:seguir|sigue|continua(?:r)?|quiero seguir) leyendo(?: {Mine}(?:pdf|documento|libro))?|(?:continua(?:r)?|sigue|retoma(?:r)?)(?: con)? {Mine}(?:lectura|libro)|{Open}lo que estaba leyendo|(?:keep|continue) reading)$",Plain)),
        (WidgetOrder.Agenda,new($"^(?:{Open}{Mine}(?:agenda|calendario|citas?|proximas? citas?|calendar|appointments?|schedule)|que tengo(?: para)? hoy|que hay hoy)$",Plain)),
        (WidgetOrder.Machine,new($"^(?:{Open}(?:estado|informacion) (?:del|de mi) equipo|cuanta (?:bateria|pila) (?:tengo|queda|me queda)|cuanto espacio (?:tengo|queda|me queda)|(?:how much )?battery left)$",Plain)),
        (WidgetOrder.Tasks,new($"^(?:(?:lo )?que (?:esta haciendo scout|scout esta haciendo|haces|estas haciendo)|{Open}{Mine}tareas de scout|what is scout doing)$",Plain))
    ];
    /// <summary>The words that are already understood half written, while there is music.</summary>
    static readonly (string Word,WidgetOrder Order)[] Begun=[("pausar",WidgetOrder.Pause),("reanudar",WidgetOrder.Play),("siguiente",WidgetOrder.Next),("anterior",WidgetOrder.Previous)];
    static readonly Regex Named=new($"^{Open}{Mine}(?<name>.+?)(?: web)?$",Plain);

    static string[] Names(string page)=>page switch
    {
        "whatsapp-web"=>["whatsapp","whats app","whatsap","wasap","guasap","wats","whats","mensajes de whatsapp"],
        "apple-music-web"=>["apple music","apple musica"],
        "spotify-web"=>["spotify","espotifai","spotifai"],
        "youtube-music"=>["youtube music","youtube musica","you tube music","yt music"],
        "google-calendar"=>["google calendar","calendario de google"],
        "outlook-calendar"=>["outlook calendar","calendario de outlook"],
        _=>[]
    };

    static string Spoken(string text)=>Manners().Replace(Marks().Replace(Ranking.Normalize(text)," ").Trim(),"").Trim();

    /// <summary>Null when it is a search.</summary>
    /// <param name="now">For the reminders and the days; the clock of this computer when it is not given.</param>
    internal static Asked? Parse(string? text,DateTime? now=null)
    {
        if(string.IsNullOrWhiteSpace(text))return null;
        if(ParseAssistant(text,now??DateTime.Now) is {} assistant)return assistant;
        if(text.Length>80)return Question();
        string said=Spoken(text);
        if(said.Length==0)return null;
        // Before the rest: it is one look at a table.
        if(ParsePlaceOfScout(text) is {} own)return own;
        foreach(var (order,says) in Phrases)if(says.IsMatch(said))return new(order);
        if(ParseCommand(Misheard(said)) is {} usual)return usual;
        if(ParseFiles(said,text) is {} files)return files;
        if(Question() is {} question)return question;
        if(said.Length>=Beginning&&Begun.FirstOrDefault(one=>one.Word.StartsWith(said,StringComparison.Ordinal)) is {Word:not null} half)return new(half.Order,Whole:false);
        if(ParseApplication(Misheard(said)) is {} application)return application;
        string name=Named.Match(said).Groups["name"].Value;
        if(name.Length==0)return null;
        if(WebWidgetCatalog.Presets.FirstOrDefault(page=>Names(page.Id).Contains(name)) is {} whole)return new(WidgetOrder.Page,whole);
        // Half written, only a name of one word says which one it is: «goog» may be anything.
        return name.Length<Beginning?null
            :WebWidgetCatalog.Presets.FirstOrDefault(page=>Names(page.Id)[0] is var first&&!first.Contains(' ')&&first.StartsWith(name,StringComparison.Ordinal)) is {} begun?new(WidgetOrder.Page,begun,Whole:false):null;

        Asked? Question()=>GeneralQuestion.Of(text) is {} question?new(WidgetOrder.Web,Value:"google|"+question):null;
    }

    internal static bool IsMusic(WidgetOrder order)=>order is WidgetOrder.Pause or WidgetOrder.Play or WidgetOrder.Next or WidgetOrder.Previous;
    internal static bool IsTimer(WidgetOrder order)=>order is WidgetOrder.TimerPause or WidgetOrder.TimerResume or WidgetOrder.TimerRestart or WidgetOrder.TimerRemove;

    internal static string Command(Asked asked,bool sure)=>(sure?Sure:Unsure)+asked.Order+((asked.Page?.Id??asked.Value) is {} what?":"+what:"");

    /// <summary>What the command of a row asks for, or null when the row is another thing.</summary>
    internal static Asked? Of(string? command)
    {
        if(command is null)return null;
        string? rest=command.StartsWith(Sure,StringComparison.Ordinal)?command[Sure.Length..]:command.StartsWith(Unsure,StringComparison.Ordinal)?command[Unsure.Length..]:null;
        if(rest?.Split(':',2) is not {} parts||!Enum.TryParse<WidgetOrder>(parts[0],out var order))return null;
        if(parts.Length<2)return new(order);
        return order==WidgetOrder.Page?new(order,WebWidgetCatalog.FindById(parts[1])):new(order,Value:parts[1]);
    }

    /// <summary>The usual command that says the same, which would only be repeated below.</summary>
    internal static bool Covers(Asked asked,string command)=>command switch
    {
        "play-pause"=>asked.Order is WidgetOrder.Pause or WidgetOrder.Play,
        "media-next"=>asked.Order==WidgetOrder.Next,
        "media-prev"=>asked.Order==WidgetOrder.Previous,
        "scout-widgets"=>asked.Order==WidgetOrder.Widgets,
        _=>asked.Order==WidgetOrder.Command&&asked.Value==command
    };

    /// <summary>Whether something on this computer is called exactly like what was written.</summary>
    internal static bool SameName(Hit hit,string text)
        =>hit.Kind is HitKinds.File or HitKinds.Folder?DocumentNameRanking.Exact(hit.Title,text):hit.Kind==HitKinds.App&&Ranking.Normalize(hit.Title)==Ranking.Normalize(text.Trim());
}
