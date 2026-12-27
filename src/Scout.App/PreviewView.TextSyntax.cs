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
    }

    /// <param name="typed">What was written in the search of the document, or null for what was searched in Scout.</param>
    async Task RenderRichTextDocumentAsync(string content, Hit hit, string query, string? typed, CancellationToken token)
    {
        textBarIsWordDocument = false;
        matchAnchors.Clear();
        syntaxRuns.Clear();
        primaryWashParagraphs.Clear();
        primaryMatchParagraph = null;
        primaryMatchOffset = 0;
        currentMatchIndex = 0;

        string normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        // The line break at the end of a file does not start another line.
        if (lines.Length > 1 && lines[^1].Length == 0) lines = lines[..^1];
        TextMatchResult matchInfo;
        if (typed is null)
        {
            matchInfo = await Task.Run(() => LocateTextMatches(hit, normalized, lines, query) with { Terms = DocumentTerms(hit, query, terms => ContainsAnyTerm(normalized, terms)) }, token);
            if (token.IsCancellationRequested) return;
        }
        else
        {
            var term = typed.Length > 0 ? new List<string> { typed } : [];
            int first = term.Count > 0 ? Array.FindIndex(lines, line => ContainsAnyTerm(line, term)) : -1;
            matchInfo = new(first >= 0 ? first + 1 : null, null, null, term);
        }

        var language = CodeSyntaxHighlighter.DetectLanguage(hit.Path);
        bool isCode = SearchQuery.IsCode(hit.Path) || language != SyntaxLanguage.Plain;
        bool useSyntax = language != SyntaxLanguage.Plain;
        ResetTextCardFrame(documentSheet: false, codeSheet: isCode);

        int totalLines = lines.Length;
        int windowStart = 1, windowEnd = totalLines;
        const int maxLines = 2000, maxRenderedChars = 260_000, maxSingleLineChars = 8000;

        if (totalLines > maxLines || normalized.Length > maxRenderedChars)
        {
            int anchor = matchInfo.PrimaryLine ?? 1;
            windowStart = Math.Max(1, anchor - 450);
            windowEnd = Math.Min(totalLines, windowStart + maxLines - 1);
            int budget = 0;
            for (int i = windowStart; i <= windowEnd; i++)
            {
                budget += Math.Min(lines[i - 1].Length, maxSingleLineChars) + 1;
                if (budget > maxRenderedChars && i >= anchor + 50)
                {
                    windowEnd = i;
                    break;
                }
            }
        }

        (inactiveMatchBrush, activeMatchBrush, lineWashBrush) = CreateHighlightBrushes();

        var doc = new FlowDocument
        {
            PagePadding = new Thickness(isCode ? 6 : 4, 4, isCode ? 8 : 4, 4),
            FontFamily = isCode ? new FontFamily("Consolas") : Application.Current.TryFindResource("UiFont") as FontFamily ?? FontFamily,
            FontSize = isCode ? 12 : 13
        };
        doc.SetResourceReference(FlowDocument.ForegroundProperty, "Ink");

        if (windowStart > 1)
        {
            var topNotice = new Paragraph(new Run(UiText.Get(UiStrings.PreviewOmittedPreviousLines, windowStart - 1))) { Margin = new Thickness(0, 0, 0, 6), FontSize = 12 };
            topNotice.SetResourceReference(TextElement.ForegroundProperty, "Muted");
            doc.Blocks.Add(topNotice);
        }

        int lineNumWidth = windowEnd.ToString(CultureInfo.InvariantCulture).Length;
        var lineFont = isCode ? doc.FontFamily : new FontFamily("Consolas");

        // Advance lexer state cleanly from line 1 to windowStart-1 so multi-line comments/strings
        // crossing into the visible window render with exact syntax state.
        var lexerState = SyntaxLineState.Normal;
        var scratchSyntax = new List<SyntaxSpan>(16);
        if (useSyntax)
        {
            for (int pre = 1; pre < windowStart; pre++)
                lexerState = CodeSyntaxHighlighter.TokenizeLine(lines[pre - 1].AsSpan(), language, lexerState, scratchSyntax);
        }

        var passage = matchInfo.Passage;
        var written = new List<(Paragraph Drawn, string Text)>();
        for (int lineNumber = windowStart; lineNumber <= windowEnd; lineNumber++)
        {
            string rawLine = lines[lineNumber - 1];
            if (useSyntax)
                lexerState = CodeSyntaxHighlighter.TokenizeLine(rawLine.AsSpan(), language, lexerState, scratchSyntax);

            string lineText = rawLine;
            bool slicedLongLine = false;
            if (lineText.Length > maxSingleLineChars)
            {
                slicedLongLine = true;
                int focus = 0;
                var firstMatch = FindTermSpans(lineText, matchInfo.Terms).FirstOrDefault();
                if (passage?.Piece == lineNumber - 1) focus = Math.Max(0, passage.Start - 1200);
                else if (firstMatch.Length > 0) focus = Math.Max(0, firstMatch.Start - 1200);
                if (passage?.Piece == lineNumber - 1 && focus > 0) passage = passage with { Start = passage.Start - focus + 1 };
                int sliceLen = Math.Min(maxSingleLineChars, lineText.Length - focus);
                lineText = (focus > 0 ? "…" : "") + lineText.Substring(focus, sliceLen) + (focus + sliceLen < lineText.Length ? "…" : "");
            }

            var paragraph = new Paragraph
            {
                Margin = new Thickness(0, 0, 0, isCode ? 1 : 4),
                LineHeight = isCode ? 18 : 20
            };

            if (isCode)
            {
                var gutter = new Run($" {lineNumber.ToString(CultureInfo.InvariantCulture).PadLeft(lineNumWidth)} │ ") { FontFamily = lineFont };
                gutter.SetResourceReference(TextElement.ForegroundProperty, "Muted");
                paragraph.Inlines.Add(gutter);
            }

            var spans = FindTermSpans(lineText, matchInfo.Terms);
            bool isPrimaryLine = matchInfo.PrimaryLine == lineNumber || (matchInfo.PrimaryLine is null && spans.Count > 0 && primaryMatchParagraph is null);
            if (isPrimaryLine)
            {
                paragraph.Background = lineWashBrush;
                primaryMatchParagraph ??= paragraph;
                primaryWashParagraphs.Add(paragraph);
            }

            var localMatchRuns = new List<MatchMark>();
            if (useSyntax && !slicedLongLine)
            {
                AppendSyntaxHighlightedRuns(paragraph.Inlines, lineText, scratchSyntax, spans, inactiveMatchBrush, localMatchRuns, syntaxRuns);
            }
            else
            {
                AppendSyntaxHighlightedRuns(paragraph.Inlines, lineText, [], spans, inactiveMatchBrush, localMatchRuns);
            }
            foreach (var mark in localMatchRuns)
                matchAnchors.Add((paragraph, mark, lineNumber, null));

            written.Add((paragraph, lineText));
            doc.Blocks.Add(paragraph);
            if ((lineNumber - windowStart) % 120 == 119)
            {
                await Dispatcher.Yield(DispatcherPriority.Background);
                if (token.IsCancellationRequested || cancellation.IsCancellationRequested) return;
            }
        }

        if (windowEnd < totalLines)
        {
            var bottomNotice = new Paragraph(new Run(UiText.Get(UiStrings.PreviewLimited).TrimStart('\r', '\n'))) { Margin = new Thickness(0, 6, 0, 0), FontSize = 12 };
            bottomNotice.SetResourceReference(TextElement.ForegroundProperty, "Muted");
            doc.Blocks.Add(bottomNotice);
        }

        Text.Document = doc;

        // Wide enough for its longest line, in the letter of the document, when the lines are not wrapped.
        longestLine = Math.Min(20_000, lines.Skip(windowStart - 1).Take(windowEnd - windowStart + 1).Max(line => Math.Min(line.Length, maxSingleLineChars)) * (isCode ? 6.7 : 7.6) + 90);
        WrapButton.Visibility = Visibility.Visible;
        ShowWrap();
        ShowFact(Counted(totalLines, UiStrings.PreviewOneLine, UiStrings.PreviewLines));

        matchesArePartial = windowStart > 1 || windowEnd < totalLines;
        // The result may point to a line in the middle of the document: that is where to start, not at the first word of the file.
        int start;
        if (passage is not null && passage.Piece + 1 >= windowStart && passage.Piece + 1 <= windowEnd)
        {
            int before = windowStart - 1;
            start = StartAtPassage(written, passage with { Piece = passage.Piece - before, First = Math.Max(0, passage.First - before), Last = Math.Min(written.Count - 1, passage.Last - before) }, matchInfo.Terms);
        }
        else start = matchInfo.PrimaryLine is int primary ? matchAnchors.FindIndex(a => a.LineNumber >= primary && a.LineNumber <= Math.Max(primary, matchInfo.EndLine ?? 0)) : 0;
        TextLineLabel.Text = matchInfo.PrimaryLine is int line ? UiText.Get(UiStrings.PreviewCodeLine, line) : "";
        TextLineLabel.Visibility = Visibility.Visible;
        ShowFirstTextMatch(start, token);

        if (isCode && matchInfo.PrimaryLine is int codeStart)
        {
            int codeEnd = matchInfo.EndLine ?? codeStart;
            Note.Text = UiText.Get(UiStrings.CodeLines, codeStart, codeEnd) + (matchInfo.Symbol is null ? "" : " · " + matchInfo.Symbol);
        }
    }
}
