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
    async Task LoadOfficePreviewAsync(Hit hit, IndexStore store, string query, string ext)
    {
        activeOfficeHit = hit;
        activeOfficeStore = store;
        activeOfficeQuery = query;
        activeOfficeExt = ext;

        if (ext == ".xlsx")
        {
            workbookLook = await Task.Run(() => ReadWorkbook(hit.Path, cancellation.Token), cancellation.Token);
            if (cancellation.IsCancellationRequested) return;
            if (workbookLook is not null)
            {
                await LoadStructuredOfficeFallbackAsync(hit, store, query, ext);
                return;
            }
        }

        if (ext == ".docx")
        {
            wordSheet = await Task.Run(() => ReadSheet(hit.Path, cancellation.Token), cancellation.Token);
            if (cancellation.IsCancellationRequested) return;
            if (wordSheet is not null)
            {
                await LoadStructuredOfficeFallbackAsync(hit, store, query, ext);
                return;
            }
        }

        // Slides that Scout can draw need no other program: they open at once, and their words can be marked and copied.
        if (ext == ".pptx")
        {
            slideDeck = await Task.Run(() => ReadDeck(hit.Path, cancellation.Token), cancellation.Token);
            if (cancellation.IsCancellationRequested) return;
            if (slideDeck is not null)
            {
                await LoadStructuredOfficeFallbackAsync(hit, store, query, ext);
                return;
            }
        }

        var (hasShellHandler, clsid) = await ShellPreviewHost.TryResolveHandlerClsidAsync(hit.Path, cancellation.Token);
        if (cancellation.IsCancellationRequested) return;
        if (hasShellHandler)
        {
            var host = new ShellPreviewHost();
            host.EscapeRequested += () => CloseRequested?.Invoke();
            shellPreview = host;
            ShellHost.Children.Clear();
            ShellHost.Children.Add(host);
            ShellLoadingText.Text = UiText.Get(UiStrings.PreviewShellLoading);
            ShellLoadingText.Visibility = Visibility.Visible;
            ShowSurface(PreviewSurface.Shell);
            Note.Text = UiText.Get(UiStrings.PreviewShellLoadingNote) + hit.Path;
            ShellHost.UpdateLayout();

            bool attached = await host.ActivateAndPreviewAsync(clsid, hit.Path, cancellation.Token);
            if (cancellation.IsCancellationRequested)
            {
                DisposeShellPreview();
                return;
            }

            if (attached)
            {
                ShellLoadingText.Visibility = Visibility.Collapsed;
                shellPreviewAvailable = true;
                showingShellPreview = true;
                Note.Text = ShellPreviewNotePrefix + hit.Path;
                await UpdateShellHeaderControlsAsync(hit, store, query, ext);
                return;
            }

            DisposeShellPreview();
        }

        await LoadStructuredOfficeFallbackAsync(hit, store, query, ext);
    }

    async Task UpdateShellHeaderControlsAsync(Hit hit, IndexStore store, string query, string ext)
    {
        bool canShowMatches = !ShellPreviewHost.IsLegacyBinaryOfficeExtension(ext);
        if (!canShowMatches)
        {
            if (!string.IsNullOrWhiteSpace(hit.Preview))
            {
                canShowMatches = true;
            }
            else
            {
                string? indexed = await Task.Run(() =>
                {
                    try { return store.DocumentBody(hit.Path); }
                    catch { return null; }
                }, cancellation.Token);
                if (cancellation.IsCancellationRequested) return;
                canShowMatches = !string.IsNullOrEmpty(indexed);
            }
        }

        if (!canShowMatches || !showingShellPreview)
        {
            OfficeModeToggleButton.Visibility = Visibility.Collapsed;
            ShellMatchJumpPill.Visibility = Visibility.Collapsed;
            return;
        }

        OfficeModeToggleButton.Content = ToggleToMatchesLabel;
        OfficeModeToggleButton.Visibility = Visibility.Visible;

        shellMatchPillText = BuildShellMatchPillText(hit, query, ext);
        if (!string.IsNullOrWhiteSpace(shellMatchPillText))
        {
            ShellMatchJumpPill.Content = shellMatchPillText;
            ShellMatchJumpPill.Visibility = Visibility.Visible;
        }
        else
        {
            ShellMatchJumpPill.Visibility = Visibility.Collapsed;
        }
    }

    static string? BuildShellMatchPillText(Hit hit, string query, string ext)
    {
        if (string.IsNullOrWhiteSpace(query) && string.IsNullOrWhiteSpace(hit.Preview))
            return null;

        if (ext == ".pptx" && ParseSlideNumberHint(hit.Preview) is int slideNum)
            return UiText.Get(UiStrings.PreviewSlideJumpMatch, slideNum);

        if (ext == ".xlsx" && ParseSheetNameHint(hit.Preview) is string sheetName)
        {
            string shortSheet = TruncateLabel(sheetName, 24);
            return UiText.Get(UiStrings.PreviewSheetJumpMatch, shortSheet);
        }

        return !string.IsNullOrWhiteSpace(query)
            ? UiText.Get(UiStrings.PreviewJumpToMatches)
            : UiText.Get(UiStrings.PreviewViewMatchedExcerpt);
    }

    async Task LoadStructuredOfficeFallbackAsync(Hit hit, IndexStore store, string query, string ext)
    {
        if (ext is ".docx" or ".odt")
        {
            await LoadWordDocumentPreviewAsync(hit, store, query);
        }
        else if (ext == ".pptx")
        {
            await LoadPowerPointPreviewAsync(hit, store, query);
        }
        else if (ext == ".xlsx")
        {
            await LoadExcelPreviewAsync(hit, store, query);
        }
        else
        {
            string? indexed = await Task.Run(() =>
            {
                try { return store.DocumentBody(hit.Path); }
                catch { return null; }
            }, cancellation.Token);
            if (cancellation.IsCancellationRequested) return;

            ShowSurface(PreviewSurface.Text);
            if (!string.IsNullOrWhiteSpace(indexed))
            {
                await ShowTextDocumentAsync(indexed, hit, query);
            }
            else if (!string.IsNullOrWhiteSpace(hit.Preview))
            {
                SetPlainText(UiText.Get(UiStrings.MatchResultExcerpt) + hit.Preview + "\n\n────────\n" + LegacyBinaryFallbackMessage);
            }
            else
            {
                SetPlainText(LegacyBinaryFallbackMessage);
            }
        }

        if (!cancellation.IsCancellationRequested)
        {
            structuredOfficeSurface = currentSurface;
            structuredOfficeNote = Note.Text;
            structuredOfficeLoaded = true;
        }
    }

    async void OfficeModeToggle_Click(object sender, RoutedEventArgs e)
    {
        if (!shellPreviewAvailable || switchingOfficeMode || activeOfficeHit is null || activeOfficeStore is null)
            return;

        if (showingShellPreview)
            await SwitchToStructuredOfficeViewAsync(jumpToMatch: false);
        else
            SwitchToShellOfficeView();
    }

    async void ShellMatchJump_Click(object sender, RoutedEventArgs e)
    {
        if (!shellPreviewAvailable || switchingOfficeMode || activeOfficeHit is null || activeOfficeStore is null)
            return;

        await SwitchToStructuredOfficeViewAsync(jumpToMatch: true);
    }

    async Task SwitchToStructuredOfficeViewAsync(bool jumpToMatch)
    {
        if (activeOfficeHit is null || activeOfficeStore is null) return;
        switchingOfficeMode = true;
        OfficeModeToggleButton.IsEnabled = false;
        ShellMatchJumpPill.IsEnabled = false;
        try
        {
            if (!structuredOfficeLoaded)
            {
                await LoadStructuredOfficeFallbackAsync(activeOfficeHit, activeOfficeStore, activeOfficeQuery, activeOfficeExt);
                if (cancellation.IsCancellationRequested) return;
            }
            else
            {
                ShowSurface(structuredOfficeSurface);
                Note.Text = structuredOfficeNote;

                if (jumpToMatch) StepMatch(0);
            }

            showingShellPreview = false;
            OfficeModeToggleButton.Content = ToggleToVisualLabel;
            ShellMatchJumpPill.Visibility = Visibility.Collapsed;
        }
        finally
        {
            OfficeModeToggleButton.IsEnabled = true;
            ShellMatchJumpPill.IsEnabled = true;
            switchingOfficeMode = false;
        }
    }

    void SwitchToShellOfficeView()
    {
        if (activeOfficeHit is null || shellPreview is null) return;
        ShowSurface(PreviewSurface.Shell);
        shellPreview.RefreshBounds();
        showingShellPreview = true;
        OfficeModeToggleButton.Content = ToggleToMatchesLabel;
        ShellMatchJumpPill.Visibility = !string.IsNullOrWhiteSpace(shellMatchPillText) ? Visibility.Visible : Visibility.Collapsed;
        Note.Text = ShellPreviewNotePrefix + activeOfficeHit.Path;
    }

    void DisposeShellPreview()
    {
        var host = shellPreview;
        shellPreview = null;
        if (host is not null)
        {
            try { host.Dispose(); }
            catch { }
        }
        ShellLoadingText.Visibility = Visibility.Collapsed;
        ShellHost.Children.Clear();
        ShellSurface.Visibility = Visibility.Collapsed;
    }

    async Task LoadWordDocumentPreviewAsync(Hit hit, IndexStore store, string query)
    {
        WordDocumentModel? model = null;
        try
        {
            model = await Task.Run(() => WordDocumentModel.Parse(hit.Path, maxBlocks: ShownBlocks, maxChars: ContentReader.MaxTextChars, token: cancellation.Token), cancellation.Token);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            model = null;
        }
        if (cancellation.IsCancellationRequested) return;

        if (model is null || model.Blocks.Count == 0)
        {
            string ext = Path.GetExtension(hit.Path).ToLowerInvariant();
            string content = await ReadPreviewContentAsync(hit.Path, ext, store, cancellation.Token);
            if (cancellation.IsCancellationRequested) return;
            ShowSurface(PreviewSurface.Text);
            if (string.IsNullOrWhiteSpace(content))
            {
                SetPlainText(UiText.Get(UiStrings.PreviewEmptyDocument));
                return;
            }
            await ShowTextDocumentAsync(content, hit, query);
            return;
        }

        ShowSurface(PreviewSurface.Text);
        if (wordSheet is { } sheet)
        {
            var pictures = new OfficePictures(hit.Path, cancellation.Token);
            DrawWordSheet(sheet, pictures, model, hit, query, null, cancellation.Token);
            if (sheet.Pages > 0) ShowFact(Counted(sheet.Pages, UiStrings.PreviewOnePage, UiStrings.PreviewPages)); else _ = ShowFileSize(hit.Path);
            OpenFind(query, (typed, token) =>
            {
                DrawWordSheet(sheet, pictures, model, hit, query, typed, token);
                return Task.CompletedTask;
            });
            return;
        }
        await RenderWordDocumentAsync(model, hit, query, null, cancellation.Token);
        _ = ShowFileSize(hit.Path);
        if (!cancellation.IsCancellationRequested) OpenFind(query, (typed, token) => RenderWordDocumentAsync(model, hit, query, typed, token));
    }

    static WordSheet? ReadSheet(string path, CancellationToken token)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return WordSheet.Read(file, 20_000, token);
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException or FormatException) { return null; }
    }

    /// <param name="typed">What was written in the search of the document, or null for what was searched in Scout.</param>
    void DrawWordSheet(WordSheet whole, OfficePictures pictures, WordDocumentModel model, Hit hit, string query, string? typed, CancellationToken token)
    {
        var sheet = PartWithPassage(whole, hit, query, typed);
        ResetTextCardFrame(documentSheet: true, codeSheet: false);
        textBarIsWordDocument = true;
        matchAnchors.Clear();
        syntaxRuns.Clear();
        primaryWashParagraphs.Clear();
        primaryMatchParagraph = null;
        primaryMatchOffset = 0;
        currentMatchIndex = 0;

        var terms = typed is null ? DocumentTerms(hit, query, words => WordPaper.Texts(sheet).Any(text => ContainsAnyTerm(text, words))) : [typed];
        string? section = typed is not null ? null : model.FindMatchingSection(!string.IsNullOrWhiteSpace(hit.Preview) ? hit.Preview : query) ?? (string.IsNullOrWhiteSpace(query) ? null : model.FindMatchingSection(query));
        var written = new List<(Paragraph Drawn, string Text, string? Heading)>();
        var document = WordPaper.Draw(sheet, pictures, terms, (paragraph, mark, place, heading) => matchAnchors.Add((paragraph, mark, place, heading)),
            (paragraph, text, heading) => written.Add((paragraph, text, heading)));
        if (sheet.Truncated)
        {
            var notice = new Paragraph(new Run(UiText.Get(UiStrings.PreviewLimited).TrimStart('\r', '\n'))) { FontSize = 11 };
            notice.SetResourceReference(TextElement.ForegroundProperty, "Muted");
            document.Blocks.Add(notice);
        }
        Text.Document = document;
        shownPaper = sheet;
        FitPaper();

        matchesArePartial = sheet.Truncated;
        WrapButton.Visibility = Visibility.Collapsed;
        ShowWrap();
        int start;
        if (typed is null && PassageLocator.Find(written.Select(w => w.Text).ToArray(), hit.Preview, query, token) is { } found)
        {
            start = StartAtPassage(written.Select(w => (w.Drawn, w.Text)).ToArray(), found, terms);
            section = written[found.Piece].Heading;
        }
        else start = section is null ? 0 : Math.Max(0, matchAnchors.FindIndex(a => string.Equals(a.Label, section, StringComparison.OrdinalIgnoreCase)));
        TextLineLabel.Text = string.IsNullOrWhiteSpace(section) ? "" : UiText.Get(UiStrings.PillReasonSection, TruncateLabel(section, 48));
        ShowFirstTextMatch(start, token);
    }

    /// <summary>The paper takes the width there is. When it is little, first its margins give way and then the whole sheet is seen smaller.</summary>
    void FitPaper()
    {
        if (shownPaper is not { } sheet || TextPanel.ActualWidth < 40) return;
        const double bar = 20, least = 28, most = 1.25;
        double room = Math.Min(TextPanel.ActualWidth, (sheet.Width + bar) * most), sides = sheet.Margins.Left + sheet.Margins.Right, text = sheet.Width - sides;
        double width = Math.Clamp(room - bar, Math.Min(sheet.Width, text + 2 * least), sheet.Width), kept = sides > 0 ? (width - text) / sides : 0;
        TextCardFrame.Width = room;
        TextCardFrame.HorizontalAlignment = HorizontalAlignment.Center;
        TextCardFrame.Padding = new Thickness(0);
        double zoom = (room - 2) / (width + bar);
        Text.LayoutTransform = new ScaleTransform(zoom, zoom);
        TextOptions.SetTextFormattingMode(Text, TextFormattingMode.Ideal);
        Text.Document.PagePadding = new Thickness(sheet.Margins.Left * kept, Math.Min(sheet.Margins.Top, 56), sheet.Margins.Right * kept, Math.Min(sheet.Margins.Bottom, 56));
        DrawTextTicks();
    }

    static IEnumerable<string> WordTexts(WordDocumentModel model) => model.Blocks.SelectMany(block => block switch
    {
        WordBlock.Heading h => h.Runs,
        WordBlock.Paragraph p => p.Runs,
        WordBlock.ListItem li => li.Runs,
        WordBlock.Table t => t.Rows.SelectMany(row => row.SelectMany(cell => cell)),
        _ => []
    }).Select(run => run.Text ?? "");

    /// <param name="typed">What was written in the search of the document, or null for what was searched in Scout.</param>
    async Task RenderWordDocumentAsync(WordDocumentModel model, Hit hit, string query, string? typed, CancellationToken token)
    {
        ResetTextCardFrame(documentSheet: true, codeSheet: false);
        textBarIsWordDocument = true;
        matchAnchors.Clear();
        syntaxRuns.Clear();
        primaryWashParagraphs.Clear();
        primaryMatchParagraph = null;
        primaryMatchOffset = 0;
        currentMatchIndex = 0;

        (inactiveMatchBrush, activeMatchBrush, lineWashBrush) = CreateHighlightBrushes();
        var terms = typed is null ? DocumentTerms(hit, query, words => WordTexts(model).Any(text => ContainsAnyTerm(text, words))) : [typed];
        string? matchedSection = typed is not null ? null : model.FindMatchingSection(!string.IsNullOrWhiteSpace(hit.Preview) ? hit.Preview : query);
        if (typed is null && matchedSection is null && !string.IsNullOrWhiteSpace(query))
            matchedSection = model.FindMatchingSection(query);

        var uiFont = Application.Current.TryFindResource("UiFont") as FontFamily ?? FontFamily;
        var monoFont = new FontFamily("Consolas");
        var doc = new FlowDocument
        {
            PagePadding = new Thickness(24, 18, 24, 24),
            FontFamily = uiFont,
            FontSize = 13.5,
            LineStackingStrategy = LineStackingStrategy.MaxHeight
        };
        doc.SetResourceReference(FlowDocument.ForegroundProperty, "Ink");

        var listCounters = new Dictionary<int, int>();
        int headingCount = 0;
        int blockIndex = 0;
        string? runningHeading = null;
        var written = new List<(Paragraph Drawn, string Text, string? Heading)>();

        bool yieldBetweenBlocks = model.Blocks.Count > 80;
        const int maxWordTableRows = 60, maxWordTableCols = 12;
        foreach (var block in model.Blocks)
        {
            blockIndex++;
            if (yieldBetweenBlocks && (blockIndex & 63) == 0)
            {
                await Dispatcher.Yield(DispatcherPriority.Background);
                if (token.IsCancellationRequested) return;
            }
            switch (block)
            {
                case WordBlock.Heading h:
                {
                    listCounters.Clear();
                    headingCount++;
                    string headingText = WordDocumentModel.JoinRuns(h.Runs).Trim();
                    if (!string.IsNullOrWhiteSpace(headingText)) runningHeading = headingText;
                    double fontSize = h.Level switch { 1 => 21, 2 => 17.5, 3 => 15, _ => 13.5 };
                    var p = new Paragraph
                    {
                        Margin = new Thickness(0, headingCount == 1 ? 2 : 16, 0, 6),
                        FontSize = fontSize,
                        FontWeight = FontWeights.SemiBold,
                        LineHeight = fontSize + 7
                    };
                    if (h.Level <= 2)
                    {
                        p.Padding = new Thickness(0, 0, 0, 4);
                        p.BorderThickness = new Thickness(0, 0, 0, 1);
                        p.SetResourceReference(Block.BorderBrushProperty, "BorderBrush");
                    }
                    var localRuns = new List<MatchMark>();
                    AppendRichRuns(p.Inlines, h.Runs, terms, inactiveMatchBrush, localRuns, monoFont);
                    written.Add((p, WordDocumentModel.JoinRuns(h.Runs), runningHeading));
                    foreach (var r in localRuns)
                        matchAnchors.Add((p, r, blockIndex, runningHeading));
                    if (localRuns.Count > 0 && primaryMatchParagraph is null)
                    {
                        primaryMatchParagraph = p;
                        p.Background = lineWashBrush;
                        primaryWashParagraphs.Add(p);
                    }
                    else if (matchedSection is not null && string.Equals(headingText, matchedSection, StringComparison.OrdinalIgnoreCase) && primaryMatchParagraph is null)
                    {
                        primaryMatchParagraph = p;
                    }
                    doc.Blocks.Add(p);
                    break;
                }
                case WordBlock.Paragraph para:
                {
                    listCounters.Clear();
                    var p = new Paragraph
                    {
                        Margin = new Thickness(0, 0, 0, 9),
                        LineHeight = 22
                    };
                    var localRuns = new List<MatchMark>();
                    AppendRichRuns(p.Inlines, para.Runs, terms, inactiveMatchBrush, localRuns, monoFont);
                    written.Add((p, WordDocumentModel.JoinRuns(para.Runs), runningHeading));
                    foreach (var r in localRuns)
                        matchAnchors.Add((p, r, blockIndex, runningHeading));
                    if (localRuns.Count > 0 && primaryMatchParagraph is null)
                    {
                        primaryMatchParagraph = p;
                        p.Background = lineWashBrush;
                        primaryWashParagraphs.Add(p);
                    }
                    doc.Blocks.Add(p);
                    break;
                }
                case WordBlock.ListItem li:
                {
                    int level = Math.Clamp(li.Level, 0, 6);
                    foreach (int key in listCounters.Keys.Where(k => k > level).ToArray())
                        listCounters.Remove(key);
                    string marker;
                    if (li.Numbered)
                    {
                        int next = listCounters.GetValueOrDefault(level) + 1;
                        listCounters[level] = next;
                        marker = $"{next}. ";
                    }
                    else
                    {
                        marker = level % 2 == 0 ? "•  " : "◦  ";
                    }
                    var p = new Paragraph
                    {
                        Margin = new Thickness(16 + level * 18, 0, 0, 5),
                        TextIndent = -14,
                        LineHeight = 21
                    };
                    var markerRun = new Run(marker) { FontWeight = FontWeights.SemiBold };
                    markerRun.SetResourceReference(TextElement.ForegroundProperty, "Muted");
                    p.Inlines.Add(markerRun);

                    var localRuns = new List<MatchMark>();
                    AppendRichRuns(p.Inlines, li.Runs, terms, inactiveMatchBrush, localRuns, monoFont);
                    written.Add((p, WordDocumentModel.JoinRuns(li.Runs), runningHeading));
                    foreach (var r in localRuns)
                        matchAnchors.Add((p, r, blockIndex, runningHeading));
                    if (localRuns.Count > 0 && primaryMatchParagraph is null)
                    {
                        primaryMatchParagraph = p;
                        p.Background = lineWashBrush;
                        primaryWashParagraphs.Add(p);
                    }
                    doc.Blocks.Add(p);
                    break;
                }
                case WordBlock.Table tbl when tbl.Rows.Count > 0:
                {
                    listCounters.Clear();
                    int maxCols = Math.Min(maxWordTableCols, tbl.Rows.Max(r => r.Count));
                    int rowLimit = Math.Min(maxWordTableRows, tbl.Rows.Count);
                    if (maxCols <= 0) break;
                    var table = new Table
                    {
                        CellSpacing = 0,
                        Margin = new Thickness(0, 8, 0, 12),
                        BorderThickness = new Thickness(1)
                    };
                    table.SetResourceReference(Table.BorderBrushProperty, "BorderBrush");
                    for (int c = 0; c < maxCols; c++)
                        table.Columns.Add(new TableColumn());

                    var group = new TableRowGroup();
                    for (int rIdx = 0; rIdx < rowLimit; rIdx++)
                    {
                        var sourceRow = tbl.Rows[rIdx];
                        var row = new TableRow();
                        if (rIdx == 0)
                            row.SetResourceReference(TableRow.BackgroundProperty, "AccentSoft");
                        else if (rIdx % 2 == 1)
                            row.SetResourceReference(TableRow.BackgroundProperty, "SurfaceBrush");

                        for (int cIdx = 0; cIdx < maxCols; cIdx++)
                        {
                            var cellParagraph = new Paragraph
                            {
                                Margin = new Thickness(0),
                                FontSize = 12.5,
                                LineHeight = 18,
                                FontWeight = rIdx == 0 ? FontWeights.SemiBold : FontWeights.Normal
                            };
                            if (cIdx < sourceRow.Count)
                            {
                                var localRuns = new List<MatchMark>();
                                AppendRichRuns(cellParagraph.Inlines, sourceRow[cIdx], terms, inactiveMatchBrush, localRuns, monoFont);
                                written.Add((cellParagraph, WordDocumentModel.JoinRuns(sourceRow[cIdx]), runningHeading));
                                foreach (var run in localRuns)
                                    matchAnchors.Add((cellParagraph, run, blockIndex, runningHeading));
                                if (localRuns.Count > 0 && primaryMatchParagraph is null)
                                    primaryMatchParagraph = cellParagraph;
                            }
                            var cell = new TableCell(cellParagraph)
                            {
                                Padding = new Thickness(8, 5, 8, 5),
                                BorderThickness = new Thickness(0, 0, cIdx + 1 < maxCols ? 1 : 0, rIdx + 1 < rowLimit ? 1 : 0)
                            };
                            cell.SetResourceReference(TableCell.BorderBrushProperty, "BorderBrush");
                            row.Cells.Add(cell);
                        }
                        group.Rows.Add(row);
                    }
                    table.RowGroups.Add(group);
                    doc.Blocks.Add(table);
                    break;
                }
            }
        }

        if (model.Truncated)
        {
            var bottomNotice = new Paragraph(new Run(UiText.Get(UiStrings.PreviewLimited).TrimStart('\r', '\n'))) { Margin = new Thickness(0, 10, 0, 0), FontSize = 11 };
            bottomNotice.SetResourceReference(TextElement.ForegroundProperty, "Muted");
            doc.Blocks.Add(bottomNotice);
        }

        Text.Document = doc;

        matchesArePartial = model.Truncated;
        WrapButton.Visibility = Visibility.Collapsed;
        ShowWrap();
        int start;
        if (typed is null && PassageLocator.Find(written.Select(w => w.Text).ToArray(), hit.Preview, query, token) is { } found)
        {
            start = StartAtPassage(written.Select(w => (w.Drawn, w.Text)).ToArray(), found, terms);
            matchedSection = written[found.Piece].Heading;
        }
        // The section of the result is where to start: the same word may be many pages before it.
        else start = matchedSection is null ? 0 : Math.Max(0, matchAnchors.FindIndex(a => string.Equals(a.Label, matchedSection, StringComparison.OrdinalIgnoreCase)));
        TextLineLabel.Text = !string.IsNullOrWhiteSpace(matchedSection) ? UiText.Get(UiStrings.PillReasonSection, TruncateLabel(matchedSection, 48))
            : headingCount > 0 ? UiText.Get(UiStrings.PreviewWordHeadingCount, headingCount) : "";
        ShowFirstTextMatch(start, token);
    }

    async Task LoadPowerPointPreviewAsync(Hit hit, IndexStore store, string query)
    {
        PresentationModel? model = null;
        SlideDeck? deck = slideDeck;
        try
        {
            (model, deck) = await Task.Run(() =>
            {
                var read = PresentationModel.Parse(hit.Path, token: cancellation.Token);
                return Paired(read, deck);
            }, cancellation.Token);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            model = null;
        }
        if (cancellation.IsCancellationRequested) return;

        if (model is null || model.Slides.Count == 0)
        {
            ShowSurface(PreviewSurface.Text);
            SetPlainText(UiText.Get(UiStrings.PreviewEmptyDocument));
            return;
        }

        slideDeck = deck;
        slidePictures = deck is null ? null : new OfficePictures(hit.Path, cancellation.Token);
        officeIsPowerPoint = true;
        ShowSurface(PreviewSurface.Office);
        SheetGridHost.Visibility = Visibility.Collapsed;
        SlidesScroller.Visibility = Visibility.Visible;
        Glass.Motion.Paper(SlidesScroller);
        ShowFact(Counted(model.Slides.Count, UiStrings.PreviewOneSlide, UiStrings.PreviewSlides));
        int? preferredSlide = ParseSlideNumberHint(hit.Preview);
        if (preferredSlide is null)
        {
            var evidence = await Task.Run(() =>
            {
                try { return store.ContentEvidenceFor(hit.Path, hit.Preview); }
                catch { return null; }
            }, cancellation.Token);
            if (cancellation.IsCancellationRequested) return;
            preferredSlide = evidence?.Units.FirstOrDefault(u => u.Kind == "pptx_slide" && u.Page.HasValue)?.Page;
        }
        var matchedByModel = model.FindMatchingSlide(!string.IsNullOrWhiteSpace(hit.Preview) ? hit.Preview : query)
            ?? (!string.IsNullOrWhiteSpace(query) ? model.FindMatchingSlide(query) : null);
        preferredSlide ??= matchedByModel?.Number;

        int? opensAt = preferredSlide is int number ? model.Slides.ToList().FindIndex(s => s.Number == number) : null;
        var terms = DocumentTerms(hit, query, words => HasWords(model, words));
        // What the result says is looked for in the slides themselves. The number is only for when its words are not there.
        int match = 0;
        if (PassageInSlides(model, hit, query, terms) is { } passage) (opensAt, match) = passage;
        RenderSlides(model, terms, opensAt, match);
        OpenFind(query, (typed, _) =>
        {
            if (typed is null) RenderSlides(model, terms, opensAt, match);
            else RenderSlides(model, [typed], null);
            return Task.CompletedTask;
        });
    }

    static SlideDeck? ReadDeck(string path, CancellationToken token)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return SlideDeck.Read(file, 200, token);
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException or FormatException) { return null; }
    }

    /// <summary>
    /// Puts the texts in the order of the presentation, one for each slide that is drawn.
    /// When they are not the same slides, what is known is their text and that is what is shown.
    /// </summary>
    static (PresentationModel, SlideDeck?) Paired(PresentationModel model, SlideDeck? deck)
    {
        if (deck is null) return (model, null);
        var byFile = model.Slides.ToDictionary(s => s.Number);
        if (deck.Slides.Any(s => !byFile.ContainsKey(s.FileNumber))) return (model, null);
        return (model with { Slides = deck.Slides.Select(s => byFile[s.FileNumber]).ToList() }, deck);
    }

    bool HasWords(PresentationModel model, IReadOnlyList<string> words) => Enumerable.Range(0, model.Slides.Count).Any(i => TextsAt(model, i).Any(text => ContainsAnyTerm(text, words)));

    IEnumerable<string> TextsAt(PresentationModel model, int index) =>
        slideDeck is null ? SlideTexts(model.Slides[index]) : SlideArt.Texts(slideDeck.Slides[index]).Append(model.Slides[index].Notes ?? "");

    /// <summary>The texts of a slide in the order in which its card draws them, which is the order of its matches.</summary>
    static IEnumerable<string> SlideTexts(SlideModel slide) =>
        [slide.Title ?? "", .. slide.Bullets, .. slide.Tables.SelectMany(row => row), slide.Notes ?? ""];

    /// <param name="opensAt">The slide of the result, which is shown even if none of the words is in it.</param>
    void RenderSlides(PresentationModel model, List<string> terms, int? opensAt, int match = 0)
    {
        SlidesScroller.ItemsSource = null;
        slideEntries.Clear();
        slideMatches.Clear();
        currentSlideMatchIndex = -1;
        slideCount = model.Slides.Count;
        var uiFont = Application.Current.TryFindResource("UiFont") as FontFamily ?? FontFamily;

        for (int idx = 0; idx < model.Slides.Count; idx++)
        {
            var slide = model.Slides[idx];
            int inSlide = TextsAt(model, idx).Sum(text => FindTermSpans(text, terms).Count);
            for (int i = 0; i < inSlide; i++) slideMatches.Add((idx, i));
            string title = string.IsNullOrWhiteSpace(slide.Title)
                ? UiText.Get(UiStrings.PreviewSlideHeader, idx + 1)
                : $"{idx + 1}. {TruncateLabel(slide.Title, 48)}";
            var drawn = slideDeck?.Slides[idx];
            slideEntries.Add(new SlideCardEntry(title, marks => drawn is null ? BuildSlideCardVisual(slide, terms, uiFont, marks) : BuildDrawnSlide(drawn, slide.Notes, terms, uiFont, marks)));
        }

        if (model.Truncated)
        {
            slideEntries.Add(new SlideCardEntry("", _ =>
            {
                var notice = new TextBlock
                {
                    Text = UiText.Get(UiStrings.PreviewLimited).TrimStart('\r', '\n'),
                    FontSize = 11,
                    Margin = new Thickness(4, 2, 4, 8)
                };
                notice.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                return notice;
            }));
        }

        SlidesScroller.ItemsSource = slideEntries;
        ShowSlideThumbs(model);
        ShowSlideNumber(Math.Clamp(opensAt ?? 0, 0, Math.Max(0, slideCount - 1)));

        int start = opensAt is int slideIndex ? slideMatches.FindIndex(m => m.SlideIndex == slideIndex && m.Item2 == match) : slideMatches.Count > 0 ? 0 : -1;
        if (start >= 0) JumpToSlideMatch(start);
        else
        {
            if (opensAt is int place) JumpToSlideIndex(place);
            ShowCount();
            DrawSlideTicks();
        }
    }

    /// <summary>The slide as large as it fits, with the notes of who presents under it.</summary>
    UIElement BuildDrawnSlide(DeckSlide drawn, string? notes, List<string> terms, FontFamily uiFont, List<MatchMark> marks)
    {
        var slide = SlideArt.Draw(slideDeck!, drawn, slidePictures!, terms, marks);
        _ = new SlideSelection(slide, chosen =>
        {
            if (slideSelection != chosen) slideSelection?.Clear();
            slideSelection = chosen;
        });
        var page = new Viewbox { Child = slide, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center };
        // A whole slide is always seen, also in a wide and low window.
        page.SetBinding(MaxHeightProperty, new System.Windows.Data.Binding(nameof(ActualHeight)) { Source = SlidesScroller });
        var card = new StackPanel { Margin = new Thickness(0, 0, 4, 14) };
        card.Children.Add(page);
        if (!string.IsNullOrWhiteSpace(notes)) card.Children.Add(BuildSlideNotes(notes, terms, uiFont, marks));
        return card;
    }

    UIElement BuildSlideCardVisual(SlideModel slide, List<string> terms, FontFamily uiFont, List<MatchMark> marks)
    {
        var card = new Border
        {
            Padding = new Thickness(20, 16, 20, 16),
            Margin = new Thickness(0, 0, 4, 14)
        };
        DressCard(card);

        var body = new StackPanel();
        card.Child = body;

        // Slide header bar: Slide N pill + Title
        var headerRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 10) };
        var badge = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        badge.SetResourceReference(Border.BackgroundProperty, "ChipBrush");
        var badgeText = new TextBlock
        {
            Text = UiText.Get(UiStrings.PreviewSlideHeader, slide.Number),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold
        };
        badgeText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        badge.Child = badgeText;
        DockPanel.SetDock(badge, Dock.Left);
        headerRow.Children.Add(badge);

        if (!string.IsNullOrWhiteSpace(slide.Title))
        {
            var titleBlock = BuildHighlightedTextBlock(slide.Title, terms, 17, FontWeights.SemiBold, uiFont, marks: marks);
            titleBlock.VerticalAlignment = VerticalAlignment.Center;
            headerRow.Children.Add(titleBlock);
        }
        body.Children.Add(headerRow);

        // Bullets
        foreach (string bullet in slide.Bullets)
        {
            var row = new Grid { Margin = new Thickness(4, 0, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var dot = new TextBlock { Text = "•", FontSize = 14, FontWeight = FontWeights.Bold };
            dot.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            row.Children.Add(dot);
            var textBlock = BuildHighlightedTextBlock(bullet, terms, 13.5, FontWeights.Normal, uiFont, marks: marks);
            textBlock.LineHeight = 20;
            Grid.SetColumn(textBlock, 1);
            row.Children.Add(textBlock);
            body.Children.Add(row);
        }

        // Tables inside slide
        if (slide.Tables.Count > 0)
        {
            body.Children.Add(BuildSlideTableElement(slide.Tables, terms, uiFont, marks));
        }

        // Speaker notes
        if (!string.IsNullOrWhiteSpace(slide.Notes)) body.Children.Add(BuildSlideNotes(slide.Notes, terms, uiFont, marks));

        return card;
    }

    static Border BuildSlideNotes(string notes, List<string> terms, FontFamily uiFont, List<MatchMark> marks)
    {
        var notesBox = new Border
        {
            Margin = new Thickness(0, 10, 0, 0),
            Padding = new Thickness(12, 8, 12, 8)
        };
        DressCard(notesBox, "SurfaceBrush", 8);
        var notesStack = new StackPanel();
        var notesLabel = new TextBlock
        {
            Text = UiText.Get(UiStrings.PreviewSlideSpeakerNotes),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 4)
        };
        notesLabel.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        notesStack.Children.Add(notesLabel);
        var notesText = BuildHighlightedTextBlock(notes, terms, 12.5, FontWeights.Normal, uiFont, marks: marks);
        notesText.LineHeight = 19;
        notesStack.Children.Add(notesText);
        notesBox.Child = notesStack;
        return notesBox;
    }

    FrameworkElement BuildSlideTableElement(IReadOnlyList<IReadOnlyList<string>> rows, List<string> terms, FontFamily uiFont, List<MatchMark> marks)
    {
        int maxCols = Math.Max(1, rows.Max(r => r.Count));
        var outer = new Border
        {
            Margin = new Thickness(0, 8, 0, 4),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            ClipToBounds = true
        };
        outer.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        var grid = new Grid();
        for (int c = 0; c < maxCols; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r < rows.Count; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (int r = 0; r < rows.Count; r++)
        {
            var sourceRow = rows[r];
            for (int c = 0; c < maxCols; c++)
            {
                string val = c < sourceRow.Count ? sourceRow[c] : "";
                var cellBorder = new Border
                {
                    Padding = new Thickness(8, 5, 8, 5),
                    BorderThickness = new Thickness(0, 0, c + 1 < maxCols ? 1 : 0, r + 1 < rows.Count ? 1 : 0)
                };
                cellBorder.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
                if (r == 0) cellBorder.SetResourceReference(Border.BackgroundProperty, "AccentSoft");
                else if (r % 2 == 1) cellBorder.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");

                var tb = BuildHighlightedTextBlock(val, terms, 12.5, r == 0 ? FontWeights.SemiBold : FontWeights.Normal, uiFont, marks: marks);
                cellBorder.Child = tb;
                Grid.SetRow(cellBorder, r);
                Grid.SetColumn(cellBorder, c);
                grid.Children.Add(cellBorder);
            }
        }
        outer.Child = grid;
        return outer;
    }

    void JumpToSlideIndex(int index)
    {
        if (index < 0 || index >= slideCount) return;
        slideAskedFor = true;
        ShowSlideNumber(index);
        var entry = slideEntries[index];
        SlidesScroller.ScrollIntoView(entry);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (ScrollerOf(SlidesScroller) is { } view && SlidesScroller.ItemContainerGenerator.ContainerFromItem(entry) is UIElement card && view.IsAncestorOf(card))
                view.ScrollToVerticalOffset(view.VerticalOffset + card.TransformToAncestor(view).Transform(new Point()).Y);
        });
    }

    void JumpToSlideMatch(int index)
    {
        if (index < 0 || index >= slideMatches.Count) return;
        MarkOf(currentSlideMatchIndex)?.Show(false);
        currentSlideMatchIndex = index;
        var entry = slideEntries[slideMatches[index].SlideIndex];
        var mark = MarkOf(index);
        mark?.Show(true);
        slideAskedFor = true;
        ShowSlideNumber(slideMatches[index].SlideIndex);
        ShowCount();
        DrawSlideTicks();
        SlidesScroller.ScrollIntoView(entry);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (index != currentSlideMatchIndex || mark is null || ScrollerOf(SlidesScroller) is not { } view) return;
            // A drawn slide is read whole: it only moves to the word when that is in its notes, or the slide is taller than the view.
            if (slideDeck is not null && SlidesScroller.ItemContainerGenerator.ContainerFromItem(entry) is FrameworkElement card && view.IsAncestorOf(card) && mark.First.Parent is TextBlock written && written.IsDescendantOf(card))
            {
                double top = view.VerticalOffset + card.TransformToAncestor(view).Transform(new Point()).Y, below = written.TransformToAncestor(card).TransformBounds(new Rect(written.RenderSize)).Bottom;
                if (below <= view.ViewportHeight) { view.ScrollToVerticalOffset(top); return; }
            }
            if (mark.First.Parent is TextBlock line) Center(view, line, mark.First.ContentStart.GetCharacterRect(LogicalDirection.Forward));
        });
    }

    // Asking for the card draws it, and drawing it fills its matches.
    MatchMark? MarkOf(int match)
    {
        if (match < 0 || match >= slideMatches.Count) return null;
        var (slide, ordinal) = slideMatches[match];
        var entry = slideEntries[slide];
        _ = entry.Visual;
        return ordinal < entry.Marks.Count ? entry.Marks[ordinal] : null;
    }

    // The cards are measured as they are seen, so the place of a match is that of its slide.
    void DrawSlideTicks() => officeTicks.Show(slideMatches.Select(m => slideCount > 1 ? (double)m.SlideIndex / (slideCount - 1) : 0).ToArray(), currentSlideMatchIndex);

    void InitializeSlides()
    {
        SlidesScroller.PreviewMouseWheel += (_, _) => slideAskedFor = false;
        SlidesScroller.PreviewMouseDown += (_, _) => slideAskedFor = false;
        SlidesScroller.PreviewKeyDown += (_, _) => slideAskedFor = false;
    }

    void ShowSlideNumber(int index)
    {
        currentSlide = index;
        MarkCurrentSlide(index);
        SlideLabel.Content = UiText.Get(UiStrings.PreviewSlideHeader, index + 1) + " " + UiText.Get(UiStrings.PageCountOf, slideCount);
        PrevSlideButton.IsEnabled = index > 0;
        NextSlideButton.IsEnabled = index + 1 < slideCount;
        PaintPlace();
    }

    void PrevSlide_Click(object sender, RoutedEventArgs e) => JumpToSlideIndex(currentSlide - 1);

    void NextSlide_Click(object sender, RoutedEventArgs e) => JumpToSlideIndex(currentSlide + 1);

    void SlideLabel_Click(object sender, RoutedEventArgs e)
    {
        OpenMenu(SlideLabel, Enumerable.Range(0, slideCount).Select(i => (slideEntries[i].Title, i == currentSlide, true, (Action)(() => JumpToSlideIndex(i)))).ToArray());
    }

    void Slides_Scrolled(object sender, ScrollChangedEventArgs e)
    {
        if (slideCount == 0 || e.OriginalSource is not ScrollViewer view) return;
        (double Top, double Bottom)? Place(int index) =>
            SlidesScroller.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement { IsVisible: true } card && view.IsAncestorOf(card)
                ? (card.TransformToAncestor(view).Transform(new Point()).Y, card.TransformToAncestor(view).Transform(new Point(0, card.ActualHeight)).Y)
                : null;
        // After a jump the number stays on the slide that was asked for: the last ones never reach the top.
        if (slideAskedFor) return;
        double looked = view.ViewportHeight / 3;
        for (int i = 0; i < slideCount; i++)
            if (Place(i) is { } card && card.Top <= looked && card.Bottom > looked) { if (i != currentSlide) ShowSlideNumber(i); return; }
    }

    async Task LoadExcelPreviewAsync(Hit hit, IndexStore store, string query)
    {
        if (workbookLook is { } book)
        {
            await ShowWorkbookAsync(book, hit, query);
            return;
        }

        WorkbookModel? model = null;
        try
        {
            model = await Task.Run(() => WorkbookModel.Parse(hit.Path, maxSheets: 32, maxRowsPerSheet: 500, maxColsPerRow: MaxSheetColumns, maxChars: 160_000, token: cancellation.Token), cancellation.Token);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            model = null;
        }
        if (cancellation.IsCancellationRequested) return;

        if (model is null || model.Sheets.Count == 0)
        {
            ShowSurface(PreviewSurface.Text);
            SetPlainText(UiText.Get(UiStrings.PreviewEmptyDocument));
            return;
        }

        officeIsPowerPoint = false;
        ShowSurface(PreviewSurface.Office);
        SlidesScroller.Visibility = Visibility.Collapsed;
        SheetGridHost.Visibility = Visibility.Visible;
        SlideThumbs.Visibility = Visibility.Collapsed;
        UsePaper(SheetGridHost, true);
        ShowFact(Counted(model.Sheets.Count, UiStrings.PreviewOneSheet, UiStrings.PreviewSheets));

        activeWorkbook = model;
        AddSheetTabs(model.Sheets.Count);

        string? preferredName = ParseSheetNameHint(hit.Preview);
        int preferredSheet = preferredName is null ? -1 : model.Sheets.ToList().FindIndex(s => string.Equals(s.Name, preferredName, StringComparison.OrdinalIgnoreCase));
        await FindCellsAsync(model, hit, query, null, Math.Max(0, preferredSheet), cancellation.Token);
        if (!cancellation.IsCancellationRequested) OpenFind(query, (typed, token) => FindCellsAsync(model, hit, query, typed, Math.Max(0, activeSheetIndex), token));
    }

    /// <summary>A match is a cell, however many times the word is in it: that is what is looked for in a table.</summary>
    async Task FindCellsAsync(WorkbookModel model, Hit hit, string query, string? typed, int fromSheet, CancellationToken token)
    {
        var (terms, cells, place) = await Task.Run(() =>
        {
            var words = typed is not null ? [typed] : DocumentTerms(hit, query, some => model.Sheets.Any(s => s.Rows.Any(row => row.Any(cell => ContainsAnyTerm(cell, some)))));
            var found = new List<(int, int, int)>();
            for (int s = 0; s < model.Sheets.Count; s++)
                for (int r = 0; r < model.Sheets[s].Rows.Count; r++)
                {
                    token.ThrowIfCancellationRequested();
                    var row = model.Sheets[s].Rows[r];
                    for (int c = 0; c < Math.Min(row.Count, MaxSheetColumns); c++)
                        if (ContainsAnyTerm(row[c], words)) found.Add((s, r, c));
                }
            var all = typed is not null ? [] : model.Sheets.SelectMany((sheet, s) => sheet.Rows.SelectMany((row, r) => row.Take(MaxSheetColumns).Select((text, c) => (s, r, c, text)))).ToArray();
            return (words, found, typed is not null ? null : PassageInCells(all, hit, query, fromSheet, found, token));
        }, token);
        if (token.IsCancellationRequested) return;

        activeExcelTerms = terms;
        excelMatches.Clear();
        excelMatches.AddRange(cells);
        currentExcelMatchIndex = -1;
        matchesArePartial = false;
        for (int s = 0; s < sheetTabButtons.Count; s++)
            sheetTabButtons[s].Content = model.Sheets[s].Name + (excelMatches.Any(m => m.SheetIndex == s) ? " •" : "");

        if (place is { } cell && !excelMatches.Contains(cell))
        {
            SelectExcelSheet(cell.Sheet);
            ShowCount();
            if (activeSheetList is { } list && activeSheetRows is { } rows && cell.Row < rows.Count) list.ScrollIntoView(rows[cell.Row]);
            return;
        }
        int start = place is { } there ? excelMatches.IndexOf(there) : excelMatches.FindIndex(m => m.SheetIndex >= fromSheet);
        if (start < 0 && excelMatches.Count > 0) start = 0;
        SelectExcelSheet(start >= 0 ? excelMatches[start].SheetIndex : fromSheet);
        if (start >= 0) JumpToCellMatch(start);
        else ShowCount();
    }

    void SelectExcelSheet(int sheetIndex)
    {
        if (sheetIndex < 0 || sheetIndex >= (workbookLook?.Sheets.Count ?? activeWorkbook?.Sheets.Count ?? 0)) return;
        activeSheetIndex = sheetIndex;
        DrawSheetTicks();

        for (int i = 0; i < sheetTabButtons.Count; i++)
        {
            var btn = sheetTabButtons[i];
            if (i == sheetIndex)
            {
                btn.SetResourceReference(Control.BackgroundProperty, "SelectionBrush");
                btn.FontWeight = FontWeights.SemiBold;
            }
            else
            {
                btn.ClearValue(Control.BackgroundProperty);
                btn.ClearValue(Control.FontWeightProperty);
            }
        }

        SheetGridHost.Children.Clear();
        activeSheetList = null;
        activeSheetScroller = null;
        activeSheetRows = null;
        sheetBoard = null;
        if (workbookLook is { } book)
        {
            DrawSheet(book.Sheets[sheetIndex]);
            DrawSheetTicks();
            return;
        }

        var sheet = activeWorkbook!.Sheets[sheetIndex];
        if (sheet.Rows.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = UiText.Get(UiStrings.PreviewSheetEmpty),
                Margin = new Thickness(12),
                FontSize = 13
            };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            SheetGridHost.Children.Add(empty);
            return;
        }

        int colCount = Math.Clamp(sheet.Rows.Max(r => r.Count), 1, MaxSheetColumns);
        var colWidths = new double[colCount];
        Array.Fill(colWidths, 88d);
        for (int r = 0; r < Math.Min(sheet.Rows.Count, 80); r++)
        {
            var row = sheet.Rows[r];
            for (int c = 0; c < Math.Min(row.Count, colCount); c++)
            {
                double est = Math.Clamp(row[c].Length * 7.6 + 22, 82, 240);
                if (est > colWidths[c]) colWidths[c] = est;
            }
        }

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Column letters header
        var headerRow = new StackPanel { Orientation = Orientation.Horizontal };
        var cornerCell = new Border
        {
            Width = RowHeaderWidth,
            Padding = new Thickness(6, 6, 6, 6),
            BorderThickness = new Thickness(0, 0, 1, 1)
        };
        cornerCell.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        cornerCell.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        cornerCell.Child = new TextBlock
        {
            Text = "#",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center
        }.UseTheme(TextBlock.ForegroundProperty, "Muted");
        headerRow.Children.Add(cornerCell);

        for (int c = 0; c < colCount; c++)
        {
            var colCell = new Border
            {
                Width = colWidths[c],
                Padding = new Thickness(8, 6, 8, 6),
                BorderThickness = new Thickness(0, 0, 1, 1)
            };
            colCell.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
            colCell.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            colCell.Child = new TextBlock
            {
                Text = ColumnLetter(c),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center
            }.UseTheme(TextBlock.ForegroundProperty, "Muted");
            headerRow.Children.Add(colCell);
        }
        Grid.SetRow(headerRow, 0);
        grid.Children.Add(headerRow);

        var shown = currentExcelMatchIndex >= 0 && excelMatches[currentExcelMatchIndex].SheetIndex == sheetIndex ? excelMatches[currentExcelMatchIndex] : default((int SheetIndex, int RowIndex, int ColumnIndex)?);
        var rowItems = new List<SheetRowItem>(sheet.Rows.Count);
        for (int r = 0; r < sheet.Rows.Count; r++)
        {
            rowItems.Add(new SheetRowItem(r + 1, sheet.Rows[r]) { CurrentColumn = shown?.RowIndex == r ? shown.Value.ColumnIndex : -1 });
        }

        var list = new ListBox
        {
            ItemsSource = rowItems,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Left
        };
        list.SetResourceReference(Control.ForegroundProperty, "Ink");
        ScrollViewer.SetCanContentScroll(list, true);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Auto);
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(list, ScrollUnit.Pixel);

        // The column letters stay fixed above: the rows end there with a line, and dissolve only at the bottom.
        double edge = Glass.ScrollEdge.GetSize(this);
        Glass.ScrollEdge.SetSize(list, edge);
        Glass.ScrollEdge.SetHardTop(list, true);

        list.ItemContainerStyle = ExcelRowContainerStyle.Value;

        var rowHostFactory = new FrameworkElementFactory(typeof(Border));
        rowHostFactory.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 0, 1));
        rowHostFactory.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        rowHostFactory.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding(nameof(SheetRowItem.RowBackgroundKey))
        {
            Converter = SheetBrushLookupConverter.Instance
        });

        var rowStackFactory = new FrameworkElementFactory(typeof(StackPanel));
        rowStackFactory.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);

        var numBorderFactory = new FrameworkElementFactory(typeof(Border));
        numBorderFactory.SetValue(FrameworkElement.WidthProperty, RowHeaderWidth);
        numBorderFactory.SetValue(Border.PaddingProperty, new Thickness(6, 5, 6, 5));
        numBorderFactory.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 1, 0));
        numBorderFactory.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        numBorderFactory.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        var numTextFactory = new FrameworkElementFactory(typeof(TextBlock));
        numTextFactory.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(SheetRowItem.Number)));
        numTextFactory.SetValue(TextBlock.FontSizeProperty, 11.0);
        numTextFactory.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        numTextFactory.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        numBorderFactory.AppendChild(numTextFactory);
        rowStackFactory.AppendChild(numBorderFactory);

        var capturedTerms = activeExcelTerms.ToArray();
        for (int c = 0; c < colCount; c++)
        {
            int colIdx = c;
            var cellBorderFactory = new FrameworkElementFactory(typeof(Border));
            cellBorderFactory.SetValue(FrameworkElement.WidthProperty, colWidths[colIdx]);
            cellBorderFactory.SetValue(Border.PaddingProperty, new Thickness(8, 5, 8, 5));
            cellBorderFactory.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 1, 0));
            cellBorderFactory.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            cellBorderFactory.SetValue(HighlightRunBehavior.ColumnProperty, colIdx);
            cellBorderFactory.SetBinding(HighlightRunBehavior.CurrentColumnProperty, new System.Windows.Data.Binding(nameof(SheetRowItem.CurrentColumn)));

            var cellTextFactory = new FrameworkElementFactory(typeof(TextBlock));
            cellTextFactory.SetValue(TextBlock.FontSizeProperty, 12.0);
            cellTextFactory.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            cellTextFactory.SetValue(HighlightRunBehavior.TermsProperty, capturedTerms);
            cellTextFactory.SetValue(HighlightRunBehavior.ColumnProperty, colIdx);
            cellTextFactory.SetBinding(HighlightRunBehavior.CurrentColumnProperty, new System.Windows.Data.Binding(nameof(SheetRowItem.CurrentColumn)));
            cellTextFactory.SetBinding(HighlightRunBehavior.SourceTextProperty, new System.Windows.Data.Binding($"Cells[{colIdx}]") { FallbackValue = "" });
            cellTextFactory.SetBinding(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding($"Cells[{colIdx}]") { FallbackValue = null });
            cellTextFactory.SetBinding(TextBlock.FontWeightProperty, new System.Windows.Data.Binding(nameof(SheetRowItem.RowFontWeight)));
            cellBorderFactory.AppendChild(cellTextFactory);
            rowStackFactory.AppendChild(cellBorderFactory);
        }

        rowHostFactory.AppendChild(rowStackFactory);
        list.ItemTemplate = new DataTemplate { VisualTree = rowHostFactory };

        Grid.SetRow(list, 1);
        grid.Children.Add(list);

        var horizontalScroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = grid
        };
        // Sideways the row numbers and the letters would fade along with the cells.
        Glass.ScrollEdge.SetSize(horizontalScroller, 0);
        var sheetFrame = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = horizontalScroller
        };
        sheetFrame.SetResourceReference(Border.BackgroundProperty, "RaisedBrush");
        sheetFrame.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        SheetGridHost.Children.Add(sheetFrame);

        activeSheetList = list;
        activeSheetRows = rowItems;
        activeSheetScroller = horizontalScroller;
        activeColumnWidths = colWidths;
    }

    void JumpToCellMatch(int index)
    {
        if (index < 0 || index >= excelMatches.Count) return;
        if (workbookLook is not null) { ShowCellMatch(index); return; }
        if (activeWorkbook is null) return;
        if (currentExcelMatchIndex >= 0 && excelMatches[currentExcelMatchIndex] is var before && before.SheetIndex == activeSheetIndex && activeSheetRows is not null)
            activeSheetRows[before.RowIndex].CurrentColumn = -1;
        currentExcelMatchIndex = index;
        var (sheet, row, column) = excelMatches[index];
        if (activeSheetIndex != sheet) SelectExcelSheet(sheet);
        if (activeSheetList is not { } list || activeSheetRows is not { } rows || row >= rows.Count) return;
        rows[row].CurrentColumn = column;
        ShowCount();
        DrawSheetTicks();
        list.ScrollIntoView(rows[row]);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (index != currentExcelMatchIndex || !ReferenceEquals(list, activeSheetList)) return;
            if (ScrollerOf(list) is { } view && list.ItemContainerGenerator.ContainerFromItem(rows[row]) is FrameworkElement line)
                Center(view, line, new Rect(line.RenderSize));
            if (activeSheetScroller is not { } sideways) return;
            double left = RowHeaderWidth + activeColumnWidths.Take(column).Sum(), width = activeColumnWidths[column];
            if (left < sideways.HorizontalOffset + RowHeaderWidth || left + width > sideways.HorizontalOffset + sideways.ViewportWidth)
                sideways.ScrollToHorizontalOffset(Math.Max(0, left + width / 2 - sideways.ViewportWidth / 2));
        });
    }

    void DrawSheetTicks()
    {
        if (activeSheetIndex < 0 || workbookLook is null && activeWorkbook is null) return;
        var board = sheetBoard;
        double rows = Math.Max(1, (activeWorkbook?.Sheets[activeSheetIndex].Rows.Count ?? 0) - 1);
        int first = excelMatches.FindIndex(m => m.SheetIndex == activeSheetIndex);
        officeTicks.Show(excelMatches.Where(m => m.SheetIndex == activeSheetIndex).Select(m => board?.PlaceOf(m.RowIndex) ?? m.RowIndex / rows).ToArray(),
            first < 0 || currentExcelMatchIndex < first ? -1 : currentExcelMatchIndex - first);
    }

    internal static string ColumnLetter(int zeroBasedIndex)
    {
        var sb = new StringBuilder(3);
        int n = zeroBasedIndex;
        while (n >= 0)
        {
            sb.Insert(0, (char)('A' + (n % 26)));
            n = (n / 26) - 1;
        }
        return sb.ToString();
    }

    internal static TextBlock BuildHighlightedTextBlock(string text, IReadOnlyList<string> terms, double fontSize, FontWeight weight, FontFamily font, Brush? inactiveMatchBrush = null, List<MatchMark>? marks = null)
    {
        var tb = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = fontSize,
            FontWeight = weight,
            FontFamily = font,
            LineHeight = fontSize + 5
        }.UseTheme(TextBlock.ForegroundProperty, "Ink");
        var brush = inactiveMatchBrush ?? CreateHighlightBrushes().Inactive;
        AppendSyntaxHighlightedRuns(tb.Inlines, text, [], FindTermSpans(text, terms), brush, marks);
        return tb;
    }

    internal static int? ParseSlideNumberHint(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = Regex.Match(text, @"\[(?:Diapositiva|Slide)\s+(\d+)\]", RegexOptions.IgnoreCase);
        return m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n > 0 ? n : null;
    }

    internal static string? ParseSheetNameHint(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = Regex.Match(text, @"\[(?:Hoja|Sheet):\s*([^\[\]\r\n]{1,64})\]", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    internal static string TruncateLabel(string value, int maxLength)
    {
        string trimmed = Regex.Replace(value.Trim(), @"\s+", " ");
        if (trimmed.Length <= maxLength) return trimmed;
        return trimmed[..Math.Max(1, maxLength - 1)].TrimEnd() + "…";
    }

    static readonly Lazy<Style> ExcelRowContainerStyle = new(() =>
    {
        var style = new Style(typeof(ListBoxItem));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0)));
        var cpFactory = new FrameworkElementFactory(typeof(ContentPresenter));
        style.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(ListBoxItem)) { VisualTree = cpFactory }));
        style.Seal();
        return style;
    });

    const int MaxSheetColumns = 24;
    const double RowHeaderWidth = 52;

    internal sealed class SheetRowItem(int number, IReadOnlyList<string> cells) : System.ComponentModel.INotifyPropertyChanged
    {
        int currentColumn = -1;
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        public int Number => number;
        public IReadOnlyList<string> Cells => cells;
        /// <summary>The cell of the match being read, or -1.</summary>
        public int CurrentColumn
        {
            get => currentColumn;
            set
            {
                if (currentColumn == value) return;
                currentColumn = value;
                PropertyChanged?.Invoke(this, new(nameof(CurrentColumn)));
            }
        }
        public string RowBackgroundKey => Number == 1 ? "SurfaceBrush" : Number % 2 == 0 ? "RaisedBrush" : "SurfaceBrush";
        public FontWeight RowFontWeight => Number == 1 ? FontWeights.SemiBold : FontWeights.Normal;
    }

    sealed class SheetBrushLookupConverter : System.Windows.Data.IValueConverter
    {
        internal static readonly SheetBrushLookupConverter Instance = new();
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is string key ? PaperBrush(key) ?? Brushes.Transparent : Brushes.Transparent;
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => System.Windows.Data.Binding.DoNothing;
    }

    static class HighlightRunBehavior
    {
        public static readonly DependencyProperty SourceTextProperty = DependencyProperty.RegisterAttached(
            "SourceText", typeof(string), typeof(HighlightRunBehavior), new PropertyMetadata("", OnChanged));

        public static readonly DependencyProperty TermsProperty = DependencyProperty.RegisterAttached(
            "Terms", typeof(string[]), typeof(HighlightRunBehavior), new PropertyMetadata(Array.Empty<string>(), OnChanged));

        public static readonly DependencyProperty ColumnProperty = DependencyProperty.RegisterAttached(
            "Column", typeof(int), typeof(HighlightRunBehavior), new PropertyMetadata(0));

        public static readonly DependencyProperty CurrentColumnProperty = DependencyProperty.RegisterAttached(
            "CurrentColumn", typeof(int), typeof(HighlightRunBehavior), new PropertyMetadata(-1, (d, e) =>
            {
                // Only the cell that gains or loses the match is drawn again, not the whole row.
                int column = (int)d.GetValue(ColumnProperty);
                if (column == (int)e.OldValue || column == (int)e.NewValue) OnChanged(d, e);
            }));

        public static void SetSourceText(DependencyObject obj, string value) => obj.SetValue(SourceTextProperty, value);
        public static string GetSourceText(DependencyObject obj) => (string)obj.GetValue(SourceTextProperty);
        public static void SetTerms(DependencyObject obj, string[] value) => obj.SetValue(TermsProperty, value);
        public static string[] GetTerms(DependencyObject obj) => (string[])obj.GetValue(TermsProperty);

        static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is Border cell)
            {
                // The cell being read has a border all around, without moving what is in it.
                bool current = !ThemePalette.HighContrast && (int)cell.GetValue(CurrentColumnProperty) == (int)cell.GetValue(ColumnProperty);
                cell.BorderThickness = current ? new Thickness(1) : new Thickness(0, 0, 1, 0);
                cell.Padding = current ? new Thickness(7, 4, 8, 4) : new Thickness(8, 5, 8, 5);
                if (current) cell.BorderBrush = MatchBorder.Line;
                else cell.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
                return;
            }
            if (d is not TextBlock tb) return;
            string text = GetSourceText(tb) ?? "";
            string[] terms = GetTerms(tb) ?? [];
            tb.Inlines.Clear();
            if (text.Length == 0) return;
            var marks = new List<MatchMark>();
            AppendSyntaxHighlightedRuns(tb.Inlines, text, [], FindTermSpans(text, terms), CreateHighlightBrushes().Inactive, marks);
            if ((int)tb.GetValue(ColumnProperty) == (int)tb.GetValue(CurrentColumnProperty))
                foreach (var mark in marks) mark.Show(true);
        }
    }
}
