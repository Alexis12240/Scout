using System;
using System.Collections.Generic;
using System.IO;
using Scout.Core;

namespace Scout;

internal sealed record NativePdfTools(MediaArtifact Rasterizer, MediaArtifact Info, Dictionary<string, string> Libraries);
internal sealed record NativeMediaTools(MediaArtifact Ffmpeg, MediaArtifact Ffprobe, NativePdfTools? Pdf = null)
{
    internal static NativeMediaTools? Load(string modelPath, string? runtimePath = null)
    {
        string? manifest = null;
        if (Path.IsPathFullyQualified(modelPath))
        {
            string sibling = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(modelPath))!, "media-tools.json");
            if (File.Exists(sibling)) manifest = sibling;
        }
        if (manifest is null && !string.IsNullOrWhiteSpace(runtimePath) && Path.IsPathFullyQualified(runtimePath))
        {
            string server = Path.GetFullPath(runtimePath);
            string serverDir = Directory.Exists(server) ? server : Path.GetDirectoryName(server)!;
            string fromRuntime = Path.Combine(Path.GetFullPath(Path.Combine(serverDir, "..")), "media-tools.json");
            if (File.Exists(fromRuntime)) manifest = fromRuntime;
        }
        if (manifest is null && Path.IsPathFullyQualified(modelPath) && Path.IsPathFullyQualified(AppContext.BaseDirectory))
        {
            string installed = Path.Combine(AppContext.BaseDirectory, "runtime", "media-tools.json");
            if (File.Exists(installed)) manifest = installed;
        }
        if (manifest is null) return null;
        var tools = RuntimeAssetPaths.ReadManifest<NativeMediaTools>(manifest);
        NativePdfTools? pdf = null;
        if (tools.Pdf is not null)
        {
            RuntimeAssetPaths.ValidateDependencies(tools.Pdf.Libraries);
            pdf = tools.Pdf with
            {
                Rasterizer = RuntimeAssetPaths.Resolve(manifest, tools.Pdf.Rasterizer),
                Info = RuntimeAssetPaths.Resolve(manifest, tools.Pdf.Info)
            };
        }
        return new(RuntimeAssetPaths.Resolve(manifest, tools.Ffmpeg), RuntimeAssetPaths.Resolve(manifest, tools.Ffprobe), pdf);
    }
}
