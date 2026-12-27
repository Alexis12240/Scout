using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Scout.Glass;

/// <summary>Finds the searched words inside a text without minding capitals or accents, the way the search itself does.
/// No WPF, so it can be checked anywhere.</summary>
internal static class MatchFinder
{
    static readonly CompareInfo Rules = CultureInfo.InvariantCulture.CompareInfo;
    const CompareOptions Loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;

    /// <summary>Where each match starts and how long it is in this text, in order and without overlaps.</summary>
    internal static List<(int Start, int Length)> Find(string text, IReadOnlyList<string> terms)
    {
        var found = new List<(int Start, int Length)>();
        if (text.Length == 0) return found;
        bool plain = Ascii.IsValid(text);
        foreach (string term in terms.Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string needle = plain ? WithoutAccents(term) : term;
            for (int at = 0; at < text.Length;)
            {
                int hit = Next(text, at, needle, plain, out int length);
                if (hit < 0) break;
                found.Add((hit, length));
                at = hit + length;
            }
        }
        if (found.Count < 2) return found;
        found.Sort();
        // Two terms over the same letters are one match: they would be painted and counted twice.
        var merged = new List<(int Start, int Length)>(found.Count);
        foreach (var hit in found)
            if (merged.Count > 0 && hit.Start < merged[^1].Start + merged[^1].Length)
                merged[^1] = (merged[^1].Start, Math.Max(merged[^1].Length, hit.Start + hit.Length - merged[^1].Start));
            else merged.Add(hit);
        return merged;
    }

    internal static bool Contains(string text, IReadOnlyList<string> terms)
    {
        if (text.Length == 0) return false;
        bool plain = Ascii.IsValid(text);
        foreach (string term in terms)
            if (term.Length > 0 && Next(text, 0, plain ? WithoutAccents(term) : term, plain, out _) >= 0) return true;
        return false;
    }

    // A text with no accents is most of the code and most of the cells, and comparing it letter by letter is many times faster.
    static int Next(string text, int from, string term, bool plain, out int length)
    {
        length = term.Length;
        if (plain) return text.IndexOf(term, from, StringComparison.OrdinalIgnoreCase);
        // The length found can differ from the term's: an accent may be stored as a letter of its own.
        int hit = Rules.IndexOf(text.AsSpan(from), term, Loose, out length);
        return hit < 0 || length == 0 ? -1 : from + hit;
    }

    static string WithoutAccents(string term) => Ascii.IsValid(term)
        ? term
        : string.Concat(term.Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark));
}
