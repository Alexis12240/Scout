using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Scout.Core;

namespace Scout;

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
        string localModel=Path.IsPathFullyQualified(modelPath)?modelPath:Path.Combine(appBase,"runtime","embeddinggemma-2-Q8_0.gguf");
        var media=NativeMediaTools.Load(localModel);
        return media is null?options:Resolve(options,localModel,media.Ffmpeg);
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
        if (!File.Exists(manifest)) return options;
        var tools = RuntimeAssetPaths.ReadManifest<SpeechTools>(manifest);
        RuntimeAssetPaths.ValidateDependencies(tools.Dependencies);
        options.Whisper = RuntimeAssetPaths.Resolve(manifest, tools.Whisper); options.WhisperModel = RuntimeAssetPaths.Resolve(manifest, tools.Model); options.WhisperDependencies = tools.Dependencies; if (tools.Vad is { } vad) options.WhisperVad = RuntimeAssetPaths.Resolve(manifest, vad); options.Ffmpeg = ffmpeg; options.AllowExternalProcesses = true;
        return options;
    }
}
