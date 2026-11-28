using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Scout.Core;
namespace Scout;

/// <summary>Downloadable models: what each is for, its size, download/cancel/remove, and
/// which one transcription uses. Downloads start only from a click here, carry no user
/// data, and keep going if the page closes; a partial download resumes later.</summary>
public partial class MainWindow
{
    readonly Dictionary<string, (CancellationTokenSource Cancel, long Done)> modelDownloads = new();
    static readonly Lazy<HttpClient> modelClient = new(() =>
    {
        var client = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.None }) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Scout");
        return client;
    });
    static string Size(long bytes) => (bytes / 1048576d).ToString("N0", CultureInfo.CurrentCulture) + " MB";

    /// <summary>Downloads a model with progress in <see cref="modelDownloads"/>; the same download
    /// serves the Models page and the status page's one-click button. Returns the failure, or
    /// null when it finished or was cancelled. A finished model is picked up at once.</summary>
    async Task<string?> DownloadModelAsync(CatalogModel model, Action refresh)
    {
        if (modelDownloads.ContainsKey(model.Id)) return null;
        var store = new ModelStore(ScoutSettings.ModelsDirectory);
        var cancel = new CancellationTokenSource();
        modelDownloads[model.Id] = (cancel, store.PartialBytes(model)); refresh();
        var progress = new Progress<(long Done, long Total)>(p => { if (modelDownloads.ContainsKey(model.Id)) { modelDownloads[model.Id] = (cancel, p.Done); refresh(); } });
        try { await Task.Run(() => store.DownloadAsync(model, modelClient.Value, progress, cancel.Token)); ConfigureMediaExtraction(); return null; }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return null; }
        catch (Exception error) when (error is HttpRequestException or System.IO.IOException or System.IO.InvalidDataException or UnauthorizedAccessException) { return error.Message; }
        finally { modelDownloads.Remove(model.Id); cancel.Dispose(); refresh(); }
    }

    void ShowModelsSettings()
    {
        var store = new ModelStore(ScoutSettings.ModelsDirectory);
        bool gpu = semanticWorker?.ActiveDeviceId?.StartsWith("Vulkan", StringComparison.Ordinal) == true;
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = UiText.Get(UiStrings.ModelsTitle), FontSize = 19, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = UiText.Get(UiStrings.ModelsIntro), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 14) });
        panel.Children.Add(new TextBlock { Text = UiText.Get(UiStrings.ModelsSpeech), FontSize = 15, Margin = new Thickness(0, 4, 0, 6) });
        var inUse = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var automatic = new Button { Content = UiText.Get(UiStrings.ModelsAutomatic), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 2), MinWidth = 120, ToolTip = UiText.Get(UiStrings.ModelsAutomaticHint) };
        panel.Children.Add(inUse); panel.Children.Add(automatic);
        var refreshers = new List<Action>();
        void Refresh() { foreach (var refresh in refreshers) refresh(); }
        bool Available(CatalogModel model) => model.Bundled || store.Installed(model);
        void Choose(string id) { settings.SpeechModel = id; settings.Save(); ConfigureMediaExtraction(); Refresh(); }
        automatic.Click += (_, _) => Choose(ModelCatalog.Automatic);
        refreshers.Add(() =>
        {
            var active = ModelCatalog.Choose(ModelCatalog.Speech, settings.SpeechModel, gpu, Available);
            inUse.Text = UiText.Get(UiStrings.ModelsInUse, (active?.Name ?? "—") + (settings.SpeechModel == ModelCatalog.Automatic ? " · " + UiText.Get(UiStrings.ModelsAutomatic) : ""));
            automatic.IsEnabled = settings.SpeechModel != ModelCatalog.Automatic;
        });
        var recommended = ModelCatalog.Recommended(ModelCatalog.Speech, gpu, Available);
        foreach (var model in ModelCatalog.All.Where(m => m.Kind == ModelCatalog.Speech))
        {
            var card = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12), Margin = new Thickness(0, 10, 0, 0) };
            card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            var body = new StackPanel(); card.Child = body;
            body.Children.Add(new TextBlock { Text = model.Name + " · " + Size(model.Bytes) + (model == recommended ? " · " + UiText.Get(UiStrings.ModelsRecommended) : ""), FontSize = 14 });
            var detail = new TextBlock { Text = UiText.Get(model.Hardware switch { ModelHardware.Gpu => UiStrings.ModelsHardwareGpu, ModelHardware.Cpu => UiStrings.ModelsHardwareCpu, _ => UiStrings.ModelsHardwareAny }), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 6) };
            detail.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); body.Children.Add(detail);
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) }; body.Children.Add(status);
            var buttons = new WrapPanel(); body.Children.Add(buttons);
            var download = new Button { MinWidth = 140, Margin = new Thickness(0, 0, 6, 0) }; download.SetResourceReference(StyleProperty, "PrimaryButton");
            var use = new Button { Content = UiText.Get(UiStrings.ModelsUse), MinWidth = 90, Margin = new Thickness(0, 0, 6, 0) };
            var remove = new Button { Content = UiText.Get(UiStrings.ModelsRemove), MinWidth = 90 };
            buttons.Children.Add(download); buttons.Children.Add(use); buttons.Children.Add(remove);
            string? failure = null;
            refreshers.Add(() =>
            {
                bool running = modelDownloads.TryGetValue(model.Id, out var job), installed = Available(model);
                long partial = model.Bundled ? 0 : store.PartialBytes(model);
                status.Text = failure is not null ? UiText.Get(UiStrings.ModelsFailed, failure)
                    : running ? UiText.Get(UiStrings.ModelsDownloading, Size(job.Done), Size(model.Bytes))
                    : model.Bundled ? UiText.Get(UiStrings.ModelsBundled)
                    : installed ? UiText.Get(UiStrings.ModelsInstalled)
                    : partial > 0 ? UiText.Get(UiStrings.ModelsPartial, Size(partial), Size(model.Bytes))
                    : UiText.Get(UiStrings.ModelsNotInstalled);
                download.Visibility = model.Bundled || installed ? Visibility.Collapsed : Visibility.Visible;
                download.Content = UiText.Get(running ? UiStrings.ModelsCancel : partial > 0 ? UiStrings.ModelsResume : UiStrings.ModelsDownload);
                use.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
                use.IsEnabled = settings.SpeechModel != model.Id;
                remove.Visibility = !model.Bundled && (installed || partial > 0) && !running ? Visibility.Visible : Visibility.Collapsed;
            });
            download.Click += async (_, _) =>
            {
                if (modelDownloads.TryGetValue(model.Id, out var running)) { running.Cancel.Cancel(); return; }
                failure = null;
                failure = await DownloadModelAsync(model, Refresh);
            };
            use.Click += (_, _) => Choose(model.Id);
            remove.Click += (_, _) =>
            {
                // A model in use by a running transcription is read-locked; it stays until then.
                try { store.Remove(model); failure = null; }
                catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException) { failure = error.Message; }
                if (settings.SpeechModel == model.Id && !Available(model)) settings.SpeechModel = ModelCatalog.Automatic;
                settings.Save(); ConfigureMediaExtraction(); Refresh();
            };
            panel.Children.Add(card);
        }
        var done = new Button { Content = UiText.Get(UiStrings.BackScout), HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 110, Margin = new Thickness(0, 20, 0, 0) };
        done.Click += (_, _) => BackInternalPage(); panel.Children.Add(done);
        Refresh();
        ShowInternalPage(UiText.Get(UiStrings.ModelsTitle), new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
    }
}
