using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Scout.Core;

namespace Scout;

// What is not a document: a folder shows what changed last in it, and an application its icon, its version and its place.
public partial class PreviewView
{
    const int MostRecent = 60, MostCounted = 400;

    /// <summary>Programs that start others: their version is not the one of the application.</summary>
    static readonly HashSet<string> Starters = new(StringComparer.OrdinalIgnoreCase)
    {
        "update", "chrome_proxy", "msedge_proxy", "cmd", "powershell", "pwsh", "java", "javaw", "explorer", "rundll32", "msiexec", "wscript", "cscript", "mmc", "python", "pythonw", "wsl", "conhost"
    };

    /// <summary>Opens what is previewed as the list of results does, so that it is remembered.</summary>
    internal event Action? OpenRequested;

    sealed record FoundEntry(string Path, bool Folder, long Bytes, DateTime Changed);
    sealed record FolderLook(IReadOnlyList<FoundEntry> Recent, int Count);
    internal sealed record AppLook(string Version, string Location, bool OnDisk);

    /// <summary>A row of a folder. Its icon is read the first time that it is seen.</summary>
    internal sealed class PlaceEntry(string path, bool folder, string detail, string when) : INotifyPropertyChanged
    {
        ImageSource? icon;
        bool asked;
        public event PropertyChangedEventHandler? PropertyChanged;
        public string Path => path;
        public string Name { get; } = System.IO.Path.GetFileName(path);
        public string Detail => detail;
        public string When => when;
        public bool Folder => folder;
        public string Spoken => string.Join(", ", new[] { Name, detail, when }.Where(part => part.Length > 0));

        public ImageSource? Icon
        {
            get
            {
                if (!folder && !asked) { asked = true; Fetch().Observe("place-icon"); }
                return icon;
            }
        }

        async Task Fetch()
        {
            icon = await FileIcons.GetAsync(path);
            PropertyChanged?.Invoke(this, new(nameof(Icon)));
        }
    }

    void InitializePlaces()
    {
        // The same rows as in any list of Scout, only lower.
        var row = new Style(typeof(ListBoxItem), TryFindResource(typeof(ListBoxItem)) as Style);
        row.Setters.Add(new Setter(HeightProperty, 44.0));
        row.Setters.Add(new Setter(HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        row.Setters.Add(new Setter(VerticalContentAlignmentProperty, VerticalAlignment.Center));
        row.Setters.Add(new Setter(System.Windows.Automation.AutomationProperties.NameProperty, new System.Windows.Data.Binding(nameof(PlaceEntry.Spoken))));
        FolderItems.ItemContainerStyle = row;
        FolderItems.MouseDoubleClick += FolderItem_Open;
        FolderItems.KeyDown += FolderItem_Key;
    }

    // ---- A folder

    async Task LoadFolderAsync(Hit hit, IndexStore store)
    {
        var token = cancellation.Token;
        var look = await Task.Run(() => Directory.Exists(hit.Path) ? ReadFolder(hit.Path, store, token) : throw new IOException(UiText.Get(UiStrings.FolderNoLongerAvailable)), token);
        if (token.IsCancellationRequested) return;
        FolderPath.Text = hit.Path;
        FolderPath.ToolTip = hit.Path;
        var today = DateTime.Now;
        // At the side the name needs the room of the size.
        showFolderRows = () => FolderItems.ItemsSource = look?.Recent.Select(e => new PlaceEntry(e.Path, e.Folder, e.Folder || beside ? "" : StorageUsage.FormatBytes(e.Bytes), WhenText(e.Changed, today))).ToList();
        showFolderRows();
        // A folder that is not searched can be opened, but Scout does not tell what is in it.
        FolderRecentLabel.Visibility = look is { Recent.Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        FolderEmpty.SetResourceReference(TextBlock.TextProperty, "Ui." + (look is null ? UiStrings.PreviewFolderOutside : UiStrings.PreviewFolderEmpty).Key);
        FolderEmpty.Visibility = look is { Recent.Count: > 0 } ? Visibility.Collapsed : Visibility.Visible;
        kindOfFile = UiText.Get(UiStrings.KindFolder);
        if (look is not null) ShowFact(Counted(look.Count, UiStrings.PreviewOneItem, UiStrings.PreviewItems));
        ShowSurface(PreviewSurface.Folder);
    }

    /// <summary>What is directly in a folder, the last that changed first, without what is hidden or excluded. Null when the folder is not one of those that are searched.</summary>
    static FolderLook? ReadFolder(string path, IndexStore store, CancellationToken token)
    {
        if (!store.CanAccessDirectory(path)) return null;
        var all = new List<FoundEntry>();
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
        foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos("*", options))
        {
            token.ThrowIfCancellationRequested();
            try { all.Add(new(entry.FullName, entry is DirectoryInfo, (entry as FileInfo)?.Length ?? 0, entry.LastWriteTime)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* It went away while it was read. */ }
        }
        all.Sort((a, b) => b.Changed.CompareTo(a.Changed));
        bool Allowed(FoundEntry entry) => entry.Folder ? store.CanAccessDirectory(entry.Path) : store.CanAccessPath(entry.Path);
        // In a big folder only what is going to be seen is checked one by one.
        if (all.Count <= MostCounted)
        {
            var allowed = all.Where(Allowed).ToList();
            return new(allowed.Take(MostRecent).ToList(), allowed.Count);
        }
        return new(all.Where(Allowed).Take(MostRecent).ToList(), all.Count);
    }

    /// <summary>The hour for today, the day for the rest of the year and the whole date before.</summary>
    internal static string WhenText(DateTime changed, DateTime now) => changed.ToString(changed.Date == now.Date ? "t" : changed.Year == now.Year ? "d MMM" : "d MMM yyyy");

    void FolderItem_Open(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && (e.OriginalSource as DependencyObject) is { } from && ItemsControl.ContainerFromElement(FolderItems, from) is ListBoxItem { DataContext: PlaceEntry entry }) OpenEntry(entry);
    }

    void FolderItem_Key(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || FolderItems.SelectedItem is not PlaceEntry entry) return;
        e.Handled = true;
        OpenEntry(entry);
    }

    async void OpenEntry(PlaceEntry entry)
    {
        Note.Text = "";
        try { await OpenPath(entry.Path); }
        catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException or UnauthorizedAccessException) { Note.Text = PlainError.Text(error, UiText.Language); PaintPlace(); }
    }

    /// <summary>Off the window: a folder of a network that does not answer would freeze it.</summary>
    internal static Func<string, Task> OpenPath = path => OffWindow.Run(() => Launcher.Open(path));

    // ---- An application

    async Task LoadAppAsync(Hit hit)
    {
        var token = cancellation.Token;
        var look = await Task.Run(() => ReadApp(hit.Path), token);
        var icon = await FileIcons.GetAsync(hit.Path);
        if (token.IsCancellationRequested) return;
        AppIcon.Source = icon;
        AppIcon.Visibility = icon is null ? Visibility.Collapsed : Visibility.Visible;
        AppGlyph.Visibility = icon is null ? Visibility.Visible : Visibility.Collapsed;
        AppName.Text = hit.Title;
        AppVersion.Text = look.Version.Length > 0 ? UiText.Get(UiStrings.PreviewVersion, look.Version) : "";
        AppVersion.Visibility = look.Version.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        AppLocation.Text = look.Location;
        openPath = look.OnDisk ? look.Location : hit.Path;
        openIsThere = look.OnDisk;
        AppShowLocation.Visibility = look.OnDisk ? Visibility.Visible : Visibility.Collapsed;
        ShowSurface(PreviewSurface.Application);
    }

    internal static AppLook ReadApp(string path)
    {
        if (LauncherSelection.IsShellAppsFolderSpecialPath(path)) return new(PackageVersion(path), UiText.Get(UiStrings.PreviewWindowsApp), false);
        string target = path;
        try { if (ShortcutMetadata.Read(path).Target is { Length: > 0 } found) target = found; }
        catch (Exception error) when (error is IOException or COMException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { /* The shortcut itself is shown. */ }
        // A shortcut can lead to a page of Windows or to another shell place, which are not files.
        bool onDisk = File.Exists(target);
        if (!onDisk && File.Exists(path)) (target, onDisk) = (path, true);
        return new(onDisk && Path.GetExtension(target).Equals(".exe", StringComparison.OrdinalIgnoreCase) && !Starters.Contains(Path.GetFileNameWithoutExtension(target)) ? FileVersion(target) : "", target, onDisk);
    }

    static string FileVersion(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return ShortVersion(info.ProductVersion) is { Length: > 0 } product ? product : ShortVersion(info.FileVersion);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return ""; }
    }

    /// <summary>The number alone: «10.0.1 (build 5)» and «2.4+a1b2c3» also say how it was made.</summary>
    internal static string ShortVersion(string? version)
    {
        string text = (version ?? "").Trim().Replace(", ", ".").Replace(',', '.');
        int end = text.IndexOfAny([' ', '+', '(']);
        if (end >= 0) text = text[..end];
        return text.Length > 0 && char.IsAsciiDigit(text[0]) && text.Any(c => c is >= '1' and <= '9') ? text : "";
    }

    static string PackageVersion(string path)
    {
        // shell:AppsFolder\Family_id!App
        string id = path[(path.LastIndexOf('\\') + 1)..];
        int end = id.IndexOf('!');
        if (end <= 0) return "";
        try
        {
            return new Windows.Management.Deployment.PackageManager().FindPackagesForUser("", id[..end]).Select(p => p.Id.Version).Select(v => $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}").FirstOrDefault() ?? "";
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or SecurityException or FileNotFoundException) { return ""; }
    }

    void PlaceOpen_Click(object sender, RoutedEventArgs e)
    {
        if (OpenRequested is { } open) open();
        else Outside(OpenPath);
    }

    void AppShowLocation_Click(object sender, RoutedEventArgs e) => Outside(path => OffWindow.Run(() => Launcher.Reveal(path)));
}
