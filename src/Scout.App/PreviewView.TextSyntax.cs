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
        currentMatchIndex = 0;
        TextMatchBar.Visibility = Visibility.Collapsed;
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

    sealed record TextMatchResult(int? PrimaryLine, int? EndLine, string? Symbol, List<string> Terms);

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

        return new(primaryLine, endLine, symbol, terms);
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

    internal static bool ContainsAnyTerm(string line, IReadOnlyList<string> terms)
    {
        foreach (var term in terms)
            if (line.Contains(term, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    internal static List<(int Start, int Length)> FindTermSpans(string line, IReadOnlyList<string> terms)
    {
        var spans = new List<(int Start, int Length)>();
        if (terms.Count == 0 || line.Length == 0) return spans;

        int pos = 0;
        while (pos < line.Length)
        {
            int bestStart = -1, bestLen = 0;
            foreach (var term in terms)
            {
                if (string.IsNullOrEmpty(term)) continue;
                int idx = line.IndexOf(term, pos, StringComparison.OrdinalIgnoreCase);
                if (idx >= 0 && (bestStart < 0 || idx < bestStart || (idx == bestStart && term.Length > bestLen)))
                {
                    bestStart = idx;
                    bestLen = term.Length;
                }
            }
            if (bestStart < 0) break;
            spans.Add((bestStart, bestLen));
            pos = bestStart + bestLen;
        }
        return spans;
    }

    static (bool IsDark, bool HighContrast, Color AccentColor, Brush Inactive, Brush Active, Brush LineWash)? cachedHighlightBrushes;

    internal static (Brush Inactive, Brush Active, Brush LineWash) CreateHighlightBrushes()
    {
        bool highContrast = ThemePalette.HighContrast;
        bool isDark = ThemePalette.GlassIsDark;
        if (highContrast)
            return (SystemColors.HighlightBrush, SystemColors.HighlightBrush, SystemColors.ControlBrush);

        var accent = (ThemePalette.OnGlass("Accent") as SolidColorBrush ?? ThemePalette.Brush("Accent")).Color;
        if (cachedHighlightBrushes is { } cached
            && cached.IsDark == isDark
            && !cached.HighContrast
            && cached.AccentColor == accent)
        {
            return (cached.Inactive, cached.Active, cached.LineWash);
        }

        var inactive = new SolidColorBrush(Color.FromArgb(0x45, accent.R, accent.G, accent.B));
        inactive.Freeze();
        var active = new SolidColorBrush(Color.FromArgb(0x88, accent.R, accent.G, accent.B));
        active.Freeze();
        var wash = new SolidColorBrush(Color.FromArgb(0x20, accent.R, accent.G, accent.B));
        wash.Freeze();
        cachedHighlightBrushes = (isDark, highContrast, accent, inactive, active, wash);
        return (inactive, active, wash);
    }

    internal static void AppendRichRuns(
        InlineCollection inlines,
        IReadOnlyList<RichRun> runs,
        IReadOnlyList<string> terms,
        Brush inactiveMatchBrush,
        List<Run>? matchRuns,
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
                    run.FontWeight = FontWeights.Bold;
                    if (ThemePalette.HighContrast) run.Foreground = SystemColors.HighlightTextBrush;
                    matchRuns?.Add(run);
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
        List<Run>? matchRuns,
        List<(SyntaxKind Kind, Run Run)>? trackedSyntaxRuns = null)
    {
        if (lineText.Length == 0) return;

        void EmitSegment(int start, int length, SyntaxKind kind, bool isMatch)
        {
            if (length <= 0) return;
            var run = new Run(lineText.Substring(start, length));
            var syntaxBrush = SyntaxBrushFor(kind);
            if (syntaxBrush is not null) run.Foreground = syntaxBrush;
            if (IsItalicSyntax(kind)) run.FontStyle = FontStyles.Italic;
            if (kind is SyntaxKind.Keyword or SyntaxKind.Attribute) run.FontWeight = FontWeights.Medium;

            if (isMatch)
            {
                run.Background = inactiveMatchBrush;
                run.FontWeight = FontWeights.Bold;
                if (ThemePalette.HighContrast) run.Foreground = SystemColors.HighlightTextBrush;
                matchRuns?.Add(run);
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
            foreach (var (mStart, mLen) in matchSpans)
            {
                if (mStart > cursor) EmitSegment(cursor, mStart - cursor, SyntaxKind.Plain, false);
                EmitSegment(mStart, mLen, SyntaxKind.Plain, true);
                cursor = mStart + mLen;
            }
            if (cursor < lineText.Length) EmitSegment(cursor, lineText.Length - cursor, SyntaxKind.Plain, false);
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
                    EmitSegment(cur, mStart - cur, syn.Kind, false);
                int hitStart = Math.Max(cur, mStart);
                int hitEnd = Math.Min(sEnd, mEnd);
                if (hitEnd > hitStart)
                    EmitSegment(hitStart, hitEnd - hitStart, syn.Kind, true);
                cur = hitEnd;
                if (mEnd <= sEnd) scan++;
                else break;
            }
            if (cur < sEnd)
                EmitSegment(cur, sEnd - cur, syn.Kind, false);
        }
    }

    async Task RenderRichTextDocumentAsync(string content, Hit hit, string query, CancellationToken token = default)
    {
        textBarIsWordDocument = false;
        matchAnchors.Clear();
        syntaxRuns.Clear();
        primaryWashParagraphs.Clear();
        primaryMatchParagraph = null;
        currentMatchIndex = 0;

        string normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        var matchInfo = LocateTextMatches(hit, normalized, lines, query);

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
            var topNotice = new Paragraph(new Run(UiText.Get(UiStrings.PreviewOmittedPreviousLines, windowStart - 1))) { Margin = new Thickness(0, 0, 0, 6), FontSize = 11 };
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
                if (firstMatch.Length > 0) focus = Math.Max(0, firstMatch.Start - 1200);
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

            var localMatchRuns = new List<Run>();
            if (useSyntax && !slicedLongLine)
            {
                AppendSyntaxHighlightedRuns(paragraph.Inlines, lineText, scratchSyntax, spans, inactiveMatchBrush, localMatchRuns, syntaxRuns);
            }
            else
            {
                AppendSyntaxHighlightedRuns(paragraph.Inlines, lineText, [], spans, inactiveMatchBrush, localMatchRuns);
            }
            foreach (var run in localMatchRuns)
                matchAnchors.Add((paragraph, run, lineNumber, null));

            doc.Blocks.Add(paragraph);
            if ((lineNumber - windowStart) % 120 == 119)
            {
                await Dispatcher.Yield(DispatcherPriority.Background);
                if (token.IsCancellationRequested || cancellation.IsCancellationRequested) return;
            }
        }

        if (windowEnd < totalLines)
        {
            var bottomNotice = new Paragraph(new Run(UiText.Get(UiStrings.PreviewLimited).TrimStart('\r', '\n'))) { Margin = new Thickness(0, 6, 0, 0), FontSize = 11 };
            bottomNotice.SetResourceReference(TextElement.ForegroundProperty, "Muted");
            doc.Blocks.Add(bottomNotice);
        }

        Text.Document = doc;

        int? primaryDisplayLine = matchAnchors.Count > 0 ? matchAnchors[0].LineNumber : matchInfo.PrimaryLine;
        if (primaryDisplayLine is int displayLine)
        {
            TextMatchBar.Visibility = Visibility.Visible;
            TextLineLabel.Text = UiText.Get(UiStrings.PreviewCodeLine, displayLine);
            TextLinePill.Visibility = Visibility.Visible;
            TextJumpButton.Visibility = Visibility.Visible;
            if (matchAnchors.Count > 0)
            {
                TextMatchLabel.Text = UiText.Get(UiStrings.PreviewMatchCount, matchAnchors.Count);
                TextMatchPill.Visibility = Visibility.Visible;
            }
            else
            {
                TextMatchPill.Visibility = Visibility.Collapsed;
            }
            _ = Dispatcher.BeginInvoke(new Action(() => JumpToTextMatch(0)), DispatcherPriority.Loaded);
        }
        else
        {
            TextMatchBar.Visibility = Visibility.Collapsed;
        }

        if (isCode && matchInfo.PrimaryLine is int codeStart)
        {
            int codeEnd = matchInfo.EndLine ?? codeStart;
            Note.Text = UiText.Get(UiStrings.CodeLines, codeStart, codeEnd) + (matchInfo.Symbol is null ? "" : " · " + matchInfo.Symbol) + " · " + hit.Path;
        }
        else
        {
            Note.Text = hit.Path;
        }
    }

    void JumpToTextMatch(int index)
    {
        if (matchAnchors.Count > 0)
        {
            if (currentMatchIndex >= 0 && currentMatchIndex < matchAnchors.Count)
                matchAnchors[currentMatchIndex].Run.Background = inactiveMatchBrush;
            currentMatchIndex = ((index % matchAnchors.Count) + matchAnchors.Count) % matchAnchors.Count;
            var target = matchAnchors[currentMatchIndex];
            target.Run.Background = activeMatchBrush;
            if (!string.IsNullOrWhiteSpace(target.Label))
                TextLineLabel.Text = UiText.Get(UiStrings.PillReasonSection, TruncateLabel(target.Label, 48));
            else if (!textBarIsWordDocument && target.LineNumber > 0)
                TextLineLabel.Text = UiText.Get(UiStrings.PreviewCodeLine, target.LineNumber);
            target.Paragraph.BringIntoView();
            return;
        }
        primaryMatchParagraph?.BringIntoView();
    }

    void TextJump_Click(object sender, RoutedEventArgs e)
    {
        if (matchAnchors.Count > 0) JumpToTextMatch(currentMatchIndex + 1);
        else primaryMatchParagraph?.BringIntoView();
    }
}
