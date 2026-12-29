using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Scout.Core;

namespace Scout;

// The pages of Word as they look. When the file does not say it, its text is shown by PreviewView.Office.cs.
public partial class PreviewView
{
    /// <summary>How the Word document looks, or null when only its text is known.</summary>
    WordSheet? wordSheet;
    WordPages? wordPages;
    WordBoard? wordBoard;
    readonly MatchTicks paperTicks = new();
    readonly List<(int Piece, int Start, int Length)> paperMatches = [];
    int currentPaperMatch = -1;
    bool paperPassage;

    static (WordSheet Sheet, WordPages Pages)? ReadSheet(string path, CancellationToken token)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return WordSheet.Read(file, 20_000, token) is { } sheet ? (sheet, WordPages.Lay(sheet, new PageFonts(), token)) : null;
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException or FormatException) { return null; }
    }

    async Task ShowPaperAsync(WordSheet sheet, WordPages pages, Hit hit, string query)
    {
        var scroller = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        var board = wordBoard = new WordBoard(pages, new OfficePictures(hit.Path, cancellation.Token), scroller);
        System.Windows.Automation.AutomationProperties.SetName(board, hit.Title);
        board.PageChanged += PaintPaperPlace;
        var column = new StackPanel();
        column.Children.Add(board);
        if (sheet.Truncated)
        {
            var notice = new TextBlock { Text = UiText.Get(UiStrings.PreviewLimited).TrimStart('\r', '\n'), TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(12, 0, 12, 20) };
            notice.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            column.Children.Add(notice);
        }
        scroller.Content = column;
        // Another width leaves the matches at another height.
        scroller.ScrollChanged += (_, e) =>
        {
            if (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0) DrawPaperTicks();
            // Only going to a match moves the pages without another size and without somebody moving them.
            else if (e.VerticalChange != 0 && !goingToPaper && keep is not null) leftAt ??= e.VerticalOffset - e.VerticalChange;
        };
        PaperHost.Children.Clear();
        PaperHost.Children.Add(scroller);
        PaperHost.Children.Add(paperTicks);
        matchesArePartial = sheet.Truncated;
        ShowFact(Counted(pages.Pages.Count, UiStrings.PreviewOnePage, UiStrings.PreviewPages));
        ShowSurface(PreviewSurface.Paper);
        Glass.Motion.Paper(PaperHost);
        await FindInPaperAsync(pages, board, hit, query, null, cancellation.Token);
        if (!cancellation.IsCancellationRequested) OpenFind(query, (typed, token) => FindInPaperAsync(pages, board, hit, query, typed, token));
    }

    /// <param name="typed">What was written in the search of the document, or null for what was searched in Scout.</param>
    async Task FindInPaperAsync(WordPages pages, WordBoard board, Hit hit, string query, string? typed, CancellationToken token)
    {
        var (matches, found, start) = await Task.Run(() =>
        {
            var texts = pages.Pieces.Select(p => p.Text).ToArray();
            var terms = typed is not null ? [typed] : DocumentTerms(hit, query, words => texts.Any(text => ContainsAnyTerm(text, words)));
            var all = new List<(int Piece, int Start, int Length)>();
            for (int i = 0; i < texts.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                foreach (var (at, length) in FindTermSpans(texts[i], terms)) all.Add((i, at, length));
            }
            var passage = typed is null ? PassageLocator.Find(texts, hit.Preview, query, token) : null;
            return (all, passage, passage is null ? all.Count > 0 ? 0 : -1 : MatchInPassage(all, passage));
        }, token);
        if (token.IsCancellationRequested) return;

        paperMatches.Clear();
        paperMatches.AddRange(matches);
        currentPaperMatch = start;
        // When none of its words is in it, the whole passage is marked.
        paperPassage = found is not null && start < 0;
        board.Mark(matches, start, paperPassage ? (found!.First, found.Last) : null);
        ShowCount();
        // Nothing has a place until the pages are laid out.
        await Dispatcher.InvokeAsync(() =>
        {
            if (token.IsCancellationRequested || cancellation.IsCancellationRequested) return;
            if (currentPaperMatch >= 0) JumpToPaperMatch(currentPaperMatch);
            else if (found is not null) BringPaper(found.Piece, found.Start);
            PaintPaperPlace();
            DrawPaperTicks();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>The match nearest to the place that was found, from it on and then before it, without leaving the passage.</summary>
    static int MatchInPassage(List<(int Piece, int Start, int Length)> matches, FoundPassage found)
    {
        int next = matches.FindIndex(m => m.Piece > found.Piece || m.Piece == found.Piece && m.Start + m.Length > found.Start);
        if (next >= 0 && matches[next].Piece <= found.Last) return next;
        int before = matches.FindLastIndex(m => m.Piece < found.Piece || m.Piece == found.Piece && m.Start < found.Start);
        return before >= 0 && matches[before].Piece >= found.First ? before : -1;
    }

    void JumpToPaperMatch(int index)
    {
        if (wordBoard is not { } board || index < 0 || index >= paperMatches.Count) return;
        currentPaperMatch = index;
        board.Choose(index);
        BringPaper(paperMatches[index].Piece, paperMatches[index].Start);
        ShowCount();
        DrawPaperTicks();
        PaintPaperPlace();
    }

    bool goingToPaper;

    void BringPaper(int piece, int start)
    {
        if (wordBoard is not { } board) return;
        goingToPaper = true;
        board.Bring(piece, start);
        goingToPaper = false;
        Keep(() => BringPaper(piece, start));
    }

    string PaperPlace() => wordBoard is not { Pages: > 0 } board ? "" : UiText.Get(UiStrings.PreviewPageStarts, board.Page + 1) + " " + UiText.Get(UiStrings.PageCountOf, board.Pages);

    void PaintPaperPlace()
    {
        if (currentSurface != PreviewSurface.Paper) return;
        TextLineLabel.Text = PaperPlace();
        PaintPlace();
    }

    void DrawPaperTicks()
    {
        if (currentSurface != PreviewSurface.Paper || wordBoard is not { } board || searchAgain is null && paperMatches.Count == 0) return;
        if (PaperHost.Children.OfType<ScrollViewer>().FirstOrDefault() is not { ScrollableHeight: > 0 } || paperMatches.Count == 0) { paperTicks.Clear(); return; }
        paperTicks.Show(Enumerable.Range(0, paperMatches.Count).Select(board.Depth).ToArray(), currentPaperMatch);
    }

    void ClosePaper()
    {
        wordSheet = null;
        wordPages = null;
        wordBoard = null;
        paperMatches.Clear();
        currentPaperMatch = -1;
        PaperHost.Children.Clear();
    }
}
