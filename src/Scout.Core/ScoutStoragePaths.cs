using System.Security.Cryptography;
using System.Text;

namespace Scout.Core;

/// <summary>Canonical consolidated domain SQLite paths and legacy filenames for safe migration.</summary>
public static class ScoutStoragePaths
{
    public const string CatalogFileName = "catalog.sqlite";
    public const string MediaFileName = "media.sqlite";
    public const string PreferencesFileName = "preferences.sqlite";
    public const string NativeVectorPrefix = "semantic-native-";

    public const string LegacyIndexFileName = "index.sqlite";
    public const string LegacyWorkGraphSuffix = ".work-graph.sqlite";
    public const string LegacyMftSuffix = ".mft.sqlite";
    public const string LegacyPdfPagesSuffix = ".pdf-pages.sqlite";
    public const string LegacyChangesFileName = "changes.sqlite";
    public const string LegacyContentHashesFileName = "content-hashes.sqlite";
    public const string LegacySemanticJobsFileName = "semantic-jobs.sqlite";
    public const string LegacySemanticMultimodalFileName = "semantic-multimodal.sqlite";
    public const string LegacyTranscriptsFileName = "transcripts.sqlite";
    public const string LegacyQueryPreferencesFileName = "query-preferences.sqlite";
    public const string LegacySemanticFileName = "semantic.sqlite";

    public static string Catalog(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        return Path.Combine(Path.GetFullPath(dataDirectory), CatalogFileName);
    }

    public static string Media(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        return Path.Combine(Path.GetFullPath(dataDirectory), MediaFileName);
    }

    public static string Preferences(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        return Path.Combine(Path.GetFullPath(dataDirectory), PreferencesFileName);
    }

    public static string NativeVectors(string dataDirectory, string profile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profile))).ToLowerInvariant();
        return Path.Combine(Path.GetFullPath(dataDirectory), NativeVectorPrefix + hash + ".sqlite");
    }

    internal static bool IsConsolidatedCatalogPath(string databasePath)
        => Path.GetFileName(Path.GetFullPath(databasePath)).Equals(CatalogFileName, StringComparison.OrdinalIgnoreCase);

    internal static bool IsConsolidatedMediaPath(string databasePath)
        => Path.GetFileName(Path.GetFullPath(databasePath)).Equals(MediaFileName, StringComparison.OrdinalIgnoreCase);
}
