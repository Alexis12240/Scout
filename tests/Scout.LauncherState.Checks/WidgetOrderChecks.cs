using Scout;
using Scout.Core;

/// <summary>What the widgets do, asked for in the bar: which words are an order, which stay a search, and what goes first.</summary>
static class WidgetOrderChecks
{
    sealed record Row(Hit Hit,string Group,CommandSpec? Command=null);

    internal static void Run(Action<bool,string> check)
    {
        foreach(var (order,said) in new (WidgetOrder,string[])[]
        {
            (WidgetOrder.Widgets,["widgets","Widget","mis widgets","abre widgets","abre los widgets","muéstrame los widgets","ver mis widgets","open widgets"]),
            (WidgetOrder.Pause,["pausa","Pausa.","pausar","pausa la música","pon pausa","ponle pausa","para la música","detén la canción","pausa por favor","posa la canción","pause","stop the music","Scout, pausa la música"]),
            (WidgetOrder.Play,["reanudar","reanuda la música","continúa la música","sigue con la música","dale play","play","reproducir","quita la pausa"]),
            (WidgetOrder.Next,["siguiente","siguiente canción","la siguiente","canción siguiente","pásala","salta la canción","cambia la canción","cambia de canción","otra canción","next song","skip"]),
            (WidgetOrder.Previous,["anterior","canción anterior","la anterior","regresa la canción","vuelve a la canción anterior","previous song"]),
            (WidgetOrder.TimerPause,["pausa el temporizador","detén el temporizador","pause the timer"]),
            (WidgetOrder.TimerResume,["reanuda el temporizador","continúa el temporizador"]),
            (WidgetOrder.TimerRestart,["reinicia el temporizador","restart the timer"]),
            (WidgetOrder.TimerRemove,["cancela el temporizador","quita mi temporizador","cancel the timer"]),
            (WidgetOrder.Copied,["lo copiado","lo último que copié","lo que copié","portapapeles","mi portapapeles","historial del portapapeles","textos copiados","clipboard history"]),
            (WidgetOrder.Reading,["seguir leyendo","sigue leyendo","continuar leyendo","continúa con mi lectura","keep reading"]),
            (WidgetOrder.Agenda,["agenda","mi agenda","calendario","mis citas","próxima cita","¿qué tengo hoy?"]),
            (WidgetOrder.Machine,["estado del equipo","¿cuánta batería me queda?","cuánto espacio queda"]),
            (WidgetOrder.Tasks,["qué está haciendo Scout","lo que Scout está haciendo"])
        })
            foreach(string text in said)check(WidgetOrders.Parse(text) is {Whole:true} asked&&asked.Order==order,$"widget order: «{text}» is {order} ({WidgetOrders.Parse(text)?.Order})");

        foreach(var (command,said) in new (string,string[])[]
        {
            ("screenshot",["toma una captura","Tómame una captura de pantalla","haz una captura","¿puedes tomar una captura?","saca un pantallazo","captura de pantalla","captura la pantalla","toma una foto de la pantalla","take a screenshot"]),
            ("desktop",["minimiza todo","minimiza todas las ventanas","muestra el escritorio","ver el escritorio","show desktop"]),
            ("recycle-empty",["vacía la papelera","Vacía la papelera de reciclaje.","¿puedes vaciar la papelera?","empty the recycle bin"]),
            ("close-active",["cierra la ventana","cierra esta ventana","close the window"]),
            ("scout-index",["actualiza el índice","actualizar índice de Scout","vuelve a indexar"]),("scout-pause",["pausa el índice","detén la indexación"]),("scout-resume",["reanuda el índice"]),
            ("scout-news",["¿qué hay de nuevo?","qué hay de nuevo en Scout","novedades de Scout"]),("scout-storage",["¿cuánto espacio ocupa Scout?","cuánto ocupa Scout"]),
            ("scout-preferences",["ajustes de Scout","abre los ajustes de Scout"]),("scout-identity",["cambia el color de acento"]),("disk-cleanup",["libera espacio"]),
            ("win:airplane",["modo avión","activa el modo avión"]),("win:energysaver",["ahorro de batería","activa el ahorro de energía"]),
            ("downloads",["abre la carpeta descargas","abre la carpeta de descargas"]),("documents",["abre la carpeta Documentos","carpeta de mis documentos"]),("desktop-folder",["abre la carpeta del escritorio"])
        })
            foreach(string text in said)check(WidgetOrders.Parse(text) is {Order:WidgetOrder.Command,Whole:true} asked&&asked.Value==command,$"command order: «{text}» is {command} ({WidgetOrders.Parse(text)})");
        check(WidgetOrders.Parse("abre la carpeta de imágenes") is {Order:WidgetOrder.Folder,Value:"MyPictures"}&&WidgetOrders.Parse("carpeta de música") is {Order:WidgetOrder.Folder,Value:"MyMusic"},"command order: the other folders of the user");
        foreach(string text in new[]{"ver atajos","atajos de teclado","¿cuáles son los atajos?","keyboard shortcuts"})check(WidgetOrders.Parse(text)?.Order==WidgetOrder.Shortcuts,$"command order: «{text}» shows the shortcuts");
        foreach(string text in new[]{"¿Qué canción es esta?","qué canción es","qué suena","qué canción está sonando","cómo se llama esta canción","quién canta","what song is this"})check(WidgetOrders.Parse(text)?.Order==WidgetOrder.Song,$"command order: «{text}» is the song ({WidgetOrders.Parse(text)})");
        foreach(var (text,seconds) in new[]{("adelanta 30 segundos","+30"),("Adelanta treinta segundos.","+30"),("adelanta la canción 1 minuto","+60"),("adelanta un minuto","+60"),("adelanta medio minuto","+30"),("avanza 10 segundos la canción","+10"),
            ("atrasa 15 segundos","-15"),("regresa cuarenta y cinco segundos","-45"),("retrocede 2 minutos","-120"),("skip forward 30 seconds","+30"),("go back 10 seconds","-10")})
            check(WidgetOrders.Parse(text) is {Order:WidgetOrder.Seek} jump&&jump.Value==seconds,$"command order: «{text}» moves {seconds} ({WidgetOrders.Parse(text)})");
        foreach(string text in new[]{"captura","capturas","captura 2026","captura de pago","toma","minimiza","papelera","ventana","cierra","índice","índice de precios","indice.docx","carpeta","documentos","carpeta documentos viejos",
            "canción","canción de cuna","qué es esta canción de cuna","adelanta","adelanta la reunión","adelanta 3 días","regresa en 10 minutos","adelanta 0 segundos","adelanta muchos segundos","ajustes","color","cambia el color del texto","qué cambió","espacio","sound","skip 3 pages"})
            check(WidgetOrders.Parse(text) is not {} other||!WidgetOrders.IsCommand(other.Order),$"command order: «{text}» is not one ({WidgetOrders.Parse(text)})");

        foreach(var (text,order,value) in new (string,WidgetOrder,string?)[]{("Hacía la papelera",WidgetOrder.Command,"recycle-empty"),("Saco un pantallazo",WidgetOrder.Command,"screenshot"),("Tómale una captura de pantalla",WidgetOrder.Command,"screenshot"),("Adelante treinta segundos",WidgetOrder.Seek,"+30"),
            ("Adelanta a la canción un minuto",WidgetOrder.Seek,"+60"),("Atrás a quince segundos",WidgetOrder.Seek,"-15"),("¿Qué canciones esta?",WidgetOrder.Song,null),("¿Cuánto espacio ocupa Scoutch?",WidgetOrder.Command,"scout-storage")})
            check(WidgetOrders.Parse(text) is {Whole:true} heard&&heard.Order==order&&heard.Value==value,$"command order: heard «{text}», it is still {order} ({WidgetOrders.Parse(text)})");
        foreach(string text in new[]{"hacia la papelera azul","tras una captura","adelante","atrás","detrás de cámaras","qué canciones tengo","saco de dormir"})
            check(WidgetOrders.Parse(text) is not {} slip||!WidgetOrders.IsCommand(slip.Order),$"command order: «{text}» is not one ({WidgetOrders.Parse(text)})");
        foreach(var (order,value,said) in new (WidgetOrder,string?,string[])[]
        {
            (WidgetOrder.Latest,"downloads",["abre lo último que descargué","lo último que descargué","ábreme la última descarga","mi última descarga","open my last download"]),(WidgetOrder.Latest,"downloads:pdf",["abre el último PDF que descargué"]),
            (WidgetOrder.Latest,"pdf",["abre el último PDF","¿puedes abrir el último pdf?"]),(WidgetOrder.Latest,"captures",["abre la última captura","muéstrame mi última captura de pantalla"]),(WidgetOrder.Latest,"image",["abre la última foto"]),(WidgetOrder.Latest,"word",["abre el último documento de Word"]),
            (WidgetOrder.Captures,null,["mis capturas","abre mis capturas","ver las capturas de pantalla","my screenshots"]),
            (WidgetOrder.NewFolder,"documents|",["crea una carpeta","crea una carpeta nueva","haz una nueva carpeta","create a folder"]),(WidgetOrder.NewFolder,"documents|Viaje a Perú",["crea una carpeta llamada Viaje a Perú","Créame una carpeta llamada Viaje a Perú."]),
            (WidgetOrder.NewFolder,"desktop|",["crea una carpeta en el escritorio"]),(WidgetOrder.NewFolder,"downloads|Año 2026",["crea una carpeta llamada Año 2026 en descargas"])
        })
            foreach(string text in said)check(WidgetOrders.Parse(text) is {Whole:true} asked&&asked.Order==order&&asked.Value==value,$"file order: «{text}» is {order} ({WidgetOrders.Parse(text)})");
        foreach(string text in new[]{"último pdf","la última cena","último informe","abre el último informe","capturas de pago","carpeta nueva","crea","crea un documento de Word","carpeta llamada fotos"})
            check(WidgetOrders.Parse(text)?.Order is null or <WidgetOrder.Latest,$"file order: «{text}» is not one ({WidgetOrders.Parse(text)})");
        foreach(var (order,value,said) in new (WidgetOrder,string?,string[])[]
        {
            (WidgetOrder.Close,"chrome",["cierra Chrome","¿puedes cerrar Chrome?","cierra la aplicación Chrome","cierra todas las ventanas de Chrome","close Chrome"]),
            (WidgetOrder.Switch,"word",["cambia a Word","ve a Word","vuelve a Word","switch to Word"]),
            (WidgetOrder.Arrange,"maximize|chrome",["Maximiza Chrome","maximizar Chrome","¿puedes maximizar Chrome?","maximísame Chrome","maximisa chrome","maximiza la ventana de Chrome","maximiza a Chrome","agranda Chrome","pon Chrome en pantalla completa","haz Chrome más grande","maximize Chrome"]),
            (WidgetOrder.Arrange,"minimize|word",["minimiza Word","minimízame Word.","minimiza la aplicación Word","esconde Word","oculta el Word","hide Word"]),(WidgetOrder.Arrange,"restore|visual studio code",["restaura Visual Studio Code","quítale la pantalla completa a Visual Studio Code"]),
            (WidgetOrder.Arrange,"left|excel",["pon Excel a la izquierda","manda Excel al lado izquierdo","acomoda Excel en la mitad izquierda","pon Excel a la izquierda de la pantalla","move Excel to the left"]),(WidgetOrder.Arrange,"right|chrome",["pon Chrome a la derecha","mueve la ventana de Chrome a la mitad derecha"]),
            (WidgetOrder.Arrange,"other|chrome",["pasa Chrome a la otra pantalla","manda Chrome al otro monitor"]),
            (WidgetOrder.Command,"window-maximize",["maximiza la ventana","maximiza esta ventana","pon la ventana en pantalla completa"]),(WidgetOrder.Command,"window-minimize",["minimiza la ventana","esconde esta ventana"]),(WidgetOrder.Command,"window-restore",["restaura la ventana"]),
            (WidgetOrder.Command,"window-snap-left",["pon la ventana a la izquierda"]),(WidgetOrder.Command,"window-snap-right",["manda esta ventana a la derecha"]),(WidgetOrder.Command,"desktop",["minimiza todo","minimiza todas las ventanas"]),
            (WidgetOrder.OtherScreen,null,["mueve la ventana a la otra pantalla","pasa la ventana al otro monitor","manda esta ventana a la segunda pantalla","move the window to the other screen"]),
            (WidgetOrder.MicOff,null,["silencia el micrófono","apaga el micrófono","mute the microphone"]),(WidgetOrder.MicOn,null,["activa el micrófono","prende el micrófono","quita el silencio del micrófono"]),
            (WidgetOrder.TurnOffLater,"1800",["apaga la compu en 30 minutos","Apaga la computadora en treinta minutos.","apaga el equipo dentro de media hora"]),(WidgetOrder.TurnOffLater,"3600",["apaga la laptop en una hora"]),
            (WidgetOrder.TurnOffCancel,null,["cancela el apagado","ya no apagues la compu"]),
            (WidgetOrder.Memory,null,["¿qué está usando la memoria?","qué me está comiendo la memoria","qué programas usan más memoria","qué usa más RAM"])
        })
            foreach(string text in said)check(WidgetOrders.Parse(text) is {Whole:true} asked&&asked.Order==order&&asked.Value==value,$"machine order: «{text}» is {order} ({WidgetOrders.Parse(text)})");
        foreach(var (text,order,value) in new (string,WidgetOrder,string?)[]{("Para la compu en treinta minutos",WidgetOrder.TurnOffLater,"1800"),("Págala compo en 30 minutos",WidgetOrder.TurnOffLater,"1800"),("Apaga la compo en una hora",WidgetOrder.TurnOffLater,"3600"),
            ("Paga el micrófono",WidgetOrder.MicOff,null),("Papa el micrófono",WidgetOrder.MicOff,null),("Silencio el micrófono",WidgetOrder.MicOff,null),("Silencia al micrófono",WidgetOrder.MicOff,null),("Silencia de micrófono",WidgetOrder.MicOff,null),
            ("Tierra Chrome",WidgetOrder.Close,"chrome"),("Sierra Word",WidgetOrder.Close,"word"),("Vea Word",WidgetOrder.Switch,"word"),("Va a Word",WidgetOrder.Switch,"word")})
            check(WidgetOrders.Parse(text) is {Whole:true} heard&&heard.Order==order&&heard.Value==value,$"machine order: heard «{text}», it is still {order} ({WidgetOrders.Parse(text)})");
        check(WidgetOrders.NamesApplication("vuelve a Rome")=="rome"&&WidgetOrders.NamesApplication("Cierra crum.")=="crum"&&WidgetOrders.NamesApplication("cambia a la aplicación Word")=="word","machine order: only an application can be meant");
        check(WidgetOrders.NamesApplication("Maximiza Chrome.")=="chrome"&&WidgetOrders.NamesApplication("minimiza Word")=="word"&&WidgetOrders.NamesApplication("esconde las llaves") is null&&WidgetOrders.NamesApplication("restaura mi foto") is null,"machine order: maximizing can only be an application too");
        foreach(string text in new[]{"va a llover","ve a la tienda","tierra santa","sierra nevada","cierre de mes","vuelve a la canción anterior","para la música"})check(WidgetOrders.NamesApplication(text) is null,$"machine order: «{text}» may be a search");
        foreach(string text in new[]{"maximiza","maximizar","pantalla completa","a la izquierda","pon música","pon Bailando en Spotify","ventana maximizada.png","cierra sesión","cierra Scout","cierra todas las ventanas","cierre de mes","apaga la compu","apaga la compu en la noche","apaga la compu en 30 minutos si puedes","micrófono","otra pantalla","memoria","memoria descriptiva","cambia el color","vuelve a la canción anterior","ve a WhatsApp"})
            check(WidgetOrders.Parse(text)?.Order is null or <WidgetOrder.Close,$"machine order: «{text}» is not one ({WidgetOrders.Parse(text)})");

        var folder=Directory.CreateTempSubdirectory("scout-newest-");
        try
        {
            void Put(string name,int minute){string path=Path.Combine(folder.FullName,name);File.WriteAllText(path,"x");File.SetLastWriteTimeUtc(path,new(2026,12,28,10,minute,0,DateTimeKind.Utc));File.SetCreationTimeUtc(path,new(2026,12,28,10,minute,0,DateTimeKind.Utc));}
            Put("viejo.pdf",1);Put("informe.pdf",2);Put("foto.png",3);Put("pelicula.mkv.crdownload",4);
            check(NewestFile.In(folder.FullName)?.Name=="foto.png"&&NewestFile.In(folder.FullName,"pdf")?.Name=="informe.pdf"&&NewestFile.In(folder.FullName,"video") is null,"file order: the newest that is whole, and of the kind that was asked for");
            check(NewestFile.In(Path.Combine(folder.FullName,"nada")) is null&&NewestFile.In(null) is null,"file order: with no folder there is none");
        }
        finally{folder.Delete(true);}
        check(NewestFile.Runs("C:/a/instalador.EXE")&&NewestFile.Runs("C:/a/x.msi")&&!NewestFile.Runs("C:/a/informe.pdf"),"file order: a program is not run by itself");

        OpenApps.Open[] open=[new("Correo - Google Chrome","C:/Apps/chrome.exe","Google Chrome"),new("Word de ejemplo - Google Chrome","C:/Apps/chrome.exe","Google Chrome"),new("Informe - Word","C:/Office/WINWORD.EXE","Microsoft Word"),
            new("Calculadora","C:/Win/ApplicationFrameHost.exe","Application Frame Host"),new("Fotos","C:/Win/ApplicationFrameHost.exe","Application Frame Host"),new("notas.md - Visual Studio Code","C:/Apps/Code.exe","Visual Studio Code")];
        foreach(var (name,which) in new (string,int[])[]{("Chrome",[0,1]),("google chrome",[0,1]),("word",[2]),("Calculadora",[3]),("fotos",[4]),("Visual Studio Code",[5]),("code",[5]),("ejemplo",[]),("correo",[]),("excel",[]),("c",[])})
            check(OpenApps.Find(name,open).SequenceEqual(which),$"machine order: «{name}» is the windows {string.Join(",",which)} ({string.Join(",",OpenApps.Find(name,open))})");
        check(OpenApps.Find("Bloc",open,"c:/apps/code.exe").SequenceEqual([5]),"machine order: what is installed with that name goes first");
        check(OpenApps.Heaviest([("A",5),("B",7),("a",4),("C",1)],2).SequenceEqual([("A",9L),("B",7L)]),"machine order: the processes of a program count together");
        var turning=new ScoutTimer(()=>new(2026,12,28));turning.Start(TimeSpan.FromMinutes(5),null,turnsOff:true);
        check(turning.TurnsOff&&turning.Keep() is null,"machine order: closing Scout calls the turning off off");
        turning.Start(TimeSpan.FromMinutes(5),null);check(!turning.TurnsOff&&turning.Keep() is not null,"machine order: another timer does not turn anything off");
        foreach(var (window,moved) in new[]{(new WindowWorkRect(0,0,800,600),new WindowSnapPlacement(1920,0,800,600)),(new WindowWorkRect(1120,480,1920,1080),new WindowSnapPlacement(2400,168,800,600)),(new WindowWorkRect(-8,-8,1928,1088),new WindowSnapPlacement(1920,0,1280,768))})
            check(WindowLayoutMath.ComputeMove(window,new(0,0,1920,1080),new(1920,0,3200,768))==moved,$"machine order: a window keeps its place in the other screen ({WindowLayoutMath.ComputeMove(window,new(0,0,1920,1080),new(1920,0,3200,768))})");

        foreach(var (page,said) in new (string,string[])[]
        {
            ("whatsapp-web",["WhatsApp","abre WhatsApp","ábreme el WhatsApp","abrir whatsapp web","entra a WhatsApp","wasap","open WhatsApp"]),
            ("spotify-web",["spotify","abre Spotify"]),("apple-music-web",["Apple Music","abre apple music"]),("youtube-music",["YouTube Music","abre YouTube Music"]),
            ("google-calendar",["Google Calendar","abre mi google calendar"]),("outlook-calendar",["outlook calendar"])
        })
            foreach(string text in said)check(WidgetOrders.Parse(text) is {Order:WidgetOrder.Page,Whole:true} asked&&asked.Page?.Id==page,$"widget order: «{text}» is the page {page}");
        check(WidgetOrders.Parse("whats") is {Page.Id:"whatsapp-web"}&&WidgetOrders.Parse("spoti") is {Page.Id:"spotify-web",Whole:false},"widget order: half a name already offers its page");

        check(WidgetOrders.Parse("paus") is {Order:WidgetOrder.Pause,Whole:false}&&WidgetOrders.Parse("sigui") is {Order:WidgetOrder.Next,Whole:false}&&WidgetOrders.Parse("pau") is null,"widget order: half a word already offers the music");

        foreach(string text in new[]{"","wha","para","música","pausa activa","pausa.docx","el siguiente informe","anteriores","siguiente reunión","informe de widgets","widgets.js","whatsapp image 2026","google","calendario 2026","agenda de la reunión",
            "leyendo","portapapeles.cs","batería de pruebas","temporizador","temporizador 25 min","reproduce Noche de verano","reproduce Pausa en Spotify","abre Word","abre","timer","sigue","continúa","stop"})
            check(WidgetOrders.Parse(text) is null,$"widget order: «{text}» is not one ({WidgetOrders.Parse(text)?.Order})");

        foreach(var asked in Enum.GetValues<WidgetOrder>().Where(order=>order!=WidgetOrder.Page).Select(order=>new WidgetOrders.Asked(order)).Append(new(WidgetOrder.Page,WebWidgetCatalog.FindById("spotify-web"))).Append(new(WidgetOrder.Command,Value:"win:airplane")).Append(new(WidgetOrder.Seek,Value:"-15")))
            check(WidgetOrders.Of(WidgetOrders.Command(asked,true))==asked&&WidgetOrders.Of(WidgetOrders.Command(asked,false))==asked,$"widget order: the row of {asked.Order} remembers what it does");
        check(WidgetOrders.Of("play-pause") is null&&WidgetOrders.Of(null) is null,"widget order: the other commands are not one");

        LauncherBestMatchRow<Row> Create()=>new(new(r=>r.Hit,r=>r.Group,r=>r.Command,(r,group)=>r with{Group=group}));
        Row Order(WidgetOrders.Asked asked,bool sure)
        {
            string id=WidgetOrders.Command(asked,sure);
            var command=new CommandSpec(id,"Pausar la música",CommandCategories.Utilities,"PauseMaterialIcon","");
            return new(new(command.Title,"cmd:"+id,command.Category,"",HitKinds.Command),ResultGroups.BestMatch,command);
        }
        var file=new Row(new("pausa.docx","C:/Docs/pausa.docx","Docs","",HitKinds.File),ResultGroups.Documents);
        var app=new Row(new("Pausa","C:/Apps/Pausa.lnk","","",HitKinds.App),ResultGroups.Applications);
        var code=new Row(new("pausa-activa.cs","C:/Code/pausa-activa.cs","Code","",HitKinds.File),ResultGroups.Documents);
        var pause=new WidgetOrders.Asked(WidgetOrder.Pause);
        var playing=Create().Apply([Order(pause,true),app,file],SearchModes.All,"pausa");
        check(playing.Count==3&&playing.Single(r=>r.Group==ResultGroups.BestMatch).Command is not null&&playing.Contains(file)&&playing.Contains(app),"widget order: it goes first and what has the same name stays below");
        var quiet=Create().Apply([Order(pause,false),file,code],SearchModes.All,"pausa");
        check(quiet.Single(r=>r.Group==ResultGroups.BestMatch).Hit==file.Hit&&quiet.Any(r=>r.Group==ResultGroups.Commands),"widget order: with nothing playing, the file with that name goes first and the order stays below");
        check(Create().Apply([Order(pause,false),app],SearchModes.All,"pausa").Single(r=>r.Group==ResultGroups.BestMatch).Hit==app.Hit,"widget order: and so does an application");
        check(Create().Apply([Order(pause,false),code],SearchModes.All,"pausa").Single(r=>r.Group==ResultGroups.BestMatch).Command is not null,"widget order: a file that only resembles it does not go first");
    }
}
