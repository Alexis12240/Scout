using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Scout.Core;

namespace Scout;

/// <summary>One match on screen. It is in one piece, or in several when it crosses two colors of the code.</summary>
internal sealed class MatchMark
{
    static readonly Brush InkOnAmber = Frozen(0x14, 0x14, 0x1B);
    readonly List<(Run Run, SyntaxKind Kind, object Weight, object Decorations)> pieces = new(1);

    internal MatchMark(Run run, SyntaxKind kind = SyntaxKind.Plain) => Add(run, kind);

    internal void Add(Run run, SyntaxKind kind) =>
        pieces.Add((run, kind, run.ReadLocalValue(TextElement.FontWeightProperty), run.ReadLocalValue(Inline.TextDecorationsProperty)));

    internal Run First => pieces[0].Run;

    /// <summary>All the matches are amber; the one being read is almost solid, with dark letters and a heavier weight.</summary>
    internal void Show(bool current)
    {
        var (inactive, active, _) = PreviewView.CreateHighlightBrushes();
        foreach (var (run, kind, weight, decorations) in pieces)
        {
            run.Background = current ? active : inactive;
            if (current) run.FontWeight = FontWeights.SemiBold; else Restore(run, TextElement.FontWeightProperty, weight);
            if (ThemePalette.HighContrast)
            {
                run.Foreground = SystemColors.HighlightTextBrush;
                if (current) run.TextDecorations = TextDecorations.Underline; else Restore(run, Inline.TextDecorationsProperty, decorations);
            }
            else if (current) run.Foreground = InkOnAmber;
            else if (PreviewView.SyntaxBrushFor(kind) is { } color) run.Foreground = color;
            else run.ClearValue(TextElement.ForegroundProperty);
        }
    }

    static void Restore(DependencyObject target, DependencyProperty property, object value)
    {
        if (value == DependencyProperty.UnsetValue) target.ClearValue(property);
        else target.SetValue(property, value);
    }

    static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

/// <summary>Where the matches are in the whole document: a thin amber line for each one, beside the scroll bar.</summary>
internal sealed class MatchTicks : FrameworkElement
{
    const double Thickness = 3;
    IReadOnlyList<double> places = [];
    int current = -1;

    internal MatchTicks()
    {
        Width = 8;
        HorizontalAlignment = HorizontalAlignment.Right;
        IsHitTestVisible = false;
    }

    /// <param name="fractions">From 0, the start of the document, to 1.</param>
    internal void Show(IReadOnlyList<double> fractions, int currentMatch)
    {
        places = fractions;
        current = currentMatch;
        InvalidateVisual();
    }

    internal void Clear() => Show([], -1);

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualHeight <= Thickness) return;
        var (inactive, active, _) = PreviewView.CreateHighlightBrushes();
        double drawn = double.NegativeInfinity;
        for (int i = 0; i < places.Count; i++)
        {
            double y = At(places[i]);
            // Two lines on the same pixels would only make the amber heavier.
            if (i == current || y < drawn + Thickness) continue;
            dc.DrawRectangle(inactive, null, new Rect(3, y, 5, Thickness));
            drawn = y;
        }
        if (current >= 0 && current < places.Count) dc.DrawRectangle(active, null, new Rect(0, At(places[current]), 8, Thickness));
    }

    double At(double fraction) => Math.Round(Math.Clamp(fraction, 0, 1) * (ActualHeight - Thickness));
}

// The search inside the document: the same control and the same keys for every kind.
public partial class PreviewView
{
    readonly FindBar find = new() { Visibility = Visibility.Collapsed };
    readonly MatchTicks textTicks = new(), officeTicks = new();
    Func<string?, CancellationToken, Task>? searchAgain;
    CancellationTokenSource? searching;
    Task searchDone = Task.CompletedTask;
    string searchedInScout = "";
    bool matchesArePartial, drawingTicks;

    void InitializeFind()
    {
        FindHost.Content = find;
        find.Step += StepMatch;
        find.TermChanged += SearchDocument;
        TextPanel.Children.Add(textTicks);
        OfficePanel.Children.Add(officeTicks);
        // A long document is measured little by little, and each time its matches are somewhere else in the whole.
        Text.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            if (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0) DrawTextTicks();
        }));
        PreviewKeyDown += Find_Key;
    }

    void Find_Key(object sender, KeyEventArgs e)
    {
        if (!find.IsVisible) return;
        if (e.Key == Key.F3 && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift) StepMatch(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1);
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) find.FocusTerm();
        else return;
        e.Handled = true;
    }

    /// <summary>Offers the search for the document that has just been drawn.</summary>
    /// <param name="again">Draws the document again for what was written, or for what was searched in Scout when it is null.</param>
    void OpenFind(string query, Func<string?, CancellationToken, Task> again)
    {
        searchedInScout = string.IsNullOrWhiteSpace(query) ? "" : SearchQuery.Parse(query).Text.Trim();
        find.Term = searchedInScout;
        find.Visibility = Visibility.Visible;
        searchAgain = again;
        ShowTools();
        ShowCount();
    }

    void CloseFind()
    {
        searching?.Cancel();
        searchAgain = null;
        find.Visibility = Visibility.Collapsed;
        textTicks.Clear();
        officeTicks.Clear();
        ShowTools();
    }

    void ShowTools() => ToolsRow.Visibility =
        searchAgain is not null && currentSurface is PreviewSurface.Text or PreviewSurface.Office ? Visibility.Visible : Visibility.Collapsed;

    async void SearchDocument(string typed)
    {
        if (searchAgain is not { } again) return;
        searching?.Cancel();
        var run = searching = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
        // Two searches must never write the same document at once: this one waits for the other to notice it was cancelled.
        var before = searchDone;
        var done = new TaskCompletionSource();
        searchDone = done.Task;
        try
        {
            await before;
            if (!run.IsCancellationRequested) await again(typed == searchedInScout ? null : typed, run.Token);
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(searching, run)) searching = null;
            run.Dispose();
            done.SetResult();
        }
    }

    void StepMatch(int by)
    {
        // While another search is being drawn its matches are not all there yet.
        if (!searchDone.IsCompleted) return;
        if (currentSurface == PreviewSurface.Text) JumpToTextMatch(Neighbor(currentMatchIndex, by, matchAnchors.Count));
        else if (currentSurface == PreviewSurface.Office && officeIsPowerPoint) JumpToSlideMatch(Neighbor(currentSlideMatchIndex, by, slideMatches.Count));
        else if (currentSurface == PreviewSurface.Office) JumpToCellMatch(Neighbor(currentExcelMatchIndex, by, excelMatches.Count));
    }

    /// <summary>After the last match comes the first one.</summary>
    internal static int Neighbor(int current, int by, int total) =>
        total == 0 ? -1 : current < 0 ? (by < 0 ? total - 1 : 0) : ((current + by) % total + total) % total;

    void ShowCount()
    {
        if (currentSurface == PreviewSurface.Text) find.Show(currentMatchIndex, matchAnchors.Count, matchesArePartial);
        else if (officeIsPowerPoint) find.Show(currentSlideMatchIndex, slideMatches.Count);
        else find.Show(currentExcelMatchIndex, excelMatches.Count);
    }

    // ---- Text, code and Word

    /// <param name="start">-1 when the result points to a place after the last match: the document opens there, not at a match.</param>
    void ShowFirstTextMatch(int start, CancellationToken token)
    {
        currentMatchIndex = matchAnchors.Count > 0 ? start : -1;
        ShowCount();
        // Nothing has a place until the document is laid out.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (token.IsCancellationRequested || cancellation.IsCancellationRequested) return;
            if (currentMatchIndex >= 0) JumpToTextMatch(currentMatchIndex);
            else primaryMatchParagraph?.BringIntoView();
            DrawTextTicks();
        });
    }

    void JumpToTextMatch(int index)
    {
        if (index < 0 || index >= matchAnchors.Count) return;
        if (currentMatchIndex >= 0 && currentMatchIndex < matchAnchors.Count) matchAnchors[currentMatchIndex].Mark.Show(false);
        currentMatchIndex = index;
        var (_, mark, line, section) = matchAnchors[index];
        mark.Show(true);
        mark.First.BringIntoView();
        Text.UpdateLayout();
        var place = mark.First.ContentStart.GetCharacterRect(LogicalDirection.Forward);
        if (!place.IsEmpty) Text.ScrollToVerticalOffset(Math.Max(0, Text.VerticalOffset + place.Top + place.Height / 2 - Text.ViewportHeight / 2));
        if (!textBarIsWordDocument) TextLineLabel.Text = UiText.Get(UiStrings.PreviewCodeLine, line);
        else if (!string.IsNullOrWhiteSpace(section)) TextLineLabel.Text = UiText.Get(UiStrings.PillReasonSection, TruncateLabel(section, 48));
        ShowCount();
        DrawTextTicks();
    }

    void DrawTextTicks()
    {
        if (drawingTicks) return;
        drawingTicks = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            drawingTicks = false;
            if (cancellation.IsCancellationRequested || searchAgain is null || currentSurface != PreviewSurface.Text || !searchDone.IsCompleted) return;
            double height = Text.ExtentHeight;
            // A document that fits whole has nothing to look for further down.
            if (matchAnchors.Count == 0 || height <= Text.ViewportHeight) { textTicks.Clear(); return; }
            var places = new double[matchAnchors.Count];
            for (int i = 0; i < places.Length; i++)
            {
                var place = matchAnchors[i].Mark.First.ContentStart.GetCharacterRect(LogicalDirection.Forward);
                places[i] = place.IsEmpty ? 1 : (Text.VerticalOffset + place.Top) / height;
            }
            textTicks.Show(places, currentMatchIndex);
        });
    }

    // ---- What is looked for

    // Words that are in every paragraph: painting them would hide what was really looked for.
    static readonly HashSet<string> SmallWords = new(StringComparer.OrdinalIgnoreCase) { "una", "uno", "los", "las", "del", "por", "que", "con", "para", "the", "and", "this" };

    [GeneratedRegex(@"^(?:(?:Página|Page|Diapositiva|Slide)\s+\d+|(?:Hoja|Sheet):.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex PlaceHint();

    /// <summary>The words that the search marked in the result and the ones that were written, or the excerpt itself when none of them is in the document.</summary>
    internal static List<string> DocumentTerms(Hit hit, string query, Func<IReadOnlyList<string>, bool> appears)
    {
        var words = Regex.Matches(hit.Preview ?? "", @"\[([^\[\]\r\n]{1,64})\]")
            .Select(m => m.Groups[1].Value.Trim())
            .Where(word => word.Length >= 2 && !PlaceHint().IsMatch(word))
            .ToList();
        var written = Regex.Matches(string.IsNullOrWhiteSpace(query) ? "" : SearchQuery.Parse(query).Text, @"[\p{L}\p{N}_]{2,}").Select(m => m.Value).ToList();
        words.AddRange(written.Where(word => word.Length >= 3 && !SmallWords.Contains(word)));
        if (words.Count == 0) words.AddRange(written);
        words = words.Distinct(StringComparer.OrdinalIgnoreCase).Take(16).ToList();
        return words.Count > 0 && appears(words) ? words : ExtractMatchTerms(hit, query);
    }

    /// <summary>Leaves a place of a list in the middle of what is seen.</summary>
    static void Center(ScrollViewer view, UIElement host, Rect place)
    {
        if (!view.IsAncestorOf(host)) return;
        var at = host.TransformToAncestor(view).TransformBounds(place);
        view.ScrollToVerticalOffset(Math.Max(0, view.VerticalOffset + at.Top + at.Height / 2 - view.ViewportHeight / 2));
    }

    static ScrollViewer? ScrollerOf(DependencyObject root)
    {
        if (root is ScrollViewer found) return found;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (ScrollerOf(VisualTreeHelper.GetChild(root, i)) is { } inside) return inside;
        return null;
    }
}
