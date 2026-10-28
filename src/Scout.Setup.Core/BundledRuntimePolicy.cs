using System.Text.Json;

namespace Scout.Setup.Core;

// The application package owns only these immutable, version-pinned weights.
// User-selected models, indexes and preferences remain outside its authority.
internal static class BundledRuntimePolicy
{
    sealed record Weight(string Asset,string File,long Bytes);
    static readonly IReadOnlyDictionary<string,Weight> Weights=new Dictionary<string,Weight>(StringComparer.Ordinal)
    {
        ["runtime/embeddinggemma-2-Q8_0.gguf"]=new("model","embeddinggemma-2-Q8_0.gguf",309855456),
        ["runtime/mmproj-embeddinggemma-2-Q8_0.gguf"]=new("projector","mmproj-embeddinggemma-2-Q8_0.gguf",554821024),
        ["runtime/speech-models/ggml-base.bin"]=new("speech_model","ggml-base.bin",147951465)
    };
    static readonly Lazy<IReadOnlyDictionary<string,string>> Hashes=new(ReadHashes);

    internal static bool IsWeightPath(string relative)=>Weights.ContainsKey(relative);

    internal static bool IsReservedWeightPath(string relative)=>
        relative.StartsWith("runtime/speech-models/",StringComparison.OrdinalIgnoreCase)
        ||Path.GetFileName(relative).Equals("ggml-base.bin",StringComparison.OrdinalIgnoreCase);

    internal static void Validate(PackageFile file)
    {
        if(!Weights.TryGetValue(file.Path,out var expected))return;
        if(file.Length!=expected.Bytes||!string.Equals(file.Sha256,Hashes.Value[file.Path],StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("El peso incluido no coincide con el artefacto oficial fijado para Scout.");
    }

    static IReadOnlyDictionary<string,string> ReadHashes()
    {
        using var input=typeof(BundledRuntimePolicy).Assembly.GetManifestResourceStream("Scout.Setup.Core.RuntimeLock.json")
            ??throw new InvalidDataException("Falta el contrato integrado de dependencias Scout.");
        using var document=JsonDocument.Parse(input);
        var root=document.RootElement;
        if(root.GetProperty("SchemaVersion").GetInt32()!=1)throw new InvalidDataException("Contrato de dependencias Scout incompatible.");
        var assets=root.GetProperty("Assets");var result=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var (path,weight) in Weights)
        {
            var asset=assets.GetProperty(weight.Asset);string? hash=asset.GetProperty("Sha256").GetString();
            if(asset.GetProperty("File").GetString()!=weight.File||hash is not {Length:64}||!hash.All(Uri.IsHexDigit))
                throw new InvalidDataException("Contrato integrado de pesos Scout inválido.");
            result.Add(path,hash);
        }
        return result;
    }
}
