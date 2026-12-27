using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Threading;
using Scout.Core;

namespace Scout;

// The place of the result in the document, for every kind that is drawn with paragraphs.
public partial class PreviewView
{
    /// <summary>What can be drawn at once without the window waiting. A longer document is drawn around the place of the result.</summary>
    const int ShownBlocks = 2500, BlocksBefore = 400;
    /// <summary>Where in <see cref="primaryMatchParagraph"/> the passage is, in letters.</summary>
    int primaryMatchOffset;

    /// <summary>Marks the paragraphs of the passage and chooses the match to open at.</summary>
    /// <param name="written">The paragraphs in their order, with the text that was looked in.</param>
    /// <returns>-1 when none of the words is in the passage: the document opens at the passage itself.</returns>
    int StartAtPassage(IReadOnlyList<(Paragraph Drawn, string Text)> written, FoundPassage found, IReadOnlyList<string> terms)
    {
        primaryMatchParagraph = written[found.Piece].Drawn;
        primaryMatchOffset = found.Start;
        int start = MatchInPassage(written, found, terms);
        foreach (var other in primaryWashParagraphs) other.ClearValue(TextElement.BackgroundProperty);
        primaryWashParagraphs.Clear();
        if (start < 0)
            for (int i = found.First; i <= found.Last; i++)
            {
                // The colour that a paragraph has in the document stays.
                if (written[i].Drawn is not { Background: null } paragraph || written[i].Text.Length == 0) continue;
                paragraph.Background = CreateHighlightBrushes().Inactive;
                primaryWashParagraphs.Add(paragraph);
            }
        return start;
    }

    /// <summary>The match nearest to the place that was found, from it on and then before it, without leaving the passage.</summary>
    int MatchInPassage(IReadOnlyList<(Paragraph Drawn, string Text)> written, FoundPassage found, IReadOnlyList<string> terms)
    {
        foreach (int i in Enumerable.Range(found.Piece, found.Last - found.Piece + 1).Concat(Enumerable.Range(found.First, found.Piece - found.First).Reverse()))
        {
            int first = matchAnchors.FindIndex(a => ReferenceEquals(a.Paragraph, written[i].Drawn));
            if (first < 0) continue;
            int nth = i == found.Piece ? FindTermSpans(written[i].Text, terms).FindIndex(s => s.Start + s.Length > found.Start) : 0;
            if (nth >= 0) return Math.Min(first + nth, matchAnchors.FindLastIndex(a => ReferenceEquals(a.Paragraph, written[i].Drawn)));
        }
        return -1;
    }

    void ShowPassage()
    {
        if (primaryMatchParagraph is not { } paragraph) return;
        paragraph.BringIntoView();
        Text.UpdateLayout();
        CenterText(PlaceIn(paragraph, primaryMatchOffset));
    }

    void CenterText(TextPointer at)
    {
        var place = at.GetCharacterRect(LogicalDirection.Forward);
        if (!place.IsEmpty) Text.ScrollToVerticalOffset(Math.Max(0, Text.VerticalOffset + place.Top + place.Height / 2 - Text.ViewportHeight / 2));
    }

    static TextPointer PlaceIn(Paragraph paragraph, int letters)
    {
        for (var at = paragraph.ContentStart; at is not null && at.CompareTo(paragraph.ContentEnd) < 0; at = at.GetNextContextPosition(LogicalDirection.Forward))
        {
            if (at.GetPointerContext(LogicalDirection.Forward) != TextPointerContext.Text) continue;
            int run = at.GetTextRunLength(LogicalDirection.Forward);
            if (letters < run) return at.GetPositionAtOffset(letters) ?? at;
            letters -= run;
        }
        return paragraph.ContentStart;
    }

    /// <summary>The part of a very long document that has the place of the result, or what is being looked for in it.</summary>
    static WordSheet PartWithPassage(WordSheet sheet, Hit hit, string query, string? typed)
    {
        if (sheet.Blocks.Count <= ShownBlocks) return sheet;
        int block = 0;
        if (typed is { Length: > 0 }) block = Math.Max(0, sheet.Blocks.ToList().FindIndex(b => WordPaper.Texts([b]).Any(text => ContainsAnyTerm(text, [typed]))));
        else if (typed is null && PassageLocator.Find(sheet.Blocks.Select(b => string.Join("\n", WordPaper.Texts([b]))).ToArray(), hit.Preview, query) is { } found) block = found.Piece;
        return sheet.Part(Math.Clamp(block - BlocksBefore, 0, sheet.Blocks.Count - ShownBlocks), ShownBlocks);
    }

    /// <summary>The place of the result among the matches and the texts of the slides.</summary>
    (int Slide, int Match)? PassageInSlides(PresentationModel model, Hit hit, string query, IReadOnlyList<string> terms)
    {
        var places = new List<(int Slide, int Before)>();
        var texts = new List<string>();
        for (int s = 0; s < model.Slides.Count; s++)
        {
            int before = 0;
            foreach (string text in TextsAt(model, s))
            {
                places.Add((s, before));
                texts.Add(text);
                before += FindTermSpans(text, terms).Count;
            }
        }
        if (PassageLocator.Find(texts, hit.Preview, query) is not { } found) return null;
        int slide = places[found.Piece].Slide;
        int inside = places[found.Piece].Before + FindTermSpans(texts[found.Piece], terms).Count(s => s.Start + s.Length <= found.Start);
        int total = TextsAt(model, slide).Sum(text => FindTermSpans(text, terms).Count);
        return (slide, total == 0 ? -1 : Math.Min(inside, total - 1));
    }

    /// <summary>The cell of the result. The same rows can be in every sheet, so the one that the result names is looked in first.</summary>
    static (int Sheet, int Row, int Column)? PassageInCells(IReadOnlyList<(int Sheet, int Row, int Column, string Text)> cells, Hit hit, string query, int preferred, IReadOnlyList<(int, int, int)> matches, System.Threading.CancellationToken token)
    {
        foreach (var some in new[] { preferred < 0 ? [] : cells.Where(c => c.Sheet == preferred).ToArray(), cells })
        {
            if (PassageLocator.Find(some.Select(c => c.Text).ToArray(), hit.Preview, query, token) is not { } found) continue;
            var lit = matches.ToHashSet();
            // A cell with one of the words, in the passage, says more than the first of its cells.
            foreach (int i in Enumerable.Range(found.Piece, found.Last - found.Piece + 1).Concat(Enumerable.Range(found.First, found.Piece - found.First).Reverse()))
                if (lit.Contains((some[i].Sheet, some[i].Row, some[i].Column))) return (some[i].Sheet, some[i].Row, some[i].Column);
            return (some[found.Piece].Sheet, some[found.Piece].Row, some[found.Piece].Column);
        }
        return null;
    }
}
