namespace Scout.Core;

/// <summary>Which documents Scout reads inside, besides PDF, web pages and the texts it always read.</summary>
public static class DocumentKinds
{
    /// <summary>Documents that keep their images apart from their words are read whatever their images weigh.</summary>
    public const long MaxContainerBytes = 200L * 1024 * 1024;

    // With macros, or as a template or a show, it is the same document inside.
    static readonly Dictionary<string, string> Same = new(StringComparer.OrdinalIgnoreCase)
    {
        [".docm"] = ".docx", [".dotx"] = ".docx", [".dotm"] = ".docx", [".ott"] = ".odt",
        [".pptm"] = ".pptx", [".ppsx"] = ".pptx", [".ppsm"] = ".pptx", [".potx"] = ".pptx", [".potm"] = ".pptx", [".otp"] = ".odp",
        [".xlsm"] = ".xlsx", [".xltx"] = ".xlsx", [".xltm"] = ".xlsx", [".ots"] = ".ods",
        [".dot"] = ".doc", [".pps"] = ".ppt", [".pot"] = ".ppt", [".xlt"] = ".xls", [".mht"] = ".eml", [".mhtml"] = ".eml"
    };

    static readonly HashSet<string> Containers = new(StringComparer.OrdinalIgnoreCase)
    { ".docx", ".odt", ".pptx", ".xlsx", ".ods", ".odp", ".epub", ".doc", ".xls", ".ppt", ".msg" };

    static readonly HashSet<string> Added = new(StringComparer.OrdinalIgnoreCase)
    { ".ods", ".odp", ".epub", ".doc", ".xls", ".ppt", ".msg", ".rtf", ".eml" };

    /// <summary>Plain texts read since 0.14.0. Their version is 1, so the ones already in the index are read too.</summary>
    static readonly HashSet<string> Texts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".text", ".markdown", ".tsv", ".srt", ".vtt", ".lrc", ".ics", ".vcf", ".bib", ".adoc", ".org", ".jsonl", ".ndjson", ".conf", ".properties",
        ".cmd", ".psm1", ".psd1", ".vbs", ".scss", ".sass", ".less", ".mjs", ".cjs", ".lua", ".r", ".dart", ".scala", ".pl", ".vb", ".fs", ".cc", ".cxx", ".hxx",
        ".kts", ".gradle", ".asm", ".proto", ".graphql", ".diff", ".patch"
    };

    /// <summary>The usual extension of this kind of document: «.docx» for «.docm», the same one when there is no other.</summary>
    public static string Usual(string extension) => Same.GetValueOrDefault(extension, extension).ToLowerInvariant();

    /// <summary>What Scout shows as text, because it does not draw it.</summary>
    public static bool ShownAsText(string path) => Path.GetExtension(path) is { Length: > 0 } extension
        && (Texts.Contains(extension) || Usual(extension) is ".ods" or ".odp" or ".epub" or ".msg" or ".rtf" or ".eml");

    internal static bool IsText(string extension) => Texts.Contains(extension);
    internal static bool IsAdded(string extension) => Added.Contains(Usual(extension));
    internal static bool IsContainer(string extension) => Containers.Contains(Usual(extension));
    internal static long Limit(string path) => IsContainer(Path.GetExtension(path)) ? MaxContainerBytes : ContentReader.MaxFileBytes;
}
