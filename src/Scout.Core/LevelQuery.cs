using System.Globalization;

namespace Scout.Core;

/// <summary>The words that ask for the volume or the brightness, and nothing else: «vol», «brillo 40», «volume to 60», «sube el volumen al setenta».</summary>
/// <param name="Term">What was written of the word.</param>
/// <param name="Value">The level that was asked for, from 0 to 100.</param>
/// <param name="Change">How much more or less was asked for, «un veinte por ciento más», when it was not a level.</param>
public sealed record LevelQuery(bool Brightness, string Term, int? Value, int? Change = null)
{
    static readonly string[] Volume = ["volumen", "volume"], Light = ["brillo", "brightness"];

    /// <summary>From here on it can hardly mean something else, so it goes before any other result.</summary>
    public bool Certain => Term.Length >= 3;

    /// <summary>The same words without the signs that slipped in, so the results are always the same.</summary>
    public string Text => Value is { } value ? Term + " " + value : Term;

    /// <summary>The level to set, from the one there is now.</summary>
    public int? Target(int now) => Value ?? (Change is { } change ? Math.Clamp(now + change, 0, 100) : null);

    public static LevelQuery? Parse(string text) => Named(text) ?? Ordered(text);

    /// <summary>A whole order with its level, as it is said. Without a level, «sube el volumen», it has its own row.</summary>
    static LevelQuery? Ordered(string text)
    {
        if (text.Length > 120 || SpokenLevel.Parse(text) is not { } order || !int.TryParse(order.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int level)) return null;
        string term = order.Brightness ? Light[0] : Volume[0];
        return order.Value[0] is '+' or '-' ? new(order.Brightness, term, null, level) : new(order.Brightness, term, level);
    }

    static LevelQuery? Named(string text)
    {
        // A key next to the one that was meant, as in «vol|», changes nothing.
        var words = Ranking.Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(word => word is ['-', >= '0' and <= '9', ..] ? word : word.Trim([.. word.Where(letter => !char.IsLetterOrDigit(letter))])).Where(word => word.Length > 0).ToArray();
        if (words.Length == 0 || words[0].Length < 2) return null;
        bool light = Light.Any(word => word.StartsWith(words[0], StringComparison.Ordinal));
        if (!light && !Volume.Any(word => word.StartsWith(words[0], StringComparison.Ordinal))) return null;
        var rest = words.Skip(words.Length > 1 && words[1] is ("al" or "a" or "to") ? 2 : 1).ToArray();
        if (rest.Length == 0) return new(light, words[0], null);
        // «brillo cien por ciento», as it is said.
        if (SpokenLevel.Number(rest) is { Words: > 0 } said && rest.Length == said.Words + SpokenLevel.Percent(rest.AsSpan(said.Words)))
            return new(light, words[0], said.Value);
        return rest.Length == 1 && int.TryParse(rest[0], out int level) && level is >= 0 and <= 100 ? new(light, words[0], level) : null;
    }

    /// <summary>The control already does what these rows would.</summary>
    public bool Covers(string commandId) => commandId.StartsWith(Brightness ? "brightness-" : "volume-", StringComparison.Ordinal);
}
