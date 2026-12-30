using System;
using System.Collections.Generic;
using System.Linq;
using Scout.Core;
namespace Scout;

internal enum GuessAnswer{Yes,No,Search}

/// <summary>The order that was probably meant when the words are none: «masivisa crom» is «maximiza Google Chrome».
/// The first word has to sound like a verb of an order and the corrected sentence has to be an order that can be done;
/// anything else stays a search. No WPF, so it can be checked anywhere.</summary>
/// <param name="known">Whether a sentence is an order that can be done now.</param>
internal sealed class OrderGuess(Func<string,bool> known)
{
    const double Alike=.7;
    const int Longest=10;

    // Those that take whatever follows, «busca» or «apunta», would make an order of any sentence.
    static readonly string[] Verbs=["abre","cierra","maximiza","minimiza","restaura","sube","baja","pon","quita","activa","desactiva","enciende","apaga","silencia","pausa","reanuda","reproduce","siguiente","anterior","adelanta","atrasa",
        "cancela","vacía","bloquea","reinicia","suspende","cambia","muestra","toma","recuérdame","despiértame","libera","actualiza","manda","mueve"];
    static readonly Dictionary<string,string> Asks=new()
    {
        ["abre"]="abrir",["cierra"]="cerrar",["pon"]="poner",["enciende"]="encender",["reproduce"]="reproducir",["siguiente"]="siguiente",["anterior"]="anterior",["vacía"]="vaciar",["suspende"]="suspender",["muestra"]="mostrar",
        ["recuérdame"]="recordarte",["despiértame"]="despertarte",["mueve"]="mover",["sube"]="subir"
    };
    static readonly string[] Things=["volumen","brillo","música","canción","temporizador","alarma","recordatorio","papelera","pantalla","captura","ventana","ventanas","micrófono","bluetooth","izquierda","derecha","computadora","laptop","escritorio","widgets",
        "notas","calendario","descargas","índice","minutos","segundos","completa","silencio","pausa","todo","spotify","youtube"];

    /// <summary>The corrected sentence, or null. An order that was already understood is not guessed.</summary>
    /// <param name="names">What can be opened: the applications installed and open, and the pages.</param>
    internal string? Of(string text,IReadOnlyCollection<string> names)
    {
        string[] words=[..text.Split(' ',StringSplitOptions.RemoveEmptyEntries).Select(word=>word.Trim('¿','?','¡','!','.',',',';',':','«','»','"')).Where(word=>word.Length>0)];
        int from=words.TakeWhile(word=>DictationText.Letters(word) is "oye" or "hey" or "scout" or "por" or "favor" or "porfa").Count();
        words=words[from..];
        if(words.Length is <2 or >Longest||words.Any(word=>word.Contains('.')||word.Contains('\\')||word.Contains('/'))||known(string.Join(' ',words)))return null;

        string first=DictationText.Letters(words[0]);
        var verbs=Verbs.Select(verb=>(Verb:verb,Like:Likeness(first,DictationText.Letters(verb)))).Where(one=>one.Like>=Alike).OrderByDescending(one=>one.Like).Take(4);
        string[] rest=words[1..],mended=[..rest.Select(Mend)];
        string? found=null;double best=0;
        foreach(var (verb,like) in verbs)
        {
            foreach(string candidate in Endings())
            {
                string whole=verb+" "+candidate;
                if(like<=best||!known(whole))continue;
                (found,best)=(whole,like);
                break;
            }
        }
        return found is null||Ranking.Normalize(found)==Ranking.Normalize(string.Join(' ',words))?null:found;

        // The name of an application first; then the words that sound like something Scout moves, and last as it was said.
        IEnumerable<string> Endings()
        {
            if(Name(rest) is {} name)yield return name;
            // «Pon crom a la izquierda»: the name is before the place.
            for(int cut=1;cut<rest.Length;cut++)
                if(DictationText.Letters(rest[cut]) is "a" or "al" or "en"&&Name(rest[..cut]) is {} placed)yield return placed+" "+string.Join(' ',mended[cut..]);
            if(!mended.SequenceEqual(rest))yield return string.Join(' ',mended);
            yield return string.Join(' ',rest);
        }
        string? Name(string[] said)
        {
            string bare=string.Join(' ',said.SkipWhile(word=>DictationText.Letters(word) is "el" or "la" or "a" or "al" or "de"));
            if(bare.Length<3)return null;
            string opened=DictationText.FixAppNames("abre "+bare,names);
            string meant=opened.StartsWith("abre ",StringComparison.OrdinalIgnoreCase)?opened[5..]:bare;
            return names.FirstOrDefault(name=>Ranking.Normalize(name)==Ranking.Normalize(meant))??(Ranking.Normalize(meant)!=Ranking.Normalize(bare)?meant:null);
        }
    }

    /// <summary>The order as it is asked back: «sube el volumen» is «Subir el volumen».</summary>
    internal static string Asked(string order)
    {
        int space=order.IndexOf(' ');
        string verb=space<0?order:order[..space],said=Asks.TryGetValue(verb,out string? known)?known:Verbs.Contains(verb)?verb+"r":verb;
        return char.ToUpperInvariant(said[0])+said[1..]+(space<0?"":order[space..]);
    }

    /// <summary>What was answered to the question, or null when it is something else.</summary>
    internal static GuessAnswer? Answer(string said)=>string.Join(' ',said.Split(' ',StringSplitOptions.RemoveEmptyEntries).Select(DictationText.Letters).Where(word=>word.Length>0&&word is not ("por" or "favor" or "gracias" or "please"))) switch
    {
        "si" or "sip" or "si si" or "si claro" or "si hazlo" or "claro" or "claro que si" or "hazlo" or "eso" or "eso es" or "asi es" or "dale" or "ok" or "okay" or "va" or "exacto" or "correcto" or "yes" or "yeah" or "do it" or "sure"=>GuessAnswer.Yes,
        "no" or "nop" or "no no" or "nada" or "no nada" or "cancela" or "cancelar" or "dejalo" or "olvidalo" or "nope" or "cancel" or "never mind"=>GuessAnswer.No,
        "buscalo" or "busca" or "buscar" or "no buscalo" or "search" or "search it"=>GuessAnswer.Search,
        _=>null
    };

    static string Mend(string word)
    {
        string heard=DictationText.Letters(word);
        if(heard.Length<4||Things.Any(one=>DictationText.Letters(one)==heard))return word;
        var (thing,like)=Things.Select(one=>(one,Likeness(heard,DictationText.Letters(one)))).MaxBy(one=>one.Item2);
        return like>=Alike?thing:word;
    }

    /// <summary>From 0 to 1, by the letters or by how they sound, whichever is closer.</summary>
    internal static double Likeness(string heard,string meant)
    {
        return Math.Max(Close(heard,meant),Close(Sound(heard),Sound(meant)));
        static double Close(string a,string b)=>a.Length==0||b.Length==0?0:1-(double)Distance(a,b)/Math.Max(a.Length,b.Length);
        static string Sound(string word)=>DictationText.Sound(word).Replace('x','s').Replace("ll","i");
    }

    static int Distance(string a,string b)
    {
        var row=Enumerable.Range(0,b.Length+1).ToArray();
        for(int i=1;i<=a.Length;i++)
        {
            int corner=row[0];row[0]=i;
            for(int j=1;j<=b.Length;j++)(corner,row[j])=(row[j],Math.Min(Math.Min(row[j],row[j-1])+1,corner+(a[i-1]==b[j-1]?0:1)));
        }
        return row[b.Length];
    }
}
