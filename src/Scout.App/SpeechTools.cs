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
