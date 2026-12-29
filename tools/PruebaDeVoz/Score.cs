using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Scout.VoiceTrial;

/// <summary>Compares what was heard with what was said, whichever way each engine writes the numbers.</summary>
internal static partial class Score
{
    static readonly Dictionary<string, int> Units = new()
    {
        ["uno"] = 1, ["dos"] = 2, ["tres"] = 3, ["cuatro"] = 4, ["cinco"] = 5, ["seis"] = 6, ["siete"] = 7, ["ocho"] = 8, ["nueve"] = 9, ["diez"] = 10,
        ["once"] = 11, ["doce"] = 12, ["trece"] = 13, ["catorce"] = 14, ["quince"] = 15, ["dieciseis"] = 16, ["diecisiete"] = 17, ["dieciocho"] = 18, ["diecinueve"] = 19,
        ["veinte"] = 20, ["veintiuno"] = 21, ["veintidos"] = 22, ["veintitres"] = 23, ["veinticuatro"] = 24, ["veinticinco"] = 25, ["veintiseis"] = 26, ["veintisiete"] = 27, ["veintiocho"] = 28, ["veintinueve"] = 29,
    };
    static readonly Dictionary<string, int> Tens = new() { ["treinta"] = 30, ["cuarenta"] = 40, ["cincuenta"] = 50, ["sesenta"] = 60, ["setenta"] = 70, ["ochenta"] = 80, ["noventa"] = 90 };
    static readonly Dictionary<string, int> Hundreds = new() { ["cien"] = 100, ["ciento"] = 100, ["doscientos"] = 200, ["trescientos"] = 300, ["cuatrocientos"] = 400, ["quinientos"] = 500 };

    [GeneratedRegex("[^a-z0-9 ]")] private static partial Regex Signs();
    [GeneratedRegex(@"\b(\d+) y cuarto\b")] private static partial Regex Quarter();
    [GeneratedRegex(@"\b(?:eh|este|em|mm)\b")] private static partial Regex Fillers();

    /// <summary>In lower case, without accents, signs or «eh», and with the numbers in figures.</summary>
    internal static string[] Words(string text)
    {
        string plain = string.Concat(text.ToLowerInvariant().Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark))
            .Replace("÷", " entre ").Replace("/", " entre ").Replace("%", " por ciento ");
        plain = Fillers().Replace(Signs().Replace(plain, " "), " ").Replace("you tube", "youtube").Replace("whats app", "whatsapp").Replace("lo fi", "lofi");
        string[] said = plain.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var words = new List<string>();
        for (int i = 0; i < said.Length; i++)
        {
            int value = 0, used = 0;
            if (Hundreds.TryGetValue(said[i], out int hundred)) { value = hundred; used = 1; }
            if (i + used < said.Length && Tens.TryGetValue(said[i + used], out int ten))
            {
                value += ten; used++;
                if (i + used + 1 < said.Length && said[i + used] == "y" && Units.TryGetValue(said[i + used + 1], out int unit) && unit < 10) { value += unit; used += 2; }
            }
            else if (i + used < said.Length && Units.TryGetValue(said[i + used], out int small)) { value += small; used++; }
            if (used == 0) { words.Add(said[i]); continue; }
            words.Add(value.ToString(CultureInfo.InvariantCulture));
            i += used - 1;
        }

        return Quarter().Replace(string.Join(' ', words), "$1 15").Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>Words that were changed, are missing or are too many.</summary>
    internal static int Wrong(string[] said, string[] heard)
    {
        var row = Enumerable.Range(0, heard.Length + 1).ToArray();
        for (int i = 1; i <= said.Length; i++)
        {
            int corner = row[0];
            row[0] = i;
            for (int j = 1; j <= heard.Length; j++)
            {
                int above = row[j];
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), corner + (said[i - 1] == heard[j - 1] ? 0 : 1));
                corner = above;
            }
        }

        return row[^1];
    }

    internal static bool Has(string[] heard, string key)
    {
        string whole = " " + string.Join(' ', heard) + " ";
        return key.Split('|').Any(way => whole.Contains(" " + string.Join(' ', Words(way)) + " ", StringComparison.Ordinal));
    }
}
