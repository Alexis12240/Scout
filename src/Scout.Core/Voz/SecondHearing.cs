using System;

namespace Scout.Core;

/// <summary>What was dictated is heard twice: by the engine that writes while the person speaks, and, once they stop, by a
/// larger one that has the whole phrase. This decides which of the two is believed.</summary>
public static class SecondHearing
{
    /// <summary>The careful engine never says that it heard nothing: from noise it makes up a phrase. It is not believed
    /// without words of the live one, nor when it wrote something that has little to do with them.</summary>
    /// <param name="understood">Whether Scout can carry out these words as they are.</param>
    public static string Choose(string? live, string? careful, Func<string, bool> understood)
    {
        ArgumentNullException.ThrowIfNull(understood);
        live = (live ?? "").Trim();
        careful = (careful ?? "").Trim();
        if (live.Length == 0 || careful.Length == 0) return live;
        if (understood(careful)) return careful;
        if (understood(live)) return live;
        string a = DictationText.Letters(live), b = DictationText.Letters(careful);
        return b.Length > 0 && DictationText.EditDistance(a, b) * 2 <= Math.Max(a.Length, b.Length) ? careful : live;
    }
}
