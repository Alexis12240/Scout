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
    // The one that comes in is laid out first, so that nothing heavy falls in the middle of its movement.
    static readonly TimeSpan BesideFirstWait = TimeSpan.FromMilliseconds(160);
    /// <summary>How far to its right it comes from, and where it goes to.</summary>
    const double BesideSlide = 32;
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
        await SpareView();
    }

    /// <summary>A view that is already built for the next document: building it takes several frames.</summary>
    PreviewView? spareView;
    bool spareAsked;

    /// <param name="rest">What the document that has just come in takes to be at rest.</param>
    async Task SpareView(TimeSpan rest = default)
    {
        if (spareAsked || spareView is not null) return;
        spareAsked = true;
        try
        {
            do await Task.Delay(rest); while (besideRun?.Running == true);
            await Dispatcher.InvokeAsync(() => { if (!exiting) spareView ??= new PreviewView(settings); }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        finally { spareAsked = false; }
    }

    PreviewView TakeView()
    {
        var view = spareView ?? new PreviewView(settings);
        spareView = null;
        return view;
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
        if (besideLeaves) EmptyBeside();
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
            // It was going away, or it comes back from under another page.
            if (!BesideIsOpen && !besideLeaves) PlaceBeside(known, waits: true);
            MoveBeside(open: true);
            selectionCardSignature = previewSignature;
            known.ResumePlayback();
            return;
        }
        bool isFile = item.Hit.Kind == HitKinds.File, allowed;
        try { allowed = await EnsureIndexReady() && await Task.Run(() => isFile ? store.CanAccessPath(item.Hit.Path) : store.CanAccessDirectory(item.Hit.Path), token); }
        catch (OperationCanceledException) { return; }
        if (token.IsCancellationRequested || previewOpen || !ReferenceEquals(Results.SelectedItem, item)) return;
        if (!allowed) { HidePreviewCard(); return; }
        // The one that was going away comes back, and stays until this one can take its place.
        if (besideLeaves) MoveBeside(open: true);
        bool appears = !BesideIsOpen;
        // The one that is there stays until the new one is drawn, or the side would blink with each letter and with each row.
        bool sameDocument = string.Equals(previewPath, item.Hit.Path, StringComparison.OrdinalIgnoreCase);
        var before = !appears && preview is { Beside: true } && PreviewHost.IsVisible
            ? PreviewHost.Children.OfType<PreviewView>().FirstOrDefault(shown => shown.Opacity > 0) : null;
        if (ReferenceEquals(before, preview)) preview = null;
        var view = NewPreview(item.Hit, signature, isFile ? null : () => ExecuteItem(item).Observe("preview-open"));
        PlaceBeside(view, before, waits: appears);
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
        if (appears)
        {
            await Task.WhenAny(loading, Task.Delay(BesideFirstWait, CancellationToken.None));
            // Meanwhile it may have been made big, another may have been chosen or everything may have been hidden.
            if (ReferenceEquals(preview, view) && view.Beside && !previewOpen && PreviewHost.IsVisible) MoveBeside(open: true);
        }
        await loading;
        SpareView(TimeSpan.FromMilliseconds(400)).Observe("preview-spare");
    }

    /// <param name="under">The one that is still seen while this one is drawn.</param>
    /// <param name="waits">It is laid out with its size but not seen, and the list keeps all the panel, until <see cref="MoveBeside"/>.</param>
    void PlaceBeside(PreviewView view, PreviewView? under = null, bool waits = false)
    {
        view.Beside = true;
        selectionCardSignature = previewSignature;
        Grid.SetColumn(PreviewHost, 1);
        Grid.SetColumnSpan(PreviewHost, 1);
        if (waits)
        {
            SettleBeside();
            PreviewColumn.Width = new GridLength(0);
            PreviewHost.HorizontalAlignment = HorizontalAlignment.Left;
            PreviewHost.Width = Math.Max(0, ((FrameworkElement)PreviewHost.Parent).ActualWidth * BesideShare / (1 + BesideShare) - PreviewHost.Margin.Left - PreviewHost.Margin.Right);
            PreviewHost.Opacity = 0;
        }
        else if (besideRun?.Running != true)
        {
            SettleBeside();
            PreviewColumn.Width = new GridLength(BesideShare, GridUnitType.Star);
        }
        PreviewHost.Visibility = Visibility.Visible;
        HostPreview(view, new Rectangle { Width = 1, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(3, 8, 0, 8), Fill = BesideLine, IsHitTestVisible = false }, under);
    }

    SpringRun? besideRun;
    readonly TranslateTransform besideShift = new();
    /// <summary>It is on its way out.</summary>
    bool besideLeaves;

    /// <summary>The document has its part of the panel and is not on its way out.</summary>
    bool BesideIsOpen => !besideLeaves && PreviewHost.Visibility == Visibility.Visible && Grid.GetColumn(PreviewHost) == 1 && PreviewColumn.Width.Value > 0;

    /// <summary>The document comes in from the right or goes back there. The list changes its width once, before the first and
    /// after the last: laying it out in every frame, as well as the document, is what made it stumble.</summary>
    void MoveBeside(bool open)
    {
        if (open == BesideIsOpen) return;
        bool moves = Motion.Enabled && IsVisible && ((FrameworkElement)PreviewHost.Parent).ActualWidth > 0;
        if (!moves)
        {
            if (!open) { EmptyBeside(); return; }
            besideLeaves = false;
            SettleBeside();
            PreviewColumn.Width = new GridLength(BesideShare, GridUnitType.Star);
            Motion.Reveal(PreviewHost);
            return;
        }
        bool turns = besideRun?.Running == true;
        besideLeaves = !open;
        if (!turns)
        {
            sideReturns?.Stop();
            if (open)
            {
                PreviewHost.ClearValue(WidthProperty);
                PreviewHost.ClearValue(HorizontalAlignmentProperty);
                PreviewColumn.Width = new GridLength(BesideShare, GridUnitType.Star);
            }
            PreviewHost.RenderTransform = besideShift;
            PoseBeside(open ? 0 : 1);
            // Everything takes its place now: in the first frame of the movement it would be a jump.
            ((FrameworkElement)PreviewHost.Parent).UpdateLayout();
        }
        besideRun ??= new(PoseBeside, near: 0.002, arrived: () => { if (besideLeaves) EmptyBeside(); else SettleBeside(); });
        var shape = Spring.Shape with { Bounce = 0 };
        besideRun.To(open ? 1 : 0, open ? shape : shape.Exit, open ? 0 : 1);
    }

    /// <param name="part">From 0, gone, to 1, in its place. Only what is already drawn moves.</param>
    void PoseBeside(double part)
    {
        besideShift.X = (1 - Math.Clamp(part, 0, 1)) * BesideSlide;
        PreviewHost.Opacity = Math.Clamp(part / 0.7, 0, 1);
    }

    /// <summary>Drops a movement half way and leaves it in its place. Whoever calls it says how wide the column is.</summary>
    void SettleBeside()
    {
        besideRun?.Stop();
        sideReturns?.Stop();
        besideLeaves = false;
        PreviewHost.ClearValue(WidthProperty);
        PreviewHost.ClearValue(HorizontalAlignmentProperty);
        PreviewHost.ClearValue(OpacityProperty);
        StopGrowing();
        if (ReferenceEquals(PreviewHost.RenderTransform, besideShift)) PreviewHost.ClearValue(RenderTransformProperty);
    }

    SpringRun? sideReturns;
    void PoseReturning(double part)
    {
        besideShift.X = (part - 1) * BesideSlide * 2;
        PreviewHost.Opacity = Math.Clamp(0.3 + part / 0.5, 0, 1);
    }

    /// <summary>It has gone: the document is let go of, and the list takes its room.</summary>
    void EmptyBeside()
    {
        PreviewHost.Children.Clear();
        preview?.Dispose();
        preview = null;
        previewPath = previewSignature = null;
        StopPreviewCard();
        CloseBeside();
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

    SpringRun? sideGrows;
    Rect sideFrom;
    readonly TranslateTransform sideShift = new();
    readonly RectangleGeometry sideClip = new();

    /// <summary>The document of the side takes the whole panel from the place it had. It is laid out once, with its final size:
    /// what moves is how much of it is seen, always with its middle in the middle.</summary>
    /// <param name="from">Where it was; empty, it was not at the side.</param>
    void GrowFromSide(Rect from)
    {
        if (from.IsEmpty || !Motion.Enabled || !IsVisible || preview is { IsWindow: true }) { RevealLaidOut(PreviewHost); return; }
        ((FrameworkElement)PreviewHost.Parent).UpdateLayout();
        sideFrom = from;
        PreviewHost.RenderTransform = sideShift;
        PreviewHost.Clip = sideClip;
        sideGrows ??= new(PoseGrowing, near: 0.002, arrived: StopGrowing);
        sideGrows.To(1, Spring.Page, 0);
    }

    void PoseGrowing(double part)
    {
        double whole = PreviewHost.ActualWidth, width = sideFrom.Width + (whole - sideFrom.Width) * part;
        double middle = (sideFrom.X + sideFrom.Width / 2) * (1 - part) + whole / 2 * part;
        sideShift.X = middle - whole / 2;
        sideClip.Rect = new Rect((whole - width) / 2, 0, Math.Max(0, width), PreviewHost.ActualHeight);
        PreviewHost.Opacity = Math.Clamp(0.3 + part / 0.5, 0, 1);
    }

    void StopGrowing()
    {
        sideGrows?.Stop();
        if (!ReferenceEquals(PreviewHost.Clip, sideClip)) return;
        PreviewHost.Clip = null;
        PreviewHost.ClearValue(OpacityProperty);
        if (ReferenceEquals(PreviewHost.RenderTransform, sideShift)) PreviewHost.ClearValue(RenderTransformProperty);
    }

    /// <summary>What changes size is laid out before its movement begins, not in its first frame.</summary>
    void RevealLaidOut(FrameworkElement element)
    {
        StopGrowing();
        ((FrameworkElement)PreviewHost.Parent).UpdateLayout();
        ScoutMotion.Reveal(element);
    }

    /// <summary>Esc: from the whole screen to the panel, and from the panel to the list.</summary>
    void BackFromPreview() { if (preview?.BackOneStep() != true && !BackToFolder()) ClosePreview(); }

    /// <summary>The big one goes back to the side of the list when it grew from there. The document stays where it was being read.</summary>
    bool StepBackBeside()
    {
        if (!IsVisible || webVisible || internalPageOpen || preview is not { } view || !FitsBeside(ResultsIsland.ActualWidth) || Results.SelectedItem is not ResultItem item || !CanShowBeside(item) || !string.Equals(item.Hit.Path, previewPath, StringComparison.OrdinalIgnoreCase)) return false;
        previewSignature = BesideSignature(item);
        PlaceBeside(view);
        bool comes = Motion.Enabled && !view.IsWindow;
        LauncherPanel.Visibility = Visibility.Visible;
        UpdateLauncherLayout();
        RevealLaidOut(LauncherPanel);
        // It settles in its place from the middle, where it was.
        if (comes)
        {
            PreviewHost.RenderTransform = besideShift;
            (sideReturns ??= new(PoseReturning, near: 0.002, arrived: SettleBeside)).To(1, Spring.Shape with { Bounce = 0 }, 0);
        }
        QueryBox.Focus();
        return true;
    }
}
