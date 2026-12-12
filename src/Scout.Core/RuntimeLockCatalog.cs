using System.Text.Json;

namespace Scout.Core;

public sealed record RuntimeLockAsset(string Key, string File, string Url, string Sha256, string License);

/// <summary>Single source of truth loaded from the embedded <c>semantic/runtime-lock.json</c> contract.</summary>
public static class RuntimeLockCatalog
{
    static readonly Lazy<IReadOnlyDictionary<string, RuntimeLockAsset>> AssetsByKey = new(Load);

    public static RuntimeLockAsset Get(string key) =>
        AssetsByKey.Value.TryGetValue(key, out var asset)
            ? asset
            : throw new KeyNotFoundException($"Missing runtime-lock asset '{key}'.");

    public static RuntimeLockAsset Llama => Get("llama");
    public static RuntimeLockAsset Model => Get("model");
    public static RuntimeLockAsset Projector => Get("projector");
    public static RuntimeLockAsset SpeechModel => Get("speech_model");
    public static RuntimeLockAsset SpeechVad => Get("speech_vad");
    public static RuntimeLockAsset Pdfium => Get("pdfium");

    static IReadOnlyDictionary<string, RuntimeLockAsset> Load()
    {
        using var stream = typeof(RuntimeLockCatalog).Assembly.GetManifestResourceStream("Scout.Core.RuntimeLock.json")
            ?? throw new InvalidDataException("Falta el recurso integrado Scout.Core.RuntimeLock.json.");
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        if (root.GetProperty("SchemaVersion").GetInt32() != 1)
        {
            throw new InvalidDataException("Versión de runtime-lock incompatible.");
        }

        var map = new Dictionary<string, RuntimeLockAsset>(StringComparer.Ordinal);
        foreach (var prop in root.GetProperty("Assets").EnumerateObject())
        {
            string file = prop.Value.GetProperty("File").GetString() ?? "";
            string url = prop.Value.GetProperty("Url").GetString() ?? "";
            string sha256 = (prop.Value.GetProperty("Sha256").GetString() ?? "").ToLowerInvariant();
            string license = prop.Value.TryGetProperty("License", out var lic) ? (lic.GetString() ?? "") : "";
            if (string.IsNullOrWhiteSpace(file) || sha256 is not { Length: 64 } || !sha256.All(Uri.IsHexDigit))
            {
                throw new InvalidDataException($"Contrato inválido para '{prop.Name}' en runtime-lock.json.");
            }
            map[prop.Name] = new RuntimeLockAsset(prop.Name, file, url, sha256, license);
        }
        return map;
    }
}
