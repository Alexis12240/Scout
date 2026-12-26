using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Scout.Core;

namespace Scout;

/// <summary>
/// The document at the side of the list, to compare several results: it changes with the arrows and never takes the keyboard.
/// Its button makes it big, and Esc goes back one step each time.
/// </summary>
public partial class MainWindow
{
    /// <summary>What the document takes when the results take one, so they share 55 and 45 %.</summary>
    internal const double BesideShare = 45 / 55d;
    // At its usual size the panel measures 710, and 45 % of that is the 320 that the document needs.
    const double BesideLeast = 319;
    bool previewBeside, besideWatched;

    /// <summary>False when the panel is too narrow: the preview then takes all of it instead of being squeezed.</summary>
    internal static bool FitsBeside(double panel) => panel * BesideShare / (1 + BesideShare) >= BesideLeast;

    bool ShowsBeside => previewBeside && FitsBeside(ResultsIsland.ActualWidth);

    static bool CanShowBeside(ResultItem item) => item.Hit.Kind is HitKinds.File or HitKinds.App or HitKinds.Folder;

    async Task ToggleBesidePreview()
    {
        if (previewBeside && !previewOpen) { LeaveBesidePreview(); return; }
        previewBeside = true;
        if (previewOpen || compact || webVisible || internalPageOpen || !ShowsBeside || Results.SelectedItem is not ResultItem item || !CanShowBeside(item))
        {
            previewBeside = false;
            await ShowPreview();
            return;
        }
        if (!besideWatched)
        {
            besideWatched = true;
            // Hidden, Scout forgets it; covered by a page of the web, it only stops.
            IsVisibleChanged += (_, _) => { if (!IsVisible) DropBeside(); };
            BrowserPanel.IsVisibleChanged += (_, _) =>
            {
                if (preview is not { Beside: true }) return;
                if (BrowserPanel.IsVisible) preview.PausePlayback(); else preview.ResumePlayback();
            };
        }
        previewSelectionTimer.Stop();
        await ShowSelectionCard();
        if (preview is { Beside: true }) ScoutMotion.Reveal(PreviewHost);
    }

    void LeaveBesidePreview()
    {
        bool inside = PreviewHost.IsKeyboardFocusWithin;
        // The card of the same file takes the place of the document, so the list does not move.
        DropBeside(keepRoom: Results.SelectedItem is ResultItem { Hit.Kind: HitKinds.File } && ShowsBeside);
        if (inside) QueryBox.Focus();
        if (IsVisible) RefreshSelectionPreview();
    }

    void DropBeside(bool keepRoom = false)
    {
        if (!previewBeside) return;
        previewBeside = false;
        if (previewOpen) return;
        PreviewHost.Children.Clear();
        preview?.Dispose();
        preview = null;
        previewPath = previewSignature = null;
        if (keepRoom) selectionCardSignature = null; else HidePreviewCard();
    }

    async Task ShowBeside(ResultItem item, CancellationToken token)
    {
        string signature = SelectionCardSignature(item);
        if (preview is { Beside: true } known && previewSignature == signature)
        {
            // It only comes back from under another page.
            PlaceBeside(known);
            known.ResumePlayback();
            return;
        }
        bool isFile = item.Hit.Kind == HitKinds.File, allowed;
        try { allowed = item.Hit.Kind == HitKinds.App || await EnsureIndexReady() && (!isFile || await Task.Run(() => store.CanAccessPath(item.Hit.Path), token)); }
        catch (OperationCanceledException) { return; }
        if (token.IsCancellationRequested || previewOpen || !ReferenceEquals(Results.SelectedItem, item)) return;
        if (!allowed) { HidePreviewCard(); return; }
        var view = NewPreview(item.Hit, signature, isFile ? null : () => ExecuteItem(item).Observe("preview-open"));
        view.Beside = true;
        PlaceBeside(view);
        EnsureMediaExtractionConfigured();
        await view.Load(item.Hit, store, SearchQuery.Parse(QueryBox.Text).Text);
    }

    void PlaceBeside(PreviewView view)
    {
        view.Beside = true;
        selectionCardSignature = previewSignature;
        Grid.SetColumn(PreviewHost, 1);
        Grid.SetColumnSpan(PreviewHost, 1);
        PreviewColumn.Width = new GridLength(BesideShare, GridUnitType.Star);
        PreviewHost.Visibility = Visibility.Visible;
        HostPreview(view, new Rectangle { Width = 1, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(3, 8, 0, 8), Fill = BesideLine, IsHitTestVisible = false });
    }

    /// <summary>Leaves only these in the panel. A view that was already there is not taken out: a video would start again.</summary>
    void HostPreview(PreviewView view, UIElement? line)
    {
        for (int i = PreviewHost.Children.Count - 1; i >= 0; i--)
            if (!ReferenceEquals(PreviewHost.Children[i], view)) PreviewHost.Children.RemoveAt(i);
        if (PreviewHost.Children.Count == 0) PreviewHost.Children.Add(view);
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
    void BackFromPreview() { if (preview?.BackOneStep() != true) ClosePreview(); }

    /// <summary>The big one goes back to the side of the list when it grew from there. The document stays where it was being read.</summary>
    bool StepBackBeside()
    {
        if (!IsVisible || webVisible || internalPageOpen || preview is not { } view || !ShowsBeside || Results.SelectedItem is not ResultItem item || !string.Equals(item.Hit.Path, previewPath, StringComparison.OrdinalIgnoreCase)) return false;
        previewSignature = SelectionCardSignature(item);
        PlaceBeside(view);
        LauncherPanel.Visibility = Visibility.Visible;
        UpdateLauncherLayout();
        QueryBox.Focus();
        return true;
    }
}
