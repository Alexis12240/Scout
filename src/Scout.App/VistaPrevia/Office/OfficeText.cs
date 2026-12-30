using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using Scout.Core;

namespace Scout;

internal static class OfficeText
{
    /// <summary>Writes the pieces of a paragraph with its matches in amber, also when a word is in more than one piece.</summary>
    /// <param name="pieces">Each text and how a part of it is made. An empty one is made once: it is not text.</param>
    public static void Append(InlineCollection into, IEnumerable<(string Text, Func<string, Inline> Make)> pieces, IReadOnlyList<string> terms, List<MatchMark> marks)
    {
        var all = pieces.ToList();
        var spans = PreviewView.FindTermSpans(string.Concat(all.Select(p => p.Text)), terms);
        var amber = PreviewView.CreateHighlightBrushes().Inactive;
        int start = 0, next = 0;
        MatchMark? open = null;
        foreach (var (text, make) in all)
        {
            if (text.Length == 0) { into.Add(make("")); continue; }
            int end = start + text.Length, at = start;
            while (at < end)
            {
                while (next < spans.Count && spans[next].Start + spans[next].Length <= at) { next++; open = null; }
                bool inside = next < spans.Count && spans[next].Start <= at;
                int until = Math.Min(end, next >= spans.Count ? end : inside ? spans[next].Start + spans[next].Length : spans[next].Start);
                var piece = make(text[(at - start)..(until - start)]);
                if (inside && piece is Run run)
                {
                    if (open is null) marks.Add(open = new MatchMark(run)); else open.Add(run, SyntaxKind.Plain);
                    run.Background = amber;
                    if (ThemePalette.HighContrast) run.Foreground = SystemColors.HighlightTextBrush;
                }
                into.Add(piece);
                at = until;
            }
            start = end;
        }
    }

    public static TextDecorationCollection? Lines(bool under, bool through)
    {
        if (!under && !through) return null;
        var lines = new TextDecorationCollection();
        if (under) lines.Add(TextDecorations.Underline);
        if (through) lines.Add(TextDecorations.Strikethrough);
        return lines;
    }
}
