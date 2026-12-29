using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Scout.Core;
namespace Scout;

/// <summary>What is said while thinking: «eh, este, abre el, abre el Excel», «pon a Molotov, no, mejor a Caifanes en Spotify». It leaves the
/// order that was meant, and only when Scout can carry it out; if not, the words stay as they were heard. No WPF, so it can be checked anywhere.</summary>
internal static partial class SpokenRepair
{
    const RegexOptions Loose=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
    const string Number=@"(?:\d+(?::\d+)?|un[ao]?|dos|tres|cuatro|cinco|seis|siete|ocho|nueve|diez|once|doce|trece|catorce|quince|dieci\w+|veint\w+|(?:treinta|cuarenta|cincuenta|sesenta|setenta|ochenta|noventa)(?: y \w+)?|cien(?:to)?)";
    const string Time=@"(?:(?:ma[ñn]ana |hoy |el (?:lunes|martes|mi[eé]rcoles|jueves|viernes|s[aá]bado|domingo) )?a las? "+Number+@"(?: (?:y (?:media|cuarto)|y "+Number+"|"+Number+@"))?(?: (?:de|en|por) la (?:ma[ñn]ana|tarde|noche))?|(?:en|dentro de) (?:"+Number+@" (?:minutos?|horas?|segundos?)|media hora|una hora)|el (?:lunes|martes|mi[eé]rcoles|jueves|viernes|s[aá]bado|domingo)|(?:ma[ñn]ana|hoy)(?= |$))";

    [GeneratedRegex(@"(?<![\p{L}\d])(?:e+h+|e+m+|m{2,}|ehm)(?![\p{L}\d])[\s,.…]*",Loose)]
    private static partial Regex Sounds();
    // «Abre este archivo» needs its word; before another article, or between commas, it was only a pause.
    [GeneratedRegex(@"(?<![\p{L}\d])este(?:\s*[,…]+\s*|\s+(?=(?:m[uú]sica|canci[oó]n|la|el|los|las|una?|a|al)\s))",Loose)]
    private static partial Regex Pauses();
    [GeneratedRegex(@"^este[\s,…]+(?=(?:abre|pon|sube|baja|busca|reproduce|cierra|activa|apaga|quita|pausa|recu[eé]rdame)\s)",Loose)]
    private static partial Regex Starts();
    [GeneratedRegex(@"^(?:(?:pues|bueno|o sea|a ver)[\s,…]+)+(?=\p{L}+[\s,])",Loose)]
    private static partial Regex Openings();
    // «Eh» and the «el» that was left hanging, as the dictation writes them: «E este abre él abre el Excel».
    [GeneratedRegex(@"^e[\s,.…]+(?=este[\s,.…])",Loose)]
    private static partial Regex Heard();
    [GeneratedRegex(@"(?<![\p{L}\d])él(?=[\s,.…]+(?:abre|pon|sube|baja|busca|reproduce|cierra|activa|apaga|quita|recu[eé]rdame)\s)",Loose)]
    private static partial Regex Hanging();
    /// <summary>«…no, mejor bájalo al veinte»: what it speaks of was said before.</summary>
    [GeneratedRegex(@"^(?<verb>s[uú]be|b[aá]ja|p[oó]n)l[oe]\s+(?=al?\s)",Loose)]
    private static partial Regex SameLevel();
    [GeneratedRegex(@"\b(?:volumen|brillo)\b",Loose)]
    private static partial Regex Level();
    [GeneratedRegex(@"^(?:ma[ñn]ana|hoy|el \p{L}+)(?=\s+a las?\s)",Loose)]
    private static partial Regex Day();
    [GeneratedRegex(@"\b(?<said>(?:abre|pon|sube|baja|busca|reproduce|cierra|activa|apaga|quita|recu[eé]rdame)(?:\s+[\p{L}\d]+){0,3})[\s,.…]+(?=\k<said>(?:\s|$))",Loose)]
    private static partial Regex Restarts();
    [GeneratedRegex(@"(?<![\p{L}\d])(?<said>el|de|en|al|un|que|a|los)[\s,…]+(?=\k<said>\s)",Loose)]
    private static partial Regex Twice();

    /// <summary>«sure» can hardly be part of a name; «maybe» may be, and then something else has to show that it is a correction.</summary>
    [GeneratedRegex(@"(?<before>[\s,.;…]+)(?:(?<sure>no[\s,.]+(?:no[\s,.]+)?(?:(?:perd[oó]n|espera|digo)[\s,.]+)?mejor|no[\s,.]+(?:perd[oó]n|espera|digo)|mejor dicho|quiero decir|quise decir)|(?<maybe>no|perd[oó]n|digo|espera|mejor|corrijo|m[aá]s bien))(?![\p{L}\d])(?<after>[\s,.;…]+)(?=\S)",Loose)]
    private static partial Regex Markers();
    [GeneratedRegex(@"(?:^|\s)(?:que|qu[eé]|qui[eé]n|c[oó]mo|lo|la|el|los|las|mi|te|me|se|si)$",Loose)]
    private static partial Regex Joined();
    [GeneratedRegex(@"^(?:a|al|la|las|el|los|de|del|en|un|una)(?=\s)",Loose)]
    private static partial Regex Anchor();
    [GeneratedRegex("^"+Number+"$",Loose)]
    private static partial Regex OnlyNumber();
    [GeneratedRegex("^"+Number+@"(?=\s|$)",Loose)]
    private static partial Regex FirstNumber();
    [GeneratedRegex(@"(?<![\p{L}\d])"+Number+@"(?![\p{L}\d])",Loose|RegexOptions.RightToLeft)]
    private static partial Regex LastNumber();
    [GeneratedRegex(@"(?<![\p{L}\d])"+Time,Loose|RegexOptions.RightToLeft)]
    private static partial Regex LastTime();
    [GeneratedRegex("^"+Time,Loose)]
    private static partial Regex FirstTime();
    [GeneratedRegex(@"\s+en\s+(?:spotify|apple music|you ?tube(?: music)?|google|mis \w+)$",Loose)]
    private static partial Regex Place();
    // Whatever is written down is theirs, word by word.
    [GeneratedRegex(@"^\W*(?:(?:oye|hey|scout|por favor)\W+)*(?:anota|an[oó]tame|apunta|ap[uú]ntame|toma nota|escribe)\b",Loose)]
    private static partial Regex Dictates();
    [GeneratedRegex(@"\brecu[eé]rda|\brecordatorio\b|\balarma\b|\bdespi[eé]rta",Loose)]
    private static partial Regex Reminds();
    [GeneratedRegex(@"^\W*(?:(?:oye|hey|scout|por favor)\W+)*(?:busca|b[uú]scame|buscar|encuentra|mu[eé]strame|ens[eé][nñ]ame)\s",Loose)]
    private static partial Regex Looks();
    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    /// <param name="titles">The applications that are installed.</param>
    internal static string Clean(string text,IReadOnlyCollection<string> titles)
    {
        if(text.Length is 0 or >200||Dictates().IsMatch(text))return text;
        string smooth=Smooth(text),best=Mend(smooth,titles)??smooth;
        if(best==text)return text;
        string named=DictationText.FixOrders(best,titles);
        return Understood(named,titles)||Looks().IsMatch(named)?named:text;
    }

    static string Smooth(string text)
    {
        string kept=Starts().Replace(Openings().Replace(Pauses().Replace(Sounds().Replace(Hanging().Replace(Heard().Replace(text,""),"el"),""),""),""),"").TrimStart(' ',',','.','…');
        for(int i=0;i<3&&Restarts().Replace(kept,"") is var next&&next!=kept;i++)kept=next;
        kept=Twice().Replace(kept,"");
        return kept==text?text:Spaces().Replace(kept," ").Trim();
    }

    static bool Understood(string text,IReadOnlyCollection<string> titles)
    {
        string plain=DictationText.ForSearch(text);
        return VoiceOrders.Understood(plain,titles)||WidgetOrders.Parse(plain) is {Whole:true,Order:not WidgetOrder.Web}||MusicOrder.Parse(plain) is not null||TimerText.Ordered(plain) is not null;
    }

    /// <summary>With each correction in the place of what it corrects; null when there was none.</summary>
    static string? Mend(string text,IReadOnlyCollection<string> titles)
    {
        string? mended=null;
        for(int from=0,round=0;round<4&&Markers().Match(text,from) is {Success:true} marker;round++)
        {
            if(Join(text[..marker.Index].TrimEnd(' ',',','.',';','…'),text[(marker.Index+marker.Length)..],marker,titles) is {} joined){mended=text=joined;from=0;}
            else from=marker.Index+Math.Max(1,marker.Length-marker.Groups["after"].Length);
        }
        return mended;
    }

    static string? Join(string first,string second,Match marker,IReadOnlyCollection<string> titles)
    {
        string[] words=first.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        int verb=OrderText.VerbAt(words,called:true);
        bool looks=Looks().IsMatch(first+" "),reminds=Reminds().IsMatch(first);
        bool whole=Understood(first,titles);
        if(verb<0&&!looks&&!reminds&&!whole)return null;
        bool sure=marker.Groups["sure"].Success,apart=marker.Groups["before"].Value.Contains(',')&&marker.Groups["after"].Value.Contains(',');
        // «La que no me gusta», «lo mejor de Queen»: it belongs to the sentence.
        if(!apart&&Joined().IsMatch(first))return null;
        // A whole order after the correction takes the place of the first one.
        if(SameLevel().Match(second) is {Success:true} same&&Level().Match(first) is {Success:true} level)
            return same.Groups["verb"].Value.ToLowerInvariant().Replace('ú','u').Replace('á','a').Replace('ó','o')+" el "+level.Value+" "+second[same.Length..];
        if((!looks||sure||apart)&&Understood(second,titles)&&OrderText.VerbAt(second.Split(' ',StringSplitOptions.RemoveEmptyEntries),called:true)==0)return second;
        if(reminds)
        {
            if(FirstTime().Match(second) is not {Success:true} now||LastTime().Match(first) is not {Success:true} before)return null;
            string rest=second[now.Length..].TrimStart(' ',',');
            // «Mañana a las tres, perdón, a las cuatro»: the day is still the same.
            string day=Day().Match(before.Value) is {Success:true} said&&!Day().IsMatch(now.Value)&&now.Value.StartsWith("a la",StringComparison.OrdinalIgnoreCase)?said.Value+" ":"";
            return (first[..before.Index]+day+now.Value+(rest.Length>0?" "+rest:first[(before.Index+before.Length)..])).Trim();
        }
        if(words.Length<=Math.Max(verb,0)+1)return null; // Nothing had been asked for yet.
        int start=first.IndexOf(words[Math.Max(verb,0)],StringComparison.Ordinal)+words[Math.Max(verb,0)].Length+1;
        if(OnlyNumber().IsMatch(second.Trim(' ','.')))
            return LastNumber().Match(first) is {Success:true} old?first[..old.Index]+second.Trim(' ','.')+first[(old.Index+old.Length)..]:null;
        int cut=-1;
        if(Anchor().Match(second) is {Success:true} anchor)
        {
            var again=new Regex(@"(?<!\S)"+anchor.Value+@"(?!\S)",Loose|RegexOptions.RightToLeft).Match(first);
            if(again.Success&&again.Index>=start)cut=again.Index;
        }
        else if(FirstNumber().IsMatch(second)&&LastNumber().Match(first) is {Success:true} number)cut=number.Index;
        // «El amor no el dolor» may be a song.
        if(cut>=0&&!sure&&!apart&&MusicOrder.Parse(first+" en Spotify") is not null&&Anchor().Match(second) is {Success:true,Value:var one}&&one.ToLowerInvariant() is not ("a" or "en" or "de"))return null;
        if(cut<0&&whole&&(sure||apart)&&Understood(second,titles))return second;
        // Without anything in common, only what can be nothing but a correction replaces all that was asked for.
        if(cut<0&&(sure||apart)&&Place().Match(" "+second) is not {Success:true,Index:0})cut=start;
        if(cut<0)return null;
        string place=Place().Match(first) is {Success:true} where&&where.Index>=cut&&!Place().IsMatch(second.TrimEnd('.'))?where.Value:"";
        return first[..cut]+second.TrimEnd('.')+place;
    }
}
