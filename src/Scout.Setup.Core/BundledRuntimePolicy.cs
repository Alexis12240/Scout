using System.Text.Json;

namespace Scout.Setup.Core;

// The application package owns only these immutable, version-pinned weights
// and native runtime artifacts declared in semantic/runtime-lock.json.
// User-selected models, indexes and preferences remain outside its authority.
internal static class BundledRuntimePolicy
{
    sealed record Weight(string Asset, string File, long Bytes);

    sealed record LockSnapshot(
        IReadOnlyDictionary<string, string> WeightHashes,
        IReadOnlyDictionary<string, string> NativeAssetHashesByFileName);

    static readonly IReadOnlyDictionary<string, Weight> Weights = new Dictionary<string, Weight>(StringComparer.Ordinal)
    {
        ["runtime/embeddinggemma-2-Q8_0.gguf"] = new("model", "embeddinggemma-2-Q8_0.gguf", 309855456),
        ["runtime/mmproj-embeddinggemma-2-Q8_0.gguf"] = new("projector", "mmproj-embeddinggemma-2-Q8_0.gguf", 554821024),
        ["runtime/speech-models/ggml-base.bin"] = new("speech_model", "ggml-base.bin", 147951465),
        ["runtime/speech-models/ggml-silero-v6.2.0.bin"] = new("speech_vad", "ggml-silero-v6.2.0.bin", 885098)
    };

    static readonly string[] NativeAssetKeys = ["llama", "poppler", "ffmpeg", "ffprobe", "whisper", "pdfium"];

    static readonly Lazy<LockSnapshot> Snapshot = new(ReadLock);

    internal static bool IsWeightPath(string relative)
    {
        return Weights.ContainsKey(relative);
    }

    internal static bool IsReservedWeightPath(string relative)
    {
        return relative.StartsWith("runtime/speech-models/", StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(relative).Equals("ggml-base.bin", StringComparison.OrdinalIgnoreCase);
    }

    internal static void Validate(PackageFile file)
    {
        if (Weights.TryGetValue(file.Path, out var expected))
        {
            if (file.Length != expected.Bytes || !string.Equals(file.Sha256, Snapshot.Value.WeightHashes[file.Path], StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("El peso incluido no coincide con el artefacto oficial fijado para Scout.");
            }
            return;
        }

        // Native executables and pinned runtime archives staged under runtime/
        // must match the SHA-256 hashes pinned in semantic/runtime-lock.json
        // whenever they are present in a package.
        if (file.Path.StartsWith("runtime/", StringComparison.OrdinalIgnoreCase))
        {
            string fileName = Path.GetFileName(file.Path);
            if (Snapshot.Value.NativeAssetHashesByFileName.TryGetValue(fileName, out string? expectedHash)
                && !string.Equals(file.Sha256, expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("El artefacto nativo incluido no coincide con el artefacto oficial fijado para Scout.");
            }
        }
    }

    static LockSnapshot ReadLock()
    {
        using var input = typeof(BundledRuntimePolicy).Assembly.GetManifestResourceStream("Scout.Setup.Core.RuntimeLock.json")
            ?? throw new InvalidDataException("Falta el contrato integrado de dependencias Scout.");
        using var document = JsonDocument.Parse(input);
        var root = document.RootElement;
        if (root.GetProperty("SchemaVersion").GetInt32() != 1)
        {
            throw new InvalidDataException("Contrato de dependencias Scout incompatible.");
        }

        var assets = root.GetProperty("Assets");
        var weightHashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (path, weight) in Weights)
        {
            var asset = assets.GetProperty(weight.Asset);
            string? hash = asset.GetProperty("Sha256").GetString();
            if (asset.GetProperty("File").GetString() != weight.File || hash is not { Length: 64 } || !hash.All(Uri.IsHexDigit))
            {
                throw new InvalidDataException("Contrato integrado de pesos Scout inválido.");
            }
            weightHashes.Add(path, hash);
        }

        var nativeHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string key in NativeAssetKeys)
        {
            var asset = assets.GetProperty(key);
            string? fileName = asset.GetProperty("File").GetString();
            string? hash = asset.GetProperty("Sha256").GetString();
            if (string.IsNullOrWhiteSpace(fileName) || hash is not { Length: 64 } || !hash.All(Uri.IsHexDigit))
            {
                throw new InvalidDataException("Contrato integrado de artefactos nativos Scout inválido.");
            }
            nativeHashes.Add(fileName, hash);
        }

        return new LockSnapshot(weightHashes, nativeHashes);
    }
}
