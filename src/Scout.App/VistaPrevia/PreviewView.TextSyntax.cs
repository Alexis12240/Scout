using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Scout.Core;

namespace Scout;

public partial class PreviewView
{
    static async Task<string> ReadPreviewContentAsync(string path, string ext, IndexStore store, CancellationToken token)
    {
        var extraction = await Task.Run(() => ContentReader.ReadDetailed(path, token), token);
        if (!string.IsNullOrEmpty(extraction.Text)) return extraction.Text;

        // The bytes of these say nothing to anyone.
        if (ext is ".rtf" or ".epub" or ".ods" or ".odp" or ".msg" or ".eml") return "";
        if (extraction.Coverage == ExtractionCoverage.Unsupported || (extraction.Coverage == ExtractionCoverage.Skipped && ext is not (".docx" or ".odt" or ".ipynb")))
            return await Task.Run(() => ReadBoundedTextFallback(path, token), token);

        if (ext is ".docx" or ".odt" or ".ipynb")
        {
            var indexed = await Task.Run(() => store.DocumentBody(path), token);
            if (!string.IsNullOrEmpty(indexed)) return indexed;
        }
        return extraction.Text;
    }

    static string ReadBoundedTextFallback(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(file);
        var chars = new char[300_001];
        int count = reader.ReadBlock(chars, 0, chars.Length);
        return new string(chars, 0, Math.Min(count, 300_000));
    }

    void SetPlainText(string message)
    {
        ResetTextCardFrame(documentSheet: false, codeSheet: false);
        matchAnchors.Clear();
        syntaxRuns.Clear();
        primaryWashParagraphs.Clear();
        primaryMatchParagraph = null;
        primaryMatchOffset = 0;
        currentMatchIndex = 0;
        TextLineLabel.Visibility = Visibility.Collapsed;
        WrapButton.Visibility = Visibility.Collapsed;
        CloseFind();
        var doc = new FlowDocument
        {
            PagePadding = new Thickness(4, 2, 4, 2),
            FontFamily = Application.Current.TryFindResource("UiFont") as FontFamily ?? FontFamily,
            FontSize = 13
        };
        doc.SetResourceReference(FlowDocument.ForegroundProperty, "Ink");
        doc.Blocks.Add(new Paragraph(new Run(message)) { Margin = new Thickness(0) });
        Text.Document = doc;
    }

    sealed record TextMatchResult(int? PrimaryLine, int? EndLine, string? Symbol, List<string> Terms, FoundPassage? Passage = null);

    internal static List<string> ExtractMatchTerms(Hit hit, string query)
    {
        var rawTerms = new List<string>();
        if (!string.IsNullOrWhiteSpace(hit.Preview))
        {
            foreach (Match m in Regex.Matches(hit.Preview, @"\[([^\[\]\r\n]{1,64})\]"))
            {
                var value = m.Groups[1].Value.Trim();
                if (value.Length >= 2) rawTerms.Add(value);
            }

            string cleaned = hit.Preview.Replace("[", "", StringComparison.Ordinal).Replace("]", "", StringComparison.Ordinal);
            var fragments = cleaned.Split(['…'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var fragment in fragments)
            {
                string trimmed = fragment.Trim('.', ' ');
                if (trimmed.Length is >= 4 and <= 80 && !trimmed.Contains('\n'))
                    rawTerms.Add(trimmed);
            }
        }

        var parsedQuery = string.IsNullOrWhiteSpace(query) ? "" : SearchQuery.Parse(query).Text;
        foreach (Match m in Regex.Matches(parsedQuery, @"[\p{L}\p{N}_]{3,}"))
            rawTerms.Add(m.Value);

        if (rawTerms.Count == 0 && !string.IsNullOrWhiteSpace(hit.Preview))
        {
            string cleaned = hit.Preview.Replace("[", "", StringComparison.Ordinal).Replace("]", "", StringComparison.Ordinal);
            foreach (Match m in Regex.Matches(cleaned, @"[\p{L}\p{N}_]{3,}"))
            {
                rawTerms.Add(m.Value);
                if (rawTerms.Count >= 8) break;
            }
        }

        return rawTerms
            .Where(t => t.Length >= 2)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(t => t.Length)
            .Take(16)
            .ToList();
    }

    static TextMatchResult LocateTextMatches(Hit hit, string content, string[] lines, string query)
    {
        int? primaryLine = hit.Code is { StartLine: > 0 } cl ? Math.Clamp(cl.StartLine, 1, lines.Length) : null;
        int? endLine = hit.Code is { EndLine: > 0 } ce ? Math.Clamp(ce.EndLine, 1, lines.Length) : null;
        string? symbol = hit.Code?.Symbol;

        bool isCode = SearchQuery.IsCode(hit.Path);
        if (isCode && primaryLine is null && !string.IsNullOrWhiteSpace(hit.Preview))
        {
            var located = CodeEvidence.Locate(hit.Path, content, hit.Preview);
            if (located is not null)
            {
                primaryLine = Math.Clamp(located.StartLine, 1, lines.Length);
                endLine = Math.Clamp(located.EndLine, 1, lines.Length);
                symbol ??= located.Symbol;
            }
        }

        var terms = ExtractMatchTerms(hit, query);
        var passage = PassageLocator.Find(lines, hit.Preview, query);
        // The lines of a piece of code are known: its excerpt only says where in them.
        if (primaryLine is int from && passage is { } other && (other.Piece + 1 < from || other.Piece + 1 > (endLine ?? from))) passage = null;
        primaryLine ??= passage?.Piece + 1;
        if (primaryLine is null && !string.IsNullOrWhiteSpace(hit.Preview))
        {
            string cleaned = hit.Preview.Replace("[", "", StringComparison.Ordinal).Replace("]", "", StringComparison.Ordinal);
            foreach (var fragment in cleaned.Split(['…'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string trimmed = fragment.Trim('.', ' ');
                if (trimmed.Length < 4) continue;
                primaryLine = FindFragmentLine(lines, trimmed);
                if (primaryLine.HasValue) break;
            }
        }

        if (primaryLine is null && terms.Count > 0)
        {
            for (int i = 0; i < lines.Length; i++)
            {
                if (ContainsAnyTerm(lines[i], terms))
                {
                    primaryLine = i + 1;
                    break;
                }
            }
        }

        return new(primaryLine, endLine, symbol, terms, passage);
    }

    internal static int? FindFragmentLine(string[] lines, string fragment)
    {
        var fragmentLines = fragment.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string needle = fragmentLines.FirstOrDefault(l => l.Length >= 4) ?? fragment;
        string collapsedNeedle = Regex.Replace(needle.Trim(), @"\s+", " ");
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Contains(needle, StringComparison.OrdinalIgnoreCase)) return i + 1;
            if (collapsedNeedle.Length >= 6 && Regex.Replace(lines[i].Trim(), @"\s+", " ").Contains(collapsedNeedle, StringComparison.OrdinalIgnoreCase))
                return i + 1;
        }
        return null;
    }

    internal static bool ContainsAnyTerm(string line, IReadOnlyList<string> terms) => Glass.MatchFinder.Contains(line, terms);

    internal static List<(int Start, int Length)> FindTermSpans(string line, IReadOnlyList<string> terms) => Glass.MatchFinder.Find(line, terms);

    // Amber in every document, so a match is never taken for a selection, which is blue in Windows.
    static readonly Brush MatchBrush = Amber(0x59), CurrentMatchBrush = Amber(0xD9), MatchLineBrush = Amber(0x14);
    static Brush Amber(byte alpha)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, ThemePalette.Amber.R, ThemePalette.Amber.G, ThemePalette.Amber.B));
        brush.Freeze();
        return brush;
    }

    internal static (Brush Inactive, Brush Active, Brush LineWash) CreateHighlightBrushes() => ThemePalette.HighContrast
        ? (SystemColors.HighlightBrush, SystemColors.HighlightBrush, SystemColors.ControlBrush)
        : (MatchBrush, CurrentMatchBrush, MatchLineBrush);

    internal static void AppendRichRuns(
        InlineCollection inlines,
        IReadOnlyList<RichRun> runs,
        IReadOnlyList<string> terms,
        Brush inactiveMatchBrush,
        List<MatchMark>? marks,
        FontFamily? codeFont = null)
    {
        foreach (var rich in runs)
        {
            if (string.IsNullOrEmpty(rich.Text)) continue;
            var matchSpans = FindTermSpans(rich.Text, terms);
            void EmitSegment(string text, bool isMatch)
            {
                var run = new Run(text);
                if (rich.Bold) run.FontWeight = FontWeights.Bold;
                if (rich.Italic) run.FontStyle = FontStyles.Italic;
                if (rich.Underline) run.TextDecorations = TextDecorations.Underline;
                if (rich.Code)
                {
                    if (codeFont is not null) run.FontFamily = codeFont;
                    if (!isMatch) run.SetResourceReference(TextElement.BackgroundProperty, "PreviewCanvasBrush");
                }
                if (isMatch)
                {
                    run.Background = inactiveMatchBrush;
                    if (ThemePalette.HighContrast) run.Foreground = SystemColors.HighlightTextBrush;
                    marks?.Add(new MatchMark(run));
                }
                inlines.Add(run);
            }

            if (matchSpans.Count == 0)
            {
                EmitSegment(rich.Text, false);
            }
            else
            {
                int cursor = 0;
                foreach (var (start, length) in matchSpans)
                {
                    if (start > cursor) EmitSegment(rich.Text.Substring(cursor, start - cursor), false);
                    EmitSegment(rich.Text.Substring(start, length), true);
                    cursor = start + length;
                }
                if (cursor < rich.Text.Length) EmitSegment(rich.Text.Substring(cursor), false);
            }
        }
    }

    internal static void AppendSyntaxHighlightedRuns(
        InlineCollection inlines,
        string lineText,
        IReadOnlyList<SyntaxSpan> syntaxSpans,
        IReadOnlyList<(int Start, int Length)> matchSpans,
        Brush inactiveMatchBrush,
        List<MatchMark>? marks,
        List<(SyntaxKind Kind, Run Run)>? trackedSyntaxRuns = null)
    {
        if (lineText.Length == 0) return;

        // A match can cross two colors of the code: it is painted in pieces, but it is still one.
        int lastMatch = -1;
        void EmitSegment(int start, int length, SyntaxKind kind, int match)
        {
            if (length <= 0) return;
            var run = new Run(lineText.Substring(start, length));
            var syntaxBrush = SyntaxBrushFor(kind);
            if (syntaxBrush is not null) run.Foreground = syntaxBrush;
            if (IsItalicSyntax(kind)) run.FontStyle = FontStyles.Italic;
            if (kind is SyntaxKind.Keyword or SyntaxKind.Attribute) run.FontWeight = FontWeights.Medium;

            if (match >= 0)
            {
                run.Background = inactiveMatchBrush;
                if (ThemePalette.HighContrast) run.Foreground = SystemColors.HighlightTextBrush;
                if (marks is not null)
                {
                    if (match == lastMatch) marks[^1].Add(run, kind);
                    else marks.Add(new MatchMark(run, kind));
                }
                lastMatch = match;
            }
            else if (syntaxBrush is not null)
            {
                trackedSyntaxRuns?.Add((kind, run));
            }
            inlines.Add(run);
        }

        if (syntaxSpans.Count == 0)
        {
            if (matchSpans.Count == 0)
            {
                inlines.Add(new Run(lineText));
                return;
            }
            int cursor = 0;
            for (int match = 0; match < matchSpans.Count; match++)
            {
                var (mStart, mLen) = matchSpans[match];
                if (mStart > cursor) EmitSegment(cursor, mStart - cursor, SyntaxKind.Plain, -1);
                EmitSegment(mStart, mLen, SyntaxKind.Plain, match);
                cursor = mStart + mLen;
            }
            if (cursor < lineText.Length) EmitSegment(cursor, lineText.Length - cursor, SyntaxKind.Plain, -1);
            return;
        }

        int mIdx = 0;
        foreach (var syn in syntaxSpans)
        {
            int sPos = syn.Start;
            int sEnd = Math.Min(lineText.Length, syn.Start + syn.Length);
            if (sPos >= sEnd) continue;

            while (mIdx < matchSpans.Count && matchSpans[mIdx].Start + matchSpans[mIdx].Length <= sPos) mIdx++;

            int cur = sPos;
            int scan = mIdx;
            while (cur < sEnd && scan < matchSpans.Count)
            {
                var (mStart, mLen) = matchSpans[scan];
                int mEnd = mStart + mLen;
                if (mStart >= sEnd) break;
                if (mStart > cur)
                    EmitSegment(cur, mStart - cur, syn.Kind, -1);
                int hitStart = Math.Max(cur, mStart);
                int hitEnd = Math.Min(sEnd, mEnd);
                if (hitEnd > hitStart)
                    EmitSegment(hitStart, hitEnd - hitStart, syn.Kind, scan);
                cur = hitEnd;
                if (mEnd <= sEnd) scan++;
                else break;
            }
            if (cur < sEnd)
                EmitSegment(cur, sEnd - cur, syn.Kind, -1);
        }
    }

    async Task ShowTextDocumentAsync(string content, Hit hit, string query)
    {
        await RenderRichTextDocumentAsync(content, hit, query, null, cancellation.Token);
        if (!cancellation.IsCancellationRequested) OpenFind(query, (typed, token) => RenderRichTextDocumentAsync(content, hit, query, typed, token));
        // At the side the rest is only drawn when it is needed.
        if (!beside) await restOfText;
    }

    /// <param name="typed">What was written in the search of the document, or null for what was searched in Scout.</param>
    async Task RenderRichTextDocumentAsync(string content, Hit hit, string query, string? typed, CancellationToken token)
    {
        const int maxLines = 2000, maxRenderedChars = 260_000;
        var language = CodeSyntaxHighlighter.DetectLanguage(hit.Path);
        bool isCode = SearchQuery.IsCode(hit.Path) || language != SyntaxLanguage.Plain;
        // Everything that needs no window is done out of its thread.
        var (matchInfo, lines, totalLines, passage) = await Task.Run(() =>
        {
            string normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
            string[] all = normalized.Split('\n');
            // The line break at the end of a file does not start another line.
            if (all.Length > 1 && all[^1].Length == 0) all = all[..^1];
            TextMatchResult found;
            if (typed is null) found = LocateTextMatches(hit, normalized, all, query) with { Terms = DocumentTerms(hit, query, terms => ContainsAnyTerm(normalized, terms)) };
            else
            {
                var term = typed.Length > 0 ? new List<string> { typed } : [];
                int first = term.Count > 0 ? Array.FindIndex(all, line => ContainsAnyTerm(line, term)) : -1;
                found = new(first >= 0 ? first + 1 : null, null, null, term);
            }
            token.ThrowIfCancellationRequested();

            int from = 1, to = all.Length;
            if (all.Length > maxLines || normalized.Length > maxRenderedChars)
            {
                int anchor = found.PrimaryLine ?? 1;
                from = Math.Max(1, anchor - 450);
                to = Math.Min(all.Length, from + maxLines - 1);
                int budget = 0;
                for (int i = from; i <= to; i++)
                {
                    budget += Math.Min(all[i - 1].Length, MaxSingleLineChars) + 1;
                    if (budget > maxRenderedChars && i >= anchor + 50)
                    {
                        to = i;
                        break;
                    }
                }
            }
            var place = found.Passage;
            var ready = PrepareLines(all, from, to, language, found.Terms, ref place);
            return (found, ready, all.Length, place);
        }, token);
        if (token.IsCancellationRequested || cancellation.IsCancellationRequested) return;

        textBarIsWordDocument = false;
        matchAnchors.Clear();
        syntaxRuns.Clear();
        primaryWashParagraphs.Clear();
        primaryMatchParagraph = null;
        primaryMatchOffset = 0;
        currentMatchIndex = 0;
        ResetTextCardFrame(documentSheet: false, codeSheet: isCode);
        (inactiveMatchBrush, activeMatchBrush, lineWashBrush) = CreateHighlightBrushes();
        int windowStart = lines[0].Number, windowEnd = lines[^1].Number;

        var doc = new FlowDocument
        {
            PagePadding = new Thickness(isCode ? 6 : 4, 4, isCode ? 8 : 4, 4),
            FontFamily = isCode ? new FontFamily("Consolas") : Application.Current.TryFindResource("UiFont") as FontFamily ?? FontFamily,
            FontSize = isCode ? 12 : 13
        };
        doc.SetResourceReference(FlowDocument.ForegroundProperty, "Ink");

        int lineNumWidth = windowEnd.ToString(CultureInfo.InvariantCulture).Length;
        var lineFont = isCode ? doc.FontFamily : new FontFamily("Consolas");
        Paragraph Draw(TextLine line, List<(Paragraph, MatchMark, int, string?)> anchors)
        {
            var paragraph = new Paragraph
            {
                Margin = new Thickness(0, 0, 0, isCode ? 1 : 4),
                LineHeight = isCode ? 18 : 20
            };
            if (isCode)
            {
                var gutter = new Run($" {line.Number.ToString(CultureInfo.InvariantCulture).PadLeft(lineNumWidth)} │ ") { FontFamily = lineFont };
                gutter.SetResourceReference(TextElement.ForegroundProperty, "Muted");
                paragraph.Inlines.Add(gutter);
            }
            if (matchInfo.PrimaryLine == line.Number)
            {
                paragraph.Background = lineWashBrush;
                primaryMatchParagraph ??= paragraph;
                primaryWashParagraphs.Add(paragraph);
            }
            var marks = new List<MatchMark>();
            AppendSyntaxHighlightedRuns(paragraph.Inlines, line.Text, line.Syntax, line.Found, inactiveMatchBrush, marks, line.Syntax.Count > 0 ? syntaxRuns : null);
            foreach (var mark in marks) anchors.Add((paragraph, mark, line.Number, null));
            return paragraph;
        }

        // First what is going to be seen, around the place of the result. The rest comes later, little by little: drawing a
        // whole file at once stopped the window each time that another row was chosen.
        int centre = Math.Clamp((matchInfo.PrimaryLine ?? windowStart) - windowStart, 0, lines.Count - 1), firstDrawn = centre, lastDrawn = centre;
        bool passageShown = passage is not null && passage.Piece + 1 >= windowStart && passage.Piece + 1 <= windowEnd;
        if (passageShown)
        {
            firstDrawn = Math.Max(0, Math.Min(firstDrawn, passage!.First + 1 - windowStart));
            lastDrawn = Math.Clamp(passage.Last + 1 - windowStart, Math.Max(lastDrawn, passage.Piece + 1 - windowStart), lines.Count - 1);
        }
        for (int rows = 0; firstDrawn > 0 && rows < FirstRows / 3; firstDrawn--) rows += lines[firstDrawn - 1].Rows;
        for (int rows = 0; lastDrawn < lines.Count - 1 && rows < FirstRows; lastDrawn++) rows += lines[lastDrawn + 1].Rows;

        if (windowStart > 1)
        {
            var topNotice = new Paragraph(new Run(UiText.Get(UiStrings.PreviewOmittedPreviousLines, windowStart - 1))) { Margin = new Thickness(0, 0, 0, 6), FontSize = 12 };
            topNotice.SetResourceReference(TextElement.ForegroundProperty, "Muted");
            doc.Blocks.Add(topNotice);
        }
        var written = new List<(Paragraph Drawn, string Text)>();
        for (int i = firstDrawn; i <= lastDrawn; i++)
        {
            var paragraph = Draw(lines[i], matchAnchors);
            written.Add((paragraph, lines[i].Text));
            doc.Blocks.Add(paragraph);
        }
        Text.Document = doc;
        drawnText = new(doc, lines, lines.Take(firstDrawn).Sum(line => line.Found.Count), lines.Sum(line => line.Found.Count));

        // Wide enough for its longest line, in the letter of the document, when the lines are not wrapped.
        longestLine = Math.Min(20_000, lines.Max(line => line.Text.Length) * (isCode ? 6.7 : 7.6) + 90);
        WrapButton.Visibility = Visibility.Visible;
        ShowWrap();
        ShowFact(Counted(totalLines, UiStrings.PreviewOneLine, UiStrings.PreviewLines));

        matchesArePartial = windowStart > 1 || windowEnd < totalLines;
        // The result may point to a line in the middle of the document: that is where to start, not at the first word of the file.
        int start;
        if (passageShown)
        {
            int before = lines[firstDrawn].Number - 1;
            start = StartAtPassage(written, passage! with { Piece = passage.Piece - before, First = Math.Max(0, passage.First - before), Last = Math.Min(written.Count - 1, passage.Last - before) }, matchInfo.Terms);
        }
        else start = matchInfo.PrimaryLine is int primary ? matchAnchors.FindIndex(a => a.LineNumber >= primary && a.LineNumber <= Math.Max(primary, matchInfo.EndLine ?? 0)) : 0;
        TextLineLabel.Text = matchInfo.PrimaryLine is int at ? UiText.Get(UiStrings.PreviewCodeLine, at) : "";
        TextLineLabel.Visibility = Visibility.Visible;
        ShowFirstTextMatch(start, token);

        if (isCode && matchInfo.PrimaryLine is int codeStart)
        {
            int codeEnd = matchInfo.EndLine ?? codeStart;
            Note.Text = UiText.Get(UiStrings.CodeLines, codeStart, codeEnd) + (matchInfo.Symbol is null ? "" : " · " + matchInfo.Symbol);
        }
        restOfText = DrawRest(drawnText, firstDrawn, lastDrawn, windowEnd < totalLines, Draw, token);
        restOfText.Observe("preview-rest");
    }

    const int MaxSingleLineChars = 8000;
    /// <summary>What is drawn at once: more than fits at the side, less than a frame notices.</summary>
    const int FirstRows = 36;
    /// <summary>Longest turn, in milliseconds, that the rest of a document takes from the window.</summary>
    const double SliceMs = 5;
    /// <summary>The same with nobody at the keyboard or the mouse: fewer turns end much sooner.</summary>
    const double IdleSliceMs = 20;

    /// <summary>A line of the document ready to be drawn.</summary>
    /// <param name="Rows">About how many it takes when it is wrapped.</param>
    sealed record TextLine(int Number, string Text, IReadOnlyList<(int Start, int Length)> Found, IReadOnlyList<SyntaxSpan> Syntax, int Rows);

    /// <summary>The text that is on screen, whole, although only a part of it is drawn yet.</summary>
    sealed class DrawnText(FlowDocument document, List<TextLine> lines, int matchesAbove, int matches)
    {
        internal FlowDocument Document => document;
        internal List<TextLine> Lines => lines;
        /// <summary>Matches before the first line that is drawn.</summary>
        internal int MatchesAbove { get; set; } = matchesAbove;
        internal int Matches => matches;
        internal bool Whole { get; set; }
    }
    DrawnText? drawnText;
    Task restOfText = Task.CompletedTask;
    TaskCompletionSource? restAsked;

    /// <summary>The document of text on screen, or null with one of another kind.</summary>
    DrawnText? ShownText => drawnText is { } text && ReferenceEquals(text.Document, Text.Document) ? text : null;

    static List<TextLine> PrepareLines(string[] all, int from, int to, SyntaxLanguage language, List<string> terms, ref FoundPassage? passage)
    {
        bool useSyntax = language != SyntaxLanguage.Plain;
        // From the first line, so a comment or a text that crosses into the window has its colour.
        var state = SyntaxLineState.Normal;
        var spans = new List<SyntaxSpan>(16);
        if (useSyntax)
            for (int before = 1; before < from; before++)
                state = CodeSyntaxHighlighter.TokenizeLine(all[before - 1].AsSpan(), language, state, spans);
        var ready = new List<TextLine>(to - from + 1);
        for (int number = from; number <= to; number++)
        {
            string text = all[number - 1];
            if (useSyntax) state = CodeSyntaxHighlighter.TokenizeLine(text.AsSpan(), language, state, spans);
            bool cut = text.Length > MaxSingleLineChars;
            if (cut)
            {
                int focus = 0;
                var first = FindTermSpans(text, terms).FirstOrDefault();
                if (passage?.Piece == number - 1) focus = Math.Max(0, passage.Start - 1200);
                else if (first.Length > 0) focus = Math.Max(0, first.Start - 1200);
                if (passage?.Piece == number - 1 && focus > 0) passage = passage with { Start = passage.Start - focus + 1 };
                int length = Math.Min(MaxSingleLineChars, text.Length - focus);
                text = (focus > 0 ? "…" : "") + text.Substring(focus, length) + (focus + length < text.Length ? "…" : "");
            }
            ready.Add(new(number, text, FindTermSpans(text, terms), useSyntax && !cut ? spans.ToArray() : [], 1 + text.Length / 60));
        }
        return ready;
    }

    /// <summary>Whether more of the document is needed: all of it when it is big, and only what is near when it is at the side.</summary>
    bool NeedsMore(bool above, bool below) => !beside
        || above && Text.VerticalOffset < Text.ViewportHeight * 1.5
        || below && Text.ExtentHeight - Text.VerticalOffset - Text.ViewportHeight < Text.ViewportHeight * 1.5;

    void AskForMoreText() => restAsked?.TrySetResult();

    async Task DrawRest(DrawnText text, int first, int last, bool cutBelow, Func<TextLine, List<(Paragraph, MatchMark, int, string?)>, Block> draw, CancellationToken token)
    {
        using var both = CancellationTokenSource.CreateLinkedTokenSource(token, cancellation.Token);
        var stop = both.Token;
        var lines = text.Lines;
        var blocks = text.Document.Blocks;
        double size = 8;
        try
        {
            // Going down the list, most documents are only passed by.
            if (beside) await Task.Delay(300, stop);
            while (first > 0 || last < lines.Count - 1)
            {
                await Dispatcher.Yield(DispatcherPriority.Background);
                stop.ThrowIfCancellationRequested();
                if (!ReferenceEquals(Text.Document, text.Document)) return;
                if (!NeedsMore(first > 0, last < lines.Count - 1))
                {
                    restAsked = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    await restAsked.Task.WaitAsync(stop);
                    continue;
                }
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                int count = Math.Max(1, (int)size);
                bool down = last < lines.Count - 1 && (first == 0 || Text.ExtentHeight - Text.VerticalOffset - Text.ViewportHeight <= Text.VerticalOffset);
                var anchors = new List<(Paragraph, MatchMark, int, string?)>();
                if (down)
                {
                    for (; count > 0 && last < lines.Count - 1; count -= lines[last].Rows) blocks.Add(draw(lines[++last], anchors));
                    matchAnchors.AddRange(anchors);
                    Text.UpdateLayout();
                }
                else
                {
                    int from = first;
                    for (; count > 0 && from > 0; count -= lines[from].Rows) from--;
                    var head = lines[0].Number > 1 ? blocks.FirstBlock.NextBlock : blocks.FirstBlock;
                    double before = head.ContentStart.GetCharacterRect(LogicalDirection.Forward).Top;
                    for (int i = from; i < first; i++) blocks.InsertBefore(head, draw(lines[i], anchors));
                    first = from;
                    matchAnchors.InsertRange(0, anchors);
                    if (currentMatchIndex >= 0) currentMatchIndex += anchors.Count;
                    text.MatchesAbove -= anchors.Count;
                    // What is being read stays where it is.
                    Text.UpdateLayout();
                    double moved = head.ContentStart.GetCharacterRect(LogicalDirection.Forward).Top - before;
                    if (Math.Abs(moved) > .5)
                    {
                        Text.ScrollToVerticalOffset(Text.VerticalOffset + moved);
                        Text.UpdateLayout();
                    }
                }
                double took = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                double turn = ForegroundUse.SinceInput < TimeSpan.FromMilliseconds(500) ? SliceMs : IdleSliceMs;
                size = Math.Clamp(size * Math.Clamp(turn / Math.Max(took, .1), .3, 1.6), 1, 120);
            }
            if (cutBelow)
            {
                var bottomNotice = new Paragraph(new Run(UiText.Get(UiStrings.PreviewLimited).TrimStart('\r', '\n'))) { Margin = new Thickness(0, 6, 0, 0), FontSize = 12 };
                bottomNotice.SetResourceReference(TextElement.ForegroundProperty, "Muted");
                blocks.Add(bottomNotice);
            }
            text.Whole = true;
            ShowCount();
        }
        catch (OperationCanceledException) { }
    }
}
