using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Scout.Core;

namespace Scout;

// What is chosen in a folder is seen beside its list, as a result is seen beside the results.
public partial class PreviewView
{
    /// <summary>The least that the list and the document need to be together: the document takes the same part as beside the results.</summary>
    const double InsideLeast = 600;
    /// <summary>The document that is there stays this long while the next one is drawn, and no longer: it is not the one of the chosen row.</summary>
    static readonly TimeSpan InsideWait = TimeSpan.FromMilliseconds(200);

    readonly DispatcherTimer insideTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    PreviewView? inside;
    PlaceEntry? insideEntry;
    IndexStore? folderStore;

    /// <summary>The row that is chosen when the folder is seen again after looking at something that is in it.</summary>
    internal string? ChosenEntry { get; set; }
    /// <summary>The document that is beside the list of a folder.</summary>
    internal PreviewView? Inside => inside;
    bool ShowsInside => !beside && currentSurface == PreviewSurface.Folder && FolderPanel.ActualWidth >= InsideLeast && FolderItems.HasItems;

    void InitializeInside()
    {
        insideTimer.Tick += (_, _) => { insideTimer.Stop(); ShowInsideAsync().Observe("folder-document"); };
        FolderPanel.SizeChanged += (_, e) => { if (e.WidthChanged) PlaceInside(); };
        FolderItems.SelectionChanged += (_, _) =>
        {
            if (FolderItems.SelectedItem is not PlaceEntry chosen) return;
            ChosenEntry = chosen.Path;
            if (!ShowsInside) return;
            insideTimer.Stop();
            // The first one is seen at once; with the arrows held down only the one where they stop.
            if (inside is null) ShowInsideAsync().Observe("folder-document"); else insideTimer.Start();
        };
    }

    /// <summary>Gives the document its part of the panel, or the whole panel to the list when it does not fit.</summary>
    void PlaceInside()
    {
        bool shows = ShowsInside;
        var part = new GridLength(shows ? MainWindow.BesideShare : 0, GridUnitType.Star);
        if (InsideColumn.Width != part)
        {
            InsideColumn.Width = part;
            FolderRows.Margin = new Thickness(0, 0, shows ? 10 : 0, 0);
            // Beside the document its size is already said.
            showFolderRows?.Invoke();
        }
        InsideHost.Visibility = shows ? Visibility.Visible : Visibility.Collapsed;
        if (!shows) { CloseInside(); return; }
        if (FolderItems.SelectedItem is null) ChooseEntry();
        else if (inside is null) ShowInsideAsync().Observe("folder-document");
    }

    /// <summary>The one that was being seen, or the first.</summary>
    void ChooseEntry()
    {
        var rows = FolderItems.Items.OfType<PlaceEntry>().ToList();
        var chosen = rows.Find(row => string.Equals(row.Path, ChosenEntry, StringComparison.OrdinalIgnoreCase)) ?? rows.FirstOrDefault();
        if (chosen is null) return;
        FolderItems.SelectedItem = chosen;
        FolderItems.ScrollIntoView(chosen);
        // The arrows move in the list from the start, without having to press it.
        if (!IsKeyboardFocusWithin) return;
        FolderItems.UpdateLayout();
        if (FolderItems.ItemContainerGenerator.ContainerFromItem(chosen) is ListBoxItem row) row.Focus(); else FolderItems.Focus();
    }

    static Hit HitOf(PlaceEntry entry) => entry.Match ?? new Hit(entry.Name, entry.Path, "", "", entry.Folder ? HitKinds.Folder : HitKinds.File);

    async Task ShowInsideAsync()
    {
        if (!ShowsInside || folderStore is not { } store || FolderItems.SelectedItem is not PlaceEntry entry || cancellation.IsCancellationRequested) return;
        if (inside is not null && string.Equals(insideEntry?.Path, entry.Path, StringComparison.OrdinalIgnoreCase)) return;
        var before = InsideHost.Children.OfType<PreviewView>().FirstOrDefault(shown => shown.Opacity > 0);
        // One that was still being drawn is no longer wanted.
        foreach (var other in InsideHost.Children.OfType<PreviewView>().Where(shown => !ReferenceEquals(shown, before)).ToList()) { InsideHost.Children.Remove(other); other.Dispose(); }
        var view = inside = new PreviewView(preferences) { Beside = true };
        insideEntry = entry;
        // Once it is let go to be seen big, whoever has it answers for it.
        view.CloseRequested += () => { if (ReferenceEquals(inside, view)) FolderItems.Focus(); };
        view.MaximizeRequested += () => { if (ReferenceEquals(inside, view)) EntryChosen?.Invoke(HitOf(entry)); };
        view.EntryChosen += hit => { if (ReferenceEquals(inside, view)) EntryChosen?.Invoke(hit); };
        view.PageKeyDown += (sender, e) => { if (ReferenceEquals(inside, view)) PageKeyDown?.Invoke(sender, e); };
        view.Opacity = before is null ? 1 : 0;
        InsideHost.Children.Add(view);
        var loading = view.Load(HitOf(entry), store, shownQuery);
        if (before is not null)
        {
            await Task.WhenAny(loading, Task.Delay(InsideWait, CancellationToken.None));
            if (!ReferenceEquals(inside, view)) return;
            view.Opacity = 1;
            if (view.White) Glass.Motion.Paper(view);
            InsideHost.Children.Remove(before);
            before.Dispose();
        }
        await loading;
    }

    void CloseInside()
    {
        insideTimer.Stop();
        inside = null;
        insideEntry = null;
        foreach (var shown in InsideHost.Children.OfType<PreviewView>().ToList()) shown.Dispose();
        InsideHost.Children.Clear();
    }

    /// <summary>
    /// Hands over the document that is beside the list, to be seen big where it was being read. Null when it has to be read again:
    /// a page or a video start over when they are moved.
    /// </summary>
    internal PreviewView? LetGo(string path)
    {
        if (inside is not { Opacity: > 0 } view || !string.Equals(insideEntry?.Path, path, StringComparison.OrdinalIgnoreCase)
            || view.currentSurface is not (PreviewSurface.Text or PreviewSurface.Paper or PreviewSurface.Office or PreviewSurface.Pdf or PreviewSurface.Picture) || view.loading.IsEnabled || view.LoadingShape.IsVisible) return null;
        inside = null;
        InsideHost.Children.Remove(view);
        return view;
    }
}
