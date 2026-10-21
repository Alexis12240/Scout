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
        if (!File.Exists(manifest) || new FileInfo(manifest).Length > 32768) return options;
        var tools = JsonSerializer.Deserialize<SpeechTools>(File.ReadAllText(manifest));
        if (tools is null || !tools.Whisper.IsConfigured || !tools.Model.IsConfigured) throw new InvalidDataException("Manifiesto ASR inválido.");
        foreach (string name in tools.Dependencies.Keys) if (Path.GetFileName(name) != name) throw new InvalidDataException("Dependencia ASR inválida.");
        options.Whisper = tools.Whisper; options.WhisperModel = tools.Model; options.WhisperDependencies = tools.Dependencies; options.Ffmpeg = ffmpeg; options.AllowExternalProcesses = true;
        return options;
    }
}
