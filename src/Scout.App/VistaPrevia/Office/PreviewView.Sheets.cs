using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Scout.Core;

namespace Scout;

// The sheets of Excel as they look. When the file does not say it, its text is shown by PreviewView.Office.cs.
public partial class PreviewView
{
    WorkbookLook? workbookLook;
    OfficePictures? sheetPictures;
    SheetBoard? sheetBoard;

    static WorkbookLook? ReadWorkbook(string path, CancellationToken token)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return WorkbookLook.Read(file, CultureInfo.CurrentCulture, token);
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException or FormatException) { return null; }
    }

    async Task ShowWorkbookAsync(WorkbookLook book, Hit hit, string query)
    {
        sheetPictures = new OfficePictures(hit.Path, cancellation.Token);
        officeIsPowerPoint = false;
        ShowSurface(PreviewSurface.Office);
        SlidesScroller.Visibility = Visibility.Collapsed;
        SlideThumbs.Visibility = Visibility.Collapsed;
        SheetGridHost.Visibility = Visibility.Visible;
        UsePaper(SheetGridHost, true);
        ShowFact(Counted(book.Sheets.Count, UiStrings.PreviewOneSheet, UiStrings.PreviewSheets));
        AddSheetTabs(book.Sheets.Count);

        string? wanted = ParseSheetNameHint(hit.Preview);
        int preferred = wanted is null ? -1 : book.Sheets.ToList().FindIndex(s => string.Equals(s.Name, wanted, StringComparison.OrdinalIgnoreCase));
        await FindInWorkbookAsync(book, hit, query, null, preferred, cancellation.Token);
        if (!cancellation.IsCancellationRequested) OpenFind(query, (typed, token) => FindInWorkbookAsync(book, hit, query, typed, Math.Max(0, activeSheetIndex), token));
    }

    void AddSheetTabs(int count)
    {
        sheetTabButtons.Clear();
        SheetTabsPanel.Children.Clear();
        activeSheetIndex = -1;
        for (int s = 0; s < count; s++)
        {
            int index = s;
            var tab = new Button();
            tab.SetResourceReference(StyleProperty, "LabelButton");
            tab.Click += (_, _) => { keep = null; SelectExcelSheet(index); };
            sheetTabButtons.Add(tab);
            SheetTabsPanel.Children.Add(tab);
        }
    }

    /// <param name="fromSheet">Where to start, or a negative number to start where the book was left.</param>
    async Task FindInWorkbookAsync(WorkbookLook book, Hit hit, string query, string? typed, int fromSheet, CancellationToken token)
    {
        static bool Has(SheetCell cell, IReadOnlyList<string> words) => cell.Text.Length > 0 && (ContainsAnyTerm(cell.Text, words) || cell.Raw is { } raw && ContainsAnyTerm(raw, words));
        var (terms, cells, place) = await Task.Run(() =>
        {
            var words = typed is not null ? [typed] : DocumentTerms(hit, query, some => book.Sheets.Any(s => s.Cells.Values.Any(cell => Has(cell, some))));
            var found = new List<(int, int, int)>();
            for (int s = 0; s < book.Sheets.Count; s++)
            {
                token.ThrowIfCancellationRequested();
                var sheet = book.Sheets[s];
                // What is hidden in the sheet cannot be shown, so it does not count.
                found.AddRange(sheet.Cells.Where(c => c.Key.Row < sheet.Rows.Length && c.Key.Column < sheet.Columns.Length && sheet.Rows[c.Key.Row] > 0 && sheet.Columns[c.Key.Column] > 0 && Has(c.Value, words)).Select(c => (s, c.Key.Row, c.Key.Column)).Order());
            }
            if (typed is not null) return (words, found, null);
            // The index keeps the numbers as they are, not as the sheet shows them.
            var all = book.Sheets.SelectMany((sheet, s) => sheet.Cells
                .Where(c => c.Value.Text.Length > 0 && c.Key.Row < sheet.Rows.Length && c.Key.Column < sheet.Columns.Length && sheet.Rows[c.Key.Row] > 0 && sheet.Columns[c.Key.Column] > 0)
                .OrderBy(c => c.Key).Select(c => (s, c.Key.Row, c.Key.Column, c.Value.Raw ?? c.Value.Text))).ToArray();
            return (words, found, PassageInCells(all, hit, query, fromSheet, found, token));
        }, token);
        if (token.IsCancellationRequested) return;

        activeExcelTerms = terms;
        excelMatches.Clear();
        excelMatches.AddRange(cells);
        currentExcelMatchIndex = -1;
        matchesArePartial = book.Sheets.Any(s => s.Truncated);
        for (int s = 0; s < sheetTabButtons.Count; s++)
            sheetTabButtons[s].Content = book.Sheets[s].Name + (excelMatches.Any(m => m.SheetIndex == s) ? " •" : "");

        if (place is { } cell && !excelMatches.Contains(cell))
        {
            SelectExcelSheet(cell.Sheet);
            ShowCount();
            var board = sheetBoard;
            board?.Show(cell.Row, cell.Column);
            Keep(() => { if (ReferenceEquals(board, sheetBoard)) board?.Show(cell.Row, cell.Column); });
            _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () => { if (currentExcelMatchIndex < 0 && ReferenceEquals(board, sheetBoard)) board?.Show(cell.Row, cell.Column); });
            return;
        }
        int start = place is { } there ? excelMatches.IndexOf(there) : excelMatches.FindIndex(m => m.SheetIndex >= Math.Max(0, fromSheet));
        if (start < 0 && excelMatches.Count > 0) start = 0;
        SelectExcelSheet(start >= 0 ? excelMatches[start].SheetIndex : fromSheet >= 0 ? fromSheet : book.Active);
        if (start >= 0) JumpToCellMatch(start);
        else ShowCount();
    }

    void DrawSheet(SheetLook sheet)
    {
        sheetBoard = new SheetBoard(sheet, sheetPictures!, activeExcelTerms);
        var scroller = new ScrollViewer { CanContentScroll = true, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = sheetBoard, Focusable = false };
        // The letters of the columns stay above, so the sheet dissolves only at the bottom.
        Glass.ScrollEdge.SetSize(scroller, Glass.ScrollEdge.GetSize(this));
        Glass.ScrollEdge.SetHardTop(scroller, true);
        SheetGridHost.Children.Add(new Border { CornerRadius = new CornerRadius(8), Background = Brushes.White, ClipToBounds = true, Child = scroller });
    }

    void ShowCellMatch(int index)
    {
        currentExcelMatchIndex = index;
        var (sheet, row, column) = excelMatches[index];
        if (activeSheetIndex != sheet) SelectExcelSheet(sheet);
        ShowCount();
        DrawSheetTicks();
        var board = sheetBoard;
        board?.Show(row, column);
        Keep(() => { if (index == currentExcelMatchIndex) ShowCellMatch(index); });
        // A sheet that has just been put there has no size until it is laid out.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () => { if (index == currentExcelMatchIndex && ReferenceEquals(board, sheetBoard)) board?.Show(row, column); });
    }
}
