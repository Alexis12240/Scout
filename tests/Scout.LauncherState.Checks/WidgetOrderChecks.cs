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

        foreach(var asked in Enum.GetValues<WidgetOrder>().Where(order=>order!=WidgetOrder.Page).Select(order=>new WidgetOrders.Asked(order)).Append(new(WidgetOrder.Page,WebWidgetCatalog.FindById("spotify-web"))))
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
