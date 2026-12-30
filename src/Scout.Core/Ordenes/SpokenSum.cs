using System.Globalization;

namespace Scout.Core;

/// <summary>A sum said as a person says it: «¿cuánto es 240 por 12?», «el 15 por ciento de 320», «cuánto es doscientos entre cinco».
/// Only when the whole text says it; with one more word it is a search.</summary>
public static class SpokenSum
{
    static readonly string[][] Leads =
    [
        ["dime", "cuanto", "es"], ["cuanto", "es"], ["cuanto", "son"], ["cuantos", "son"], ["cuanto", "da"], ["cuanto", "seria"], ["cuanto", "sale"], ["a", "cuanto", "equivale"], ["a", "cuanto", "equivalen"],
        ["calcula"], ["calculame"], ["calcular"], ["convierte"], ["convertir"], ["pasa"], ["how", "much", "is"], ["how", "much", "are"], ["what", "is"], ["whats"], ["what's"], ["calculate"], ["convert"]
    ];

    static readonly Dictionary<string, int> Small = new(StringComparer.Ordinal)
    {
        ["cero"] = 0, ["un"] = 1, ["uno"] = 1, ["una"] = 1, ["dos"] = 2, ["tres"] = 3, ["cuatro"] = 4, ["cinco"] = 5, ["seis"] = 6, ["siete"] = 7, ["ocho"] = 8, ["nueve"] = 9, ["diez"] = 10,
        ["once"] = 11, ["doce"] = 12, ["trece"] = 13, ["catorce"] = 14, ["quince"] = 15, ["dieciseis"] = 16, ["diecisiete"] = 17, ["dieciocho"] = 18, ["diecinueve"] = 19, ["veinte"] = 20,
        ["veintiun"] = 21, ["veintiuno"] = 21, ["veintiuna"] = 21, ["veintidos"] = 22, ["veintitres"] = 23, ["veinticuatro"] = 24, ["veinticinco"] = 25, ["veintiseis"] = 26, ["veintisiete"] = 27, ["veintiocho"] = 28, ["veintinueve"] = 29
    };
    static readonly Dictionary<string, int> Tens = new(StringComparer.Ordinal)
    {
        ["treinta"] = 30, ["cuarenta"] = 40, ["cincuenta"] = 50, ["sesenta"] = 60, ["setenta"] = 70, ["ochenta"] = 80, ["noventa"] = 90
    };
    static readonly Dictionary<string, int> Hundreds = new(StringComparer.Ordinal)
    {
        ["cien"] = 100, ["ciento"] = 100, ["doscientos"] = 200, ["doscientas"] = 200, ["trescientos"] = 300, ["trescientas"] = 300, ["cuatrocientos"] = 400, ["cuatrocientas"] = 400, ["quinientos"] = 500, ["quinientas"] = 500,
        ["seiscientos"] = 600, ["seiscientas"] = 600, ["setecientos"] = 700, ["setecientas"] = 700, ["ochocientos"] = 800, ["ochocientas"] = 800, ["novecientos"] = 900, ["novecientas"] = 900
    };

    /// <summary>How the dictation hears «cuánto es»; a whole sum has to follow.</summary>
    static readonly string[][] HeardLeads =
    [
        ["uanto", "es"], ["anto", "es"], ["onto", "es"], ["cuanto", "les"], ["cuanto", "de"], ["cuanto", "que", "es"], ["cuanto", "que"], ["cuantos"], ["cuando", "es"], ["anto", "que", "es"], ["cuanto"]
    ];

    static string[] Split(string text) => [.. text.Replace("%", " % ").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(OrderText.Word).Where(word => word.Length > 0)];

    static bool Digits(string word) => word.Length > 0 && char.IsAsciiDigit(word[0]);

    /// <summary>A number in digits or in Spanish words, below a million, and how many words it takes. 0 words when there is none.</summary>
    public static (decimal Value, int Words) Number(ReadOnlySpan<string> words)
    {
        if (words.Length == 0) return default;
        if (Digits(words[0]))
        {
            if (Written(words[0]) is not { } written) return default;
            return words.Length > 1 && words[1] == "mil" && written < 1000 ? (written * 1000, 2) : (written, 1);
        }
        decimal value = BelowThousand(words, out int at);
        if (at < words.Length && words[at] == "mil")
        {
            at++;
            int rest = BelowThousand(words[at..], out int more);
            at += more;
            value = (value == 0 ? 1 : value) * 1000 + rest;
        }
        if (at == 0) return default;
        // «Tres punto cinco»
        if (at + 1 < words.Length && words[at] is "punto" or "coma")
        {
            int next = 0;
            string after = words[at + 1];
            int part = Digits(after) && after.All(char.IsAsciiDigit) && after.Length <= 4 ? int.Parse(after, CultureInfo.InvariantCulture) : -1;
            if (part >= 0) next = 1; else part = BelowThousand(words[(at + 1)..], out next);
            if (next > 0) return (decimal.Parse($"{value.ToString(CultureInfo.InvariantCulture)}.{(Digits(after) ? after : part.ToString(CultureInfo.InvariantCulture))}", CultureInfo.InvariantCulture), at + 1 + next);
        }
        return (value, at);
    }

    static int BelowThousand(ReadOnlySpan<string> words, out int taken)
    {
        int i = 0, value = 0;
        if (i < words.Length && Hundreds.TryGetValue(words[i], out int hundreds)) { value = hundreds; i++; }
        if (i < words.Length && Small.TryGetValue(words[i], out int small)) { value += small; i++; }
        else if (i < words.Length && Tens.TryGetValue(words[i], out int tens))
        {
            value += tens;
            i++;
            if (i + 1 < words.Length && words[i] == "y" && Small.TryGetValue(words[i + 1], out int unit) && unit is > 0 and < 10) { value += unit; i += 2; }
        }
        taken = i;
        return value;
    }

    /// <summary>A number as it is written, with a dot for its decimals. «1,250» and «1,234,567» group thousands, as in Mexico;
    /// «1.234.567» and «1.234,50» too. A single dot is always a decimal. Null when the marks make no number.</summary>
    internal static string? Plain(string word)
    {
        int comma = word.LastIndexOf(','), dot = word.LastIndexOf('.');
        if (comma < 0 && dot < 0) return word;
        if (comma >= 0 && dot >= 0)
        {
            // The last mark is the decimal one, and it appears once.
            char mark = comma > dot ? ',' : '.', other = comma > dot ? '.' : ',';
            int at = Math.Max(comma, dot);
            return word.IndexOf(mark) == at && Grouped(word[..at], other) ? word[..at].Replace(other.ToString(), "") + "." + word[(at + 1)..] : null;
        }
        char only = comma >= 0 ? ',' : '.';
        bool once = word.IndexOf(only) == word.LastIndexOf(only);
        if (Grouped(word, only) && (only == ',' || !once)) return word.Replace(only.ToString(), "");
        return once ? word.Replace(only, '.') : null;
    }

    static bool Grouped(string word, char mark)
    {
        string[] groups = word.Split(mark);
        return groups.Length > 1 && groups[0].Length is > 0 and <= 3 && groups[0][0] != '0' && groups.Skip(1).All(group => group.Length == 3);
    }

    static decimal? Written(string word) =>
        Plain(word) is { } plain && decimal.TryParse(plain, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal value) && value < 1_000_000_000_000m ? value : null;

    static ReadOnlySpan<string> WithoutLead(string[] words, out bool asked)
    {
        var lead = Leads.Concat(HeardLeads).FirstOrDefault(lead => words.Length > lead.Length && lead.SequenceEqual(words[..lead.Length]));
        asked = lead is not null;
        return lead is null ? words : words.AsSpan(lead.Length);
    }

    /// <summary>The same sum in signs, or null when it is not one.</summary>
    internal static string? Expression(string text)
    {
        string[] all = Split(text);
        if (all.Length is < 2 or > 24) return null;
        // «Doscientos» is heard as two words.
        if (all.Contains("cientos")) all = [.. string.Join(' ', all).Replace("estos cientos", "doscientos", StringComparison.Ordinal).Split(' ')];
        var words = WithoutLead(all, out bool asked);
        if (words.Length > 0 && words[0] == "=") words = words[1..];

        var parts = new List<string>();
        bool operation = false, percentOf = false, spelled = false;
        while (true)
        {
            if (words is ["el" or "la" or "the", ..]) words = words[1..];
            string before = "", after = "";
            if (words is ["mitad" or "half", "de" or "of", ..]) { after = " / 2"; words = words[2..]; operation = true; spelled = true; }
            else if (words is ["doble" or "twice", "de", ..]) { after = " * 2"; words = words[2..]; operation = true; spelled = true; }
            else if (words is ["raiz", "cuadrada", "de", ..]) { before = "sqrt("; after = ")"; words = words[3..]; operation = true; spelled = true; }
            else if (words is ["raiz", "de", ..]) { before = "sqrt("; after = ")"; words = words[2..]; operation = true; spelled = true; }
            else if (words is ["square", "root", "of", ..]) { before = "sqrt("; after = ")"; words = words[3..]; operation = true; spelled = true; }

            var (value, taken) = Number(words);
            if (taken == 0) return null;
            spelled |= !Digits(words[0]);
            string number = value.ToString(CultureInfo.InvariantCulture);
            words = words[taken..];

            int sign = PercentAt(words);
            if (sign > 0)
            {
                words = words[sign..];
                if (words is ["de" or "del" or "of", ..])
                {
                    percentOf = operation = true;
                    parts.Add(number + "% de");
                    words = words[1..];
                    continue;
                }
                // «200 más 15 por ciento» is said of the 200.
                if (parts is [var whole, "+" or "-"] && words.Length == 0) return asked || !spelled ? $"{whole} {parts[1]} {number}% de {whole}" : null;
                return null;
            }
            if (words is ["al", "cuadrado", ..]) { after = "^2" + after; words = words[2..]; operation = true; }
            else if (words is ["al", "cubo", ..]) { after = "^3" + after; words = words[2..]; operation = true; }
            else if (words is ["squared", ..]) { after = "^2" + after; words = words[1..]; operation = true; }
            parts.Add(before + number + after);
            if (words.Length == 0) break;

            var (symbol, length) = Operator(words, asked);
            if (length == 0) return null;
            parts.Add(symbol);
            operation = true;
            words = words[length..];
        }
        // In words and without asking, «uno más uno» may be the name of something.
        return operation && (asked || percentOf || !spelled) ? string.Join(' ', parts) : null;
    }

    static (string Symbol, int Words) Operator(ReadOnlySpan<string> words, bool asked) => words switch
    {
        ["mas" or "plus" or "+", ..] => ("+", 1),
        ["menos" or "minus" or "-", ..] => ("-", 1),
        ["multiplicado" or "multiplied", "por" or "by", ..] => ("*", 2),
        ["dividido" or "divided", "entre" or "por" or "by", ..] => ("/", 2),
        ["por" or "times" or "veces" or "*", ..] => ("*", 1),
        // Without asking, «1920 x 1080» is the size of a screen.
        ["x", ..] when asked => ("*", 1),
        ["entre" or "/", ..] => ("/", 1),
        _ => ("", 0)
    };

    /// <summary>«Por ciento» or «%»; followed by a number, «por ciento veinte» multiplies.</summary>
    static int PercentAt(ReadOnlySpan<string> words) => words switch
    {
        ["%" or "porciento" or "percent", ..] => 1,
        ["por", "ciento" or "cien"] => 2,
        ["por", "ciento" or "cien", var next, ..] when next is "de" or "del" => 2,
        _ => 0
    };

    /// <summary>«Convierte 30 grados centígrados a fahrenheit» as the converter reads it, or null.</summary>
    internal static string? Conversion(string text)
    {
        string[] all = Split(text);
        if (all.Length is < 4 or > 12) return null;
        var words = WithoutLead(all, out bool asked);
        var (value, taken) = Number(words);
        if (taken == 0 || words.Length == taken) return null;
        var units = new List<string>();
        foreach (string word in words[taken..])
            if (word is not ("grados" or "grado" or "degrees")) units.Add(word is "centigrados" or "centigrado" ? "celsius" : word);
        // «A cuánto» was already said; a plain conversion does not get here.
        return units.Count == 3 && (asked || units.Count != words.Length - taken) ? $"{value.ToString(CultureInfo.InvariantCulture)} {string.Join(' ', units)}" : null;
    }
}
