using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Scout.Core;
namespace Scout;

internal sealed class StorageView : UserControl
{
    readonly StackPanel rows = new() { Margin = new Thickness(4, 12, 8, 8) };
    readonly TextBlock summary = new() { FontSize = 22, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock note = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 16), FontSize = 12 };
    readonly Button refresh = new() { Content = "Actualizar medición", HorizontalAlignment = HorizontalAlignment.Left };
    CancellationTokenSource? scan;
    public StorageView()
    {
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(summary); panel.Children.Add(note); panel.Children.Add(refresh); panel.Children.Add(rows);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        refresh.Click += async (_, _) => await Refresh();
        Loaded += async (_, _) => await Refresh();
        Unloaded += (_, _) => scan?.Cancel();
    }
    async Task Refresh()
    {
        scan?.Cancel(); var current = scan = new CancellationTokenSource();
        refresh.IsEnabled = false; summary.Text = "Midiendo almacenamiento…";
        note.Text = "La búsqueda sigue disponible. Esta operación solo lee tamaños de archivos.";
        try
        {
            var result = await Task.Run(() => StorageUsage.Measure(AppContext.BaseDirectory, ScoutSettings.DataDirectory,
                StorageUsage.ModelCacheDirectory(), current.Token), current.Token);
            if (current.IsCancellationRequested) return;
            summary.Text = StorageUsage.FormatBytes(result.ExclusiveBytes) + " de Scout";
            note.Text = "Además: " + StorageUsage.FormatBytes(result.SharedBytes) + " en caché compartida del modelo. " +
                "Tamaños lógicos; no se suman accesos enlazados. .NET, WebView2 y Python compartidos con otras aplicaciones no están incluidos. " +
                (result.Incomplete ? "Medición parcial: hay archivos sin acceso." : "No se elimina ningún archivo.");
            rows.Children.Clear();
            foreach (var bucket in result.Buckets)
            {
                var block = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
                block.Children.Add(new TextBlock { Text = bucket.Name + " · " + StorageUsage.FormatBytes(bucket.Bytes), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                block.Children.Add(new TextBlock { Text = bucket.Location, TextWrapping = TextWrapping.Wrap, FontSize = 11, Opacity = .7, Margin = new Thickness(0, 4, 0, 0) });
                block.Children.Add(new TextBlock { Text = $"{bucket.Files:N0} archivos" + (bucket.Unreadable > 0 ? $" · {bucket.Unreadable} sin acceso" : ""), FontSize = 11, Opacity = .7 });
                if(bucket.Name.StartsWith("Índices") && result.IndexFiles is not null)
                foreach(var file in result.IndexFiles)
                {
                    block.Children.Add(new TextBlock{Text=file.Name+" · "+StorageUsage.FormatBytes(file.Bytes),Margin=new Thickness(12,10,0,0),FontSize=12,FontWeight=FontWeights.SemiBold});
                    block.Children.Add(new TextBlock{Text=file.Role,Margin=new Thickness(12,3,0,0),FontSize=11,Opacity=.7,TextWrapping=TextWrapping.Wrap});
                }
                rows.Children.Add(block);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { summary.Text = "No se pudo completar la medición"; note.Text = ex.Message; }
        finally { if (ReferenceEquals(scan, current)) refresh.IsEnabled = true; current.Dispose(); if (ReferenceEquals(scan, current)) scan = null; }
    }
}
