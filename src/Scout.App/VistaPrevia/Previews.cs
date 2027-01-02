using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scout.Core;

namespace Scout;

public partial class MainWindow
{
    PreviewView? preview;
    string? previewPath;
    bool previewOpen;
    string? previewSignature;
    CancellationTokenSource? previewCardCancellation;
    // Retained as write-only compatibility shims for MainWindow.xaml.cs; the 24-entry LRU cache lives in PreviewThumbnails.cs.
    string? thumbnailPath { set { } }
    BitmapSource? thumbnailCache { set { } }
    readonly DispatcherTimer previewSelectionTimer = new() { Interval = SelectionPause };
    bool previewTimerReady;
    string? selectionCardSignature;

    static readonly HashSet<string> PreviewableTextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".csv", ".log", ".json", ".xml", ".xaml", ".yaml", ".yml", ".toml", ".ini", ".cfg",
        ".c", ".h", ".cpp", ".hpp", ".cs", ".py", ".m", ".ps1", ".bat", ".js", ".ts", ".tsx", ".jsx",
        ".html", ".htm", ".css", ".sql", ".ino", ".tex", ".rst", ".rs", ".go", ".java", ".kt", ".swift",
        ".rb", ".php", ".vue", ".svelte", ".ipynb", ".sh"
    };

    internal static bool IsVideoExtension(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".mp4" or ".mkv" or ".mov" or ".avi" or ".webm" or ".wmv" or ".m4v";

    internal static bool IsPreviewableFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (LocalHtmlDocument.Supports(path) || MediaFormats.IsImage(path) || MediaFormats.IsAudioVideo(path) || SearchQuery.IsCode(path))
            return true;
        var ext = DocumentKinds.Usual(Path.GetExtension(path));
        return ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".ico", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".docx", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".odt", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".pptx", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".xlsx", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".m4v", StringComparison.OrdinalIgnoreCase)
            || PreviewableTextExtensions.Contains(ext)
            || DocumentKinds.ShownAsText(path)
            || (ShellPreviewHost.IsLegacyBinaryOfficeExtension(ext) && ShellPreviewHost.HasRegisteredHandler(ext));
    }

    string PreviewSignature(ResultItem item) => item.Hit.Path + "\n" + QueryBox.Text + "\n" + item.Hit.Preview;

    /// <summary>Opens and closes the preview of what is selected in the list.</summary>
    Task ShowPreview() => SeeInScout(null);

    /// <param name="chosen">What was pressed. The photos under the results are never the one that is selected in the list.</param>
    async Task SeeInScout(ResultItem? chosen)
    {
        if (previewOpen && (chosen is null || string.Equals(previewPath, chosen.Hit.Path, StringComparison.OrdinalIgnoreCase))) { ClosePreview(); return; }
        if ((chosen ?? Results.SelectedItem as ResultItem) is not { } item || item.Hit.Kind is not (HitKinds.File or HitKinds.App or HitKinds.Folder))
        {
            Notify(UiText.Get(UiStrings.SelectApplicationFileView));
            return;
        }
        bool isFile = item.Hit.Kind == HitKinds.File, ready = item.Hit.Kind == HitKinds.App || await EnsureIndexReady();
        // Without the index it is not known which folders can be shown.
        if (!ready && !isFile) { ShowResultDetails(item); return; }
        if (isFile && (!ready || !await Task.Run(() => store.CanAccessPath(item.Hit.Path))))
        {
            NotifyFailure(UiText.Get(UiStrings.FileNoLongerAvailable));
            return;
        }
        string requested = PreviewSignature(item);
        if ((isFile && !LocalHtmlDocument.Supports(item.Hit.Path) && !await EnsureIndexReady()) || !IsVisible) return;
        // While it was being checked, another search may have been written or another result selected.
        if ((chosen ?? Results.SelectedItem as ResultItem) is not { } current || PreviewSignature(current) != requested) return;
        await OpenPreview(item.Hit, PreviewSignature(item), item.Hit.Kind switch
        {
            HitKinds.File => null,
            // Enter already showed it here, so its button is the way to Windows.
            HitKinds.Folder => () => OpenAndLeave(item.Hit.Path, () => { Launcher.Open(item.Hit.Path); return true; }, item, () => HideAfterChoosing(item)).Observe("preview-open"),
            _ => () => ExecuteItem(item).Observe("preview-open")
        });
    }

    /// <summary>Opens a file that Scout is allowed to read, whether or not it is in the results.</summary>
    /// <param name="open">What the open button does, when it is not opening the file itself.</param>
    /// <param name="drawn">The document itself, when it was already seen beside the list of its folder.</param>
    async Task OpenPreview(Hit hit, string signature, Action? open = null, PreviewView? drawn = null)
    {
        previewCardCancellation?.Cancel();
        previewOpen = true;
        // The one beside the list grows as it is, without reading the document again. One that was drawn for other words does not
        // have marked what is looked for now.
        bool grows = preview is { Beside: true } && string.Equals(previewPath, hit.Path, StringComparison.OrdinalIgnoreCase) && previewSignature?.TrimEnd() == ("beside\n" + previewPath + "\n" + QueryBox.Text).TrimEnd();
        // Where its small photo is has to be asked before the list goes.
        var small = SmallPhotoOf(hit.Path);
        var from = small is { } photo ? On(photo.Tile.Frame, ResultsSurface.Child) : Rect.Empty;
        var side = grows && BesideIsOpen ? On(PreviewHost, ResultsSurface.Child) : Rect.Empty;
        OpenPreviewPanel();
        if (preview is not null && (grows || previewSignature == signature))
        {
            preview.Beside = false;
            preview.Opacity = 1;
            previewSignature = signature;
            HostPreview(preview, null);
            GrowFromSide(side);
            if (!from.IsEmpty) GrowPhoto(small!.Value, from, preview);
            preview.ResumePlayback();
            preview.Focus();
            return;
        }
        var view = NewPreview(hit, signature, open, drawn);
        HostPreview(view, null);
        if (drawn is not null) view.Beside = false;
        RevealLaidOut(PreviewHost);
        view.Focus();
        if (drawn is not null) return;
        if (!from.IsEmpty) GrowPhoto(small!.Value, from, view);
        await view.Load(hit, store, SearchQuery.Parse(QueryBox.Text).Text);
    }

    PreviewView NewPreview(Hit hit, string signature, Action? open, PreviewView? drawn = null)
    {
        preview?.Dispose();
        if (drawn is null) previewCardBuilds++;
        var view = preview = drawn ?? TakeView();
        previewPath = hit.Path;
        previewSignature = signature;
        view.CloseRequested += () => { if (previewOpen) ClosePreview(); else { Activate(); QueryBox.Focus(); } };
        if (open is not null) view.OpenRequested += open;
        if (hit.Kind == HitKinds.Folder) view.EntryChosen += entry =>
        {
            foldersBehind.Push((hit, open, entry.Path));
            OpenPreview(entry, "inside\n" + entry.Path + "\n" + QueryBox.Text, entry.Kind == HitKinds.Folder ? () => OpenAndLeave(entry.Path, () => { Launcher.Open(entry.Path); return true; }, null).Observe("preview-open") : null, view.LetGo(entry.Path)).Observe("preview-inside");
        };
        view.PageKeyDown += (_, e) => Window_KeyDown(this, e);
        view.MaximizeRequested += () =>
        {
            if (view.Beside) ShowPreview().Observe("preview-grow");
            else ToggleWholeScreen();
        };
        return view;
    }

    void RefreshSelectionPreview()
    {
        if (previewOpen || webVisible || internalPageOpen) return;
        var candidate = Results.SelectedItem as ResultItem;
        bool shows = candidate is not null && CanShowBeside(candidate);
        // While a search is being filled in, what is selected goes away and comes back: the document waits a moment before leaving.
        if (!shows && (PreviewHost.Visibility != Visibility.Visible || QueryBox.Text.Length == 0)) { LetBesideGo(); return; }
        if (shows && PreviewHost.Visibility == Visibility.Visible && selectionCardSignature == BesideSignature(candidate!)) { previewSelectionTimer.Stop(); return; }
        if (!previewTimerReady)
        {
            previewTimerReady = true;
            previewSelectionTimer.Tick += async (_, _) =>
            {
                previewSelectionTimer.Stop();
                if (previewOpen || webVisible || internalPageOpen || exiting) return;
                // Defer the document only while typing or waiting on the initial lexical batch,
                // never while semantic search ("Consultando por significado...") is still refining results.
                // The results come out first, on their own: building the document at the same time is what made them stumble.
                if (searchTimer.IsEnabled || resultRefresh.AwaitingInitialDocuments || IslandsInMotion || Glass.RowInTurn.Waiting > 0)
                {
                    previewSelectionTimer.Interval = ResultsPause;
                    previewSelectionTimer.Start();
                    return;
                }
                await ShowSelectionCard();
            };
        }
        previewSelectionTimer.Stop();
        // What is seen changes calmly; with nothing at the side there is nothing to disturb.
        previewSelectionTimer.Interval = BesideIsOpen || besideLeaves ? SelectionPause : FirstPause;
        previewSelectionTimer.Start();
    }

    static readonly TimeSpan SelectionPause = TimeSpan.FromMilliseconds(180), FirstPause = TimeSpan.FromMilliseconds(90), ResultsPause = TimeSpan.FromMilliseconds(30);

    /// <summary>Who calls it brings it to view with <see cref="RevealLaidOut"/>, once it has what it shows.</summary>
    void OpenPreviewPanel()
    {
        SettleBeside();
        PreviewColumn.Width = new GridLength(0);
        Grid.SetColumn(PreviewHost, 0);
        Grid.SetColumnSpan(PreviewHost, 2);
        PreviewHost.Visibility = Visibility.Visible;
        showSuggestions = true;
        UpdateLauncherLayout();
        LauncherPanel.Visibility = Visibility.Collapsed;
    }

    internal void PausePreviewUpdates() { previewSelectionTimer.Stop(); previewCardCancellation?.Cancel(); preview?.PausePlayback(); }

    internal void HidePreviewCard()
    {
        StopPreviewCard();
        CloseBeside();
    }

    void CloseBeside()
    {
        SettleBeside();
        PreviewColumn.Width = new GridLength(0);
    }

    void StopPreviewCard()
    {
        previewSelectionTimer.Stop();
        previewCardCancellation?.Cancel();
        selectionCardSignature = null;
        if (preview is { Beside: true }) preview.PausePlayback();
        PreviewHost.Visibility = Visibility.Collapsed;
    }

    /// <summary>What is selected, seen without opening it: the document itself, at the side of the list.</summary>
    async Task ShowSelectionCard()
    {
        previewCardCancellation?.Cancel();
        previewCardCancellation?.Dispose();
        var token = (previewCardCancellation = new CancellationTokenSource()).Token;
        WatchBeside();
        // Hidden, nothing is read; it is asked again when Scout comes back.
        if (!IsVisible) return;
        if (Results.SelectedItem is ResultItem item && CanShowBeside(item) && FitsBeside(ResultsIsland.ActualWidth) && !compact && !webVisible && !internalPageOpen) await ShowBeside(item, token);
        else LetBesideGo();
    }

    void LetBesideGo()
    {
        previewSelectionTimer.Stop();
        previewCardCancellation?.Cancel();
        selectionCardSignature = null;
        if (besideLeaves) return;
        // A window of its own cannot fade, and one that was not seen yet has nowhere to go from.
        if (compact || !BesideIsOpen || preview is not { Beside: true, IsWindow: false } shown) { EmptyBeside(); return; }
        shown.PausePlayback();
        MoveBeside(open: false);
    }

    void ShowResultDetails(ResultItem item)
    {
        previewCardCancellation?.Cancel();
        // The document leaves, and the keyboard would go nowhere with it.
        if (PreviewHost.IsKeyboardFocusWithin) QueryBox.Focus();
        preview?.Dispose();
        preview = null;
        previewPath = item.Hit.Path;
        previewSignature = PreviewSignature(item);
        previewOpen = true;
        PreviewHost.Children.Clear();
        OpenPreviewPanel();
        var details = new List<(UiString, string)>();
        // «cmd:shutdown» or «shell:…» is how Scout names it, not a place that can be visited.
        bool place = Path.IsPathFullyQualified(item.Hit.Path);
        if (place) details.Add((UiStrings.Location, item.Hit.Path));
        if (place && item.Hit.Kind == HitKinds.App)
        {
            try
            {
                var metadata = ShortcutMetadata.Read(item.Hit.Path);
                if (!string.Equals(metadata.Target, item.Hit.Path, StringComparison.OrdinalIgnoreCase)) details.Add((UiStrings.Target, metadata.Target));
            }
            catch { /* Optional detail: arbitrary .lnk files can fail shell-link parsing in many ways. */ }
        }
        void Reveal() => OffWindow.OpenAside(() => Launcher.Reveal(item.Hit.Path), "result-reveal", () => NotifyFailure(UiText.Get(UiStrings.ResultGone)));
        PreviewHost.Children.Add(ResultSheet.Build(item.Icon, item.Title, item.Kind, ResultText.Preview(item.Hit), details,
            () => ExecuteItem(item).Observe("result-open"), place ? Reveal : null, ClosePreview));
        RevealLaidOut(PreviewHost);
    }

    /// <summary>The folders that were left to see something that is in them, the last one first.</summary>
    readonly Stack<(Hit Folder, Action? Open, string Seen)> foldersBehind = new();

    bool BackToFolder()
    {
        if (!previewOpen || !foldersBehind.TryPop(out var last)) return false;
        OpenPreview(last.Folder, "inside\n" + last.Folder.Path + "\n" + QueryBox.Text, last.Open).Observe("preview-back");
        // The list opens where it was.
        if (preview is { } folder) folder.ChosenEntry = last.Seen;
        return true;
    }

    void ClosePreview()
    {
        foldersBehind.Clear();
        // Always release the expanded view: keeping it paused retained the PDF
        // document, decoded bitmaps and the media element after closing.
        previewSelectionTimer.Stop();
        previewCardCancellation?.Cancel();
        previewOpen = false;
        var photoBack = PhotoLeaves();
        if (StepBackBeside()) { photoBack?.Invoke(); return; }
        preview?.Dispose();
        preview = null;
        previewPath = previewSignature = null;
        PreviewHost.Children.Clear();
        PreviewHost.Visibility = Visibility.Collapsed;
        PreviewColumn.Width = new GridLength(0);
        Grid.SetColumn(PreviewHost, 1);
        Grid.SetColumnSpan(PreviewHost, 1);
        if (!webVisible) LauncherPanel.Visibility = Visibility.Visible;
        UpdateLauncherLayout();
        if (!webVisible) RevealLaidOut(LauncherPanel);
        photoBack?.Invoke();
        QueryBox.Focus();
        if (IsVisible && !webVisible && !internalPageOpen) RefreshSelectionPreview();
    }
}

internal static class PreviewThumbnail
{
    internal static Task<BitmapSource?> Load(string path, CancellationToken token) =>
        Load(path, token, null);

    internal static async Task<BitmapSource?> Load(string path, CancellationToken token, MediaArtifact? ffmpeg)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        // PDFs and video frames are rendered out of process by MainWindow.LoadThumbnail.
        if (extension == ".pdf") return null;
        if (ShellThumbnailLoader.IsSupported(path))
            return await ShellThumbnailLoader.LoadAsync(path, ShellThumbnailLoader.DefaultThumbnailSize, token);
        if (HeifImage.IsHeif(path))
        {
            if (ffmpeg is not { IsConfigured: true }) return null;
            string work = Path.Combine(Path.GetTempPath(), "Scout-heif-thumb-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            string png = Path.Combine(work, "thumb.png");
            try
            {
                var info = await Task.Run(() => new FileInfo(path), token);
                if (!info.Exists || info.Length > 40L * 1024 * 1024) return null;
                await HeifImage.ToPngAsync(ffmpeg, path, png, 360, token);
                byte[] bytes = await File.ReadAllBytesAsync(png, token);
                return await MainWindow.DecodePngBytesAsync(bytes, 360, token);
            }
            finally
            {
                try { File.Delete(png); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                try { Directory.Delete(work); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        if (extension is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".tif" or ".tiff" or ".ico" or ".webp")) return null;
        // The size check touches the disk too: keep it off the UI thread.
        return await Task.Run(() => new FileInfo(path).Length > 40L * 1024 * 1024 ? (BitmapSource?)null : BoundedPreviewImage.Load(path, 360, token).Bitmap, token);
    }
}
