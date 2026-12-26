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
        MaxHeight = 340,
        BorderThickness = new Thickness(0),
        Background = Brushes.Transparent,
        HorizontalContentAlignment = HorizontalAlignment.Stretch
    };
    readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 12) };
    readonly Button selectAll = new() { Margin = new Thickness(0, 0, 8, 0) };
    readonly Button unifyBtn = new() { Margin = new Thickness(0, 0, 8, 0) };
    readonly Button recycleBtn = new() { Margin = new Thickness(0, 0, 8, 0) };
    readonly Button rescanBtn = new() { Margin = new Thickness(0, 0, 8, 0) };
    readonly Button backBtn = new();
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

        var panel = new StackPanel { Margin = new Thickness(20) };
        string heading = mode == StorageOptimizeMode.Duplicates
            ? "Duplicados verificados (SHA-256)"
            : "Espacio recuperable";
        string explanation = mode == StorageOptimizeMode.Duplicates
            ? "Scout verifica cada duplicado byte por byte antes de mostrarlo. Puedes unificar copias con enlaces NTFS (mantiene ambas rutas ocupando espacio una sola vez) o enviar las copias extra a la Papelera."
            : "Detecta temporales antiguos, logs/volcados, instaladores viejos, cachés de compilación y carpetas vacías fuera de rutas protegidas. Nada se borra sin tu confirmación.";

        panel.Children.Add(new TextBlock { Text = heading, FontSize = 20, FontWeight = FontWeights.SemiBold });
        var desc = new TextBlock { Text = explanation, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), FontSize = 12 };
        desc.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        panel.Children.Add(desc);
        panel.Children.Add(status);
        panel.Children.Add(list);

        var buttons = new WrapPanel { Margin = new Thickness(0, 16, 0, 0) };
        selectAll.Content = "Seleccionar todo";
        rescanBtn.Content = "Volver a escanear";
        backBtn.Content = UiText.Get(UiStrings.CleanupBack);
        buttons.Children.Add(selectAll);
        if (mode == StorageOptimizeMode.Duplicates)
        {
            buttons.Children.Add(unifyBtn);
        }
        buttons.Children.Add(recycleBtn);
        buttons.Children.Add(rescanBtn);
        buttons.Children.Add(backBtn);
        panel.Children.Add(buttons);

        var bin = new Button { Content = UiText.Get(UiStrings.CleanupOpenBin), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) };
        bin.Click += (_, _) =>
        {
            try { StorageRecycle.OpenBin(); }
            catch (Exception) { status.Text = UiText.Get(UiStrings.CleanupOpenFailed); }
        };
        panel.Children.Add(bin);

        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        var check = new FrameworkElementFactory(typeof(CheckBox));
        check.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding(nameof(OptimizeRow.Selected)) { Mode = BindingMode.TwoWay });
        check.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 6, 0, 6));
        var entry = new FrameworkElementFactory(typeof(StackPanel));
        var titleBlock = new FrameworkElementFactory(typeof(TextBlock));
        titleBlock.SetBinding(TextBlock.TextProperty, new Binding(nameof(OptimizeRow.Title)));
        titleBlock.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        titleBlock.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        entry.AppendChild(titleBlock);
        var detailBlock = new FrameworkElementFactory(typeof(TextBlock));
        detailBlock.SetBinding(TextBlock.TextProperty, new Binding(nameof(OptimizeRow.Detail)));
        detailBlock.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        detailBlock.SetValue(TextBlock.FontSizeProperty, 11d);
        detailBlock.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        entry.AppendChild(detailBlock);
        check.AppendChild(entry);

        list.ItemTemplate = new DataTemplate { VisualTree = check };
        list.ItemsSource = rows;
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);

        selectAll.Click += (_, _) => ToggleSelectAll();
        unifyBtn.Click += async (_, _) => await UnifySelectedAsync();
        recycleBtn.Click += async (_, _) => await RecycleSelectedAsync();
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
        status.Text = mode == StorageOptimizeMode.Duplicates
            ? "Buscando duplicados exactos en tus carpetas…"
            : "Buscando espacio recuperable en tus carpetas…";

        try
        {
            if (mode == StorageOptimizeMode.Duplicates)
            {
                var report = await Task.Run(() => StorageDuplicateAnalyzer.Scan(roots, policy, token: lifetime.Token), lifetime.Token);
                if (lifetime.IsCancellationRequested) return;

                foreach (var group in report.Groups.Take(100))
                {
                    string shortHash = group.ContentHash.Length >= 8 ? group.ContentHash[..8] : group.ContentHash;
                    foreach (var copy in group.RedundantCopies)
                    {
                        string title = $"{Path.GetFileName(copy.Path)} · {StorageUsage.FormatBytes(group.FileBytes)} (SHA-256 {shortHash})";
                        string detail = $"Copia: {copy.Path}\nSe conserva: {group.Keeper.Path}";
                        rows.Add(new OptimizeRow(title, detail, group.FileBytes, group.Keeper, copy, null, UpdateSelection));
                    }
                }

                list.Items.Refresh();
                status.Text = report.Groups.Count == 0
                    ? $"Sin duplicados elegibles ({report.FilesScanned:N0} archivos revisados en {report.ElapsedMs:F0} ms; {report.HardLinksSkipped} enlaces NTFS ya unificados)."
                    : $"{report.Groups.Count:N0} grupos · {report.TotalRedundantFiles:N0} copias redundantes · {StorageUsage.FormatBytes(report.TotalReclaimableBytes)} recuperables ({report.ElapsedMs:F0} ms)"
                      + (report.Limited ? " · límite alcanzado" : "");
            }
            else
            {
                var report = await Task.Run(() => StorageClutterAnalyzer.Scan(roots, DateTime.UtcNow, token: lifetime.Token), lifetime.Token);
                if (lifetime.IsCancellationRequested) return;

                foreach (var item in report.Items.Take(200))
                {
                    string kindLabel = ClutterLabel(item.Kind);
                    string sizeText = item.Kind == StorageClutterKind.EmptyDirectory ? "carpeta vacía" : StorageUsage.FormatBytes(item.Bytes);
                    string title = $"[{kindLabel}] {Path.GetFileName(item.Path)} · {sizeText}";
                    string detail = $"{item.Path}\nÚltima modificación: {item.LastWriteUtc.ToLocalTime():g}";
                    rows.Add(new OptimizeRow(title, detail, item.Bytes, null, null, item, UpdateSelection));
                }

                list.Items.Refresh();
                string breakdown = string.Join(" · ", report.Items
                    .GroupBy(i => i.Kind)
                    .OrderByDescending(g => g.Sum(x => x.Bytes))
                    .Select(g => $"{ClutterLabel(g.Key)}: {g.Count()} ({StorageUsage.FormatBytes(g.Sum(x => x.Bytes))})"));
                status.Text = report.Items.Count == 0
                    ? $"No se encontró espacio recuperable seguro ({report.DirectoriesScanned:N0} carpetas revisadas en {report.ElapsedMs:F0} ms)."
                    : $"{report.Items.Count:N0} elementos · {StorageUsage.FormatBytes(report.TotalReclaimableBytes)} recuperables ({report.ElapsedMs:F0} ms)"
                      + (breakdown.Length > 0 ? $"\n{breakdown}" : "")
                      + (report.Limited ? " · límite alcanzado" : "");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            status.Text = "No se pudo completar el análisis.";
        }
        finally
        {
            working = false;
            UpdateSelection();
        }
    }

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
        string amount = selected.Length > 0 ? $" ({selected.Length} · {StorageUsage.FormatBytes(bytes)})" : "";

        selectAll.IsEnabled = !working && rows.Count > 0;
        rescanBtn.IsEnabled = !working;
        backBtn.IsEnabled = !working;
        list.IsEnabled = !working;

        unifyBtn.Content = "Unificar con enlaces NTFS" + amount;
        unifyBtn.IsEnabled = !working && mode == StorageOptimizeMode.Duplicates && selected.Length is > 0 and <= 100;

        recycleBtn.Content = (mode == StorageOptimizeMode.Duplicates ? "Enviar copias a Papelera" : "Enviar a Papelera") + amount;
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
        status.Text = "Unificando duplicados con enlaces NTFS…";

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

            status.Text = $"Unificados: {unified} ({StorageUsage.FormatBytes(reclaimed)} liberados)"
                + (already > 0 ? $" · ya enlazados: {already}" : "")
                + (failed > 0 ? $" · omitidos/error: {failed}" : "");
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

            status.Text = $"Enviados a Papelera / limpiados: {moved} ({StorageUsage.FormatBytes(reclaimed)})"
                + (skipped > 0 ? $" · omitidos: {skipped}" : "");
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
                fFlags = 0x0040 | 0x0010 | 0x0400 | 0x0004 // FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT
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

    static string ClutterLabel(StorageClutterKind kind) => kind switch
    {
        StorageClutterKind.StaleTemporary => "Temporal",
        StorageClutterKind.StaleLogOrDump => "Log/Volcado",
        StorageClutterKind.StaleArchiveOrInstaller => "Instalador/Archivo",
        StorageClutterKind.StaleBuildCache => "Caché compilación",
        StorageClutterKind.ExtractedArchive => "ZIP ya extraído",
        StorageClutterKind.EmptyDirectory => "Carpeta vacía",
        _ => "Recuperable"
    };
}
