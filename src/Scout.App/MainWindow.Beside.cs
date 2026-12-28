using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Scout.Core;
using Scout.Glass;

namespace Scout;

/// <summary>
/// What is selected, at the side of the list: it changes with the arrows and never takes the keyboard.
/// Space or its button make it big, and Esc brings it back.
/// </summary>
public partial class MainWindow
{
    /// <summary>What the document takes when the results take one, so they share 55 and 45 %.</summary>
    internal const double BesideShare = 45 / 55d;
    // At its usual size the panel measures 710, and 45 % of that is the 320 that the document needs.
    const double BesideLeast = 319;
    static readonly TimeSpan BesideWait = TimeSpan.FromMilliseconds(600);
    // Another document must not look like the one of the row that is chosen now.
    static readonly TimeSpan BesideOtherWait = TimeSpan.FromMilliseconds(200);
    bool besideWatched;

    /// <summary>False when the panel is too narrow: the list then takes all of it, and the preview too when it is asked for.</summary>
    internal static bool FitsBeside(double panel) => panel * BesideShare / (1 + BesideShare) >= BesideLeast;

    static bool CanShowBeside(ResultItem item) => item.Hit.Kind is HitKinds.File or HitKinds.Folder;

    /// <summary>What says that the document of the side is already the one of a result.</summary>
    string BesideSignature(ResultItem item) => "beside\n" + item.Hit.Path + "\n" + QueryBox.Text;

    void WatchBeside()
    {
        if (besideWatched) return;
        besideWatched = true;
        // Hidden, Scout lets the document go; covered by a page of the web, it only stops.
        IsVisibleChanged += (_, _) => { if (IsVisible) RefreshSelectionPreview(); else DropBeside(); };
        ResultsIsland.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged && FitsBeside(e.NewSize.Width) != FitsBeside(e.PreviousSize.Width))
            {
                selectionCardSignature = null;
                RefreshSelectionPreview();
            }
        };
        BrowserPanel.IsVisibleChanged += (_, _) => CoverBeside(BrowserPanel.IsVisible);
    }

    /// <summary>The first preview reads all its parts. Left for a moment without use, that does not stop the first search.</summary>
    async Task WarmPreview()
    {
        do await Task.Delay(1500); while (ForegroundUse.Active && !exiting);
        if (exiting || previewCardBuilds > 0) return;
        await Dispatcher.InvokeAsync(() => new PreviewView(settings).Dispose(), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    /// <summary>A page of the web is a window of its own: it has to go away for anything of Scout to be seen over it.</summary>
    void CoverBeside(bool covered)
    {
        if (preview is not { Beside: true }) return;
        if (covered) preview.PausePlayback();
        else if (PreviewHost.IsVisible) preview.ResumePlayback();
    }

    /// <summary>The menu of actions is drawn in Scout's window, so a page of any kind would cover it.</summary>
    void CoverPages(bool covered)
    {
        CoverBeside(covered);
        if (previewOpen) preview?.CoverPage(covered);
        if (!webVisible) return;
        if (covered) browserOverlay?.DetachAndHide();
        else if (browser is { } page) AttachBrowserHost(page);
    }

    /// <summary>Its room is kept, so the list has the same width when Scout comes back.</summary>
    void DropBeside()
    {
        if (preview is not { Beside: true }) return;
        previewSelectionTimer.Stop();
        previewCardCancellation?.Cancel();
        PreviewHost.Children.Clear();
        preview?.Dispose();
        preview = null;
        previewPath = previewSignature = selectionCardSignature = null;
    }

    async Task ShowBeside(ResultItem item, CancellationToken token)
    {
        string signature = BesideSignature(item);
        if (preview is { Beside: true } known && previewSignature == signature)
        {
            // It only comes back from under another page.
            bool returns = PreviewHost.Visibility != Visibility.Visible;
            PlaceBeside(known);
            if (returns) MoveBeside(open: true);
            known.ResumePlayback();
            return;
        }
        bool isFile = item.Hit.Kind == HitKinds.File, allowed;
        try { allowed = await EnsureIndexReady() && await Task.Run(() => isFile ? store.CanAccessPath(item.Hit.Path) : store.CanAccessDirectory(item.Hit.Path), token); }
        catch (OperationCanceledException) { return; }
        if (token.IsCancellationRequested || previewOpen || !ReferenceEquals(Results.SelectedItem, item)) return;
        if (!allowed) { HidePreviewCard(); return; }
        // The one that is there stays until the new one is drawn, or the side would blink with each letter and with each row.
        bool sameDocument = string.Equals(previewPath, item.Hit.Path, StringComparison.OrdinalIgnoreCase);
        var before = preview is { Beside: true } && PreviewHost.IsVisible
            ? PreviewHost.Children.OfType<PreviewView>().FirstOrDefault(shown => shown.Opacity > 0) : null;
        if (ReferenceEquals(before, preview)) preview = null;
        bool appears = PreviewHost.Visibility != Visibility.Visible;
        var view = NewPreview(item.Hit, signature, isFile ? null : () => ExecuteItem(item).Observe("preview-open"));
        PlaceBeside(view, before);
        if (appears) { MoveBeside(open: true); ScoutMotion.Reveal(PreviewHost); }
        EnsureMediaExtractionConfigured();
        var loading = view.Load(item.Hit, store, SearchQuery.Parse(QueryBox.Text).Text);
        if (before is not null)
        {
            view.Opacity = 0;
            await Task.WhenAny(loading, Task.Delay(sameDocument ? BesideWait : BesideOtherWait, CancellationToken.None));
            if (ReferenceEquals(preview, view))
            {
                view.Opacity = 1;
                if (view.White) Motion.Paper(view);
                PreviewHost.Children.Remove(before);
            }
            // With still newer words, the one that is seen waits for those.
            if (!PreviewHost.Children.Contains(before)) before.Dispose();
        }
        await loading;
    }

    void PlaceBeside(PreviewView view, PreviewView? under = null)
    {
        view.Beside = true;
        selectionCardSignature = previewSignature;
        Grid.SetColumn(PreviewHost, 1);
        Grid.SetColumnSpan(PreviewHost, 1);
        // The first time it opens with a movement, which its caller starts.
        if (PreviewHost.Visibility == Visibility.Visible) { SettleBeside(); PreviewColumn.Width = new GridLength(BesideShare, GridUnitType.Star); }
        PreviewHost.Visibility = Visibility.Visible;
        HostPreview(view, new Rectangle { Width = 1, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(3, 8, 0, 8), Fill = BesideLine, IsHitTestVisible = false }, under);
    }

    SpringRun? besideRun;
    bool besideOpens;

    /// <summary>The list gives room to the document, or takes it back, without jumping. The document is laid out once, with the
    /// width that it ends with: only the list changes meanwhile.</summary>
    void MoveBeside(bool open)
    {
        double all = ((FrameworkElement)PreviewHost.Parent).ActualWidth, width = all * BesideShare / (1 + BesideShare);
        double from = besideRun?.Running == true ? besideRun.At : all > 0 ? PreviewColumn.ActualWidth / width : 0;
        besideOpens = open;
        if (!Motion.Enabled || !IsVisible || all <= 0 || Math.Abs(from - (open ? 1 : 0)) < 0.01)
        {
            SettleBeside();
            RestBeside();
            return;
        }
        PreviewHost.HorizontalAlignment = HorizontalAlignment.Left;
        PreviewHost.Width = Math.Max(0, width - PreviewHost.Margin.Left - PreviewHost.Margin.Right);
        besideRun ??= new(PoseBeside, near: 0.001, arrived: () => { SettleBeside(); RestBeside(); });
        var shape = Spring.Shape with { Bounce = 0 };
        besideRun.To(open ? 1 : 0, open ? shape : shape.Exit, from);
    }

    /// <param name="part">Of the width that it has when it is all there.</param>
    void PoseBeside(double part)
    {
        // The share against the list that gives that width.
        double taken = Math.Clamp(part, 0, 1) * BesideShare / (1 + BesideShare);
        PreviewColumn.Width = new GridLength(taken / (1 - taken), GridUnitType.Star);
    }

    void RestBeside() => PreviewColumn.Width = besideOpens ? new GridLength(BesideShare, GridUnitType.Star) : new GridLength(0);

    /// <summary>Drops a movement half way. Whoever calls it says how wide the column is.</summary>
    void SettleBeside()
    {
        besideRun?.Stop();
        PreviewHost.ClearValue(WidthProperty);
        PreviewHost.ClearValue(HorizontalAlignmentProperty);
    }

    /// <summary>Leaves only these in the panel. A view that was already there is not taken out: a video would start again.</summary>
    /// <param name="under">The one that is still seen while the new one is drawn.</param>
    void HostPreview(PreviewView view, UIElement? line, PreviewView? under = null)
    {
        for (int i = PreviewHost.Children.Count - 1; i >= 0; i--)
            if (!ReferenceEquals(PreviewHost.Children[i], view) && (under is null || !ReferenceEquals(PreviewHost.Children[i], under))) PreviewHost.Children.RemoveAt(i);
        if (!PreviewHost.Children.Contains(view)) PreviewHost.Children.Add(view);
        if (line is not null) PreviewHost.Children.Add(line);
    }

    static readonly Brush BesideLine = Frozen(new SolidColorBrush(Color.FromArgb(0x24, 255, 255, 255)));
    static Brush Frozen(Brush brush) { brush.Freeze(); return brush; }

    /// <summary>Esc inside the document of the side gives the keyboard back to the search. False when it was already there.</summary>
    bool LeaveBesideKeyboard()
    {
        if (preview is not { Beside: true } || !PreviewHost.IsKeyboardFocusWithin) return false;
        QueryBox.Focus();
        return true;
    }

    /// <summary>Esc: from the whole screen to the panel, and from the panel to the list.</summary>
    void BackFromPreview() { if (preview?.BackOneStep() != true && !BackToFolder()) ClosePreview(); }

    /// <summary>The big one goes back to the side of the list when it grew from there. The document stays where it was being read.</summary>
    bool StepBackBeside()
    {
        if (!IsVisible || webVisible || internalPageOpen || preview is not { } view || !FitsBeside(ResultsIsland.ActualWidth) || Results.SelectedItem is not ResultItem item || !CanShowBeside(item) || !string.Equals(item.Hit.Path, previewPath, StringComparison.OrdinalIgnoreCase)) return false;
        previewSignature = BesideSignature(item);
        PlaceBeside(view);
        LauncherPanel.Visibility = Visibility.Visible;
        ScoutMotion.Reveal(LauncherPanel);
        UpdateLauncherLayout();
        QueryBox.Focus();
        return true;
    }
}
