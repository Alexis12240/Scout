using Scout;
using Scout.Core;

/// <summary>What is understood without a rule. The sentences of frases-nuevas*.tsv were written before looking at the answers and are never among the examples
/// it learns from (tools/Scout.Learning stops at them): they say how well it does with what it has not seen.</summary>
static class MeantChecks
{
    static readonly Dictionary<string,string> Same=new(){["toggle-wifi"]="wifi",["win:wifi"]="wifi",["win:network"]="wifi",["win:bluetooth"]="bluetooth",["toggle-bluetooth"]="bluetooth",["win:display-scale"]="display",["win:display"]="display",["win:textsize"]="display",
        ["win:display-resolution"]="display",["win:sound"]="sound",["win:sound-output"]="sound",["win:sound-input"]="sound",["win:microphone"]="sound",["mute"]="volume",["minimize"]="window",["arrange"]="window",["close-others"]="close",["turnofflater"]="shutdown",["taskmgr"]="memory"};

    internal static void Run(Action<bool,string> check)
    {
        var guess=IntentGuess.Default;
        // What each file reached when it was learned, with a little room: changing the examples must not make it worse.
        foreach(var (file,least) in new[]{("frases-nuevas.tsv",.88),("frases-nuevas-2.tsv",.88)})
        {
            int right=0,all=0,sure=0,wrong=0;
            foreach(string line in File.ReadAllLines(Path.Combine(AppContext.BaseDirectory,file)))
            {
                string[] parts=line.Split('\t');
                var wanted=parts[1].Split('|').Select(name=>name.StartsWith("app:",StringComparison.Ordinal)?"app":Same.GetValueOrDefault(name,name)).ToHashSet();
                var said=guess.Of(parts[0])!;
                bool good=wanted.Contains(said.What);
                all++;if(good)right++;
                if(MeantOrder.Certain(said,said:true)){sure++;if(!good)wrong++;}
            }
            check(right>=all*least,$"meant: {file}: {right} of {all} sentences that it had never seen");
            check(wrong<=sure*.05,$"meant: {file}: sure of {sure} and wrong in {wrong} of them");
        }

        string[] installed=["Google Chrome","Microsoft Word","Excel","Discord","Spotify","Calculadora","Bloc de notas","Visual Studio 2026","Steam","Microsoft Teams"];
        var apps=installed.Select(name=>new Hit(name,"C:/"+name,"","",HitKinds.App)).ToArray();
        var plans=new OrderPlan(name=>VoiceOrders.Application(name,apps) is not null);
        var meant=new MeantOrder(text=>(WidgetOrders.Of(text)??WidgetOrders.Parse(text)) switch
        {
            {Order:WidgetOrder.Arrange} placed=>VoiceOrders.Application(WidgetOrders.Arranged(placed).Named,apps) is not null,
            {Order:WidgetOrder.Close or WidgetOrder.Switch,Value:{} named}=>VoiceOrders.Application(named,apps) is not null,
            null=>plans.Known(text),
            _=>true
        });
        string? Order(string text)=>guess.Of(text) is {} said?meant.Of(text,said):null;
        foreach(var (text,order) in new[]
        {
            ("calla la compu","silencia el volumen"),("no escucho bien, súbele","sube el volumen"),("está muy alto","baja el volumen"),("no tan fuerte","baja el volumen"),("pon el sonido al tope","pon el volumen al 100"),
            ("la pantalla está muy brillante","baja el brillo"),("no veo nada, dale más brillo","sube el brillo"),("párale a la rola","pausa la música"),("esta canción no me gusta","siguiente canción"),
            ("se me antoja escuchar jazz","reproduce jazz"),("quiero algo de Natalia Lafourcade","reproduce Natalia Lafourcade"),("pon algo tranquilo para dormir","reproduce música tranquilo para dormir"),
            ("te encargo cuarenta minutos","temporizador de cuarenta minutos"),("en diez minutos saco el pastel, avísame","temporizador de diez minutos"),
            ("tengo que tomar la pastilla a las nueve","recuérdame tomar la pastilla a las nueve"),("hazme una nota con la contraseña del portón","anota la contraseña del portón"),
            ("ya no quiero ver Chrome","minimiza chrome"),("Word a la mitad izquierda","pon word a la izquierda"),("quiero ver Excel en grande","maximiza excel"),("ya terminé con Excel","cierra excel"),
            ("vamos a jugar algo en Steam","abre steam"),("quiero programar, abre Visual Studio","abre visual studio"),("dame el bloc de notas","abre bloc de notas"),("voy a contestar un WhatsApp","abre whatsapp"),
            ("eso es todo por hoy, apaga","apaga la computadora"),("apágate en una hora","apaga la computadora en una hora"),("me estoy quedando sin espacio","scout.maybe:Command:scout-storage"),("estoy sin internet","scout.maybe:Command:win:wifi")
        })check(Order(text)==order,$"meant: «{text}» is «{order}» ({guess.Of(text)}, {Order(text)})");
        foreach(string text in new[]{"la factura de la luz de marzo","mi título universitario","las fotos del bautizo","apuntes de química"})check(Order(text) is null&&guess.Of(text)?.What==IntentGuess.File,$"meant: «{text}» is a file");
        check(Order("quiero entrar a Photoshop") is null,"meant: an application that is not here is not offered");

        // While the name of a file is being written, it stays out of the way.
        int letters=0,between=0;
        foreach(string line in File.ReadAllLines(Path.Combine(AppContext.BaseDirectory,"frases-nuevas-2.tsv")).Where(line=>line.EndsWith("\tfile",StringComparison.Ordinal)))
            for(int length=1;length<=line.IndexOf('\t');length++,letters++)
                if(line[..length] is var begun&&MeantOrder.Worth(begun,said:false)&&guess.Of(begun) is {What:not IntentGuess.File} other&&MeantOrder.Certain(other,said:false))between++;
        check(between<=letters*.06,$"meant: writing the name of a file, something else is offered in {between} of {letters} letters");
        foreach(string text in new[]{"contrato","contrato renta","volumen 3","C:\\Datos\\mis cosas de hoy","informe del mes.pdf nuevo"})check(!MeantOrder.Worth(text,said:false),$"meant: «{text}» is only searched");
        check(guess.Of("")is null&&guess.Of("   ") is null&&guess.Of("¿?") is null&&guess.Of(new string('a',500)) is null,"meant: nothing to tell");

        long started=System.Diagnostics.Stopwatch.GetTimestamp();
        for(int time=0;time<2000;time++)guess.Of("quiero cambiar la foto de fondo del escritorio");
        double each=System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds/2000;
        check(each<2,$"meant: {each:0.000} ms for each sentence");
        using var kept=new MemoryStream();guess.Write(kept);kept.Position=0;
        check(IntentGuess.Read(kept).Of("calla la compu")==guess.Of("calla la compu"),"meant: its table is read as it was written");
    }
}
