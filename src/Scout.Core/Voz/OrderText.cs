using System.Globalization;

namespace Scout.Core;

/// <summary>The same order said in other ways: «¿puedes abrir Word?», «quiero que subas el brillo», «baja el volumen, por favor».
/// It is left as the plain order the rules know, and anything that is not an order is left as it is.</summary>
public static class OrderText
{
    // Every way of saying the verb, after the one the rules know.
    static readonly Dictionary<string, string> Verbs = new[]
    {
        "abre abrir abras abra abres abreme abrirme", "sube subir subas suba subes subele subirle", "baja bajar bajes baje bajas bajale bajarle",
        "aumenta aumentar aumentes aumente aumentas", "disminuye disminuir disminuyas disminuya", "reduce reducir reduzcas reduzca", "pon poner pongas ponga pones ponme ponerme ponle ponerle",
        "quita quitar quites quite quitas quitale quitarle", "activa activar actives active activas activame", "desactiva desactivar desactives desactive desactivas",
        "enciende encender enciendas encienda enciendes", "prende prender prendas prenda prendes", "apaga apagar apagues apague apagas apagame",
        "silencia silenciar silencies silencie silencias", "pausa pausar pauses pause pausas", "deten detener detengas detenga detienes", "para parar pares pare paras",
        "reanuda reanudar reanudes reanude reanudas", "continua continuar continues continue", "sigue seguir sigas siga sigues", "reproduce reproducir reproduzcas reproduzca reproduces",
        "cierra cerrar cierres cierre cierras", "bloquea bloquear bloquees bloquee bloqueas", "reinicia reiniciar reinicies reinicie reinicias", "suspende suspender suspendas suspenda suspendes",
        "hiberna hibernar hibernes hiberne hibernas", "cambia cambiar cambies cambie cambias", "busca buscar busques busque buscas buscame buscarme", "encuentra encontrar encuentres encuentre encuentras",
        "muestra mostrar muestres muestre muestras muestrame mostrarme", "inicia iniciar inicies inicie inicias", "ejecuta ejecutar ejecutes ejecute ejecutas", "lanza lanzar lances lance lanzas",
        "vacia vaciar vacies vacie vacias", "limpia limpiar limpies limpie limpias", "borra borrar borres borre borras", "elimina eliminar elimines elimine eliminas", "envia enviar envies envie envias", "manda mandar mandes mande mandas",
        "minimiza minimizar minimices minimice minimizas", "maximiza maximizar maximices maximice maximizas",
        "open", "close", "turn", "set", "raise", "lower", "increase", "decrease", "dim", "mute", "unmute", "pause", "play", "stop", "lock", "restart", "find", "search", "launch", "start"
    }.Select(line => line.Split(' ')).SelectMany(forms => forms.Select(form => (form, forms[0]))).DistinctBy(pair => pair.form).ToDictionary(pair => pair.form, pair => pair.Item2, StringComparer.Ordinal);

    // What is said before an order without being part of it.
    static readonly HashSet<string> Leads = new(StringComparer.Ordinal)
    {
        "por", "favor", "porfa", "porfavor", "oye", "hey", "hola", "ok", "okay", "puedes", "podrias", "puede", "podria", "quiero", "quisiera", "necesito", "gustaria", "me", "que", "ahora", "bueno", "entonces", "y",
        "please", "can", "could", "would", "you", "i", "want", "need", "to"
    };

    static readonly string[][] Endings = [["por", "favor"], ["porfa"], ["porfavor"], ["please"], ["gracias"], ["ahora"], ["ya"], ["now"]];

    static readonly char[] Signs = [' ', ',', '.', ';', ':', '!', '?', '¡', '¿', '…'];

    /// <summary>The bare word: no signs around it, no accents, no capitals.</summary>
    internal static string Word(string word) => Ranking.Normalize(word.Trim(Signs));

    /// <summary>How many words come before the verb of an order, or -1 when there is no order after them.</summary>
    /// <param name="called">Whether Scout may have been called by its name first.</param>
    public static int VerbAt(string[] words, bool called = false)
    {
        for (int i = 0; i < words.Length; i++)
        {
            string word = Word(words[i]);
            if (Verbs.ContainsKey(word)) return i;
            if (called && word == "scout") continue;
            if (!Leads.Contains(word)) return -1;
            // «Por qué baja el volumen» asks, and «que» only joins what is wanted to who wants it.
            if (word == "por" && (i + 1 >= words.Length || Word(words[i + 1]) != "favor") || word == "que" && (i == 0 || words[i].Contains('é'))) return -1;
        }
        return -1;
    }

    // Alone they do nothing, unlike «pausa» or «silencia»; and what is written down is not an order of the ones above.
    static readonly HashSet<string> Asking = new(StringComparer.Ordinal) { "abre", "busca", "encuentra", "muestra", "pon", "open", "find", "search" };
    static readonly HashSet<string> Writing = new(StringComparer.Ordinal) { "anota", "anotame", "apunta", "apuntame", "recuerdame", "avisame" };
    static readonly HashSet<string> Hanging = new(StringComparer.Ordinal) { "de", "del", "el", "la", "los", "las", "un", "una", "al", "a", "en", "con", "que", "y", "por", "para", "mi", "mis", "the", "to", "in", "of", "and", "my" };

    /// <summary>An order that was left halfway beyond doubt: «Abre», «Anota que», «Sube el volumen al».</summary>
    public static bool Halfway(string text)
    {
        string[] words = [.. text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(word => Word(word).Length > 0)];
        int verb = VerbAt(words, called: true);
        bool writes = false;
        if (verb < 0)
        {
            verb = Array.FindIndex(words, word => !(Word(word) is "scout" or "por" or "favor" || Leads.Contains(Word(word)) && Word(word) != "que"));
            writes = verb >= 0 && Writing.Contains(Word(words[verb]));
            if (!writes) return false;
        }

        return verb == words.Length - 1 ? writes || Asking.Contains(Verbs[Word(words[verb])]) : Hanging.Contains(Word(words[^1]));
    }

    /// <summary>Where the order ends, without the «por favor» or the «gracias» that follow it.</summary>
    /// <param name="least">Words that stay in any case.</param>
    internal static int EndOf(string[] words, int least)
    {
        int end = words.Length;
        while (Endings.FirstOrDefault(ending => end - ending.Length >= least && ending.SequenceEqual(words[(end - ending.Length)..end].Select(Word))) is { } found)
            end -= found.Length;
        return end;
    }

    public static string Plain(string text)
    {
        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int verb = VerbAt(words);
        // The verb alone says nothing, and an infinitive or «cierre de mes» at the start may be the name of a document.
        if (verb < 0 || verb == words.Length - 1) return text;
        int end = EndOf(words, verb + 2);
        // Said to «usted» it can only be an order; other forms, such as «cierre», are also names.
        bool formal = Word(words[verb]) is "abra" or "suba" or "ponga" or "apague" or "encienda";
        if (verb == 0 && end == words.Length && !formal) return text;
        var kept = words[verb..end];
        if (verb > 0 || formal) kept[0] = Verbs[Word(kept[0])];
        return string.Join(' ', kept).Trim(Signs);
    }
}

/// <summary>The level of the brightness or the volume that a whole sentence asks for, with the number in digits or in words:
/// «sube el brillo al cien por ciento», «baja el volumen a la mitad», «más brillo».</summary>
/// <param name="Value">«73» for that level, «+20» or «-20» for that much more or less, «up» or «down» for one step.</param>
public sealed record SpokenLevel(bool Brightness, string Value)
{
    static readonly Dictionary<string, int> Numbers = new(StringComparer.Ordinal)
    {
        ["cero"] = 0, ["uno"] = 1, ["dos"] = 2, ["tres"] = 3, ["cuatro"] = 4, ["cinco"] = 5, ["seis"] = 6, ["siete"] = 7, ["ocho"] = 8, ["nueve"] = 9, ["diez"] = 10,
        ["once"] = 11, ["doce"] = 12, ["trece"] = 13, ["catorce"] = 14, ["quince"] = 15, ["dieciseis"] = 16, ["diecisiete"] = 17, ["dieciocho"] = 18, ["diecinueve"] = 19, ["veinte"] = 20,
        ["veintiuno"] = 21, ["veintiun"] = 21, ["veintidos"] = 22, ["veintitres"] = 23, ["veinticuatro"] = 24, ["veinticinco"] = 25, ["veintiseis"] = 26, ["veintisiete"] = 27, ["veintiocho"] = 28, ["veintinueve"] = 29,
        ["treinta"] = 30, ["cuarenta"] = 40, ["cincuenta"] = 50, ["sesenta"] = 60, ["setenta"] = 70, ["ochenta"] = 80, ["noventa"] = 90, ["cien"] = 100, ["ciento"] = 100,
        ["zero"] = 0, ["one"] = 1, ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5, ["six"] = 6, ["seven"] = 7, ["eight"] = 8, ["nine"] = 9, ["ten"] = 10, ["fifteen"] = 15, ["twenty"] = 20,
        ["thirty"] = 30, ["forty"] = 40, ["fifty"] = 50, ["sixty"] = 60, ["seventy"] = 70, ["eighty"] = 80, ["ninety"] = 90, ["hundred"] = 100
    };

    static readonly HashSet<string> Up = new(StringComparer.Ordinal) { "sube", "subele", "subeme", "subelo", "subir", "aumenta", "aumentale", "aumentar", "mas", "raise", "increase", "more" };
    static readonly HashSet<string> Down = new(StringComparer.Ordinal) { "baja", "bajale", "bajame", "bajalo", "bajar", "disminuye", "disminuir", "reduce", "reducir", "menos", "lower", "decrease", "dim", "less" };
    static readonly HashSet<string> Set = new(StringComparer.Ordinal) { "pon", "ponle", "ponme", "poner", "deja", "dejame", "dale", "quiero", "cambia", "ajusta", "set", "turn", "put", "make" };
    // With these, a level is what is being looked for or what is not wanted.
    static readonly HashSet<string> NoOrder = new(StringComparer.Ordinal) { "no", "nunca", "sin", "busca", "buscar", "buscame", "encuentra", "que", "cual", "cuanto", "como", "donde", "por", "find", "search", "what", "how", "never", "dont", "don't", "not" };

    /// <summary>A number from 0 to 100, in digits or in words, and how many words it takes. 0 words when there is none.</summary>
    internal static (int Value, int Words) Number(ReadOnlySpan<string> words)
    {
        if (words.Length == 0) return default;
        string first = words[0].TrimEnd('%');
        if (int.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out int digits)) return digits <= 100 ? (digits, 1) : default;
        if (first == "one" && words.Length > 1 && words[1] == "hundred") return (100, 2);
        if (!Numbers.TryGetValue(first, out int value)) return default;
        if (value is < 20 or > 90 || value % 10 != 0) return (value, 1);
        // «setenta y cinco», «seventy five»
        int unit = words.Length > 1 && words[1] == "y" ? 2 : 1;
        if (words.Length > unit && Numbers.TryGetValue(words[unit], out int ones) && ones is > 0 and < 10) return (value + ones, unit + 1);
        return (value, 1);
    }

    static string? Joined(string word) => new[] { 1, 2 }.Select(skip => word[skip..].Replace("beint", "veint"))
        .FirstOrDefault(rest => Numbers.TryGetValue(rest, out int value) && value >= 10);

    /// <summary>«por ciento», «%» or nothing: how many of the words they are.</summary>
    internal static int Percent(ReadOnlySpan<string> words) => words switch
    {
        ["%" or "porciento" or "percent", ..] => 1,
        ["por", "ciento" or "cien", ..] => 2,
        _ => 0
    };

    public static SpokenLevel? Parse(string text)
    {
        string[] words = [.. OrderText.Plain(text).Replace("%", " % ").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(OrderText.Word).Where(word => word.Length > 0)];
        words = words[..OrderText.EndOf(words, 2)];
        int noun = Array.FindIndex(words, word => word is "brillo" or "brightness" or "volumen" or "volume");
        // «Baja el brío a la mitad»: after the verb and its article, almost the word is the word.
        if (noun < 0 && words.Length > 2 && (Up.Contains(words[0]) || Down.Contains(words[0]) || Set.Contains(words[0])) && words[1] is "el" or "al" or "del")
        {
            string? meant = words[2] is "brio" or "bri" or "bril" or "brillon" or "bebillo" or "orillo" ? "brillo" : words[2] is "golmen" or "columen" ? "volumen" : new[] { "brillo", "volumen" }.FirstOrDefault(word => words[2][0] is 'b' or 'v' && Ranking.IsWithinOneTypo(word, words[2]));
            if (meant is not null) words[noun = 2] = meant;
        }
        if (noun < 0 || noun > 6) return null;
        bool light = words[noun][0] == 'b';

        // Before the noun: which way, if it is said.
        int way = 0;
        bool known = false, whole = false, unknown = false;
        for (int i = 0; i < noun; i++)
        {
            string word = words[i];
            if (NoOrder.Contains(word)) return null;
            if (word == "turn" && noun + 1 < words.Length && words[noun + 1] is "up" or "down") way = words[noun + 1] == "up" ? 1 : -1;
            if (Up.Contains(word) || word == "up" && i > 0) way = 1;
            else if (Down.Contains(word) || word == "down" && i > 0) way = -1;
            else if (Set.Contains(word)) known = true;
            else if (word == "todo") whole = true;
            else if (word is "un" or "poco" or "bit" or "little" or "a" or "el" or "al" or "del" or "de" or "en" or "la" or "the" or "of" or "nivel") { }
            // One word that was not understood does not hide a level that was: «con el brillo al setenta».
            else if (i == 0 && (noun == 1 || noun == 2 && words[1] is "el" or "al")) unknown = true;
            else return null;
        }

        // After it: of what, and how much.
        ReadOnlySpan<string> rest = words.AsSpan(noun + 1);
        if (rest is ["up" or "down", ..]) { way = rest[0] == "up" ? 1 : -1; rest = rest[1..]; }
        if (rest is ["de" or "del" or "of", "la" or "mi" or "the" or "my", "pantalla" or "computadora" or "compu" or "laptop" or "equipo" or "screen" or "computer" or "musica" or "sonido" or "music", ..]) rest = rest[3..];
        else if (rest is ["del", "equipo" or "sonido" or "sistema", ..]) rest = rest[2..];
        string? asked = null;
        if (rest is ["un" or "a", "poco" or "poquito" or "bit" or "little", ..]) rest = rest[2..];
        else if (rest is ["mas" or "menos"]) { way = rest[0] == "mas" ? 1 : -1; rest = []; }
        else if (way != 0 && rest is ["un" or "otro", ..] && Number(rest[1..]) is { Words: > 0 } step)
        {
            asked = (way > 0 ? "+" : "-") + step.Value.ToString(CultureInfo.InvariantCulture);
            rest = rest[(1 + step.Words)..];
            rest = rest[Percent(rest)..];
        }
        else
        {
            bool to = rest is ["al" or "a" or "en" or "el" or "to" or "at" or "hasta", ..];
            if (to) rest = rest[1..];
            if (rest is ["el" or "la" or "un" or "al" or "a" or "the", ..]) rest = rest[1..];
            // «Al» is so short that it is heard as almost anything: «sube el volumen de setenta», «pon el brillo hay quince por ciento».
            // With the verb and a number that ends the sentence, it is clear without it.
            else if (!to && rest.Length > 1 && rest[0].Length <= 3 && rest[0] is not ("mas" or "no" or "por" or "sin" or "y") && Number(rest[1..]) is { Words: > 0 } next
                && Percent(rest[(1 + next.Words)..]) is var signs && 1 + next.Words + signs == rest.Length && (known || way != 0 || unknown && signs > 0))
            {
                rest = rest[1..];
                to = true;
            }
            // Or it is joined to the number: «albeinte», «asesenta».
            else if (!to && (known || way != 0) && rest is [{ Length: > 5 } joined, ..] && Joined(joined) is { } apart)
            {
                words[^rest.Length] = apart;
            }
            if (Number(rest) is { Words: > 0 } number)
            {
                // «Manga volumen 3» is a book.
                if (unknown && !to) return null;
                asked = number.Value.ToString(CultureInfo.InvariantCulture);
                rest = rest[number.Words..];
                // The end of a sentence is what gets lost: «treinta y…»
                if (rest is ["y"]) rest = [];
                rest = rest[Percent(rest)..];
            }
            else if (to && rest is [{ } edge])
            {
                asked = edge is "maximo" or "maxima" or "tope" or "full" or "max" or "maximum" || edge.Length > 1 && "maximo".StartsWith(edge, StringComparison.Ordinal) ? "100"
                    : edge is "minimo" or "minima" or "min" or "minimum" || edge.Length > 1 && "minimo".StartsWith(edge, StringComparison.Ordinal) ? "0"
                    : edge is "mitad" or "mita" or "medio" or "half" ? "50" : null;
                if (asked is not null) rest = [];
            }
            else if (rest is ["maximo" or "full"]) { asked = "100"; rest = []; }
            else if (rest is ["minimo"]) { asked = "0"; rest = []; }
        }
        if (rest.Length > 0) return null;
        if (asked is null && whole && way >= 0) asked = "100";
        if (asked is not null) return known || unknown || way != 0 || whole || noun == 0 || words[0] is "el" ? new(light, asked) : null;
        return way == 0 ? null : new(light, way > 0 ? "up" : "down");
    }
}
