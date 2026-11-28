using System.Text.RegularExpressions;

namespace Scout.Core;

/// <summary>Chooses the OCR recognizer per page or image. Windows OCR cannot detect the
/// language and the user-profile default was the first profile language (en-US here), so
/// Spanish documents lost accents and one word in seven: on the owner's PDFs recall of
/// words of four or more letters was 87.1 % with en-US and 97.1 % with es-MX, accented
/// words 11.9 % against 99.7 %. Each recognizer's output is scored against the common
/// words of its own language; a recognizer reading another language finds few of them.</summary>
public static partial class OcrLanguageChoice
{
    static readonly Dictionary<string, HashSet<string>> Common = new(StringComparer.OrdinalIgnoreCase)
    {
        ["es"] = ["de", "la", "que", "el", "en", "y", "los", "del", "se", "las", "por", "un", "para", "con", "una", "su", "al", "es", "lo", "como", "más", "pero", "sus", "le", "ya", "o", "este", "sí", "porque", "esta", "entre", "cuando", "muy", "sin", "sobre", "también", "fue", "hay", "son", "están", "desde", "nos", "durante", "todos", "uno", "les", "ni", "contra", "otros", "ese", "eso", "ante", "ellos", "e", "esto", "mí", "antes", "algunos", "qué", "unos", "yo", "otro", "otras", "otra", "él", "tanto", "esa", "estos", "mucho", "quienes", "nada", "muchos", "cual", "poco", "ella", "estar", "estas", "algunas", "algo", "nosotros", "mediante", "según", "cómo", "dónde", "será", "debe", "pueden", "puede"],
        ["en"] = ["the", "of", "and", "to", "in", "is", "that", "for", "it", "with", "as", "was", "on", "be", "by", "this", "are", "from", "or", "an", "at", "which", "not", "have", "has", "can", "we", "their", "they", "these", "but", "were", "been", "its", "more", "also", "than", "other", "into", "such", "may", "between", "each", "our", "using", "used", "when", "there", "all", "one", "two", "both", "how", "what", "will", "would", "should", "could", "about", "after", "before", "through", "under", "over", "only", "most", "some", "any", "here", "where", "who", "whose", "then", "them", "do", "does", "did", "if", "so", "no", "you", "your"],
        ["pt"] = ["de", "a", "o", "que", "e", "do", "da", "em", "um", "para", "é", "com", "não", "uma", "os", "no", "se", "na", "por", "mais", "as", "dos", "como", "mas", "foi", "ao", "ele", "das", "tem", "à", "seu", "sua", "ou", "ser", "quando", "muito", "há", "nos", "já", "está", "também", "só", "pelo", "pela", "até", "isso", "ela", "entre", "era", "depois", "sem", "mesmo", "aos", "ter", "seus", "quem", "nas", "me", "esse", "eles", "estão", "você", "tinha", "foram", "essa", "num", "nem", "suas", "meu", "às", "minha", "têm", "numa", "pelos", "elas"],
        ["fr"] = ["de", "la", "le", "et", "les", "des", "en", "un", "du", "une", "que", "est", "pour", "qui", "dans", "a", "par", "plus", "pas", "au", "sur", "ne", "se", "ce", "il", "sont", "ou", "avec", "son", "aux", "d", "l", "été", "mais", "nous", "ces", "elle", "leur", "cette", "comme", "tout", "fait", "être", "ont", "deux", "entre", "aussi", "dont", "où", "lui", "très", "sans", "on", "même", "peut", "était"],
        ["de"] = ["der", "die", "und", "in", "den", "von", "zu", "das", "mit", "sich", "des", "auf", "für", "ist", "im", "dem", "nicht", "ein", "eine", "als", "auch", "es", "an", "werden", "aus", "er", "hat", "dass", "sie", "nach", "wird", "bei", "einer", "um", "am", "sind", "noch", "wie", "einem", "über", "einen", "so", "zum", "war", "haben", "nur", "oder", "aber", "vor", "zur", "bis", "mehr", "durch", "man", "sein", "wurde", "sei"],
        ["it"] = ["di", "e", "il", "la", "che", "in", "a", "per", "un", "del", "è", "non", "una", "le", "si", "da", "con", "i", "della", "al", "dei", "sono", "come", "gli", "ha", "anche", "nel", "più", "alla", "lo", "se", "delle", "ma", "nella", "o", "questo", "suo", "tra", "essere", "dalla", "loro", "sua", "stato", "quando", "degli", "dal", "ci", "molto", "fra", "sul", "può"],
    };

    [GeneratedRegex(@"[\p{L}]+", RegexOptions.CultureInvariant)]
    private static partial Regex WordRegex();

    /// <summary>Fewer words than this cannot tell languages apart; the first recognizer's
    /// reading is kept.</summary>
    public const int MinimumWords = 6;
    /// <summary>Running prose in its own recognizer's language scores well above this.</summary>
    public const double Confident = .18;

    public static int Words(string text) => WordRegex().Count(text);

    /// <summary>Share of the words of <paramref name="text"/> that are common words of
    /// <paramref name="languageTag"/> (primary subtag), or 0 for a language without a list.</summary>
    public static double Score(string text, string languageTag)
    {
        string primary = languageTag.Split('-')[0];
        if (!Common.TryGetValue(primary, out var common)) return 0;
        int total = 0, hits = 0;
        foreach (Match word in WordRegex().Matches(text))
        {
            total++;
            if (common.Contains(word.Value.ToLowerInvariant())) hits++;
        }
        return total == 0 ? 0 : (double)hits / total;
    }

    /// <summary>Whether a reading is clear enough that other recognizers need not run.</summary>
    public static bool Settled(string text, string languageTag) => Words(text) < MinimumWords || Score(text, languageTag) >= Confident;

    /// <summary>Index of the best reading; ties keep the earlier (preferred) recognizer.</summary>
    public static int Best(IReadOnlyList<(string LanguageTag, string Text)> readings)
    {
        int best = 0; double bestScore = double.MinValue;
        for (int i = 0; i < readings.Count; i++)
        {
            double score = Score(readings[i].Text, readings[i].LanguageTag);
            if (score > bestScore + 1e-9) { best = i; bestScore = score; }
        }
        return best;
    }
}
