using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using Scout.Core;

namespace Scout;

internal enum StorageOptimizeMode { Duplicates, Clutter }

internal sealed class StorageOptimizeView : UserControl
{
    internal sealed class OptimizeRow : INotifyPropertyChanged
    {
        readonly Action onChanged;
        bool selected;
        public OptimizeRow(
            string title,
            string detail,
            long bytes,
            StorageCleanupCandidate? keeper,
            StorageCleanupCandidate? redundantCopy,
            StorageClutterItem? clutterItem,
            Action onChanged)
        {
            Title = title;
            Detail = detail;
            Bytes = bytes;
            Keeper = keeper;
            RedundantCopy = redundantCopy;
            ClutterItem = clutterItem;
            this.onChanged = onChanged;
        }

        public string Title { get; }
        public string Detail { get; }
        public string Size => Bytes > 0 ? StorageUsage.FormatBytes(Bytes) : "";
        public string Whole => RedundantCopy?.Path ?? ClutterItem?.Path ?? Title;
        public long Bytes { get; }
        public StorageCleanupCandidate? Keeper { get; }
        public StorageCleanupCandidate? RedundantCopy { get; }
        public StorageClutterItem? ClutterItem { get; }
        public bool Selected
        {
            get => selected;
            set
            {
                if (selected == value) return;
                selected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
                onChanged();
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    readonly StorageOptimizeMode mode;
    readonly IReadOnlyList<string> roots;
    readonly StorageCleanupPolicy policy;
    readonly Action? onStorageChanged;
    readonly List<OptimizeRow> rows = [];
    readonly CancellationTokenSource lifetime = new();
    readonly ListBox list = new()
    {
        MaxHeight = 360,
        Margin = new Thickness(-6, 0, -6, 0),
        BorderThickness = new Thickness(0),
        Background = Brushes.Transparent,
        HorizontalContentAlignment = HorizontalAlignment.Stretch
    };
    readonly TextBlock status = new() { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 16, 0, 8) };
    readonly Button selectAll = new(), rescanBtn = new(), backBtn = new();
    readonly Button unifyBtn = new() { Margin = new Thickness(0, 0, 8, 8) }, recycleBtn = new() { Margin = new Thickness(0, 0, 8, 8) };
    bool working, loaded;

    internal event Action? Back;

    internal StorageOptimizeView(
        StorageOptimizeMode mode,
        IReadOnlyList<string> roots,
        StorageCleanupPolicy policy,
        Action? onStorageChanged = null)
    {
        this.mode = mode;
        this.roots = roots;
        this.policy = policy;
        this.onStorageChanged = onStorageChanged;

        SetResourceReference(ForegroundProperty, "Ink");
        SetResourceReference(FontFamilyProperty, "UiFont");

        bool repeated = mode == StorageOptimizeMode.Duplicates;
        status.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        foreach (var quiet in new[] { selectAll, rescanBtn, backBtn }) quiet.SetResourceReference(StyleProperty, "QuietButton");
        backBtn.HorizontalAlignment = HorizontalAlignment.Left; backBtn.Margin = new Thickness(-PageCard.QuietPadding, 0, 0, 8); backBtn.Content = UiText.Get(UiStrings.CleanupBack);
        selectAll.Content = UiText.Get(UiStrings.ClutterSelectAll); rescanBtn.Content = UiText.Get(UiStrings.ClutterAgain);
        selectAll.Margin = new Thickness(0, 2, 4, 2);
        var bin = new Button { Content = UiText.Get(UiStrings.CleanupBin) }; bin.SetResourceReference(StyleProperty, "QuietButton");
        bin.Click += (_, _) =>
        {
            try { StorageRecycle.OpenBin(); }
            catch (Exception) { status.Text = UiText.Get(UiStrings.CleanupOpenFailed); }
        };
        var choices = new WrapPanel { Margin = new Thickness(0, 16, 0, 0), Children = { recycleBtn } };
        if (repeated) choices.Children.Add(unifyBtn);
        // The page that opens it already has its margins and its scroll bar.
        Content = new StackPanel
        {
            Margin = new Thickness(PageCard.TextLine, 0, 0, 0),
            Children =
            {
                backBtn,
                new TextBlock { Text = UiText.Get(repeated ? UiStrings.RepeatedTitle : UiStrings.ClutterTitle), FontSize = 20, FontWeight = FontWeights.SemiBold },
                new TextBlock { Text = UiText.Get(repeated ? UiStrings.RepeatedIntro : UiStrings.ClutterIntro), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) }.UseTheme(TextBlock.ForegroundProperty, "Muted"),
                status, list, choices, new WrapPanel { Margin = new Thickness(-PageCard.QuietPadding, 0, 0, 0), Children = { selectAll, rescanBtn, bin } }
            }
        };

        var check = new FrameworkElementFactory(typeof(CheckBox));
        check.SetResourceReference(StyleProperty, "PickBox");
        check.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding(nameof(OptimizeRow.Selected)) { Mode = BindingMode.TwoWay });
        check.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 6, 0, 6));
        check.SetValue(HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch);
        check.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty, new Binding(nameof(OptimizeRow.Title)));
        check.SetBinding(ToolTipProperty, new Binding(nameof(OptimizeRow.Whole)));
        static FrameworkElementFactory Line(string property, double size, string brush)
        {
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new Binding(property));
            text.SetValue(TextBlock.FontSizeProperty, size);
            text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            text.SetResourceReference(TextBlock.ForegroundProperty, brush);
            return text;
        }
        var entry = new FrameworkElementFactory(typeof(DockPanel));
        var amount = Line(nameof(OptimizeRow.Size), 12.5, "Muted");
        amount.SetValue(DockPanel.DockProperty, Dock.Right);
        amount.SetValue(FrameworkElement.MarginProperty, new Thickness(12, 0, 0, 0));
        amount.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        entry.AppendChild(amount);
        var lines = new FrameworkElementFactory(typeof(StackPanel));
        lines.AppendChild(Line(nameof(OptimizeRow.Title), 14, "Ink"));
        lines.AppendChild(Line(nameof(OptimizeRow.Detail), 12.5, "Muted"));
        entry.AppendChild(lines);
        check.AppendChild(entry);

        list.ItemTemplate = new DataTemplate { VisualTree = check };
        list.ItemsSource = rows;
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);

        selectAll.Click += (_, _) => ToggleSelectAll();
        unifyBtn.Click += async (_, _) => await UnifySelectedAsync();
        recycleBtn.SetResourceReference(StyleProperty, "DestroyButton"); recycleBtn.Click += async (_, _) => await RecycleSelectedAsync();
        rescanBtn.Click += async (_, _) => await ScanAsync();
        backBtn.Click += (_, _) => Back?.Invoke();

        UpdateSelection();
        Loaded += async (_, _) => { if (!loaded) { loaded = true; await ScanAsync(); } };
        Unloaded += (_, _) => lifetime.Cancel();
    }

    async Task ScanAsync()
    {
        if (working || lifetime.IsCancellationRequested) return;
        working = true;
        rows.Clear();
        list.Items.Refresh();
        UpdateSelection();
        status.Text = UiText.Get(mode == StorageOptimizeMode.Duplicates ? UiStrings.RepeatedReading : UiStrings.ClutterReading);

        try
        {
            if (mode == StorageOptimizeMode.Duplicates)
            {
                var report = await Task.Run(() => StorageDuplicateAnalyzer.Scan(roots, policy, token: lifetime.Token), lifetime.Token);
                if (lifetime.IsCancellationRequested) return;

                foreach (var group in report.Groups.Take(100))
                {
                    foreach (var copy in group.RedundantCopies)
                    {
                        string title = Path.GetFileName(copy.Path);
                        string detail = UiText.Get(UiStrings.RepeatedKeeps, Folder(group.Keeper.Path));
                        rows.Add(new OptimizeRow(title, detail, group.FileBytes, group.Keeper, copy, null, UpdateSelection));
                    }
                }

                list.Items.Refresh();
                ShowFound(UiStrings.RepeatedNothing, report.Limited);
            }
            else
            {
                var report = await Task.Run(() => StorageClutterAnalyzer.Scan(roots, DateTime.UtcNow, token: lifetime.Token), lifetime.Token);
                if (lifetime.IsCancellationRequested) return;

                foreach (var item in report.Items.Take(200))
                {
                    string title = Path.GetFileName(item.Path);
                    string detail = UiText.Get(ClutterLabel(item.Kind)) + " · " + Folder(item.Path) + " · " + item.LastWriteUtc.ToLocalTime().ToString("d");
                    rows.Add(new OptimizeRow(title, detail, item.Bytes, null, null, item, UpdateSelection));
                }

                list.Items.Refresh();
                ShowFound(UiStrings.CleanupNothing, report.Limited);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            status.Text = UiText.Get(UiStrings.ClutterFailed);
        }
        finally
        {
            working = false;
            UpdateSelection();
        }
    }

    static string Folder(string path) => PageRow.ShortPath.Of(Path.GetDirectoryName(path) ?? path);

    void ShowFound(UiString nothing, bool more) =>
        status.Text = (rows.Count == 0 ? UiText.Get(nothing) : rows.Count == 1 ? UiText.Get(UiStrings.ClutterFoundOne, StorageUsage.FormatBytes(rows[0].Bytes)) : UiText.Get(UiStrings.ClutterFound, rows.Count, StorageUsage.FormatBytes(rows.Sum(row => row.Bytes))))
            + (more ? " " + UiText.Get(UiStrings.ClutterPartial) : "");

    void ToggleSelectAll()
    {
        if (working || rows.Count == 0) return;
        bool target = rows.Any(r => !r.Selected);
        int limit = Math.Min(rows.Count, 100);
        for (int i = 0; i < rows.Count; i++)
        {
            rows[i].Selected = target && i < limit;
        }
    }

    void UpdateSelection()
    {
        var selected = rows.Where(r => r.Selected).ToArray();
        long bytes = selected.Sum(r => r.Bytes);
        selectAll.IsEnabled = !working && rows.Count > 0;
        rescanBtn.IsEnabled = !working;
        backBtn.IsEnabled = !working;
        list.IsEnabled = !working;

        unifyBtn.Content = UiText.Get(UiStrings.RepeatedUnifyMany, StorageUsage.FormatBytes(bytes));
        unifyBtn.IsEnabled = !working && mode == StorageOptimizeMode.Duplicates && selected.Length is > 0 and <= 100;

        recycleBtn.Content = ButtonContent.WithTrash(UiText.Get(UiStrings.ClutterSend, selected.Length));
        recycleBtn.IsEnabled = !working && selected.Length is > 0 and <= 100;
    }

    async Task UnifySelectedAsync()
    {
        if (working || lifetime.IsCancellationRequested || mode != StorageOptimizeMode.Duplicates) return;
        var selected = rows.Where(r => r.Selected && r.Keeper is not null && r.RedundantCopy is not null).ToArray();
        if (selected.Length is 0 or > 100) return;

        long totalBytes = selected.Sum(r => r.Bytes);
        if (!ConfirmDialog.Ask(
            Window.GetWindow(this),
            new Question(UiText.Get(UiStrings.AskUnify, selected.Length), UiText.Get(UiStrings.AskUnifyAfter, StorageUsage.FormatBytes(totalBytes)), UiText.Get(UiStrings.AskUnifyAction))))
        {
            return;
        }

        working = true;
        UpdateSelection();
        status.Text = UiText.Get(UiStrings.RepeatedUnifying);

        int unified = 0, already = 0, failed = 0;
        long reclaimed = 0;
        var removed = new HashSet<OptimizeRow>();

        try
        {
            await Task.Run(() =>
            {
                foreach (var row in selected)
                {
                    if (lifetime.IsCancellationRequested) break;
                    var result = StorageDuplicateAnalyzer.UnifyWithHardLink(row.Keeper!, row.RedundantCopy!, policy);
                    if (result.Outcome == StorageUnifyOutcome.Unified)
                    {
                        unified++;
                        reclaimed += result.ReclaimedBytes;
                        removed.Add(row);
                    }
                    else if (result.Outcome == StorageUnifyOutcome.AlreadyUnified)
                    {
                        already++;
                        removed.Add(row);
                    }
                    else
                    {
                        failed++;
                    }
                }
            }, lifetime.Token);
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (removed.Count > 0)
            {
                rows.RemoveAll(r => removed.Contains(r));
                list.Items.Refresh();
                if (unified > 0) onStorageChanged?.Invoke();
            }

            status.Text = UiText.Get(UiStrings.RepeatedUnified, unified + already, StorageUsage.FormatBytes(reclaimed)) + (failed > 0 ? " " + UiText.Get(UiStrings.RepeatedSkipped, failed) : "");
            working = false;
            UpdateSelection();
        }
    }

    async Task RecycleSelectedAsync()
    {
        if (working || lifetime.IsCancellationRequested) return;
        var selected = rows.Where(r => r.Selected).ToArray();
        if (selected.Length is 0 or > 100) return;

        long totalBytes = selected.Sum(r => r.Bytes);
        if (!ConfirmDialog.Ask(
            Window.GetWindow(this),
            new Question(selected.Length == 1 ? UiText.Get(UiStrings.AskRecycleOne) : UiText.Get(UiStrings.AskRecycle, selected.Length), UiText.Get(UiStrings.AskRecycleAfter, StorageUsage.FormatBytes(totalBytes)), UiText.Get(UiStrings.AskRecycleAction))))
        {
            return;
        }

        working = true;
        UpdateSelection();
        status.Text = UiText.Get(UiStrings.CleanupWorking);

        var owner = Window.GetWindow(this);
        IntPtr handle = owner is null ? IntPtr.Zero : new WindowInteropHelper(owner).Handle;
        int moved = 0, skipped = 0;
        long reclaimed = 0;
        var removed = new HashSet<OptimizeRow>();

        try
        {
            await RunSta(() =>
            {
                foreach (var row in selected)
                {
                    if (lifetime.IsCancellationRequested) break;

                    if (row.RedundantCopy is not null)
                    {
                        if (StorageRecycle.Move(row.RedundantCopy, policy, handle))
                        {
                            moved++;
                            reclaimed += row.Bytes;
                            removed.Add(row);
                        }
                        else skipped++;
                    }
                    else if (row.ClutterItem is { IsDirectory: true } dirItem)
                    {
                        bool ok = dirItem.Kind == StorageClutterKind.EmptyDirectory
                            ? TryDeleteEmptyDirectory(dirItem.Path)
                            : TryRecycleDirectory(dirItem.Path, handle);
                        if (ok)
                        {
                            moved++;
                            reclaimed += row.Bytes;
                            removed.Add(row);
                        }
                        else skipped++;
                    }
                    else if (row.ClutterItem is { IsDirectory: false } fileItem)
                    {
                        var review = policy.Review([fileItem.Path], lifetime.Token);
                        if (review.Files.Count == 1 && StorageRecycle.Move(review.Files[0], policy, handle))
                        {
                            moved++;
                            reclaimed += row.Bytes;
                            removed.Add(row);
                        }
                        else skipped++;
                    }
                }
            });
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (removed.Count > 0)
            {
                rows.RemoveAll(r => removed.Contains(r));
                list.Items.Refresh();
                if (moved > 0) onStorageChanged?.Invoke();
            }

            status.Text = UiText.Get(UiStrings.ClutterSent, moved, StorageUsage.FormatBytes(reclaimed)) + (skipped > 0 ? " " + UiText.Get(UiStrings.RepeatedSkipped, skipped) : "");
            working = false;
            UpdateSelection();
        }
    }

    static bool TryRecycleDirectory(string path, IntPtr owner)
    {
        try
        {
            if (!Directory.Exists(path)) return false;
            var attrs = File.GetAttributes(path);
            if ((attrs & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0 || StorageClutterAnalyzer.IsCloudOnlyPlaceholder(attrs))
                return false;
            var op = new ShFileOpStruct
            {
                hwnd = owner,
                wFunc = 0x0003, // FO_DELETE
                pFrom = path + "\0\0",
                // A folder that does not fit in the Recycle Bin would be erased for good: with FOF_WANTNUKEWARNING Windows asks first.
                fFlags = 0x0040 | 0x0010 | 0x4000 | 0x0004 // FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_WANTNUKEWARNING | FOF_SILENT
            };
            return SHFileOperationW(ref op) == 0 && !op.fAnyOperationsAborted && !Directory.Exists(path);
        }
        catch
        {
            return false;
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    struct ShFileOpStruct
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int SHFileOperationW(ref ShFileOpStruct fileOp);

    static bool TryDeleteEmptyDirectory(string path)
    {
        try
        {
            if (!Directory.Exists(path)) return false;
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
            if (Directory.EnumerateFileSystemEntries(path).Any()) return false;
            Directory.Delete(path, recursive: false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    static Task RunSta(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); done.SetResult(); }
            catch (Exception error) { done.SetException(error); }
        })
        {
            IsBackground = true
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    static UiString ClutterLabel(StorageClutterKind kind) => kind switch
    {
        StorageClutterKind.StaleTemporary => UiStrings.ClutterKindTemporary,
        StorageClutterKind.StaleLogOrDump => UiStrings.ClutterKindLog,
        StorageClutterKind.StaleArchiveOrInstaller => UiStrings.ClutterKindInstaller,
        StorageClutterKind.StaleBuildCache => UiStrings.ClutterKindBuild,
        StorageClutterKind.ExtractedArchive => UiStrings.ClutterKindExtracted,
        StorageClutterKind.EmptyDirectory => UiStrings.ClutterKindEmpty,
        _ => UiStrings.ClutterKindOther
    };
}
