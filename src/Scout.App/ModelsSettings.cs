using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Scout.Core;
namespace Scout;

/// <summary>Downloadable models: what each is for, its size, download/cancel/remove, and
/// which ones semantic search and transcription use. Downloads start only from a click
/// here, carry no user data, and keep going if the page closes; a partial download resumes later.</summary>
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
    /// null when it finished or was cancelled. A finished speech model is picked up at once;
    /// embedding models require an explicit click on "Usar" to keep existing vectors untouched.</summary>
    async Task<string?> DownloadModelAsync(CatalogModel model, Action refresh)
    {
        if (modelDownloads.ContainsKey(model.Id)) return null;
        var store = new ModelStore(ScoutSettings.ModelsDirectory);
        var cancel = new CancellationTokenSource();
        modelDownloads[model.Id] = (cancel, store.PartialBytes(model)); refresh();
        var progress = new Progress<(long Done, long Total)>(p => { if (modelDownloads.ContainsKey(model.Id)) { modelDownloads[model.Id] = (cancel, p.Done); refresh(); } });
        try
        {
            await Task.Run(() => store.DownloadAsync(model, modelClient.Value, progress, cancel.Token));
            if (model.Kind == ModelCatalog.Speech) ConfigureMediaExtraction();
            return null;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return null; }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException) { return error.Message; }
        finally { modelDownloads.Remove(model.Id); cancel.Dispose(); refresh(); }
    }

    static string ShortProfileSummary(string? verifiedProfile, string configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(verifiedProfile))
        {
            string summary = verifiedProfile.Length > 84 ? verifiedProfile[..84] + "…" : verifiedProfile;
            return $"{SemanticModelContract.Dimension}D · {summary}";
        }
        if (string.IsNullOrWhiteSpace(configuredPath))
            return UiText.Get(UiStrings.ModelsSemanticProfilePending);
        return $"{SemanticModelContract.Dimension}D · {Path.GetFileName(configuredPath)}";
    }

    void ShowModelsSettings()
    {
        var store = new ModelStore(ScoutSettings.ModelsDirectory);
        bool gpu = HasSpeechGpuCapability(CurrentEngineOptions);
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = UiText.Get(UiStrings.ModelsTitle), FontSize = 19, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = UiText.Get(UiStrings.ModelsIntro), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 16) }.UseTheme(TextBlock.ForegroundProperty, "Muted"));

        var refreshers = new List<Action>();
        var modelInventory = new Dictionary<string, (bool Installed, long PartialBytes)>(StringComparer.OrdinalIgnoreCase);
        (string Path, bool Exists, GgufModelInfo? Info, string? Error)? asyncLocalGgufState = null;
        int inventoryGeneration = 0;

        void Refresh() { foreach (var refresh in refreshers) refresh(); }
        bool Available(CatalogModel model) => model.Bundled || (modelInventory.TryGetValue(model.Id, out var snap) && snap.Installed);
        long CachedPartialBytes(CatalogModel model) => model.Bundled ? 0 : (modelInventory.TryGetValue(model.Id, out var snap) ? snap.PartialBytes : 0);

        void ScheduleInventoryRefresh()
        {
            int gen = Interlocked.Increment(ref inventoryGeneration);
            string configuredPath = settings.SemanticNativeModelPath.Trim();
            _ = Task.Run(() =>
            {
                var snapshots = new Dictionary<string, (bool Installed, long PartialBytes)>(StringComparer.OrdinalIgnoreCase);
                foreach (var model in ModelCatalog.All)
                {
                    snapshots[model.Id] = (model.Bundled || store.Installed(model), model.Bundled ? 0 : store.PartialBytes(model));
                }
                (string Path, bool Exists, GgufModelInfo? Info, string? Error)? ggufState = null;
                if (!string.IsNullOrWhiteSpace(configuredPath))
                {
                    CatalogModel? catalog = ModelCatalog.FindByStorePath(ModelCatalog.Embedding, configuredPath, store);
                    if (catalog is null)
                    {
                        bool exists = File.Exists(configuredPath);
                        if (!exists)
                        {
                            ggufState = (configuredPath, false, null, null);
                        }
                        else
                        {
                            try
                            {
                                var info = GgufInspector.Inspect(configuredPath);
                                ggufState = (configuredPath, true, info, null);
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                            {
                                ggufState = (configuredPath, true, null, ex.Message);
                            }
                        }
                    }
                }
                return (snapshots, ggufState);
            }).ContinueWith(t =>
            {
                if (exiting || t.IsFaulted || gen != Volatile.Read(ref inventoryGeneration)) return;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (exiting || gen != Volatile.Read(ref inventoryGeneration)) return;
                    modelInventory.Clear();
                    foreach (var kv in t.Result.snapshots) modelInventory[kv.Key] = kv.Value;
                    asyncLocalGgufState = t.Result.ggufState;
                    Refresh();
                }));
            }, TaskScheduler.Default);
        }

        // --- Section 1: Semantic / Embedding GGUF Models ---
        panel.Children.Add(new TextBlock { Text = UiText.Get(UiStrings.ModelsSemantic), FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 0, 6) });
        panel.Children.Add(new TextBlock { Text = UiText.Get(UiStrings.ModelsSemanticIntro), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) }.UseTheme(TextBlock.ForegroundProperty, "Muted"));

        var semanticInUse = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.Medium };
        var semanticProfile = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 3, 0, 8) }.UseTheme(TextBlock.ForegroundProperty, "Muted");
        var semanticFeedback = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed }.UseTheme(TextBlock.ForegroundProperty, "Muted");
        panel.Children.Add(semanticInUse);
        panel.Children.Add(semanticProfile);

        var semanticActions = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
        var useBundled = new Button { Content = UiText.Get(UiStrings.ModelsUseBundled), MinWidth = 140, Margin = new Thickness(0, 0, 8, 6) };
        var pickLocalGguf = new Button { Content = UiText.Get(UiStrings.ModelsChooseLocalGguf), MinWidth = 160, Margin = new Thickness(0, 0, 8, 6) };
        pickLocalGguf.SetResourceReference(StyleProperty, "SecondaryButton");
        semanticActions.Children.Add(useBundled);
        semanticActions.Children.Add(pickLocalGguf);
        panel.Children.Add(semanticActions);
        panel.Children.Add(semanticFeedback);

        string? localGgufValidationMessage = null;
        bool validatingLocalGguf = false;
        (string Path, GgufModelInfo Info, string Sha256)? inspectedLocalGguf = null;

        void ShowSemanticNotice(string? text, bool isWarning = false)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                semanticFeedback.Visibility = Visibility.Collapsed;
                semanticFeedback.Text = "";
                return;
            }
            semanticFeedback.Text = text;
            semanticFeedback.SetResourceReference(TextBlock.ForegroundProperty, isWarning ? "WarningBrush" : "Muted");
            semanticFeedback.Visibility = Visibility.Visible;
        }

        bool IsActiveEmbedding(CatalogModel model)
        {
            string configured = settings.SemanticNativeModelPath.Trim();
            if (model.Bundled) return string.IsNullOrWhiteSpace(configured);
            if (string.IsNullOrWhiteSpace(configured) || !Path.IsPathFullyQualified(configured)) return false;
            return string.Equals(Path.GetFullPath(configured), Path.GetFullPath(store.PathOf(model)), StringComparison.OrdinalIgnoreCase);
        }

        void SelectEmbeddingPath(string modelPath)
        {
            bool busy = ApplySemanticModelSelection(modelPath);
            ShowSemanticNotice(UiText.Get(busy ? UiStrings.ModelsSemanticAppliedBusy : UiStrings.ModelsSemanticApplied));
            ScheduleInventoryRefresh();
            Refresh();
        }

        useBundled.Click += (_, _) =>
        {
            localGgufValidationMessage = null;
            SelectEmbeddingPath("");
        };

        pickLocalGguf.Click += async (_, _) =>
        {
            var dialog = new OpenFileDialog
            {
                Title = UiText.Get(UiStrings.ModelsChooseLocalGguf),
                Filter = UiText.Get(UiStrings.ModelsLocalGgufFilter),
                CheckFileExists = true,
                Multiselect = false
            };
            if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FileName)) return;

            string chosen = Path.GetFullPath(dialog.FileName);
            validatingLocalGguf = true;
            localGgufValidationMessage = null;
            ShowSemanticNotice(UiText.Get(UiStrings.ModelsLocalGgufValidating));
            Refresh();
            try
            {
                var result = await Task.Run(async () =>
                {
                    var info = GgufInspector.Inspect(chosen);
                    string sha = await GgufInspector.ComputeSha256Async(chosen);
                    return (Info: info, Sha: sha);
                });
                inspectedLocalGguf = (chosen, result.Info, result.Sha);
                localGgufValidationMessage = null;
                validatingLocalGguf = false;
                SelectEmbeddingPath(chosen);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                validatingLocalGguf = false;
                localGgufValidationMessage = UiText.Get(UiStrings.ModelsLocalGgufInvalid, error.Message);
                ShowSemanticNotice(localGgufValidationMessage, isWarning: true);
                Refresh();
            }
        };

        // Custom local GGUF summary card (shown when a local non-catalog GGUF path is configured)
        var localCard = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12), Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
        localCard.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        var localBody = new StackPanel(); localCard.Child = localBody;
        var localHeading = new TextBlock { Text = UiText.Get(UiStrings.ModelsLocalGgufTitle), FontSize = 14, FontWeight = FontWeights.SemiBold };
        var localPathText = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 11.5, Margin = new Thickness(0, 3, 0, 4) }.UseTheme(TextBlock.ForegroundProperty, "Muted");
        var localMetaText = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 }.UseTheme(TextBlock.ForegroundProperty, "Ink");
        localBody.Children.Add(localHeading);
        localBody.Children.Add(localPathText);
        localBody.Children.Add(localMetaText);
        panel.Children.Add(localCard);

        refreshers.Add(() =>
        {
            string configured = settings.SemanticNativeModelPath.Trim();
            CatalogModel? activeCatalog = string.IsNullOrWhiteSpace(configured)
                ? ModelCatalog.BundledEmbedding
                : ModelCatalog.FindByStorePath(ModelCatalog.Embedding, configured, store);

            string activeDisplay;
            if (activeCatalog is not null)
            {
                activeDisplay = activeCatalog.Name + (activeCatalog.Bundled ? " · " + UiText.Get(UiStrings.ModelsBundled) : "");
                localCard.Visibility = Visibility.Collapsed;
            }
            else
            {
                activeDisplay = Path.GetFileName(configured);
                localCard.Visibility = Visibility.Visible;
                localPathText.Text = configured;
                if (inspectedLocalGguf is { } cached && string.Equals(cached.Path, Path.GetFullPath(configured), StringComparison.OrdinalIgnoreCase))
                {
                    localMetaText.Text = UiText.Get(UiStrings.ModelsLocalGgufDetails, Size(cached.Info.Bytes), cached.Info.Architecture, cached.Info.NativeDimension, cached.Info.Quantization, cached.Sha256[..12]);
                    localMetaText.ToolTip = "SHA-256: " + cached.Sha256;
                    localMetaText.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
                }
                else if (asyncLocalGgufState is { } snap && string.Equals(snap.Path, configured, StringComparison.Ordinal))
                {
                    if (!snap.Exists)
                    {
                        localMetaText.Text = UiText.Get(UiStrings.ModelsLocalGgufMissing, configured);
                        localMetaText.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
                    }
                    else if (snap.Info is { } info)
                    {
                        localMetaText.Text = UiText.Get(UiStrings.ModelsLocalGgufDetails, Size(info.Bytes), info.Architecture, info.NativeDimension, info.Quantization, "—");
                        localMetaText.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
                    }
                    else
                    {
                        localMetaText.Text = UiText.Get(UiStrings.ModelsLocalGgufInvalid, snap.Error ?? "");
                        localMetaText.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
                    }
                }
                else
                {
                    localMetaText.Text = UiText.Get(UiStrings.ModelsLocalGgufValidating);
                    localMetaText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                }
            }

            semanticInUse.Text = UiText.Get(UiStrings.ModelsSemanticInUse, activeDisplay);
            semanticProfile.Text = UiText.Get(UiStrings.ModelsSemanticProfile, ShortProfileSummary(semanticVerifiedProfile, configured));
            semanticProfile.ToolTip = semanticVerifiedProfile;
            useBundled.IsEnabled = !validatingLocalGguf && !string.IsNullOrWhiteSpace(configured);
            pickLocalGguf.IsEnabled = !validatingLocalGguf;
        });

        foreach (var model in ModelCatalog.All.Where(m => m.Kind == ModelCatalog.Embedding))
        {
            var card = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12), Margin = new Thickness(0, 10, 0, 0) };
            card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            var body = new StackPanel(); card.Child = body;
            body.Children.Add(new TextBlock { Text = model.Name + " · " + Size(model.Bytes) + " · " + model.License, FontSize = 14 });
            string specText = model.SupportsMultimodal
                ? UiText.Get(UiStrings.ModelsSemanticSpecMultimodal, model.NativeDimension, model.Quantization)
                : UiText.Get(UiStrings.ModelsSemanticSpecTextOnly, model.NativeDimension, model.Quantization);
            var spec = new TextBlock { Text = specText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 2) };
            spec.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); body.Children.Add(spec);
            var hwDetail = new TextBlock { Text = UiText.Get(model.Hardware switch { ModelHardware.Gpu => UiStrings.ModelsHardwareGpu, ModelHardware.Cpu => UiStrings.ModelsHardwareCpu, _ => UiStrings.ModelsHardwareAny }), TextWrapping = TextWrapping.Wrap, FontSize = 11.5, Margin = new Thickness(0, 0, 0, 6) };
            hwDetail.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); body.Children.Add(hwDetail);
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) }; body.Children.Add(status);
            var buttons = new WrapPanel(); body.Children.Add(buttons);
            var download = new Button { MinWidth = 140, Margin = new Thickness(0, 0, 6, 0) }; download.SetResourceReference(StyleProperty, "PrimaryButton");
            var use = new Button { Content = UiText.Get(UiStrings.ModelsUse), MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) }; use.SetResourceReference(StyleProperty, "PrimaryButton");
            var remove = new Button { Content = ButtonContent.WithTrash(UiText.Get(UiStrings.ModelsRemove)), MinWidth = 90 };
            buttons.Children.Add(download); buttons.Children.Add(use); buttons.Children.Add(remove);
            string? failure = null;
            refreshers.Add(() =>
            {
                bool running = modelDownloads.TryGetValue(model.Id, out var job), installed = Available(model), active = IsActiveEmbedding(model);
                long partial = CachedPartialBytes(model);
                status.Text = failure is not null ? UiText.Get(UiStrings.ModelsFailed, failure)
                    : running ? UiText.Get(UiStrings.ModelsDownloading, Size(job.Done), Size(model.Bytes))
                    : active ? UiText.Get(UiStrings.ModelsActiveNow) + (model.Bundled ? " · " + UiText.Get(UiStrings.ModelsBundled) : " · " + UiText.Get(UiStrings.ModelsInstalled))
                    : model.Bundled ? UiText.Get(UiStrings.ModelsBundled)
                    : installed ? UiText.Get(UiStrings.ModelsInstalled)
                    : partial > 0 ? UiText.Get(UiStrings.ModelsPartial, Size(partial), Size(model.Bytes))
                    : UiText.Get(UiStrings.ModelsNotInstalled);
                download.Visibility = model.Bundled || installed ? Visibility.Collapsed : Visibility.Visible;
                download.Content = UiText.Get(running ? UiStrings.ModelsCancel : partial > 0 ? UiStrings.ModelsResume : UiStrings.ModelsDownload);
                use.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
                use.IsEnabled = !active && !validatingLocalGguf;
                remove.Visibility = !model.Bundled && (installed || partial > 0) && !running ? Visibility.Visible : Visibility.Collapsed;
            });
            download.Click += async (_, _) =>
            {
                if (modelDownloads.TryGetValue(model.Id, out var running)) { running.Cancel.Cancel(); return; }
                failure = null;
                failure = await DownloadModelAsync(model, Refresh);
                ScheduleInventoryRefresh();
            };
            use.Click += (_, _) => SelectEmbeddingPath(model.Bundled ? "" : store.PathOf(model));
            remove.Click += async (_, _) =>
            {
                bool active = IsActiveEmbedding(model);
                if (active && (semanticBusy || queryBusy || checkingSemanticProfile))
                {
                    failure = UiText.Get(UiStrings.ModelsReprocessBusy);
                    Refresh();
                    return;
                }
                if (active)
                {
                    ApplySemanticModelSelection("");
                    await semanticRelease;
                }
                try { await Task.Run(() => store.Remove(model)); failure = null; }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { failure = error.Message; }
                ScheduleInventoryRefresh();
                Refresh();
            };
            panel.Children.Add(card);
        }

        // Explicit user-confirmed semantic reprocess card
        var reprocessCard = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12), Margin = new Thickness(0, 14, 0, 18) };
        reprocessCard.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        var reprocessBody = new StackPanel(); reprocessCard.Child = reprocessBody;
        reprocessBody.Children.Add(new TextBlock { Text = UiText.Get(UiStrings.ModelsReprocessTitle), FontSize = 14, FontWeight = FontWeights.SemiBold });
        reprocessBody.Children.Add(new TextBlock { Text = UiText.Get(UiStrings.ModelsReprocessHint), TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 4, 0, 10) }.UseTheme(TextBlock.ForegroundProperty, "Muted"));
        var reprocessButton = new Button { Content = ButtonContent.WithTrash(UiText.Get(UiStrings.ModelsReprocessButton)), HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 220 };
        reprocessButton.SetResourceReference(StyleProperty, "SecondaryButton");
        var reprocessStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed }.UseTheme(TextBlock.ForegroundProperty, "Muted");
        reprocessBody.Children.Add(reprocessButton);
        reprocessBody.Children.Add(reprocessStatus);
        bool reprocessing = false;
        refreshers.Add(() =>
        {
            reprocessButton.IsEnabled = !reprocessing && !semanticBusy && !queryBusy && !checkingSemanticProfile;
        });
        reprocessButton.Click += async (_, _) =>
        {
            if (reprocessing) return;
            if (semanticBusy || queryBusy || checkingSemanticProfile)
            {
                reprocessStatus.Text = UiText.Get(UiStrings.ModelsReprocessBusy);
                reprocessStatus.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
                reprocessStatus.Visibility = Visibility.Visible;
                return;
            }
            if (!ConfirmDialog.Ask(this, new Question(UiText.Get(UiStrings.AskReprocess), UiText.Get(UiStrings.AskReprocessAfter), UiText.Get(UiStrings.AskReprocessAction), Destroys: true))) return;

            reprocessing = true;
            reprocessStatus.Text = UiText.Get(UiStrings.ModelsReprocessRunning);
            reprocessStatus.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            reprocessStatus.Visibility = Visibility.Visible;
            Refresh();
            try
            {
                string? error = await ReprocessSemanticIndexAsync();
                if (error is not null)
                {
                    reprocessStatus.Text = error;
                    reprocessStatus.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
                    reprocessStatus.Visibility = Visibility.Visible;
                }
                else
                {
                    reprocessStatus.Visibility = Visibility.Collapsed;
                }
            }
            finally
            {
                reprocessing = false;
                Refresh();
            }
        };
        panel.Children.Add(reprocessCard);

        // --- NVIDIA CUDA Automatic Acceleration Card ---
        var cudaCard = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12), Margin = new Thickness(0, 10, 0, 12) };
        cudaCard.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        var cudaBody = new StackPanel();
        cudaCard.Child = cudaBody;
        cudaBody.Children.Add(new TextBlock { Text = UiText.Get(UiStrings.ModelsCudaTitle), FontSize = 14, FontWeight = FontWeights.SemiBold });
        cudaBody.Children.Add(new TextBlock { Text = UiText.Get(UiStrings.ModelsCudaDetail), TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 3, 0, 8) }.UseTheme(TextBlock.ForegroundProperty, "Muted"));
        var cudaAutoCheck = new CheckBox { Content = UiText.Get(UiStrings.ModelsCudaAutoToggle), IsChecked = settings.AutoProvisionCuda, Margin = new Thickness(0, 0, 0, 8) };
        cudaAutoCheck.SetResourceReference(StyleProperty, "SettingsToggle");
        if (!SystemParameters.HighContrast && !ThemePalette.HighContrast)
            Scout.Glass.LiquidThumb.SetIsEnabled(cudaAutoCheck, true);
        var cudaStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        var cudaInstallBtn = new Button { MinWidth = 150, HorizontalAlignment = HorizontalAlignment.Left };
        cudaInstallBtn.SetResourceReference(StyleProperty, "SecondaryButton");
        cudaBody.Children.Add(cudaAutoCheck);
        cudaBody.Children.Add(cudaStatus);
        cudaBody.Children.Add(cudaInstallBtn);

        bool cudaManualStarting = false;
        cudaAutoCheck.Checked += (_, _) =>
        {
            settings.AutoProvisionCuda = true;
            settings.Save();
            if ((semanticWorker?.HasNvidiaHardware == true || NativeGpuProbe.HasNvidiaGpu()) && semanticWorker?.HasVerifiedCudaRuntime != true)
                EnsureAutomaticCudaProvisioning();
            Refresh();
        };
        cudaAutoCheck.Unchecked += (_, _) => { settings.AutoProvisionCuda = false; settings.Save(); Refresh(); };
        cudaInstallBtn.Click += async (_, _) =>
        {
            if (cudaManualStarting) return;
            cudaManualStarting = true;
            Refresh();
            var progress = new Progress<RuntimeProvisionSnapshot>(_ => Dispatcher.BeginInvoke(new Action(Refresh)));
            try
            {
                await RuntimeProvisioning.EnsureCudaAsync(modelClient.Value, progress, CancellationToken.None);
                Environment.SetEnvironmentVariable("SCOUT_PDFIUM_DIR", RuntimeProvisioning.PdfiumDirectory);
                cudaPendingWorkerSwap = true;
                if (!semanticBusy && !queryBusy && semanticWorker is { HasVerifiedCudaRuntime: false })
                {
                    cudaPendingWorkerSwap = false;
                    textPlanLiveCache.Invalidate();
                    ReleaseWorker();
                    await semanticRelease;
                    UpdateStatus();
                }
            }
            catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException)
            {
                _ = FailureLog.Record(error, "cuda-provision-manual");
            }
            finally
            {
                cudaManualStarting = false;
                Refresh();
            }
        };
        refreshers.Add(() =>
        {
            var snap = RuntimeProvisioning.CudaStatus;
            bool cudaInstalled = snap.State == RuntimeProvisionState.Ready;
            bool activeCuda = semanticWorker?.HasVerifiedCudaRuntime == true && semanticWorker?.ActiveDeviceId?.StartsWith("CUDA", StringComparison.OrdinalIgnoreCase) == true;
            cudaAutoCheck.IsChecked = settings.AutoProvisionCuda;
            cudaStatus.Text = activeCuda ? UiText.Get(UiStrings.ModelsCudaReadyActive, semanticWorker?.ActiveDeviceId ?? "CUDA0")
                : cudaInstalled ? UiText.Get(UiStrings.ModelsCudaReady)
                : snap.State == RuntimeProvisionState.Downloading ? UiText.Get(UiStrings.ModelsCudaDownloading, Size(snap.BytesDone), Size(snap.BytesTotal))
                : snap.State == RuntimeProvisionState.Installing || cudaManualStarting ? UiText.Get(UiStrings.ModelsCudaInstalling)
                : snap.State == RuntimeProvisionState.Failed && !string.IsNullOrWhiteSpace(snap.ErrorMessage) ? UiText.Get(UiStrings.ModelsCudaFailed, snap.ErrorMessage)
                : UiText.Get(UiStrings.ModelsCudaPending);
            cudaInstallBtn.Visibility = cudaInstalled || snap.IsActive || cudaManualStarting ? Visibility.Collapsed : Visibility.Visible;
            cudaInstallBtn.Content = UiText.Get(snap.State == RuntimeProvisionState.Failed ? UiStrings.ModelsCudaRetry : UiStrings.ModelsCudaInstallNow);
        });
        panel.Children.Add(cudaCard);

        // --- Section 2: Speech Transcription Models (Whisper) ---
        panel.Children.Add(new TextBlock { Text = UiText.Get(UiStrings.ModelsSpeech), FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 6) });
        var inUse = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var automatic = new Button { Content = UiText.Get(UiStrings.ModelsAutomatic), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 2), MinWidth = 120, ToolTip = UiText.Get(UiStrings.ModelsAutomaticHint) };
        panel.Children.Add(inUse); panel.Children.Add(automatic);
        void ChooseSpeech(string id) { settings.SpeechModel = id; settings.Save(); ConfigureMediaExtraction(); Refresh(); }
        automatic.Click += (_, _) => ChooseSpeech(ModelCatalog.Automatic);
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
            var use = new Button { Content = UiText.Get(UiStrings.ModelsUse), MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) }; use.SetResourceReference(StyleProperty, "PrimaryButton");
            var remove = new Button { Content = ButtonContent.WithTrash(UiText.Get(UiStrings.ModelsRemove)), MinWidth = 90 };
            buttons.Children.Add(download); buttons.Children.Add(use); buttons.Children.Add(remove);
            string? failure = null;
            refreshers.Add(() =>
            {
                bool running = modelDownloads.TryGetValue(model.Id, out var job), installed = Available(model);
                long partial = CachedPartialBytes(model);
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
                ScheduleInventoryRefresh();
            };
            use.Click += (_, _) => ChooseSpeech(model.Id);
            remove.Click += async (_, _) =>
            {
                // A model in use by a running transcription is read-locked; it stays until then.
                try { await Task.Run(() => store.Remove(model)); failure = null; }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { failure = error.Message; }
                if (settings.SpeechModel == model.Id && !Available(model)) settings.SpeechModel = ModelCatalog.Automatic;
                settings.Save(); ConfigureMediaExtraction(); ScheduleInventoryRefresh(); Refresh();
            };
            panel.Children.Add(card);
        }

        var done = new Button { Content = UiText.Get(UiStrings.WindowBack), HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 110, Margin = new Thickness(0, 20, 0, 0) }; done.SetResourceReference(StyleProperty, "QuietButton");
        done.Click += (_, _) => BackInternalPage(); panel.Children.Add(done);
        Refresh();
        ScheduleInventoryRefresh();
        ShowInternalPage(UiText.Get(UiStrings.ModelsTitle), new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
    }
}
