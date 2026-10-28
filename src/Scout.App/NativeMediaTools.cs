using System.Collections.Generic;
using System.IO;
using Scout.Core;

namespace Scout;

internal sealed record NativePdfTools(MediaArtifact Rasterizer, MediaArtifact Info, Dictionary<string, string> Libraries);
internal sealed record NativeMediaTools(MediaArtifact Ffmpeg, MediaArtifact Ffprobe, NativePdfTools? Pdf = null)
{
    internal static NativeMediaTools? Load(string modelPath)
    {
        if (!Path.IsPathFullyQualified(modelPath)) return null;
        string manifest = Path.Combine(Path.GetDirectoryName(modelPath)!, "media-tools.json");
        if (!File.Exists(manifest)) return null;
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
