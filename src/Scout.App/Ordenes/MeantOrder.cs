using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Scout.Core;
namespace Scout;

/// <summary>From what kind of thing was asked for (<see cref="IntentGuess"/>) to an order that Scout already carries out:
/// «calla la compu» is «silencia el volumen», «me estoy quedando sin espacio» is its storage page. It only says the order in the usual words;
/// the rules decide whether it can be done, and the person whether it is. No WPF, so it can be checked anywhere.</summary>
/// <param name="known">Whether a sentence is an order that can be done now.</param>
internal sealed partial class MeantOrder(Func<string,bool> known)
{
    /// <summary>While writing, the beginning of the name of a file may look like anything: it takes more words and more certainty than what was said.</summary>
    const float Written=.7f;
    const int WordsWritten=3,WordsSaid=2,Longest=14;

    const RegexOptions Plain=RegexOptions.CultureInvariant;
    [GeneratedRegex(@"[\s¿?¡!.,;:«»""]+",Plain)]
    private static partial Regex Marks();
    [GeneratedRegex(@"^(?:(?:oye|hey|ok|scout|por favor|porfa|a ver|ahora|ya|please) )+|(?: (?:por favor|porfa|gracias|ya|ahora|please))+$",Plain)]
    private static partial Regex Manners();

    /// <summary>Said or written enough to look at it.</summary>
    internal static bool Worth(string text,bool said)=>text.Length<=120&&text.IndexOfAny(['\\','/','.'])<0&&text.Split(' ',StringSplitOptions.RemoveEmptyEntries).Length is var words&&words>=(said?WordsSaid:WordsWritten)&&words<=Longest;
    internal static bool Certain(GuessedIntent? guess,bool said)=>guess is not null&&guess.Certainty>=(said?IntentGuess.Enough:Written);

    /// <summary>The order, or null when it was a file or the rest of the sentence does not say enough. A setting comes as the command that opens it.</summary>
    internal string? Of(string text,GuessedIntent guess)=>Candidates(text,guess.What).FirstOrDefault(known);

    IEnumerable<string> Candidates(string text,string what)
    {
        string said=Manners().Replace(Marks().Replace(Ranking.Normalize(text)," ").Trim(),"").Trim();
        string[] words=said.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        // The words as they were written: what is kept in a note or looked for has its accents and its capitals.
        string[] written=[..Marks().Replace(text," ").Split(' ',StringSplitOptions.RemoveEmptyEntries)];
        return what switch
        {
            IntentGuess.File=>[],
            ScoutPlaces.Widgets=>["widgets"],
            "wifi" or "bluetooth" or "display" or "sound"=>[Opens("win:"+what)],
            _ when what.StartsWith("scout-",StringComparison.Ordinal)||what.StartsWith("win:",StringComparison.Ordinal)=>[Opens(what)],
            "screenshot" or "desktop" or "lock"=>[Opens(what)],
            "shutdown"=>words.Any(word=>Unit().IsMatch(word))?Lengths(words).Select(length=>"apaga la computadora en "+length):["apaga la computadora"],"restart"=>["reinicia la computadora"],"sleep"=>["suspende la computadora"],"recycle-empty"=>["vacía la papelera"],
            "memory"=>["qué usa la memoria"],"machine"=>["estado del equipo"],
            "pause"=>["pausa la música"],"play"=>["reanuda la música"],"next"=>["siguiente canción"],"previous"=>["canción anterior"],
            "volume"=>Level(said,light:false),"brightness"=>Level(said,light:true),
            "music"=>Music(said,written),"timer"=>Lengths(words).Select(length=>"temporizador de "+length),"remind"=>Remind(said,written),"note"=>[..Note(said,written)],
            "window"=>Window(words),"close"=>[..Names(words).Select(name=>"cierra "+name),..words.Length<=4?["cierra la ventana"]:Array.Empty<string>()],
            "app"=>Names(words).Select(name=>"abre "+name),
            "page"=>[..Names(words).Select(name=>"abre "+name),..Messages().IsMatch(said)?["abre whatsapp"]:Array.Empty<string>()],
            "web"=>[WidgetOrders.Command(new(WidgetOrder.Web,Value:"google|"+text.Trim(' ','¿','?','¡','!')),false)],
            _=>[]
        };
        static string Opens(string command)=>WidgetOrders.Command(new(WidgetOrder.Command,Value:command),false);
    }

    // --- How much

    [GeneratedRegex(@"\b(?:mudo|mute|calla(?:r|te|la|lo)?|silenci\w*|sin (?:sonido|ruido|volumen)|(?:quita(?:le|r)?|apaga(?:le|r)?) (?:el |todo el )?(?:sonido|ruido|volumen|audio))\b",Plain)]
    private static partial Regex Mutes();
    [GeneratedRegex(@"\b(?:no (?:\w+ )?(?:oigo|oye|escucho|escucha|veo|ve|alcanzo|alumbra|distingo)|ni se (?:oye|ve)|casi no|apenas)\b",Plain)]
    private static partial Regex TooLittle();
    [GeneratedRegex(@"\b(?:sub\w+|aument\w+|aclar\w+|ilumin\w+|mas (?:fuerte|alto|volumen|sonido|brillo|luz|clar[ao])|mete\w* mas|echa\w* mas|dale mas)\b",Plain)]
    private static partial Regex More();
    [GeneratedRegex(@"\b(?:baj(?:a|ale|ame|ar|arle|en|enle|e|ele)|menos|oscurec\w+|atenu\w+|mas (?:bajo|bajito|quedito|oscur[ao])|no tan (?:alto|fuerte|brillante))\b",Plain)]
    private static partial Regex Less();
    [GeneratedRegex(@"\b(?:alt[oa]|fuerte|brillante|brilla|deslumbra\w*|lastima\w*|duelen|molesta\w*|much[ao] (?:luz|brillo|ruido|volumen))\b",Plain)]
    private static partial Regex TooMuch();
    [GeneratedRegex(@"\b(?:baj[ao]|bajit[ao]|quedit[ao]|oscur[ao])\b",Plain)]
    private static partial Regex Faint();
    [GeneratedRegex(@"\b(?:tope|maximo|todo (?:volumen|brillo)|todo lo que da)\b",Plain)]
    private static partial Regex Most();
    [GeneratedRegex(@"\b(?<much>\d{1,3})\b",Plain)]
    private static partial Regex Number();

    static string[] Level(string said,bool light)
    {
        string of=light?"el brillo":"el volumen";
        if(Number().Match(said) is {Success:true} number&&int.Parse(number.Groups["much"].Value) is var much and <=100)return [$"pon {of} al {much}"];
        if(said.Contains("mitad",StringComparison.Ordinal))return [$"pon {of} al 50"];
        if(Most().IsMatch(said))return [$"pon {of} al 100"];
        if(!light&&Mutes().IsMatch(said))return ["silencia el volumen"];
        // What was asked for goes before the complaint: «no veo nada, dale más brillo», «está muy alto, bájale».
        bool? up=Less().IsMatch(said)?false:More().IsMatch(said)||TooLittle().IsMatch(said)?true:TooMuch().IsMatch(said)?false:Faint().IsMatch(said)?true:null;
        return up is null?[]:[(up==true?"sube ":"baja ")+of];
    }

    // --- What, when

    [GeneratedRegex(@"^(?:(?:quiero|quisiera|tengo ganas de|se me antoja|me gustaria|vamos a|puedes|me|que) )*(?:(?:pon|toca|echa|reproduce|busca)(?:me|te|r|nos)?|escuchar|oir|suena|bailar)? ?(?:(?:(?:una|algo|un poco) (?:de |del )|(?:unas|unos|una) ))?(?:(?:la|las|los|el) (?=\w+ (?:de|para) ))?",Plain)]
    private static partial Regex BeforeSong();
    static string[] Music(string said,string[] written)
    {
        string song=As(BeforeSong().Replace(said,"").Trim(),said,written);
        // «Algo tranquilo para dormir»: without the word, nobody would know that it is music.
        if(song.StartsWith("algo ",StringComparison.OrdinalIgnoreCase))song="música "+song[5..];
        return song.Length<3?["pon música"]:["reproduce "+song,"pon música de "+song];
    }

    /// <summary>The same words, which are together in the sentence, as they were written.</summary>
    static string As(string part,string said,string[] written)
    {
        string normal=string.Join(' ',written.Select(word=>Ranking.Normalize(word)));
        int at=(" "+normal+" ").IndexOf(" "+part+" ",StringComparison.Ordinal);
        if(part.Length==0||at<0||normal.Split(' ').Length!=written.Length)return part;
        int before=normal[..at].Count(letter=>letter==' ');
        return string.Join(' ',written.Skip(before).Take(part.Split(' ').Length));
    }

    [GeneratedRegex(@"^(?:media|segundos?|minutos?|horas?|cuarto|hora)$",Plain)]
    private static partial Regex Unit();
    /// <summary>The longest part of the sentence that is a time.</summary>
    static IEnumerable<string> Lengths(string[] words)
    {
        for(int length=Math.Min(6,words.Length);length>0;length--)
            for(int from=0;from+length<=words.Length;from++)
                if(words[from..(from+length)] is var part&&Unit().IsMatch(part[^1]))yield return string.Join(' ',part);
    }

    [GeneratedRegex(@"^(?:que no se me (?:olvide|pase|vaya a (?:olvidar|pasar))|no (?:me dejes olvidar|quiero olvidar)|avisame|dime|acuerdame|recuerdame|me recuerdas|hay que|tengo que|tengo)(?: que| de)? |(?:,? ?(?:avisame|acuerdame|recuerdame(?:lo)?|me avisas))$",Plain)]
    private static partial Regex BeforeTask();
    static string[] Remind(string said,string[] written)
    {
        string task=As(BeforeTask().Replace(said,"").Trim(),said,written),all=As(said,said,written);
        return [..task.Length>2?new[]{"recuérdame "+task}:[],"recuérdame "+all,"pon una alarma "+all];
    }

    [GeneratedRegex(@"^(?:(?:quiero|necesito|puedes) )?(?:(?:ve )?(?:escribe|escribeme|escribir|apunta|apuntame|apuntando|apuntar|anota|anotame|anotando|anotar|guarda|guardame|agrega|deja escrito|toma nota|hazme|haz|crea)(?: (?:una (?:nota|notita|lista)|esto|esta idea|este dato|a mis notas))?|(?:no quiero que|para que no) se me olvide(?: esta idea)?|que quede apuntado)(?: (?:que|de que|con|de))? ",Plain)]
    private static partial Regex BeforeNote();
    static IEnumerable<string> Note(string said,string[] written)
    {
        if(BeforeNote().Match(said) is {Success:true} before&&said[before.Length..].Trim() is {Length:>2} note)yield return "anota "+As(note,said,written);
    }

    // --- Which

    [GeneratedRegex(@"\b(?:mensajes?|chats?|escribirle|contestar|whats\w*|wasap\w*)\b",Plain)]
    private static partial Regex Messages();
    /// <summary>Words that go around the name of an application.</summary>
    static readonly HashSet<string> Around=new(("abre abreme abrir quiero necesito ocupo voy vamos a al el la los las un una en de del con para por mi mis tu que se me te lo le ver usar entrar entra metete mete meterme ponme pon prende prendeme dame saca sacame echa echame echate "
        +"andar jugar trabajar dibujar escribir editar hacer algo juego programa aplicacion app nuevo nueva documento video cierra cerrar cierrame mata termina termine acabe acabo ya no con quita quitame sal salir ahorita pantalla ventana ventanas grande completa toda todo izquierda derecha mitad lado "
        +"otro otra segundo segunda monitor frente enfrente pasa pasame manda mueve esconde haz mas chica chico quien escribio mensajes mandarle llevame abierto abierta deja solo menos y o estoy esta este esto eso unas cosas").Split(' '),StringComparer.Ordinal);
    /// <summary>The words that may be a name, the longest first: «visual studio», and then «visual».</summary>
    static IEnumerable<string> Names(string[] words)
    {
        for(int length=Math.Min(3,words.Length);length>0;length--)
            for(int from=words.Length-length;from>=0;from--)
                if(!Around.Contains(words[from])&&!Around.Contains(words[from+length-1])&&string.Join(' ',words[from..(from+length)]) is {Length:>2} name)yield return name;
    }

    [GeneratedRegex(@"\b(?:quita\w*|esconde\w*|oculta\w*|baja\w*|minimiz\w*|no quiero ver|no lo quiero|chic[ao])\b",Plain)]
    private static partial Regex Away();
    [GeneratedRegex(@"\b(?:grande|completa|toda la pantalla|maximiz\w*|agrand\w*)\b",Plain)]
    private static partial Regex Large();
    static IEnumerable<string> Window(string[] words)
    {
        string said=string.Join(' ',words);
        bool two=said.Contains(" lado a lado",StringComparison.Ordinal)||said.Contains(" junt",StringComparison.Ordinal);
        if(two)yield break; // One order for each window: they have to be said.
        string? place=words.Contains("izquierda")||words.Contains("izquierdo")?"a la izquierda":words.Contains("derecha")||words.Contains("derecho")?"a la derecha"
            :words.Any(word=>word is "otra" or "otro" or "segunda" or "segundo")&&words.Any(word=>word is "pantalla" or "monitor")?"a la otra pantalla":null;
        foreach(string name in Names(words))yield return place is not null?$"pon {name} {place}":(Large().IsMatch(said)?"maximiza ":Away().IsMatch(said)?"minimiza ":"abre ")+name;
    }
}
