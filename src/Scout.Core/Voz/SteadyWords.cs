using System;
using System.Collections.Generic;
using System.Linq;

namespace Scout.Core;

/// <summary>An engine that corrects itself while it hears writes a word one way and the next moment another. The bar shows a
/// word once two hearings in a row agree on it, and only the first one at once, so that it is seen that Scout is hearing.
/// What is already shown changes for the same reason alone.</summary>
public sealed class SteadyWords
{
    /// <summary>Two answers count as two hearings with this much new sound between them: 0.32 s, how often the engine goes
    /// over the phrase.</summary>
    public const int Between = 5120;

    string[] shown = [], before = [];
    long beforeAt;

    /// <param name="heard">Every word so far.</param>
    /// <param name="at">Samples heard until now.</param>
    public IReadOnlyList<string> Show(IReadOnlyList<string> heard, long at)
    {
        ArgumentNullException.ThrowIfNull(heard);
        if (heard.Count == 0 || at - beforeAt < Between && Alike(heard, before) == Math.Max(heard.Count, before.Length))
        {
            return shown;
        }

        int agreed = Alike(heard, before), same = Alike(heard, shown);
        before = [.. heard];
        beforeAt = at;
        if (same == shown.Length)
        {
            shown = [.. heard.Take(Math.Max(agreed, Math.Max(same, 1)))];
        }
        else if (agreed > same || agreed == heard.Count)
        {
            // Both hearings contradict what is shown. It does not get shorter while the rest is settled.
            shown = [.. heard.Take(Math.Max(agreed, shown.Length))];
        }

        return shown;
    }

    static int Alike(IReadOnlyList<string> one, IReadOnlyList<string> other)
    {
        int count = 0;
        while (count < one.Count && count < other.Count && DictationText.Letters(one[count]) == DictationText.Letters(other[count]))
        {
            count++;
        }

        return count;
    }
}
