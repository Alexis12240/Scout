using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Scout.Core;

namespace Scout;

internal sealed record SpeechTools(MediaArtifact Whisper, MediaArtifact Model, Dictionary<string, string> Dependencies)
{
    internal static MediaOptions Resolve(MediaOptions original, string modelPath, MediaArtifact ffmpeg)
    {
        var options = JsonSerializer.Deserialize<MediaOptions>(JsonSerializer.Serialize(original))!;
        if (!options.AsrEnabled) return options;
        if (options.Whisper.IsConfigured && options.WhisperModel.IsConfigured) return options;
        string manifest = Path.Combine(Path.GetDirectoryName(modelPath)!, "speech-tools.json");
        if (!File.Exists(manifest)) return options;
        var tools = RuntimeAssetPaths.ReadManifest<SpeechTools>(manifest);
        RuntimeAssetPaths.ValidateDependencies(tools.Dependencies);
        options.Whisper = RuntimeAssetPaths.Resolve(manifest, tools.Whisper); options.WhisperModel = RuntimeAssetPaths.Resolve(manifest, tools.Model); options.WhisperDependencies = tools.Dependencies; options.Ffmpeg = ffmpeg; options.AllowExternalProcesses = true;
        return options;
    }
}
