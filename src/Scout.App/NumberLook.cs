using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Scout;

/// <summary>Writes a number of Excel as its cell shows it: money, percentages, dates and hours.</summary>
internal static class NumberLook
{
    static readonly Dictionary<int, string> Known = new()
    {
        [0] = "General", [1] = "0", [2] = "0.00", [3] = "#,##0", [4] = "#,##0.00", [5] = "$#,##0;-$#,##0", [6] = "$#,##0;[Red]-$#,##0", [7] = "$#,##0.00;-$#,##0.00", [8] = "$#,##0.00;[Red]-$#,##0.00", [9] = "0%", [10] = "0.00%",
        [11] = "0.00E+00", [12] = "# ?/?", [13] = "# ??/??", [14] = "*short", [15] = "d-mmm-yy", [16] = "d-mmm", [17] = "mmm-yy", [18] = "h:mm AM/PM", [19] = "h:mm:ss AM/PM", [20] = "h:mm", [21] = "h:mm:ss", [22] = "*short h:mm",
        [37] = "#,##0;(#,##0)", [38] = "#,##0;[Red](#,##0)", [39] = "#,##0.00;(#,##0.00)", [40] = "#,##0.00;[Red](#,##0.00)", [41] = "#,##0;-#,##0;\"-\"", [42] = "$#,##0;-$#,##0;$\"-\"", [43] = "#,##0.00;-#,##0.00;\"-\"??", [44] = "$#,##0.00;-$#,##0.00;$\"-\"??",
        [45] = "mm:ss", [46] = "[h]:mm:ss", [47] = "mm:ss.0", [48] = "##0.0E+0", [49] = "@"
    };

    public static string Format(int id) => Known.GetValueOrDefault(id, "General");

    /// <returns>The text, and the colour that the format asks for, as six digits.</returns>
    public static (string Text, string? Color) Write(double value, string format, bool from1904, CultureInfo culture)
    {
        var sections = Split(format);
        int which = 0;
        bool plainSign = true;
        var conditions = sections.Select(Condition).ToList();
        if (conditions.Any(c => c is not null))
        {
            which = conditions.FindIndex(c => c is null || c(value));
            if (which < 0) return (General(value, culture), null);
        }
        else if (sections.Count > 1 && value < 0) { which = 1; plainSign = false; }
        else if (sections.Count > 2 && value == 0) which = 2;
        string? color = null;
        string section = Strip(sections[which], ref color);
        double shown = plainSign ? value : Math.Abs(value);
        if (section.Length == 0) return ("", color);
        if (section.Trim() is "General" or "GENERAL" or "@") return (General(shown, culture), color);
        if (section.StartsWith("*short", StringComparison.Ordinal)) return (Moment(value, from1904) is { } day ? day.ToString("d", culture) + (section.Length > 6 ? " " + day.ToString("H:mm", culture) : "") : General(value, culture), color);
        return (IsDate(section) ? Date(value, section, from1904, culture) : Number(shown, section, culture), color);
    }

    public static string General(double value, CultureInfo culture)
    {
        double size = Math.Abs(value);
        if (size != 0 && (size >= 1e11 || size < 1e-9)) return value.ToString("0.#####E+00", culture);
        int whole = size < 1 ? 1 : (int)Math.Floor(Math.Log10(size)) + 1;
        return value.ToString("0." + new string('#', Math.Clamp(10 - whole, 0, 9)), culture);
    }

    static List<string> Split(string format)
    {
        var parts = new List<string>();
        var part = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < format.Length; i++)
        {
            char c = format[i];
            if (c == '\\' && !quoted && i + 1 < format.Length) { part.Append(c).Append(format[++i]); continue; }
            if (c == '"') quoted = !quoted;
            if (c == ';' && !quoted) { parts.Add(part.ToString()); part.Clear(); } else part.Append(c);
        }
        parts.Add(part.ToString());
        return parts;
    }

    static Func<double, bool>? Condition(string section)
    {
        int open = section.IndexOf('[');
        while (open >= 0)
        {
            int close = section.IndexOf(']', open);
            if (close < 0) return null;
            string inside = section[(open + 1)..close];
            string sign = new(inside.TakeWhile(c => c is '<' or '>' or '=').ToArray());
            if (sign.Length > 0 && double.TryParse(inside[sign.Length..], NumberStyles.Float, CultureInfo.InvariantCulture, out double limit))
                return sign switch { "<" => v => v < limit, "<=" => v => v <= limit, ">" => v => v > limit, ">=" => v => v >= limit, "=" => v => v == limit, "<>" => v => v != limit, _ => null };
            open = section.IndexOf('[', close);
        }
        return null;
    }

    // Takes away what is between brackets and is not drawn, and leaves the sign of the money and the hours that go on counting.
    static string Strip(string section, ref string? color)
    {
        var text = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < section.Length; i++)
        {
            char c = section[i];
            if (c == '\\' && i + 1 < section.Length && !quoted) { text.Append(c).Append(section[++i]); continue; }
            if (c == '"') quoted = !quoted;
            if (c != '[' || quoted) { text.Append(c); continue; }
            int close = section.IndexOf(']', i);
            if (close < 0) break;
            string inside = section[(i + 1)..close];
            if (inside.StartsWith('$')) { int dash = inside.IndexOf('-'); text.Append('"').Append(dash < 0 ? inside[1..] : inside[1..dash]).Append('"'); }
            else if (inside.Length > 0 && inside.All(l => l is 'h' or 'H' or 'm' or 'M' or 's' or 'S')) text.Append('[').Append(inside.ToLowerInvariant()).Append(']');
            else color ??= inside.ToLowerInvariant() switch { "red" or "rojo" => "FF0000", "blue" or "azul" => "0000FF", "green" or "verde" => "00FF00", "white" => "FFFFFF", "yellow" => "FFFF00", "magenta" => "FF00FF", "cyan" => "00FFFF", "black" => "000000", _ => null };
            i = close;
        }
        return text.ToString();
    }

    static bool IsDate(string section)
    {
        bool quoted = false;
        for (int i = 0; i < section.Length; i++)
        {
            char c = section[i];
            if (c == '"') quoted = !quoted;
            else if (quoted) continue;
            else if (c is '\\' or '_' or '*') i++;
            else if (char.ToLowerInvariant(c) is 'd' or 'm' or 'y' or 'h' or 's') return true;
            else if (c is '0' or '#' or '?') return false;
        }
        return false;
    }

    static DateTime? Moment(double value, bool from1904)
    {
        // Excel believes that 1900 had a 29th of February.
        double days = from1904 ? value + 1462 : value < 60 ? value + 1 : value;
        return days is >= 0 and < 2958466 ? DateTime.FromOADate(days) : null;
    }

    static string Date(double value, string section, bool from1904, CultureInfo culture)
    {
        if (Moment(value, from1904) is not { } found) return new string('#', 6);
        // To the nearest thousandth, or 8:00 would be read as 7:59:59.
        var when = new DateTime((long)Math.Round(found.Ticks / 10000d) * 10000);
        bool noon = section.Contains("AM/PM", StringComparison.OrdinalIgnoreCase) || section.Contains("A/P", StringComparison.OrdinalIgnoreCase);
        var text = new StringBuilder();
        char last = ' ';
        for (int i = 0; i < section.Length;)
        {
            char c = section[i], low = char.ToLowerInvariant(c);
            if (c == '"') { int end = section.IndexOf('"', i + 1); if (end < 0) end = section.Length; text.Append(section[(i + 1)..end]); i = end + 1; continue; }
            if (c == '\\') { if (i + 1 < section.Length) text.Append(section[i + 1]); i += 2; continue; }
            if (c == '_') { text.Append(' '); i += 2; continue; }
            if (c == '*') { i += 2; continue; }
            if (c == '[')
            {
                int end = section.IndexOf(']', i);
                if (end < 0) break;
                string unit = section[(i + 1)..end];
                double days = Math.Abs(value);
                text.Append(Math.Floor((unit[0] == 'h' ? days * 24 : unit[0] == 'm' ? days * 1440 : days * 86400) + 1e-6).ToString(new string('0', unit.Length), culture));
                last = unit[0];
                i = end + 1;
                continue;
            }
            if (string.Compare(section, i, "AM/PM", 0, 5, StringComparison.OrdinalIgnoreCase) == 0) { text.Append(when.Hour < 12 ? "a. m." : "p. m."); i += 5; continue; }
            if (string.Compare(section, i, "A/P", 0, 3, StringComparison.OrdinalIgnoreCase) == 0) { text.Append(when.Hour < 12 ? "a" : "p"); i += 3; continue; }
            if (low is not ('d' or 'm' or 'y' or 'h' or 's'))
            {
                if (c == '0' && last == 's') { int zeros = section.Skip(i).TakeWhile(z => z == '0').Count(); text.Append((when.Millisecond / 1000d).ToString("." + new string('0', zeros), CultureInfo.InvariantCulture).TrimStart('0').TrimStart('.')); i += zeros; continue; }
                text.Append(c);
                i++;
                continue;
            }
            int count = 1;
            while (i + count < section.Length && char.ToLowerInvariant(section[i + count]) == low) count++;
            // An m after the hours, or before the seconds, is of minutes.
            bool minutes = low == 'm' && (last == 'h' || Following(section, i + count) == 's');
            text.Append(low switch
            {
                'y' => count <= 2 ? (when.Year % 100).ToString("00", culture) : when.Year.ToString("0000", culture),
                'd' => count switch { 1 => when.Day.ToString(culture), 2 => when.Day.ToString("00", culture), 3 => culture.DateTimeFormat.GetAbbreviatedDayName(when.DayOfWeek), _ => culture.DateTimeFormat.GetDayName(when.DayOfWeek) },
                'h' => (noon ? (when.Hour + 11) % 12 + 1 : when.Hour).ToString(count == 1 ? "0" : "00", culture),
                's' => when.Second.ToString(count == 1 ? "0" : "00", culture),
                _ when minutes => when.Minute.ToString(count == 1 ? "0" : "00", culture),
                _ => count switch { 1 => when.Month.ToString(culture), 2 => when.Month.ToString("00", culture), 3 => culture.DateTimeFormat.GetAbbreviatedMonthName(when.Month).TrimEnd('.'), 5 => culture.DateTimeFormat.GetMonthName(when.Month)[..1].ToUpper(culture), _ => culture.DateTimeFormat.GetMonthName(when.Month) }
            });
            last = low == 'm' && !minutes ? 'M' : low;
            i += count;
        }
        return text.ToString().Trim();

        static char Following(string section, int from)
        {
            for (int i = from; i < section.Length; i++) if (char.ToLowerInvariant(section[i]) is 'd' or 'm' or 'y' or 'h' or 's') return char.ToLowerInvariant(section[i]);
            return ' ';
        }
    }

    static string Number(double value, string section, CultureInfo culture)
    {
        // The literals are kept aside, so that only the shape of the number is read.
        var before = new StringBuilder();
        var after = new StringBuilder();
        var shape = new StringBuilder();
        int percents = 0;
        bool text = false;
        for (int i = 0; i < section.Length; i++)
        {
            char c = section[i];
            var into = shape.Length == 0 ? before : after;
            if (c == '"') { int end = section.IndexOf('"', i + 1); if (end < 0) end = section.Length; into.Append(section[(i + 1)..end]); i = end; }
            else if (c == '\\') { if (++i < section.Length) into.Append(section[i]); }
            else if (c == '_') { i++; into.Append(' '); }
            else if (c == '*') i++;
            else if (c is '0' or '#' or '?' or '.' or ',' && (shape.Length > 0 || c != ',')) shape.Append(c);
            else if (c is 'E' or 'e' && i + 1 < section.Length && section[i + 1] is '+' or '-' && shape.Length > 0) { shape.Append('E').Append(section[++i]); }
            else if (c == '/' && shape.Length > 0) return General(Math.Round(value, 4), culture);
            else if (c == '%') { percents++; into.Append('%'); }
            else if (c == '@') text = true;
            else into.Append(c);
        }
        for (int i = 0; i < percents; i++) value *= 100;
        string pattern = shape.ToString();
        if (pattern.Length == 0) return (before.ToString() + (text ? General(value, culture) : "")).Trim();
        bool spaced = pattern.Contains('?');
        pattern = pattern.Replace('?', '#');
        // A comma at the end divides by a thousand.
        int dot = pattern.IndexOf('.');
        string whole = dot < 0 ? pattern : pattern[..dot], rest = dot < 0 ? "" : pattern[dot..];
        while (whole.EndsWith(',')) { whole = whole[..^1]; value /= 1000; }
        while (rest.EndsWith(',')) { rest = rest[..^1]; value /= 1000; }
        bool grouped = whole.Contains(',');
        whole = whole.Replace(",", "");
        if (whole.Length == 0) whole = "#";
        if (grouped) whole = "#," + (whole.Length < 2 ? "#" + whole : whole);
        string written = Math.Abs(value).ToString(whole + rest.Replace(",", ""), culture);
        bool negative = value < 0 && written.Any(c => c is >= '1' and <= '9');
        string all = (negative ? "-" : "") + before + written + after;
        return spaced ? all.TrimEnd() : all.Trim();
    }
}
