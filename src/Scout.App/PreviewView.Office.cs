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
    bool structuredTextHasMatchBar;

    async Task LoadOfficePreviewAsync(Hit hit, IndexStore store, string query, string ext)
    {
        activeOfficeHit = hit;
        activeOfficeStore = store;
        activeOfficeQuery = query;
        activeOfficeExt = ext;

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
                await RenderRichTextDocumentAsync(indexed, hit, query, cancellation.Token);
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
            structuredTextHasMatchBar = currentSurface == PreviewSurface.Text && TextMatchBar.Visibility == Visibility.Visible;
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
                if (structuredOfficeSurface == PreviewSurface.Text)
                    TextMatchBar.Visibility = structuredTextHasMatchBar ? Visibility.Visible : Visibility.Collapsed;
                Note.Text = structuredOfficeNote;

                if (jumpToMatch)
                {
                    if (structuredOfficeSurface == PreviewSurface.Text)
                    {
                        JumpToTextMatch(0);
                    }
                    else if (structuredOfficeSurface == PreviewSurface.Office)
                    {
                        if (officeIsPowerPoint && slideMatches.Count > 0)
                            JumpToSlideIndex(slideMatches[currentSlideMatchIndex].SlideIndex);
                        else if (!officeIsPowerPoint && excelMatches.Count > 0)
                        {
                            var match = excelMatches[currentExcelMatchIndex];
                            if (activeSheetIndex != match.SheetIndex)
                                SelectExcelSheet(match.SheetIndex, match.RowIndex);
                            else if (activeSheetList is not null && activeSheetRows is not null && match.RowIndex < activeSheetRows.Count)
                            {
                                var item = activeSheetRows[match.RowIndex];
                                activeSheetList.ScrollIntoView(item);
                                activeSheetList.SelectedItem = item;
                            }
                        }
                    }
                }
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
            model = await Task.Run(() => WordDocumentModel.Parse(hit.Path, maxBlocks: 600, maxChars: 120_000, token: cancellation.Token), cancellation.Token);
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
            await RenderRichTextDocumentAsync(content, hit, query, cancellation.Token);
            return;
        }

        ShowSurface(PreviewSurface.Text);
        ResetTextCardFrame(documentSheet: true, codeSheet: false);
        textBarIsWordDocument = true;
        matchAnchors.Clear();
        syntaxRuns.Clear();
        primaryWashParagraphs.Clear();
        primaryMatchParagraph = null;
        currentMatchIndex = 0;

        (inactiveMatchBrush, activeMatchBrush, lineWashBrush) = CreateHighlightBrushes();
        var terms = ExtractMatchTerms(hit, query);
        string? matchedSection = model.FindMatchingSection(!string.IsNullOrWhiteSpace(hit.Preview) ? hit.Preview : query);
        if (matchedSection is null && !string.IsNullOrWhiteSpace(query))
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

        bool yieldBetweenBlocks = model.Blocks.Count > 80;
        const int maxWordTableRows = 60, maxWordTableCols = 12;
        foreach (var block in model.Blocks)
        {
            blockIndex++;
            if (yieldBetweenBlocks && (blockIndex & 63) == 0)
            {
                await Dispatcher.Yield(DispatcherPriority.Background);
                if (cancellation.IsCancellationRequested) return;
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
                    var localRuns = new List<Run>();
                    AppendRichRuns(p.Inlines, h.Runs, terms, inactiveMatchBrush, localRuns, monoFont);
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
                    var localRuns = new List<Run>();
                    AppendRichRuns(p.Inlines, para.Runs, terms, inactiveMatchBrush, localRuns, monoFont);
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

                    var localRuns = new List<Run>();
                    AppendRichRuns(p.Inlines, li.Runs, terms, inactiveMatchBrush, localRuns, monoFont);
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
                                var localRuns = new List<Run>();
                                AppendRichRuns(cellParagraph.Inlines, sourceRow[cIdx], terms, inactiveMatchBrush, localRuns, monoFont);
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

        if (matchAnchors.Count > 0 || matchedSection is not null)
        {
            TextMatchBar.Visibility = Visibility.Visible;
            if (!string.IsNullOrWhiteSpace(matchedSection))
            {
                TextLineLabel.Text = UiText.Get(UiStrings.PillReasonSection, TruncateLabel(matchedSection, 48));
                TextLinePill.Visibility = Visibility.Visible;
            }
            else if (headingCount > 0)
            {
                TextLineLabel.Text = UiText.Get(UiStrings.PreviewWordHeadingCount, headingCount);
                TextLinePill.Visibility = Visibility.Visible;
            }
            else
            {
                TextLinePill.Visibility = Visibility.Collapsed;
            }

            if (matchAnchors.Count > 0)
            {
                TextMatchLabel.Text = UiText.Get(UiStrings.PreviewMatchCount, matchAnchors.Count);
                TextMatchPill.Visibility = Visibility.Visible;
                TextJumpButton.Visibility = Visibility.Visible;
                _ = Dispatcher.BeginInvoke(new Action(() => JumpToTextMatch(0)), DispatcherPriority.Loaded);
            }
            else
            {
                TextMatchPill.Visibility = Visibility.Collapsed;
                TextJumpButton.Visibility = primaryMatchParagraph is not null ? Visibility.Visible : Visibility.Collapsed;
                if (primaryMatchParagraph is not null)
                    _ = Dispatcher.BeginInvoke(new Action(() => primaryMatchParagraph.BringIntoView()), DispatcherPriority.Loaded);
            }
        }
        else
        {
            TextMatchBar.Visibility = Visibility.Collapsed;
        }

        Note.Text = (!string.IsNullOrWhiteSpace(matchedSection)
            ? UiText.Get(UiStrings.PillReasonSection, TruncateLabel(matchedSection, 56)) + " · "
            : "") + hit.Path;
    }

    async Task LoadPowerPointPreviewAsync(Hit hit, IndexStore store, string query)
    {
        PresentationModel? model = null;
        try
        {
            model = await Task.Run(() => PresentationModel.Parse(hit.Path, token: cancellation.Token), cancellation.Token);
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

        ShowSurface(PreviewSurface.Office);
        officeIsPowerPoint = true;
        SheetTabsScroller.Visibility = Visibility.Collapsed;
        SheetGridHost.Visibility = Visibility.Collapsed;
        SlidesScroller.Visibility = Visibility.Visible;
        SlideNavPanel.Visibility = Visibility.Visible;

        SlidesScroller.ItemsSource = null;
        slideEntries.Clear();
        slideMatches.Clear();
        currentSlideMatchIndex = 0;

        var terms = ExtractMatchTerms(hit, query);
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

        OfficeSummaryLabel.Text = UiText.Get(UiStrings.PreviewSlideCount, model.Slides.Count);

        var selectorItems = new List<string>(model.Slides.Count);
        var uiFont = Application.Current.TryFindResource("UiFont") as FontFamily ?? FontFamily;

        for (int idx = 0; idx < model.Slides.Count; idx++)
        {
            var slide = model.Slides[idx];
            bool slideHasTermMatch = SlideContainsTerms(slide, terms) || preferredSlide == slide.Number;
            if (slideHasTermMatch) slideMatches.Add((idx, slide.Number));

            string navTitle = string.IsNullOrWhiteSpace(slide.Title)
                ? UiText.Get(UiStrings.PreviewSlideHeader, slide.Number)
                : $"{slide.Number}. {TruncateLabel(slide.Title, 38)}";
            selectorItems.Add(navTitle);

            slideEntries.Add(new SlideCardEntry(() => BuildSlideCardVisual(slide, slideHasTermMatch, terms, uiFont)));
        }

        if (model.Truncated)
        {
            slideEntries.Add(new SlideCardEntry(() =>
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

        updatingSlideSelector = true;
        SlideSelector.ItemsSource = selectorItems;
        SlideSelector.SelectedIndex = 0;
        updatingSlideSelector = false;
        UpdateSlideNavButtons();

        if (slideMatches.Count > 0)
        {
            int initialMatch = preferredSlide is int ps
                ? Math.Max(0, slideMatches.FindIndex(m => m.SlideNumber == ps))
                : 0;
            OfficeMatchPill.Visibility = Visibility.Visible;
            OfficeMatchLabel.Text = UiText.Get(UiStrings.PillReasonSlide, slideMatches[initialMatch].SlideNumber)
                + (slideMatches.Count > 1 ? $" ({slideMatches.Count})" : "");
            OfficeJumpButton.Visibility = Visibility.Visible;
            currentSlideMatchIndex = initialMatch;
            int targetIdx = slideMatches[initialMatch].SlideIndex;
            _ = Dispatcher.BeginInvoke(new Action(() => JumpToSlideIndex(targetIdx)), DispatcherPriority.Loaded);
        }
        else
        {
            OfficeMatchPill.Visibility = Visibility.Collapsed;
            OfficeJumpButton.Visibility = Visibility.Collapsed;
        }

        Note.Text = (slideMatches.Count > 0
            ? UiText.Get(UiStrings.PillReasonSlide, slideMatches[currentSlideMatchIndex].SlideNumber) + " · "
            : "") + hit.Path;
    }

    UIElement BuildSlideCardVisual(SlideModel slide, bool slideHasTermMatch, List<string> terms, FontFamily uiFont)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(slideHasTermMatch ? 1.5 : 1),
            Padding = new Thickness(20, 16, 20, 16),
            Margin = new Thickness(0, 0, 4, 14)
        };
        card.SetResourceReference(Border.BackgroundProperty, "RaisedBrush");
        card.SetResourceReference(Border.BorderBrushProperty, slideHasTermMatch ? "FocusBrush" : "BorderBrush");

        var body = new StackPanel();
        card.Child = body;

        // Slide header bar: Slide N pill + Title
        var headerRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 10) };
        var badge = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        badge.SetResourceReference(Border.BackgroundProperty, slideHasTermMatch ? "AccentSoft" : "SurfaceBrush");
        var badgeText = new TextBlock
        {
            Text = UiText.Get(UiStrings.PreviewSlideHeader, slide.Number),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold
        };
        badgeText.SetResourceReference(TextBlock.ForegroundProperty, slideHasTermMatch ? "Accent" : "Muted");
        badge.Child = badgeText;
        DockPanel.SetDock(badge, Dock.Left);
        headerRow.Children.Add(badge);

        if (!string.IsNullOrWhiteSpace(slide.Title))
        {
            var titleBlock = BuildHighlightedTextBlock(slide.Title, terms, 17, FontWeights.SemiBold, uiFont);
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
            var textBlock = BuildHighlightedTextBlock(bullet, terms, 13.5, FontWeights.Normal, uiFont);
            textBlock.LineHeight = 20;
            Grid.SetColumn(textBlock, 1);
            row.Children.Add(textBlock);
            body.Children.Add(row);
        }

        // Tables inside slide
        if (slide.Tables.Count > 0)
        {
            body.Children.Add(BuildSlideTableElement(slide.Tables, terms, uiFont));
        }

        // Speaker notes
        if (!string.IsNullOrWhiteSpace(slide.Notes))
        {
            var notesBox = new Border
            {
                Margin = new Thickness(0, 10, 0, 0),
                Padding = new Thickness(12, 8, 12, 8),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1)
            };
            notesBox.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
            notesBox.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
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
            var notesText = BuildHighlightedTextBlock(slide.Notes, terms, 12.5, FontWeights.Normal, uiFont);
            notesText.LineHeight = 19;
            notesStack.Children.Add(notesText);
            notesBox.Child = notesStack;
            body.Children.Add(notesBox);
        }

        return card;
    }

    static bool SlideContainsTerms(SlideModel slide, List<string> terms)
    {
        if (terms.Count == 0) return false;
        if (ContainsAnyTerm(slide.Title, terms) || ContainsAnyTerm(slide.Notes, terms)) return true;
        foreach (var b in slide.Bullets) if (ContainsAnyTerm(b, terms)) return true;
        foreach (var row in slide.Tables) foreach (var cell in row) if (ContainsAnyTerm(cell, terms)) return true;
        return false;
    }

    FrameworkElement BuildSlideTableElement(IReadOnlyList<IReadOnlyList<string>> rows, List<string> terms, FontFamily uiFont)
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

                var tb = BuildHighlightedTextBlock(val, terms, 12.5, r == 0 ? FontWeights.SemiBold : FontWeights.Normal, uiFont);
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
        if (index < 0 || index >= slideEntries.Count) return;
        updatingSlideSelector = true;
        SlideSelector.SelectedIndex = index;
        updatingSlideSelector = false;
        UpdateSlideNavButtons();
        SlidesScroller.ScrollIntoView(slideEntries[index]);
    }

    void UpdateSlideNavButtons()
    {
        int idx = SlideSelector.SelectedIndex;
        int slideCount = SlideSelector.Items.Count;
        PrevSlideButton.IsEnabled = idx > 0;
        NextSlideButton.IsEnabled = idx >= 0 && idx + 1 < slideCount;
    }

    void PrevSlide_Click(object sender, RoutedEventArgs e)
    {
        if (SlideSelector.SelectedIndex > 0)
            JumpToSlideIndex(SlideSelector.SelectedIndex - 1);
    }

    void NextSlide_Click(object sender, RoutedEventArgs e)
    {
        if (SlideSelector.SelectedIndex + 1 < SlideSelector.Items.Count)
            JumpToSlideIndex(SlideSelector.SelectedIndex + 1);
    }

    void SlideSelector_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (updatingSlideSelector) return;
        int idx = SlideSelector.SelectedIndex;
        if (idx >= 0 && idx < slideEntries.Count)
        {
            UpdateSlideNavButtons();
            SlidesScroller.ScrollIntoView(slideEntries[idx]);
        }
    }

    async Task LoadExcelPreviewAsync(Hit hit, IndexStore store, string query)
    {
        WorkbookModel? model = null;
        try
        {
            model = await Task.Run(() => WorkbookModel.Parse(hit.Path, maxSheets: 32, maxRowsPerSheet: 500, maxColsPerRow: 24, maxChars: 160_000, token: cancellation.Token), cancellation.Token);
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

        ShowSurface(PreviewSurface.Office);
        officeIsPowerPoint = false;
        SlideNavPanel.Visibility = Visibility.Collapsed;
        SlidesScroller.Visibility = Visibility.Collapsed;
        SheetTabsScroller.Visibility = Visibility.Visible;
        SheetGridHost.Visibility = Visibility.Visible;

        activeWorkbook = model;
        activeExcelTerms = ExtractMatchTerms(hit, query);
        excelMatches.Clear();
        currentExcelMatchIndex = 0;
        sheetTabButtons.Clear();
        SheetTabsPanel.Children.Clear();
        activeSheetIndex = -1;

        for (int s = 0; s < model.Sheets.Count; s++)
        {
            var sheet = model.Sheets[s];
            int sheetIndex = s;
            for (int r = 0; r < sheet.Rows.Count; r++)
            {
                var row = sheet.Rows[r];
                if (activeExcelTerms.Count > 0 && row.Any(cell => ContainsAnyTerm(cell, activeExcelTerms)))
                {
                    excelMatches.Add((sheetIndex, r));
                }
            }
        }

        string? preferredSheet = ParseSheetNameHint(hit.Preview);
        int initialSheetIndex = 0;
        int? initialRowIndex = null;
        if (excelMatches.Count > 0)
        {
            int idx = preferredSheet is not null
                ? excelMatches.FindIndex(m => string.Equals(model.Sheets[m.SheetIndex].Name, preferredSheet, StringComparison.OrdinalIgnoreCase))
                : -1;
            if (idx < 0) idx = 0;
            currentExcelMatchIndex = idx;
            initialSheetIndex = excelMatches[idx].SheetIndex;
            initialRowIndex = excelMatches[idx].RowIndex;
        }
        else if (preferredSheet is not null)
        {
            int idx = model.Sheets.ToList().FindIndex(s => string.Equals(s.Name, preferredSheet, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) initialSheetIndex = idx;
        }

        OfficeSummaryLabel.Text = UiText.Get(UiStrings.PreviewSheetCount, model.Sheets.Count);

        for (int s = 0; s < model.Sheets.Count; s++)
        {
            int sheetIdx = s;
            bool sheetHasMatch = excelMatches.Any(m => m.SheetIndex == sheetIdx);
            var tabBtn = new Button
            {
                Content = model.Sheets[s].Name + (sheetHasMatch ? " •" : "")
            };
            tabBtn.SetResourceReference(StyleProperty, "LabelButton");
            tabBtn.Click += (_, _) => SelectExcelSheet(sheetIdx);
            sheetTabButtons.Add(tabBtn);
            SheetTabsPanel.Children.Add(tabBtn);
        }

        if (excelMatches.Count > 0)
        {
            var first = excelMatches[currentExcelMatchIndex];
            OfficeMatchPill.Visibility = Visibility.Visible;
            OfficeMatchLabel.Text = UiText.Get(UiStrings.PillReasonSheetRow, model.Sheets[first.SheetIndex].Name, first.RowIndex + 1)
                + (excelMatches.Count > 1 ? $" ({excelMatches.Count})" : "");
            OfficeJumpButton.Visibility = Visibility.Visible;
        }
        else if (preferredSheet is not null)
        {
            OfficeMatchPill.Visibility = Visibility.Visible;
            OfficeMatchLabel.Text = UiText.Get(UiStrings.PillReasonSheet, preferredSheet);
            OfficeJumpButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            OfficeMatchPill.Visibility = Visibility.Collapsed;
            OfficeJumpButton.Visibility = Visibility.Collapsed;
        }

        SelectExcelSheet(initialSheetIndex, initialRowIndex);
        Note.Text = (excelMatches.Count > 0
            ? UiText.Get(UiStrings.PillReasonSheetRow, model.Sheets[initialSheetIndex].Name, (initialRowIndex ?? 0) + 1) + " · "
            : "") + hit.Path;
    }

    void SelectExcelSheet(int sheetIndex, int? scrollToRow = null)
    {
        if (activeWorkbook is null || sheetIndex < 0 || sheetIndex >= activeWorkbook.Sheets.Count) return;
        activeSheetIndex = sheetIndex;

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
        activeSheetRows = null;

        var sheet = activeWorkbook.Sheets[sheetIndex];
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

        int colCount = Math.Clamp(sheet.Rows.Max(r => r.Count), 1, 24);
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

        const double rowHeaderWidth = 52;
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Column letters header
        var headerRow = new StackPanel { Orientation = Orientation.Horizontal };
        var cornerCell = new Border
        {
            Width = rowHeaderWidth,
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

        var rowItems = new List<SheetRowItem>(sheet.Rows.Count);
        for (int r = 0; r < sheet.Rows.Count; r++)
        {
            var row = sheet.Rows[r];
            bool isMatch = activeExcelTerms.Count > 0 && row.Any(cell => ContainsAnyTerm(cell, activeExcelTerms));
            rowItems.Add(new SheetRowItem(r + 1, row, isMatch));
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
        numBorderFactory.SetValue(FrameworkElement.WidthProperty, rowHeaderWidth);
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

            var cellTextFactory = new FrameworkElementFactory(typeof(TextBlock));
            cellTextFactory.SetValue(TextBlock.FontSizeProperty, 12.0);
            cellTextFactory.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            cellTextFactory.SetValue(HighlightRunBehavior.TermsProperty, capturedTerms);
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

        if (scrollToRow is int targetRow && targetRow >= 0 && targetRow < rowItems.Count)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                list.ScrollIntoView(rowItems[targetRow]);
                list.SelectedItem = rowItems[targetRow];
            }), DispatcherPriority.Loaded);
        }
    }

    void OfficeJump_Click(object sender, RoutedEventArgs e)
    {
        if (officeIsPowerPoint)
        {
            if (slideMatches.Count == 0) return;
            currentSlideMatchIndex = (currentSlideMatchIndex + 1) % slideMatches.Count;
            var target = slideMatches[currentSlideMatchIndex];
            OfficeMatchLabel.Text = UiText.Get(UiStrings.PillReasonSlide, target.SlideNumber)
                + (slideMatches.Count > 1 ? $" ({currentSlideMatchIndex + 1}/{slideMatches.Count})" : "");
            JumpToSlideIndex(target.SlideIndex);
            return;
        }

        if (activeWorkbook is null || excelMatches.Count == 0) return;
        currentExcelMatchIndex = (currentExcelMatchIndex + 1) % excelMatches.Count;
        var match = excelMatches[currentExcelMatchIndex];
        string sheetName = activeWorkbook.Sheets[match.SheetIndex].Name;
        OfficeMatchLabel.Text = UiText.Get(UiStrings.PillReasonSheetRow, sheetName, match.RowIndex + 1)
            + (excelMatches.Count > 1 ? $" ({currentExcelMatchIndex + 1}/{excelMatches.Count})" : "");
        if (activeSheetIndex != match.SheetIndex)
        {
            SelectExcelSheet(match.SheetIndex, match.RowIndex);
        }
        else if (activeSheetList is not null && activeSheetRows is not null && match.RowIndex < activeSheetRows.Count)
        {
            var item = activeSheetRows[match.RowIndex];
            activeSheetList.ScrollIntoView(item);
            activeSheetList.SelectedItem = item;
        }
    }

    static string ColumnLetter(int zeroBasedIndex)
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

    internal static TextBlock BuildHighlightedTextBlock(string text, IReadOnlyList<string> terms, double fontSize, FontWeight weight, FontFamily font, Brush? inactiveMatchBrush = null)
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
        AppendSyntaxHighlightedRuns(tb.Inlines, text, [], FindTermSpans(text, terms), brush, null);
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

    internal sealed record SheetRowItem(int Number, IReadOnlyList<string> Cells, bool IsMatch)
    {
        public string RowBackgroundKey => IsMatch ? "AccentSoft" : Number == 1 ? "SurfaceBrush" : Number % 2 == 0 ? "RaisedBrush" : "SurfaceBrush";
        public FontWeight RowFontWeight => Number == 1 ? FontWeights.SemiBold : FontWeights.Normal;
    }

    sealed class SheetBrushLookupConverter : System.Windows.Data.IValueConverter
    {
        internal static readonly SheetBrushLookupConverter Instance = new();
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is string key ? ThemePalette.OnGlass(key) ?? Brushes.Transparent : Brushes.Transparent;
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => System.Windows.Data.Binding.DoNothing;
    }

    static class HighlightRunBehavior
    {
        public static readonly DependencyProperty SourceTextProperty = DependencyProperty.RegisterAttached(
            "SourceText", typeof(string), typeof(HighlightRunBehavior), new PropertyMetadata("", OnChanged));

        public static readonly DependencyProperty TermsProperty = DependencyProperty.RegisterAttached(
            "Terms", typeof(string[]), typeof(HighlightRunBehavior), new PropertyMetadata(Array.Empty<string>(), OnChanged));

        public static void SetSourceText(DependencyObject obj, string value) => obj.SetValue(SourceTextProperty, value);
        public static string GetSourceText(DependencyObject obj) => (string)obj.GetValue(SourceTextProperty);
        public static void SetTerms(DependencyObject obj, string[] value) => obj.SetValue(TermsProperty, value);
        public static string[] GetTerms(DependencyObject obj) => (string[])obj.GetValue(TermsProperty);

        static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not TextBlock tb) return;
            string text = GetSourceText(tb) ?? "";
            string[] terms = GetTerms(tb) ?? [];
            tb.Inlines.Clear();
            if (text.Length == 0) return;
            if (terms.Length == 0)
            {
                tb.Inlines.Add(new Run(text));
                return;
            }
            var (inactive, _, _) = CreateHighlightBrushes();
            var spans = FindTermSpans(text, terms);
            if (spans.Count == 0)
            {
                tb.Inlines.Add(new Run(text));
                return;
            }
            int cursor = 0;
            foreach (var (start, length) in spans)
            {
                if (start > cursor) tb.Inlines.Add(new Run(text.Substring(cursor, start - cursor)));
                var run = new Run(text.Substring(start, length)) { Background = inactive, FontWeight = FontWeights.Bold };
                if (ThemePalette.HighContrast) run.Foreground = SystemColors.HighlightTextBrush;
                tb.Inlines.Add(run);
                cursor = start + length;
            }
            if (cursor < text.Length) tb.Inlines.Add(new Run(text.Substring(cursor)));
        }
    }
}
