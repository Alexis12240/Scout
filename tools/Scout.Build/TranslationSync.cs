using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Scout.Build;

internal static class TranslationSync
{
    internal sealed class TranslationCatalog
    {
        [JsonPropertyName("schemaVersion")]
        public int SchemaVersion { get; set; } = 1;

        [JsonPropertyName("languages")]
        public List<string> Languages { get; set; } = ["es-MX", "en-US"];

        [JsonPropertyName("entries")]
        public List<TranslationEntry> Entries { get; set; } = [];
    }

    internal sealed class TranslationEntry
    {
        [JsonPropertyName("key")]
        public string Key { get; set; } = "";

        [JsonPropertyName("field")]
        public string Field { get; set; } = "";

        [JsonPropertyName("scope")]
        public string Scope { get; set; } = "Scout.App";

        [JsonPropertyName("es-MX")]
        public string EsMx { get; set; } = "";

        [JsonPropertyName("en-US")]
        public string EnUs { get; set; } = "";
    }

    static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    static readonly Regex UiStringLineRegex = new(
        @"^\s*public static readonly UiString (?<field>[A-Za-z0-9_]+)\s*=\s*S\(""(?<key>[^""]+)"",\s*""(?<es>(?:[^""\\]|\\.)*)"",\s*""(?<en>(?:[^""\\]|\\.)*)""\);\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    static readonly Regex PlaceholderRegex = new(
        @"\{(\d+)(,-?\d+)?(:[^}]*)?\}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static int Run(string repoRoot, string[] args)
    {
        bool exportFromCs = args.Any(a => string.Equals(a, "--export-from-cs", StringComparison.OrdinalIgnoreCase));
        bool checkOnly = args.Any(a => string.Equals(a, "--check", StringComparison.OrdinalIgnoreCase));
        foreach (string arg in args)
        {
            if (!arg.Equals("--export-from-cs", StringComparison.OrdinalIgnoreCase) &&
                !arg.Equals("--check", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException($"Opción desconocida en sync-translations: {arg}");
            }
        }

        string jsonPath = Path.Combine(repoRoot, "src", "Scout.Core", "Localization", "translations.json");
        string csPath = Path.Combine(repoRoot, "src", "Scout.Core", "Textos", "UiStrings.cs");
        string docPath = Path.Combine(repoRoot, "docs", "TRADUCCIONES.md");

        TranslationCatalog catalog;
        if (exportFromCs)
        {
            catalog = ExportCatalogFromUiStrings(csPath);
            ValidateCatalog(catalog);
            WriteJson(jsonPath, catalog);
            Console.WriteLine($"Exportadas {catalog.Entries.Count} entradas a {jsonPath}");
        }
        else
        {
            if (!File.Exists(jsonPath))
            {
                throw new FileNotFoundException("No existe la base única de traducciones.", jsonPath);
            }
            catalog = JsonSerializer.Deserialize<TranslationCatalog>(File.ReadAllText(jsonPath, Encoding.UTF8))
                ?? throw new InvalidDataException("translations.json inválido.");
            ValidateCatalog(catalog);
        }

        string expectedCs = RenderUiStringsCs(catalog);
        if (checkOnly)
        {
            string actualCs = File.Exists(csPath) ? NormalizeNewlines(File.ReadAllText(csPath, Encoding.UTF8)) : "";
            if (!string.Equals(actualCs, expectedCs, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("src/Scout.Core/Textos/UiStrings.cs no coincide con translations.json. Ejecuta: dotnet run --project tools/Scout.Build -- sync-translations");
            }
            if (File.Exists(docPath))
            {
                string doc = NormalizeNewlines(File.ReadAllText(docPath, Encoding.UTF8));
                string expectedDoc = UpdateTranslationDoc(doc, catalog);
                if (!string.Equals(doc, expectedDoc, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("docs/TRADUCCIONES.md no coincide con translations.json. Ejecuta: dotnet run --project tools/Scout.Build -- sync-translations");
                }
            }
            Console.WriteLine($"Sincronización verificada: {catalog.Entries.Count} claves en translations.json == UiStrings.cs.");
            return 0;
        }

        File.WriteAllText(csPath, expectedCs, new UTF8Encoding(false));
        Console.WriteLine($"Generado {csPath} ({catalog.Entries.Count} claves)");

        if (File.Exists(docPath))
        {
            string currentDoc = NormalizeNewlines(File.ReadAllText(docPath, Encoding.UTF8));
            string updatedDoc = UpdateTranslationDoc(currentDoc, catalog);
            File.WriteAllText(docPath, updatedDoc, new UTF8Encoding(false));
            Console.WriteLine($"Actualizado índice en {docPath}");
        }

        return 0;
    }

    static TranslationCatalog ExportCatalogFromUiStrings(string csPath)
    {
        var catalog = new TranslationCatalog();
        foreach (string rawLine in File.ReadLines(csPath, Encoding.UTF8))
        {
            Match match = UiStringLineRegex.Match(rawLine);
            if (!match.Success)
            {
                continue;
            }
            string key = match.Groups["key"].Value;
            catalog.Entries.Add(new TranslationEntry
            {
                Key = key,
                Field = match.Groups["field"].Value,
                Scope = InferScope(key),
                EsMx = UnescapeCSharpString(match.Groups["es"].Value),
                EnUs = UnescapeCSharpString(match.Groups["en"].Value)
            });
        }
        return catalog;
    }

    static string InferScope(string key)
    {
        if (key.StartsWith("Setup.", StringComparison.Ordinal)) return "Scout.Setup";
        if (key.StartsWith("KeyBridge.", StringComparison.Ordinal)) return "Scout.KeyBridge";
        if (key.StartsWith("Command.", StringComparison.Ordinal) ||
            key.StartsWith("Category.", StringComparison.Ordinal) ||
            key.StartsWith("Kind.", StringComparison.Ordinal) ||
            key.StartsWith("Phase.", StringComparison.Ordinal) ||
            key.StartsWith("ResultGroup.", StringComparison.Ordinal) ||
            key.StartsWith("PdfEvidence.", StringComparison.Ordinal) ||
            key.StartsWith("Hotkey.", StringComparison.Ordinal) ||
            key.StartsWith("Media.", StringComparison.Ordinal) ||
            key.StartsWith("Core.", StringComparison.Ordinal))
        {
            return "Scout.Core";
        }
        return "Scout.App";
    }

    internal static void ValidateCatalog(TranslationCatalog catalog)
    {
        if (catalog.SchemaVersion != 1)
        {
            throw new InvalidDataException($"SchemaVersion no compatible: {catalog.SchemaVersion}");
        }
        if (!catalog.Languages.SequenceEqual(["es-MX", "en-US"]))
        {
            throw new InvalidDataException("Languages debe ser [\"es-MX\", \"en-US\"].");
        }
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        var seenFields = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in catalog.Entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Key))
                throw new InvalidDataException("Entrada sin key en translations.json.");
            if (string.IsNullOrWhiteSpace(entry.Field) || !Regex.IsMatch(entry.Field, @"^[A-Za-z_][A-Za-z0-9_]*$"))
                throw new InvalidDataException($"Nombre de campo C# inválido para '{entry.Key}': '{entry.Field}'.");
            if (!seenKeys.Add(entry.Key))
                throw new InvalidDataException($"Clave duplicada en translations.json: '{entry.Key}'.");
            if (!seenFields.Add(entry.Field))
                throw new InvalidDataException($"Campo C# duplicado en translations.json: '{entry.Field}'.");
            if (string.IsNullOrEmpty(entry.EsMx) || string.IsNullOrEmpty(entry.EnUs))
                throw new InvalidDataException($"Texto vacío para '{entry.Key}'.");
            ValidatePlaceholders(entry);
        }
    }

    static void ValidatePlaceholders(TranslationEntry entry)
    {
        static string[] Extract(string text) => PlaceholderRegex
            .Matches(text.Replace("{{", "").Replace("}}", ""))
            .Select(m => m.Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(v => v, StringComparer.Ordinal)
            .ToArray();

        if (!Extract(entry.EsMx).SequenceEqual(Extract(entry.EnUs), StringComparer.Ordinal))
        {
            throw new InvalidDataException($"Marcadores de formato distintos entre es-MX y en-US en '{entry.Key}'.");
        }

        foreach (string langText in new[] { entry.EsMx, entry.EnUs })
        {
            if (Extract(langText).Length > 0)
            {
                _ = string.Format(CultureInfo.InvariantCulture, langText, Enumerable.Range(0, 24).Select(i => (object)i).ToArray());
            }
        }
    }

    static void WriteJson(string path, TranslationCatalog catalog)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string json = NormalizeNewlines(JsonSerializer.Serialize(catalog, JsonOptions)) + "\n";
        File.WriteAllText(path, json, new UTF8Encoding(false));
    }

    static string RenderUiStringsCs(TranslationCatalog catalog)
    {
        var sb = new StringBuilder();
        sb.Append("// Auto-generated from src/Scout.Core/Localization/translations.json by \"Scout.Build sync-translations\".\n");
        sb.Append("// Do not edit this file directly: update translations.json and run Scout.Build sync-translations.\n");
        sb.Append("#nullable enable\n\n");
        sb.Append("namespace Scout.Core;\n\n");
        sb.Append("public static partial class UiStrings\n");
        sb.Append("{\n");
        foreach (var entry in catalog.Entries)
        {
            sb.Append("    public static readonly UiString ");
            sb.Append(entry.Field);
            sb.Append("=S(\"");
            sb.Append(EscapeCSharpString(entry.Key));
            sb.Append("\",\"");
            sb.Append(EscapeCSharpString(entry.EsMx));
            sb.Append("\",\"");
            sb.Append(EscapeCSharpString(entry.EnUs));
            sb.Append("\");\n");
        }
        sb.Append("}\n");
        return sb.ToString();
    }

    static string UpdateTranslationDoc(string markdown, TranslationCatalog catalog)
    {
        const string beginMarker = "<!-- BEGIN_TRANSLATION_INDEX -->";
        const string endMarker = "<!-- END_TRANSLATION_INDEX -->";
        int start = markdown.IndexOf(beginMarker, StringComparison.Ordinal);
        int end = markdown.IndexOf(endMarker, StringComparison.Ordinal);
        if (start < 0 || end < 0 || end <= start)
        {
            return markdown;
        }

        var body = new StringBuilder();
        body.Append(beginMarker).Append('\n');
        body.Append($"**Total de claves sincronizadas:** {catalog.Entries.Count} (`es-MX` / `en-US`)  \n");
        foreach (var group in catalog.Entries.GroupBy(e => e.Scope).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            body.Append($"- `{group.Key}`: {group.Count()} claves\n");
        }
        body.Append('\n');
        body.Append("| Clave | Ámbito | Campo C# | `es-MX` | `en-US` |\n");
        body.Append("|---|---|---|---|---|\n");
        foreach (var entry in catalog.Entries)
        {
            body.Append("| `").Append(EscapeMarkdownCell(entry.Key))
                .Append("` | `").Append(EscapeMarkdownCell(entry.Scope))
                .Append("` | `").Append(EscapeMarkdownCell(entry.Field))
                .Append("` | ").Append(EscapeMarkdownCell(entry.EsMx))
                .Append(" | ").Append(EscapeMarkdownCell(entry.EnUs))
                .Append(" |\n");
        }
        body.Append(endMarker);

        return markdown[..start] + body + markdown[(end + endMarker.Length)..];
    }

    static string EscapeMarkdownCell(string value)
        => value.Replace("\\", "\\\\")
            .Replace("|", "\\|")
            .Replace("\r", "")
            .Replace("\n", "<br>");

    static string NormalizeNewlines(string value) => value.Replace("\r\n", "\n");

    static string EscapeCSharpString(string value)
    {
        var sb = new StringBuilder(value.Length + 8);
        foreach (char c in value)
        {
            sb.Append(c switch
            {
                '\\' => "\\\\",
                '"' => "\\\"",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                '\0' => "\\0",
                _ => c.ToString()
            });
        }
        return sb.ToString();
    }

    static string UnescapeCSharpString(string value)
    {
        var sb = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c != '\\' || i + 1 >= value.Length)
            {
                sb.Append(c);
                continue;
            }
            char next = value[++i];
            sb.Append(next switch
            {
                '\\' => '\\',
                '"' => '"',
                'n' => '\n',
                'r' => '\r',
                't' => '\t',
                '0' => '\0',
                'u' when i + 4 < value.Length && int.TryParse(value.Substring(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code) => SkipHex(ref i, 4, (char)code),
                _ => throw new InvalidDataException($"Escape C# no soportado: \\{next}")
            });
        }
        return sb.ToString();
    }

    static char SkipHex(ref int index, int count, char value)
    {
        index += count;
        return value;
    }
}
