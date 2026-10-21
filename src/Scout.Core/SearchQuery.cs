using System.Text;
using System.Text.RegularExpressions;

namespace Scout.Core;

/// <summary>Locale-independent search contract. Aliases are syntax, never encoder input.
/// Unknown prefixes and quoted tokens remain literal; multiple filters intersect.</summary>
public sealed record SearchQuery(string Text, IReadOnlyList<SearchFilter> Filters)
{
    static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["type"] = "type",
        ["tipo"] = "type",
        ["typ"] = "type",
        ["ext"] = "ext",
        ["extension"] = "ext",
        ["extensión"] = "ext",
        ["erweiterung"] = "ext",
        ["in"] = "in",
        ["en"] = "in",
        ["dans"] = "in",
        ["em"] = "in",
        ["code"] = "code",
        ["codigo"] = "code",
        ["código"] = "code",
        ["codice"] = "code",
        ["image"] = "image",
        ["imagen"] = "image",
        ["imagem"] = "image",
        ["bild"] = "image",
        ["text"] = "text",
        ["texto"] = "text",
        ["texte"] = "text",
        ["audio"] = "audio",
        ["sonido"] = "audio",
        ["son"] = "audio",
        ["video"] = "video",
        ["vídeo"] = "video",
        ["document"] = "document",
        ["documento"] = "document",
        ["dokument"] = "document",
        ["pdf"] = "pdf",
        ["app"] = "apps",
        ["apps"] = "apps",
        ["aplicacion"] = "apps",
        ["aplicación"] = "apps",
        ["application"] = "apps",
        ["command"] = "system",
        ["comando"] = "system",
        ["commande"] = "system",
        ["befehl"] = "system",
        ["web"] = "web",
        ["internet"] = "web",
        ["file"] = "files",
        ["archivo"] = "files",
        ["fichier"] = "files",
        ["datei"] = "files"
    };
    static readonly Dictionary<string, string[]> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        ["code"] = [".cs", ".rs", ".cpp", ".c", ".h", ".hpp", ".py", ".js", ".jsx", ".ts", ".tsx", ".java", ".kt", ".go", ".swift", ".ps1", ".sh", ".sql", ".ipynb", ".html", ".css", ".xaml", ".vue", ".svelte", ".rb", ".php", ".m", ".ino"],
        ["image"] = [".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff", ".gif", ".webp", ".heic"],
        ["text"] = [".txt", ".md", ".rst", ".log", ".csv"],
        ["audio"] = [".wav", ".mp3", ".m4a", ".flac", ".ogg", ".aac", ".wma", ".opus"],
        ["video"] = [".mp4", ".mkv", ".mov", ".avi", ".webm", ".wmv", ".m4v"],
        ["document"] = [".pdf", ".txt", ".doc", ".docx", ".rtf", ".odt", ".md", ".tex", ".csv", ".xlsx", ".pptx"],
        ["pdf"] = [".pdf"]
    };
    public bool HasFilters => Filters.Count != 0;
    public string? Target => Filters.LastOrDefault(f => f.Kind == "target")?.Value;
    public bool CodeOnly => Filters.Any(f => f.Kind == "type" && f.Value == "code");
    public static bool IsCode(string path) => Types["code"].Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
    public static SearchQuery Parse(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Length > 16_384) throw new ArgumentException("Consulta demasiado larga.", nameof(input));
        var filters = new List<SearchFilter>(); var text = new StringBuilder();
        // Quoted values may contain spaces. A fully quoted token is always literal.
        foreach (Match match in Regex.Matches(input, "(?:[^\\s\"]|\"[^\"]*\")+", RegexOptions.CultureInvariant))
        {
            string token = match.Value; int colon = token.IndexOf(':');
            if (!token.StartsWith('"') && colon > 1 && Aliases.TryGetValue(token[..colon], out var kind))
            {
                string value = token[(colon + 1)..].Trim('"');
                if (kind is "type" or "ext" or "in")
                {
                    if (value.Length > 0)
                    {
                        if (kind == "type") value = CanonicalType(value);
                        if (kind != "type" || Types.ContainsKey(value) || Regex.IsMatch(value, @"^\.?[a-zA-Z0-9]{1,12}$"))
                        { filters.Add(new(kind, value)); continue; }
                    }
                }
                else
                {
                    filters.Add(new(kind is "apps" or "system" or "web" or "files" ? "target" : "type", kind));
                    if (value.Length > 0) { if (text.Length > 0) text.Append(' '); text.Append(value); }
                    continue;
                }
            }
            if (text.Length > 0) text.Append(' '); text.Append(token);
        }
        return new(text.ToString().Trim(), filters.AsReadOnly());
    }
    static string CanonicalType(string value)
    {
        value = value.ToLowerInvariant();
        return Aliases.TryGetValue(value, out var canonical) && Types.ContainsKey(canonical) ? canonical : value;
    }
    public bool Matches(string path)
    {
        foreach (var filter in Filters)
        {
            if (filter.Kind == "target") continue;
            if (filter.Kind == "in")
            {
                // Absolute roots use path boundaries; relative fragments use directory segments.
                if (Path.IsPathFullyQualified(filter.Value))
                { if (!ContentAccessPolicy.IsWithin(path, filter.Value)) return false; }
                else if (!(Path.GetDirectoryName(path) ?? "").Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    .Contains(filter.Value, StringComparer.OrdinalIgnoreCase)) return false;
            }
            else
            {
                var extension = Path.GetExtension(path);
                if (filter.Kind == "type" && Types.TryGetValue(filter.Value, out var extensions))
                { if (!extensions.Contains(extension, StringComparer.OrdinalIgnoreCase)) return false; }
                else if (!extension.Equals("." + filter.Value.TrimStart('.'), StringComparison.OrdinalIgnoreCase)) return false;
            }
        }
        return true;
    }
}
public sealed record SearchFilter(string Kind, string Value);
