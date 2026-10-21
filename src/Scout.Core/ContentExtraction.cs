namespace Scout.Core;

/// <summary>Coverage of the bounded text channel, not of images/OCR/audio in the original.</summary>
public enum ExtractionCoverage { Complete, Partial, Empty, Unsupported, Skipped }

/// <summary>Offsets are UTF-16 code units in ContentExtraction.Text, never source HTML/ZIP offsets.</summary>
public sealed record ExtractionUnit(string Kind, int StartUtf16, int LengthUtf16,
    int? Page = null, int? FirstLine = null, int? LastLine = null);

public sealed record ContentExtraction(string Text, string ExtractorProfile, int BodyVersion,
    ExtractionCoverage Coverage, string Reason, IReadOnlyList<ExtractionUnit> Units,
    int? TotalPages = null, int? ProcessedPages = null, IReadOnlyList<MediaEvidence>? Media = null);

public static class ContentEvidence
{
    /// <summary>
    /// Maps a known extracted-text span to its original page or text lines. The
    /// caller must bind the extraction to the current document revision first.
    /// It deliberately does not guess bounding boxes or media timestamps.
    /// </summary>
    public static IReadOnlyList<ExtractionUnit> ForRange(ContentExtraction extraction, int startUtf16, int lengthUtf16)
    {
        ArgumentNullException.ThrowIfNull(extraction);
        ArgumentOutOfRangeException.ThrowIfNegative(startUtf16);
        ArgumentOutOfRangeException.ThrowIfNegative(lengthUtf16);
        if (startUtf16 > extraction.Text.Length || lengthUtf16 > extraction.Text.Length - startUtf16)
            throw new ArgumentOutOfRangeException(nameof(lengthUtf16));
        int end = startUtf16 + lengthUtf16;
        bool SplitsPair(int position) => position > 0 && position < extraction.Text.Length && char.IsHighSurrogate(extraction.Text[position - 1]) && char.IsLowSurrogate(extraction.Text[position]);
        if (SplitsPair(startUtf16) || SplitsPair(end)) throw new ArgumentException("Evidence span splits a UTF-16 surrogate pair.");
        if (lengthUtf16 == 0) return [];
        var result = new List<ExtractionUnit>();
        foreach (var unit in extraction.Units)
        {
            int first = Math.Max(startUtf16, unit.StartUtf16), last = Math.Min(end, unit.StartUtf16 + unit.LengthUtf16);
            if (first >= last) continue;
            int? firstLine = null, lastLine = null;
            if (unit.Kind == "text_lines")
            {
                firstLine = (unit.FirstLine ?? 1) + extraction.Text.AsSpan(unit.StartUtf16, first - unit.StartUtf16).Count('\n');
                // A trailing newline belongs to the preceding line, not a phantom following line.
                int lineEnd = last > first && extraction.Text[last - 1] == '\n' ? last - 1 : last;
                lastLine = firstLine + extraction.Text.AsSpan(first, lineEnd - first).Count('\n');
            }
            result.Add(new(unit.Kind, first, last - first, unit.Page, firstLine, lastLine));
        }
        return result;
    }
}
