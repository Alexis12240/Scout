using Scout;
using Scout.Core;

/// <summary>What is looked for and among what, asked for as a sentence.</summary>
static class RequestChecks
{
    static readonly DateOnly Today=new(2026,12,28);
    const string Photos=SearchModes.Photos,Docs=SearchModes.Documents,Videos=SearchModes.Videos,Audio=SearchModes.Audio,Apps=SearchModes.Apps,Files=SearchModes.Files;

    /// <summary>What was said, the kind, the words that stay and the filters besides the kind, with the dates as «date».</summary>
    static readonly (string Text,string? Mode,string Words,string Filters)[] Said=
    [
        // As they were asked for in the laptop.
        ("Busca cocodrilo en mis fotos",Photos,"cocodrilo",""),("Puedes abrir mis fotos",Photos,"",""),
        // Photos
        ("búscame cocodrilos en mis fotos",Photos,"cocodrilos",""),("buscar playa en las fotos",Photos,"playa",""),("busca fotos de cocodrilos",Photos,"cocodrilos",""),("busca una foto de un cocodrilo",Photos,"cocodrilo",""),
        ("búscame la foto del perro",Photos,"perro",""),("muéstrame las fotos de la playa",Photos,"playa",""),("enséñame fotos de mi perro",Photos,"perro",""),("quiero ver las fotos de la boda",Photos,"boda",""),
        ("encuentra la imagen del diagrama",Photos,"diagrama",""),("busca en mis fotos un cocodrilo",Photos,"cocodrilo",""),("busca en mis fotos cocodrilos",Photos,"cocodrilos",""),("¿Dónde están las fotos de la graduación?",Photos,"graduación",""),
        ("oye Scout, busca cocodrilo en mis fotos por favor",Photos,"cocodrilo",""),("me puedes buscar fotos de cocodrilos",Photos,"cocodrilos",""),("quiero que busques cocodrilo entre mis fotos",Photos,"cocodrilo",""),
        ("busca fotos donde salga un cocodrilo",Photos,"cocodrilo",""),("busca fotos donde aparezca Ana",Photos,"Ana",""),("busca las fotos en las que sale Ana",Photos,"Ana",""),("tengo alguna foto de un cocodrilo",Photos,"cocodrilo",""),("hay fotos de cocodrilos",Photos,"cocodrilos",""),
        ("busca cocodrilo pero en fotos",Photos,"cocodrilo",""),("busca cocodrilo solo en fotos",Photos,"cocodrilo",""),("busca capturas de pantalla de WhatsApp",Photos,"WhatsApp",""),("busca WhatsApp en mis capturas",Photos,"WhatsApp",""),("busca cocodrilo en mi galería",Photos,"cocodrilo",""),
        ("abre mis fotos",Photos,"",""),("muéstrame mis fotos",Photos,"",""),("quiero ver mis fotos",Photos,"",""),("enséñame las fotos",Photos,"",""),("mis fotos de la playa",Photos,"playa",""),("ver fotos",Photos,"",""),
        ("abre la foto del recibo",Photos,"recibo",""),("saca las fotos de Navidad",Photos,"Navidad",""),("dame las fotos del cumpleaños",Photos,"cumpleaños",""),("ayúdame a encontrar una foto de mi gato",Photos,"gato",""),
        // Documents and their kinds
        ("busca contrato en mis documentos",Docs,"contrato",""),("busca documentos sobre energía solar",Docs,"energía solar",""),("busca los documentos que hablen de la beca",Docs,"beca",""),("encuentra el documento de la renta",Docs,"renta",""),
        ("busca la factura en PDF",Docs,"factura","type:pdf"),("busca el PDF de la factura",Docs,"factura","type:pdf"),("busca un PDF que hable de motores",Docs,"motores","type:pdf"),("busca motores en mis PDF",Docs,"motores","type:pdf"),("búscame los archivos de Excel de gastos",Docs,"gastos","type:excel"),
        ("busca gastos en Excel",Docs,"gastos","type:excel"),("busca la hoja de cálculo de gastos",Docs,"gastos","type:excel"),("busca el documento de Word de la tesis",Docs,"tesis","type:word"),("busca la presentación de historia",Docs,"historia",""),("busca contrato en formato PDF",Docs,"contrato","type:pdf"),
        ("quiero ver mis documentos de la escuela",Docs,"escuela",""),("muéstrame los PDF de la escuela",Docs,"escuela","type:pdf"),
        // Videos, sound, applications and files
        ("busca videos de gatos",Videos,"gatos",""),("busca la fiesta en mis videos",Videos,"fiesta",""),("muéstrame los videos del viaje",Videos,"viaje",""),("abre mis videos",Videos,"",""),("busca el audio de la clase",Audio,"clase",""),("busca clase en mis audios",Audio,"clase",""),
        ("busca la aplicación calculadora",Apps,"calculadora",""),("busca calculadora en mis aplicaciones",Apps,"calculadora",""),("busca el archivo contrato",Files,"contrato",""),("busca el archivo que se llama presupuesto",Files,"presupuesto",""),("busca archivos de química",Files,"química",""),
        // Folders
        ("busca la carpeta de la escuela",Files,"escuela","folders:only"),("busca la carpeta Escuela",Files,"Escuela","folders:only"),("dónde está la carpeta de proyectos",Files,"proyectos","folders:only"),("encuentra la carpeta que se llama viajes",Files,"viajes","folders:only"),
        ("busca tarea en la carpeta Escuela",null,"tarea","within:escuela"),("busca tarea en la carpeta de la escuela",null,"tarea","within:escuela"),("busca fotos de Ana en la carpeta Viajes",Photos,"Ana","within:viajes"),("busca la factura en la carpeta de descargas",null,"factura","within:downloads|descargas"),("busca tarea dentro de mi carpeta de universidad",null,"tarea","within:universidad"),
        // With their date
        ("busca fotos de cocodrilos de ayer",Photos,"cocodrilos","date"),("busca fotos de la playa del año pasado",Photos,"playa","date"),("muéstrame las fotos que tomé ayer",Photos,"","date"),("busca los documentos de la beca de la semana pasada",Docs,"beca","date"),("fotos de ayer",Photos,"","type:image date"),("busca cocodrilo en mis fotos de este mes",Photos,"cocodrilo","date"),
        ("busca fotos de Navidad de 2024",Photos,"Navidad","date"),("busca los PDF que descargué ayer",Docs,"","type:pdf date"),
        // Only what is looked for
        ("busca el contrato por favor",null,"contrato",""),("me puedes buscar el contrato",null,"contrato",""),("estoy buscando el contrato de renta",null,"contrato de renta",""),("ayúdame a buscar la receta",null,"receta",""),("localiza el contrato",null,"contrato",""),
        // English
        ("find crocodile in my photos",Photos,"crocodile",""),("show me photos of the beach",Photos,"beach",""),("find crocodile photos",Photos,"crocodile",""),("search for invoices in my documents",Docs,"invoices",""),("find videos of cats",Videos,"cats",""),("open my photos",Photos,"",""),("can you find the budget in PDF",Docs,"budget","type:pdf"),
        ("find homework in the school folder",null,"homework","within:school"),("where are my beach photos",Photos,"beach","")
    ];

    /// <summary>What does not ask for it stays as it was written.</summary>
    static readonly (string Text,string Words)[] Others=
    [
        ("fotos de la boda","fotos de la boda"),("foto cocodrilo","foto cocodrilo"),("documentos de la escuela","documentos de la escuela"),("informe en word","informe en word"),("cómo tomar buenas fotos","cómo tomar buenas fotos"),("receta con fotos","receta con fotos"),
        ("busca el código de barras","código de barras"),("busca el texto de la canción","texto de la canción"),("busca el programa de estudios","programa de estudios"),("la persona en la foto","la persona en la foto"),("video musical","video musical"),("carpeta escuela","carpeta escuela"),("tengo tarea","tengo tarea"),("quiero dormir","quiero dormir"),("abre fotos","abre fotos"),
        ("ver para creer","ver para creer"),("hay que estudiar","hay que estudiar"),("\"busca cocodrilo en mis fotos\"","\"busca cocodrilo en mis fotos\""),("a ver","a ver"),("dame","dame")
    ];

    const string Apple="apple-music-web",Spotify="spotify-web",YouTube="youtube-music";
    /// <summary>Their own music: the page and the name of the list, empty for what they like.</summary>
    static readonly (string Text,string? Page,string List)[] Own=
    [
        ("reproduce mis favoritos de Apple Music",Apple,""),("Reproduce mis me gusta de Apple Music.",Apple,""),("reproduce mis favoritos en Apple Music",Apple,""),("pon mis me gusta en Spotify",Spotify,""),("pon lo que me gusta",null,""),("reproduce las canciones que me gustan",null,""),
        ("pon mis canciones favoritas",null,""),("reproduce mi música favorita en YouTube Music",YouTube,""),("quiero escuchar mis favoritos",null,""),("puedes reproducir mis favoritos de Spotify",Spotify,""),("pon algo que me guste",null,""),("ponme mis favoritas",null,""),
        ("en Spotify pon mis me gusta",Spotify,""),("abre Apple Music y reproduce mis favoritos",Apple,""),("mis me gusta de YouTube Music",YouTube,""),("abre mis favoritos de Apple Music",Apple,""),("reproduce mis likes en YouTube Music",YouTube,""),("con mis favoritos de Apple Music",Apple,""),
        ("oye Scout, pon mi playlist de me gusta en Spotify",Spotify,""),("reproduce música que me gusta en Spotify",Spotify,""),("reproduce canciones con me gusta en Apple Music",Apple,""),
        ("reproduce mi playlist de gym",null,"gym"),("pon mi playlist Para manejar en Spotify",Spotify,"Para manejar"),("reproduce mi lista de reproducción del gimnasio en Apple Music",Apple,"gimnasio"),("pon mi play list fiesta en YouTube Music",YouTube,"fiesta"),("reproduce la playlist de estudio",null,"estudio"),
        ("pon mi lista Tranquilas en Spotify",Spotify,"Tranquilas"),("reproduce mi playlist que se llama viernes",null,"viernes"),("play my liked songs on Spotify",Spotify,""),("play my favorites",null,""),("play my gym playlist",null,"gym"),("play my playlist road trip on Apple Music",Apple,"road trip")
    ];
    static readonly string[] NotOwn=["mis favoritos","abre mis favoritos","pon mi lista de compras","mi playlist","favoritos","reproduce Me gustas tú en Spotify","reproduce Noche de verano","pon música de Shakira","busca mis favoritos","lo que me gusta de ti","lista de reproducción.txt"];

    /// <summary>Of general knowledge, and what is of the user or of this computer.</summary>
    static readonly string[] General=
    [
        "¿Qué significa Machine learning?","qué es la fotosíntesis","¿Quién inventó el teléfono?","quién es el presidente de Francia","cuál es la capital de Australia","¿Por qué el cielo es azul?","cómo se dice perro en alemán","cómo funciona un motor de combustión","cuándo fue la Revolución Mexicana",
        "¿Cuánto mide la torre Eiffel?","dónde queda Mérida","oye Scout, qué quiere decir procrastinar","definición de entropía","explícame qué es un agujero negro","cómo hacer arroz","cuántos planetas hay","what is machine learning","who invented the telephone","how does a car engine work","why is the sky blue"
    ];
    static readonly string[] Particular=
    [
        "¿Qué dice mi contrato de renta?","qué es lo que tengo que entregar","dónde está mi pasaporte","cuál es mi contraseña","qué es este archivo","qué canción es esta","cuánto es 240 por 12","qué día es hoy","qué hora es en Tokio","cuántos días faltan para el 15 de enero","qué hay en la carpeta Escuela",
        "cuánta batería tengo","qué está usando la memoria","por qué no abre Word","cómo funciona Scout","qué es contrato.pdf","definición","qué es","dónde están las fotos de la graduación","cuándo es mi cita"
    ];

    static string Kinds(SearchQuery query)=>string.Join(' ',query.Filters.Where(one=>one.Kind!="newest").Select(one=>one.Kind.StartsWith("modified-",StringComparison.Ordinal)?"date":one.Kind+":"+one.Value).Distinct());

    internal static void Run(Action<bool,string> check)
    {
        int met=0;
        foreach(var (text,mode,words,filters) in Said)
        {
            var query=SearchQuery.Parse(text,Today);
            bool right=query.AskedMode==mode&&query.Text.TrimEnd('?')==words&&Kinds(query)==filters;
            if(right)met++;
            check(right,$"request: «{text}» → {query.AskedMode??"-"} «{query.Text}» [{Kinds(query)}]");
        }
        // The selector only moves when no order takes the words first; a folder of Windows does.
        foreach(var (text,mode,_,_) in Said)if(mode is not null)
            check(WidgetOrders.Parse(text,DateTime.Today) is null&&MusicOrder.Parse(text) is null,$"request: «{text}» is no other order ({WidgetOrders.Parse(text)}, {MusicOrder.Parse(text)})");
        foreach(var (text,page,list) in Own)
        {
            var asked=MusicOrder.Parse(text);
            check(asked is {Plays:true,Own:{} own}&&(own.Playlist??"")==list&&asked.Page?.Id==page&&WidgetOrders.Parse(text) is null,$"own music: «{text}» ({asked}, {WidgetOrders.Parse(text)})");
        }
        // Nothing in particular, on a page: something they like.
        foreach(var (text,page) in new[]{("Pon algo de música en YouTube Music",YouTube),("pon música en Spotify",Spotify),("ponme algo en Apple Music",Apple),("pon música de Spotify",Spotify),("reproduce algo de música en Spotify",Spotify),("quiero escuchar música en YouTube Music",YouTube),("toca cualquier cosa en Spotify",Spotify),
            ("pon una canción en Spotify",Spotify),("pon lo que sea en YouTube Music",YouTube),("abre Spotify y pon música",Spotify),("en Spotify pon algo de música",Spotify),("pon algo bueno en Apple Music",Apple),("con algo de música en Spotify",Spotify),("play some music on Spotify",Spotify),("oye Scout, pon un poco de música en YouTube Music por favor",YouTube)})
            check(MusicOrder.Parse(text) is {Plays:true,Own:{Any:true,Playlist:null}} some&&some.Page?.Id==page&&WidgetOrders.Parse(text) is null,$"any music: «{text}» ({MusicOrder.Parse(text)}, {WidgetOrders.Parse(text)})");
        foreach(string text in new[]{"pon la música en Spotify","busca música en Spotify","pon algo de rock en Spotify","pon algo de Shakira en Spotify","pon música tranquila en Spotify","pon la siguiente en Spotify","música en Spotify","una en Spotify","pon un poco en Spotify de Shakira"})
            check(MusicOrder.Parse(text) is not {Own.Any:true},$"any music: «{text}» is another thing ({MusicOrder.Parse(text)})");
        // Without a page it goes on with what was paused. «Pon música» used to go back one song.
        foreach(string text in new[]{"pon música","ponme música","pon algo de música","reproduce música","quiero escuchar música","quiero escuchar algo de música","toca música","play some music","play music"})
            check(WidgetOrders.Parse(text) is {Order:WidgetOrder.Play,Whole:true}&&MusicOrder.Anything(text)&&MusicOrder.Parse(text) is null,$"any music: «{text}» ({WidgetOrders.Parse(text)}, {MusicOrder.Parse(text)}, {MusicOrder.Anything(text)})");
        foreach(string text in new[]{"pon la música","pon pausa","pon la canción anterior","reanuda la música","pon música tranquila","pon a Shakira","música","pon algo"})check(!MusicOrder.Anything(text),$"any music: «{text}» is not anything");
        check(WidgetOrders.Parse("pon la canción anterior")?.Order==WidgetOrder.Previous&&WidgetOrders.Parse("pon la anterior")?.Order==WidgetOrder.Previous,"any music: the previous one is still asked for by its name");
        foreach(string text in NotOwn)check(MusicOrder.Parse(text) is not {Own:not null},$"own music: «{text}» is another thing ({MusicOrder.Parse(text)})");
        foreach(string text in General)check(WidgetOrders.Parse(text) is {Order:WidgetOrder.Web,Value:{} value}&&value.StartsWith("google|",StringComparison.Ordinal),$"question: «{text}» ({WidgetOrders.Parse(text)})");
        foreach(string text in Particular)check(WidgetOrders.Parse(text) is not {Order:WidgetOrder.Web},$"question: «{text}» is not for the internet ({WidgetOrders.Parse(text)})");
        // It already worked in the laptop.
        foreach(string text in new[]{"busca en internet Instagram","busca Instagram en internet","Busca en internet, Instagram.","puedes buscar Instagram en internet"})
            check(WidgetOrders.Parse(text) is {Order:WidgetOrder.Web,Value:"google|Instagram"}&&SearchQuery.Parse(text).AskedMode is null,$"internet: «{text}» ({WidgetOrders.Parse(text)})");
        Console.WriteLine($"requests met: {met} of {Said.Length}");
        foreach(var (text,words) in Others)
        {
            var query=SearchQuery.Parse(text,Today);
            check(query.AskedMode is null&&query.Text==words,$"request: «{text}» says no place → {query.AskedMode??"-"} «{query.Text}» [{Kinds(query)}]");
        }
    }
}
