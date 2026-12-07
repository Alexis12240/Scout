using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Scout.Core;

namespace Scout;

internal sealed record SpeechVulkanDevice(string Id, string Name, bool? Integrated = null);

internal sealed record SpeechTools(MediaArtifact Whisper, MediaArtifact Model, Dictionary<string, string> Dependencies, MediaArtifact? Vad = null)
{
    internal static MediaOptions ResolveLexical(MediaOptions original,string appBase,string modelPath)
    {
        var options=JsonSerializer.Deserialize<MediaOptions>(JsonSerializer.Serialize(original))!;
        // Literal speech extraction is part of the content index and must not
        // wait for embeddings, a GGUF, or a semantic timeline job.
        options.TimelineManagedAsr=false;
        if(!options.AsrEnabled)return options;
        if(options.Whisper.IsConfigured&&options.WhisperModel.IsConfigured&&options.Ffmpeg.IsConfigured)return options;
        string defaultModel=Path.Combine(appBase,"runtime","embeddinggemma-2-Q8_0.gguf");
        string localModel=Path.IsPathFullyQualified(modelPath)?modelPath:defaultModel;
        var media=NativeMediaTools.Load(localModel);
        if(media is null&&!string.Equals(localModel,defaultModel,StringComparison.OrdinalIgnoreCase))
        {
            localModel=defaultModel;
            media=NativeMediaTools.Load(localModel);
        }
        return media is null?options:Resolve(options,localModel,media.Ffmpeg);
    }
    /// <summary>Configures literal speech extraction with GPU Vulkan selection when available
    /// and allowed by device/power policy, falling back safely to CPU when unavailable.</summary>
    internal static MediaOptions ConfigureLexical(
        MediaOptions original,
        string appBase,
        string modelPath,
        string? speechChoice,
        string? engineDevice,
        ModelStore store,
        IReadOnlyList<SpeechVulkanDevice>? discoveredDevices = null,
        string? nativeDevicePreference = null,
        bool onBattery = false)
    {
        var options = ResolveLexical(original, appBase, modelPath);
        options.AsrDevice = ResolveAsrDevice(options, engineDevice, discoveredDevices, nativeDevicePreference, onBattery);
        return ApplyModel(options, speechChoice, options.AsrDevice.Length > 0, store);
    }

    /// <summary>Selects the speech Vulkan GPU device for active, CUDA, or idle engine states,
    /// falling back safely to CPU when ggml-vulkan or an allowed Vulkan adapter is absent.</summary>
    internal static string ResolveAsrDevice(
        MediaOptions options,
        string? engineDevice,
        IReadOnlyList<SpeechVulkanDevice>? discoveredDevices,
        string? nativeDevicePreference,
        bool onBattery)
    {
        if (engineDevice is not null && !engineDevice.StartsWith("CUDA", StringComparison.OrdinalIgnoreCase))
        {
            return Device(options, engineDevice);
        }
        if (discoveredDevices is not null)
        {
            return SelectVulkanDevice(options, discoveredDevices, nativeDevicePreference, onBattery);
        }
        return Device(options, options.AsrDevice);
    }
    /// <summary>Selects a Vulkan device for speech from enumerated native devices using the
    /// same adapter classification and battery/preference policy as the native engine.</summary>
    internal static string SelectVulkanDevice(
        MediaOptions options,
        IReadOnlyList<SpeechVulkanDevice> devices,
        string? nativeDevicePreference,
        bool onBattery)
    {
        if (devices is null || devices.Count == 0 || !options.WhisperDependencies.ContainsKey("ggml-vulkan.dll"))
        {
            return "";
        }
        var preference = SemanticDevicePolicy.ParsePreference(nativeDevicePreference ?? "");
        bool integratedAuto = string.Equals((nativeDevicePreference ?? "").Trim(), NativeDevices.AutoIntegrated, StringComparison.OrdinalIgnoreCase);
        if (preference == SemanticDevicePreference.Cpu || (preference == SemanticDevicePreference.Auto && !integratedAuto && onBattery))
        {
            return "";
        }
        var vulkan = devices.Where(d => d.Id.StartsWith("Vulkan", StringComparison.Ordinal)).ToArray();
        if (vulkan.Length == 0)
        {
            return "";
        }
        static SemanticAdapterKind? Classify(SpeechVulkanDevice device)
        {
            if (device.Integrated is bool integrated)
            {
                return integrated ? SemanticAdapterKind.Integrated : SemanticAdapterKind.Nvidia;
            }
            if (device.Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
            {
                return SemanticAdapterKind.Nvidia;
            }
            if (device.Name.Equals("AMD Radeon(TM) Graphics", StringComparison.OrdinalIgnoreCase))
            {
                return SemanticAdapterKind.Integrated;
            }
            return null;
        }
        SpeechVulkanDevice? Find(SemanticAdapterKind kind) => vulkan.FirstOrDefault(d => Classify(d) == kind);
        var candidate = preference switch
        {
            SemanticDevicePreference.Auto => onBattery
                ? Find(SemanticAdapterKind.Integrated)
                : Find(SemanticAdapterKind.Nvidia) ?? (integratedAuto ? Find(SemanticAdapterKind.Integrated) : null),
            SemanticDevicePreference.Nvidia => Find(SemanticAdapterKind.Nvidia),
            SemanticDevicePreference.Integrated => Find(SemanticAdapterKind.Integrated),
            _ => null
        };
        return candidate is not null ? Device(options, candidate.Id) : "";
    }
    /// <summary>The speech model to transcribe with: the chosen one when installed, else the
    /// best installed model this hardware runs well, else the bundled model from the runtime
    /// manifest. Without a resolved runtime nothing changes (speech stays off).</summary>
    internal static MediaOptions ApplyModel(MediaOptions options, string? choice, bool gpu, ModelStore store)
    {
        if (!options.WhisperModel.IsConfigured) return options;
        var bundled = options.WhisperModel;
        bool Available(CatalogModel model) => model.Bundled ? string.Equals(model.Sha256, bundled.Sha256, StringComparison.OrdinalIgnoreCase) : store.Installed(model);
        var chosen = ModelCatalog.Choose(ModelCatalog.Speech, choice, gpu, Available);
        if (chosen is null || chosen.Bundled) return options;
        options.WhisperModel = new MediaArtifact { Path = store.PathOf(chosen), Sha256 = chosen.Sha256, Build = "whisper.cpp model " + chosen.File, License = chosen.License };
        return options;
    }
    /// <summary>The engine's Vulkan device when the verified speech runtime includes the
    /// Vulkan backend; otherwise "" (CPU).</summary>
    internal static string Device(MediaOptions options, string? engineDevice) =>
        engineDevice is { } device && device.StartsWith("Vulkan", StringComparison.Ordinal) && options.WhisperDependencies.ContainsKey("ggml-vulkan.dll") ? device : "";
    internal static MediaOptions Resolve(MediaOptions original, string modelPath, MediaArtifact ffmpeg)
    {
        var options = JsonSerializer.Deserialize<MediaOptions>(JsonSerializer.Serialize(original))!;
        if (!options.AsrEnabled) return options;
        if (options.Whisper.IsConfigured && options.WhisperModel.IsConfigured) return options;
        string manifest = Path.Combine(Path.GetDirectoryName(modelPath)!, "speech-tools.json");
        if (!File.Exists(manifest))
        {
            string fallback = Path.Combine(AppContext.BaseDirectory, "runtime", "speech-tools.json");
            if (!File.Exists(fallback)) return options;
            manifest = fallback;
        }
        var tools = RuntimeAssetPaths.ReadManifest<SpeechTools>(manifest);
        RuntimeAssetPaths.ValidateDependencies(tools.Dependencies);
        options.Whisper = RuntimeAssetPaths.Resolve(manifest, tools.Whisper); options.WhisperModel = RuntimeAssetPaths.Resolve(manifest, tools.Model); options.WhisperDependencies = tools.Dependencies; if (tools.Vad is { } vad) options.WhisperVad = RuntimeAssetPaths.Resolve(manifest, vad); options.Ffmpeg = ffmpeg; options.AllowExternalProcesses = true;
        return options;
    }
}
