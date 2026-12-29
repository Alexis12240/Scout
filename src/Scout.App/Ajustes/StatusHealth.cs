using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Scout.Core;
namespace Scout;

/// <summary>The status page's first card: one sentence saying whether everything is all right
/// and one row per area (files, meaning, engine, transcription, errors, window
/// responsiveness), with a one-click download where a better speech model fits this computer.</summary>
public partial class MainWindow
{
    static bool IsGpuDeviceId(string? deviceId) =>
        !string.IsNullOrWhiteSpace(deviceId)
        && (deviceId.StartsWith("Vulkan", StringComparison.OrdinalIgnoreCase)
            || deviceId.StartsWith("CUDA", StringComparison.OrdinalIgnoreCase));

    bool EngineOnGpu => IsGpuDeviceId(semanticWorker?.ActiveDeviceId);
    DateTime lastSupersededSweepUtc = DateTime.MinValue;
    bool? lastKnownEngineOnGpu;
    string? lastVerifiedTextProfile;
    string? lastKnownEngineIdentityKey;
    string? lastKnownScopeKey;
    int? scopeSemanticCurrent, scopeSemanticTotal, scopeExcludedCount;
    (string Profile, int Pending, DateTime ReadUtc) namesPending = ("", 0, DateTime.MinValue);
    readonly SemanticPowerGate statusPowerGate = new();

    static string EngineIdentityKey(SemanticEngineOptions options) =>
        string.Join("\n", options.Backend, options.Device, options.NativeDevice, options.NativeRuntimePath, options.NativeModelPath);

    bool HasSpeechGpuCapability(SemanticEngineOptions engineOptions) =>
        HasSpeechGpuCapability(engineOptions, out _, out _);

    bool HasSpeechGpuCapability(SemanticEngineOptions engineOptions, out bool hardwareGpuPresent, out bool batteryConservative)
    {
        if (engineOptions.NativeDevice.Equals(NativeDevices.Cpu, StringComparison.OrdinalIgnoreCase))
        {
            hardwareGpuPresent = false;
            batteryConservative = false;
            return false;
        }
        bool integratedAuto = engineOptions.NativeDevice.Equals(NativeDevices.AutoIntegrated, StringComparison.OrdinalIgnoreCase);
        bool onBattery = statusPowerGate.Resolve(SemanticPower.OnBattery(), DateTimeOffset.UtcNow);
        batteryConservative = SemanticDevicePolicy.ParsePreference(engineOptions.NativeDevice) == SemanticDevicePreference.Auto && !integratedAuto && onBattery;
        var speechMediaOptions = resolvedLexicalMediaOptions is { WhisperDependencies.Count: > 0 } resolved
            ? resolved
            : SpeechTools.ResolveLexical(settings.Media, AppContext.BaseDirectory, engineOptions.NativeModelPath);
        var knownVulkan = lexicalVulkanDevices is { Count: > 0 }
            ? lexicalVulkanDevices
            : semanticWorker?.EnumeratedDevices
                ?.Where(d => d.Id.StartsWith("Vulkan", StringComparison.Ordinal))
                .Select(d => new SpeechVulkanDevice(d.Id, d.Name, d.Integrated))
                .ToArray() is { Length: > 0 } workerVulkan
                ? workerVulkan
                : null;
        if (knownVulkan is not null)
        {
            bool acVulkanGpu = EngineOnGpu
                || SpeechTools.SelectVulkanDevice(speechMediaOptions, knownVulkan, engineOptions.NativeDevice, onBattery: false).Length > 0;
            hardwareGpuPresent = acVulkanGpu || RuntimeProvisioning.IsCudaInstalled() || NativeGpuProbe.HasHardwareGpu();
            if (batteryConservative)
            {
                return false;
            }
            return EngineOnGpu
                || SpeechTools.SelectVulkanDevice(speechMediaOptions, knownVulkan, engineOptions.NativeDevice, onBattery).Length > 0;
        }
        hardwareGpuPresent = EngineOnGpu
            || lastKnownEngineOnGpu == true
            || RuntimeProvisioning.IsCudaInstalled()
            || NativeGpuProbe.HasHardwareGpu();
        return !batteryConservative && hardwareGpuPresent;
    }

    async Task<HealthFacts> GatherHealthAsync(long files, long filesPending)
    {
        var store = new ModelStore(ScoutSettings.ModelsDirectory);
        var engineOptions = CurrentEngineOptions;
        string identityKey = EngineIdentityKey(engineOptions);
        if (!string.Equals(lastKnownEngineIdentityKey, identityKey, StringComparison.Ordinal))
        {
            lastKnownEngineOnGpu = null;
            lastVerifiedTextProfile = null;
            scopeSemanticCurrent = scopeSemanticTotal = scopeExcludedCount = null;
            lastKnownScopeKey = null;
            lastKnownEngineIdentityKey = identityKey;
        }
        if (semanticWorker?.ActiveDeviceId is { Length: > 0 } activeDevice)
        {
            lastKnownEngineOnGpu = IsGpuDeviceId(activeDevice);
        }
        bool gpu = EngineOnGpu
            || (lastKnownEngineOnGpu == true && !engineOptions.NativeDevice.Equals(NativeDevices.Cpu, StringComparison.OrdinalIgnoreCase));
        bool speechGpu = HasSpeechGpuCapability(engineOptions, out bool hardwareGpuPresent, out bool batteryConservative);
        bool speechRecommendGpu = speechGpu || (batteryConservative && hardwareGpuPresent);
        bool Available(CatalogModel model) => model.Bundled || store.Installed(model);
        var (speech, recommended) = await Task.Run(() => (ModelCatalog.Choose(ModelCatalog.Speech, settings.SpeechModel, speechGpu, Available), ModelCatalog.Recommended(ModelCatalog.Speech, speechRecommendGpu, Available)));
        var since = DateTimeOffset.UtcNow.AddHours(-1);
        if (semanticVerifiedProfile is { } verified && (semanticStoreKey == engineOptions.Key || lastVerifiedTextProfile is null))
        {
            lastVerifiedTextProfile = verified;
        }
        string? verifiedTextProfile = (semanticVerifiedProfile is { } currentVerified && semanticStoreKey == engineOptions.Key
            ? currentVerified
            : null) ?? lastVerifiedTextProfile;
        var mediaOptionsSnapshot = verifiedTextProfile is not null && engineOptions.Native && settings.Media.NativeMultimodalEnabled
            ? System.Text.Json.JsonSerializer.Deserialize<MediaOptions>(System.Text.Json.JsonSerializer.Serialize(settings.Media))
            : null;
        var activeGraph = indexReady ? this.store.WorkGraph : null;
        bool sweepSuperseded = false;
        if (activeGraph is not null && DateTime.UtcNow - lastSupersededSweepUtc >= TimeSpan.FromMinutes(3))
        {
            lastSupersededSweepUtc = DateTime.UtcNow;
            sweepSuperseded = true;
        }
        var vectorsSnapshot = DiagnosticVectors ?? (semanticStore is not null && string.Equals(lastKnownEngineIdentityKey, identityKey, StringComparison.Ordinal) ? semanticStore : null);
        string activeScope = settings.SemanticScope;
        var activity = activeGraph is { } graph
            ? await Task.Run(() =>
            {
                try
                {
                    if (sweepSuperseded) graph.RetireSupersededPending(1000);
                    if (verifiedTextProfile is null)
                    {
                        return (Pending: 0, Done: 0);
                    }
                    var activeProfiles = new System.Collections.Generic.List<string>(4) { verifiedTextProfile };
                    if (mediaOptionsSnapshot is not null && FindMediaTools(engineOptions) is { } tools)
                    {
                        string mediaBase = NativeMediaProfile(verifiedTextProfile, mediaOptionsSnapshot, tools);
                        activeProfiles.Add(mediaBase);
                        activeProfiles.Add(mediaBase + "|" + PdfMediaProcessor.Contract(mediaOptionsSnapshot));
                        activeProfiles.Add(mediaBase + "|" + MediaTimelineProcessor.Contract(mediaOptionsSnapshot));
                    }
                    if (sweepSuperseded) graph.RetireInactiveProfilePending(activeProfiles, 2000);
                    return graph.ActivitySummary(since, activeProfiles);
                }
                catch (ObjectDisposedException)
                {
                    return (Pending: 0, Done: 0);
                }
            })
            : (Pending: 0, Done: 0);
        if (indexReady && verifiedTextProfile is { } scopeProfile && vectorsSnapshot is not null)
        {
            if (activeScope == SemanticScopes.Documents)
            {
                var scopeResult = await Task.Run(() =>
                {
                    var (totalDocs, inScope) = this.store.ReadScopeDocuments(documentsOnly: true);
                    int currentInScope = vectorsSnapshot.CurrentPaths(inScope, scopeProfile).Count;
                    return (Current: (int?)currentInScope, Total: (int?)inScope.Length, Excluded: (int?)(totalDocs - inScope.Length));
                });
                scopeSemanticCurrent = scopeResult.Current;
                scopeSemanticTotal = scopeResult.Total;
                scopeExcludedCount = scopeResult.Excluded;
            }
            else
            {
                scopeSemanticCurrent = null;
                scopeSemanticTotal = null;
                scopeExcludedCount = 0;
            }
            lastKnownScopeKey = activeScope + "|" + scopeProfile;
        }
        if (indexReady && engineOptions.Native && verifiedTextProfile is { } namesProfile && vectorsSnapshot is not null
            && (namesPending.Profile != namesProfile || DateTime.UtcNow - namesPending.ReadUtc > TimeSpan.FromSeconds(10)))
        {
            namesPending = (namesProfile, await Task.Run(() => vectorsSnapshot.UnnamedCount(namesProfile, SemanticModelContract.Dimension)), DateTime.UtcNow);
        }
        var failures = await Task.Run(() => FailureLog.Recent(200).Where(e => e.CapturedUtc >= since && e.Origin != "ui-stall")
            .GroupBy(e => e.Origin).Select(g => (g.Key, g.Count())).ToArray());
        string? device = semanticWorker?.DeviceDescription is { Length: > 0 } description && semanticWorker.ActiveDeviceId is not null
            ? description.Replace("llama.cpp · ", "").Replace(" · experimental", "") : null;
        if (!gpu && device is not null && semanticWorker?.ActiveDeviceId == "none" && batteryConservative)
        {
            device += " · " + UiText.Get(UiStrings.HealthEngineBatterySuffix);
        }
        return new(indexReady, files, filesPending,
            settings.SemanticEnabled, semanticBusy, semanticError.Length > 0 || automaticSemanticFailed, scopeSemanticCurrent, scopeSemanticTotal,
            activity.Pending, activity.Done, device, gpu,
            settings.Media.AsrEnabled, speech?.Name, speechGpu, recommended,
            recommended is not null && modelDownloads.TryGetValue(recommended.Id, out var download) ? download.Done : null,
            failures, uiStalls.Since(DateTime.Now.AddHours(-1)),
            verifiedTextProfile is not null && namesPending.Profile == verifiedTextProfile ? namesPending.Pending : null);
    }

    void RenderHealth(StatusView panel, HealthFacts facts, Action refresh)
    {
        var (overall, headline, rows) = ScoutHealth.Evaluate(facts, UiText.Language);
        bool documentsOnly = settings.SemanticScope == SemanticScopes.Documents;
        string meaningArea = UiText.Get(UiStrings.HealthMeaning);
        // Rebuilt only when something changed: a button rebuilt every second loses its click.
        string signature = headline + "|" + settings.SemanticScope + "|" + scopeSemanticCurrent + "|" + scopeSemanticTotal + "|" + string.Join("|", rows.Select(r => r.Level + r.Area + r.Text + r.Action));
        if (Equals(panel.HealthRows.Tag, signature)) return;
        panel.HealthRows.Tag = signature;
        panel.HealthHeadline.Text = headline;
        panel.HealthRows.Children.Clear();
        foreach (var row in rows)
        {
            var line = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            line.ColumnDefinitions.Add(new() { Width = new GridLength(16) });
            line.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            var dot = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 5, 0, 0) };
            dot.SetResourceReference(Shape.FillProperty, row.Level switch { HealthLevel.Attention => "WarningBrush", HealthLevel.Working => "FocusBrush", _ => "Muted" });
            line.Children.Add(dot);
            string rowText = row.Text;
            if (documentsOnly && string.Equals(row.Area, meaningArea, StringComparison.Ordinal))
            {
                string scopeLabel = scopeSemanticCurrent is int c && scopeSemanticTotal is int t
                    ? UiText.Get(UiStrings.HealthMeaningScopeDocuments, c, t)
                    : UiText.Get(UiStrings.StatusTileScopeDocumentsAll);
                rowText = rowText + " · " + scopeLabel;
            }
            var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
            text.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
            text.Inlines.Add(new System.Windows.Documents.Run(row.Area + ": ") { FontWeight = FontWeights.SemiBold });
            text.Inlines.Add(new System.Windows.Documents.Run(rowText));
            Grid.SetColumn(text, 1); line.Children.Add(text);
            if (row.Action == ScoutHealth.DownloadSpeechModel && facts.SpeechRecommended is { } model)
            {
                var download = new Button { Content = UiText.Get(UiStrings.HealthSpeechDownload), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top, MinWidth = 120 };
                download.SetResourceReference(StyleProperty, "PrimaryButton");
                download.Click += async (_, _) =>
                {
                    download.IsEnabled = false;
                    // Automatic choice picks the new model once verified; a named choice of a
                    // weaker model would hide it, so the button makes the choice automatic.
                    settings.SpeechModel = ModelCatalog.Automatic; settings.Save();
                    if (await DownloadModelAsync(model, refresh) is { } failure) Notify(UiText.Get(UiStrings.ModelsFailed, failure));
                    refresh();
                };
                Grid.SetColumn(download, 2); line.Children.Add(download);
            }
            panel.HealthRows.Children.Add(line);
        }
    }
}
