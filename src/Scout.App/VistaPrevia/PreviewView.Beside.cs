using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Scout.Core;

namespace Scout;

public partial class PreviewView
{
    // Only seen in passing: it does not count as the place where the reading was left.
    bool beside, glance;
    string factOfDocument = "", kindOfFile = "", sizeOfFile = "", whenOfFile = "", shownQuery = "";
    Hit? shownHit;
    IReadOnlyList<(double Seconds, string? Snippet)> foundMoments = [];
    Action? showFolderRows;

    /// <summary>
    /// The small form, at the side of the results: the name, one fact below it, the document and where in it is what was looked for. The tools wait for the big one.
    /// </summary>
    internal bool Beside
    {
        get => beside;
        set
        {
            if (beside == value) return;
            // It is asked before anything has another size.
            if (Keeps) leftAt = null;
            pdfTakesSize = pdfItems.Count > 0;
            beside = value;
            glance = value && (glance || pdfItems.Count == 0);
            Frame.Margin = value ? new Thickness(18, 12, 8, 10) : new Thickness(14);
            HeaderRow.Margin = new Thickness(0, 0, 0, value ? 10 : 12);
            CloseButton.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            MaximizeButton.Margin = value ? new Thickness(8, 0, 0, 0) : new Thickness(8, 0, 8, 0);
            DockPanel.SetDock(Fact, value ? Dock.Bottom : Dock.Right);
            Fact.Margin = value ? new Thickness(0, 3, 0, 0) : new Thickness(12, 2, 16, 0);
            if (value) Note.Visibility = Visibility.Collapsed; else Note.ClearValue(VisibilityProperty);
            ShowMaximize(!value && stateSource is { WindowState: WindowState.Maximized });
            ShowTools();
            PaintFact();
            PaintPlace();
            ShowWaysOut();
            showFolderRows?.Invoke();
            PlaceInside();
            // Big it was asked for; at the side it is only seen in passing.
            AskForMoreText();
            if (value) Video.Rest(); else Video.Start();
            if (pdfItems.Count > 0) LayoutPdf(true);
        }
    }

    /// <summary>A white sheet, which in a dark panel comes in slower.</summary>
    internal bool White => currentSurface == PreviewSurface.Pdf || currentSurface is PreviewSurface.Office or PreviewSurface.Paper;

    /// <summary>Beside the list, what the file is, to tell it from the others; big, how long the document is.</summary>
    void PaintFact()
    {
        // Of a picture its measures say more than its weight, and of a video its length.
        bool ownFact = currentSurface is PreviewSurface.Picture or PreviewSurface.Video or PreviewSurface.Folder && factOfDocument.Length > 0;
        Fact.Text = beside && kindOfFile.Length > 0 ? Joined(kindOfFile, ownFact ? factOfDocument : sizeOfFile, whenOfFile) : factOfDocument;
        Fact.Visibility = Fact.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    static string Joined(params string[] parts) => string.Join(" · ", parts.Where(part => part.Length > 0));

    async Task ReadFileFactAsync(string path)
    {
        var token = cancellation.Token;
        var read = await Task.Run(() =>
        {
            try
            {
                var file = new FileInfo(path);
                return (file.Extension.TrimStart('.').ToUpperInvariant(), StorageUsage.FormatBytes(file.Length), WhenText(file.LastWriteTime, DateTime.Now));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return ("", "", ""); }
        }, token);
        if (token.IsCancellationRequested) return;
        (kindOfFile, sizeOfFile, whenOfFile) = read;
        PaintFact();
    }

    /// <summary>Under the document, where in it is what was looked for.</summary>
    void PaintPlace()
    {
        Place.Text = !beside ? "" : Note.Text.Length > 0 && currentSurface == PreviewSurface.Folder ? Note.Text : currentSurface switch
        {
            PreviewSurface.Pdf when pdfItems.Count > 0 => Joined(UiText.Get(UiStrings.PreviewPageStarts, pageIndex + 1) + " " + UiText.Get(UiStrings.PageCountOf, pdfItems.Count), Matches(pdfMatches.Count)),
            PreviewSurface.Office when officeIsPowerPoint && slideCount > 0 => Joined(UiText.Get(UiStrings.PreviewSlideHeader, currentSlide + 1) + " " + UiText.Get(UiStrings.PageCountOf, slideCount), Matches(slideMatches.Count)),
            PreviewSurface.Paper when paperMatches.Count > 0 || paperPassage || shownHit is null || !NamedLike(shownHit.Path, shownQuery) => Joined(PaperPlace(), Matches(paperMatches.Count)),
            PreviewSurface.Office => Joined(SheetPlace(), Matches(excelMatches.Count)),
            PreviewSurface.Text when matchAnchors.Count > 0 || primaryMatchParagraph is not null && TextLineLabel.Text.Length > 0 => Joined(TextLineLabel.Text, Matches(ShownText?.Matches ?? matchAnchors.Count)),
            PreviewSurface.Html => Matches(htmlMatches.Total),
            PreviewSurface.Video when foundMoments.Count > 0 => UiText.Get(UiStrings.PreviewFoundAt, string.Join(" · ", foundMoments.Select(m => MediaChannels.Clock(m.Seconds)).Take(3)) + (foundMoments.Count > 3 ? "…" : "")),
            PreviewSurface.Picture when shownHit?.Media?.Channel is "ocr" or "image_ocr" => UiText.Get(UiStrings.PillReasonImageOcr),
            PreviewSurface.Text or PreviewSurface.Paper or PreviewSurface.Picture or PreviewSurface.Video or PreviewSurface.Nothing when shownHit is { } hit && NamedLike(hit.Path, shownQuery) => UiText.Get(UiStrings.PreviewFoundByName),
            _ => ""
        };
        Place.Visibility = Place.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    static string Matches(int count) => count == 0 ? "" : Counted(count, UiStrings.PreviewOneMatch, UiStrings.PreviewMatchCount);

    string SheetPlace()
    {
        string? name = activeSheetIndex < 0 ? null : workbookLook?.Sheets.ElementAtOrDefault(activeSheetIndex)?.Name ?? activeWorkbook?.Sheets.ElementAtOrDefault(activeSheetIndex)?.Name;
        if (name is null) return "";
        name = TruncateLabel(name, 24);
        return workbookLook is not null && currentExcelMatchIndex >= 0 && currentExcelMatchIndex < excelMatches.Count ? UiText.Get(UiStrings.PillReasonSheetRow, name, excelMatches[currentExcelMatchIndex].RowIndex + 1) : UiText.Get(UiStrings.PillReasonSheet, name);
    }

    /// <summary>All the words that were looked for are in the name of the file.</summary>
    internal static bool NamedLike(string path, string query)
    {
        var words = Regex.Matches(Looked(query), @"[\p{L}\p{N}]{2,}");
        string name = Ranking.Normalize(Path.GetFileNameWithoutExtension(path));
        return words.Count > 0 && words.All(word => name.Contains(Ranking.Normalize(word.Value), StringComparison.Ordinal));
    }

    /// <summary>The buttons to open it are already under the list.</summary>
    void ShowWaysOut()
    {
        NothingActions.Visibility = !beside && openIsThere ? Visibility.Visible : Visibility.Collapsed;
        FolderTools.Visibility = beside ? Visibility.Collapsed : Visibility.Visible;
    }
}
