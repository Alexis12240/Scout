namespace Scout.Core;

/// <summary>Tells what a person keeps (documents, photos, music, projects) from what programs leave on the disk (data,
/// caches, languages, temporary files). It never hides anything: it only decides what goes last. Asking for an
/// extension, for that type or for the exact name still brings those files first.</summary>
public static class FileUse
{
    static readonly HashSet<string> Personal = new(StringComparer.OrdinalIgnoreCase)
    {
        // Documents, books and mail
        ".pdf", ".doc", ".docx", ".docm", ".dotx", ".odt", ".rtf", ".txt", ".md", ".markdown", ".rst", ".tex", ".pages", ".wps",
        ".xls", ".xlsx", ".xlsm", ".xlsb", ".ods", ".csv", ".numbers", ".ppt", ".pptx", ".pptm", ".ppsx", ".odp", ".key", ".one",
        ".epub", ".mobi", ".azw3", ".djvu", ".xps", ".eml", ".msg", ".pst", ".ost", ".ics", ".vcf", ".srt", ".vtt", ".html", ".htm", ".mht", ".url", ".gdoc", ".gsheet", ".gslides",
        // Pictures and design
        ".png", ".jpg", ".jpeg", ".jfif", ".bmp", ".tif", ".tiff", ".gif", ".webp", ".heic", ".heif", ".avif", ".svg", ".ico", ".raw", ".cr2", ".cr3", ".nef", ".arw", ".dng", ".orf", ".rw2",
        ".psd", ".ai", ".eps", ".indd", ".xd", ".fig", ".sketch", ".cdr", ".kra", ".xcf", ".afphoto", ".afdesign", ".clip", ".procreate", ".drawio", ".vsdx", ".vsd",
        // Sound and video
        ".wav", ".mp3", ".m4a", ".flac", ".ogg", ".oga", ".aac", ".wma", ".opus", ".aiff", ".aif", ".mid", ".midi", ".amr",
        ".mp4", ".mkv", ".mov", ".avi", ".webm", ".wmv", ".m4v", ".mpg", ".mpeg", ".flv", ".3gp", ".m2ts", ".mts", ".vob",
        ".flp", ".als", ".logicx", ".aup3", ".prproj", ".aep", ".drp", ".veg", ".kdenlive",
        // Archives and installers
        ".zip", ".rar", ".7z", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".iso", ".img", ".exe", ".msi", ".msix", ".appx", ".apk", ".dmg", ".torrent",
        // Engineering, science and data a person makes
        ".dwg", ".dxf", ".dwf", ".sldprt", ".sldasm", ".slddrw", ".ipt", ".iam", ".idw", ".f3d", ".f3z", ".step", ".stp", ".iges", ".igs", ".stl", ".3mf", ".fbx", ".blend", ".skp", ".3dm", ".gcode", ".rvt", ".rfa", ".catpart", ".catproduct", ".prt", ".asm",
        ".kicad_pro", ".kicad_sch", ".kicad_pcb", ".sch", ".brd", ".pcbdoc", ".schdoc", ".gbr", ".dsn", ".pdsprj", ".ewprj", ".asc", ".ms14",
        ".slx", ".mdl", ".mat", ".mlx", ".fig", ".sav", ".spv", ".dta", ".rdata", ".rds", ".opj", ".opju", ".nb", ".cdf", ".hsc", ".apwz", ".bkp", ".mcdx", ".xmcd", ".ggb", ".accdb", ".mdb", ".parquet",
        ".ap17", ".ap18", ".ap19", ".acd", ".rss", ".vi", ".lvproj",
        // Projects and code; data files such as .json are left out on purpose
        ".cs", ".fs", ".vb", ".py", ".pyw", ".ipynb", ".rs", ".ts", ".tsx", ".js", ".jsx", ".mjs", ".vue", ".svelte", ".css", ".scss",
        ".cpp", ".cc", ".cxx", ".c", ".h", ".hpp", ".ino", ".m", ".r", ".rmd", ".jl", ".java", ".go", ".kt", ".swift", ".rb", ".php", ".dart", ".lua", ".scala", ".asm", ".s", ".v", ".vhd", ".vhdl", ".sv",
        ".sql", ".sh", ".ps1", ".bat", ".cmd", ".ahk", ".xaml", ".csproj", ".fsproj", ".vbproj", ".sln", ".slnx", ".code-workspace", ".hlsl", ".glsl", ".shader", ".unity", ".uproject", ".godot"
    };
    static readonly HashSet<string> KnownNames = new(StringComparer.OrdinalIgnoreCase) { "readme", "makefile", "dockerfile", "notas", "notes", "todo" };
    // What a program ships next to itself, whatever its extension.
    static readonly string[] ProgramPapers = ["license", "licence", "copying", "notice", "changelog", "third-party", "thirdparty", "third_party"];
    static readonly string[] ProgramFolders =
    [
        "\\appdata\\", "\\programdata\\", "\\program files\\", "\\program files (x86)\\", "\\$recycle.bin\\", "\\system volume information\\",
        "\\cache\\", "\\caches\\", "\\code cache\\", "\\gpucache\\", "\\locale\\", "\\locales\\", "\\lang\\", "\\i18n\\"
    ];

    // Inside AppData, where messages and mail leave what the person received or opened.
    static readonly string[] Received = ["\\transfers\\", "\\attachments\\", "\\downloads\\", "\\content.outlook\\"];

    static volatile ProgramFolderMap programFolders = ProgramFolderMap.Empty;

    /// <summary>What the catalog showed about its folders. It is replaced whole when the catalog changes.</summary>
    public static ProgramFolderMap ProgramFolderMap { get => programFolders; set => programFolders = value ?? ProgramFolderMap.Empty; }

    /// <summary>A file that nobody makes by hand, only by what it is called.</summary>
    internal static bool IsDataOfProgram(ReadOnlySpan<char> title, string extension)
        => extension.Length <= 1 ? !KnownNames.GetAlternateLookup<ReadOnlySpan<char>>().Contains(title) : !Personal.Contains(extension);

    /// <summary>True for a file that belongs to a program and not to a person. Only the folders below <paramref name="root"/>
    /// tell: whoever chose that folder to search in it already said that it is theirs. A hit knows its root only by name,
    /// so the name alone is enough.</summary>
    public static bool IsProgramFile(string path, string? root = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string title = path[(path.LastIndexOfAny(['\\', '/']) + 1)..];
        string extension = Path.GetExtension(title), stem = Path.GetFileNameWithoutExtension(title);
        if (IsDataOfProgram(title, extension) || programFolders.Holds(path)) return true;
        foreach (string paper in ProgramPapers)
            if (stem.StartsWith(paper, StringComparison.OrdinalIgnoreCase) && (stem.Length == paper.Length || !char.IsLetter(stem[paper.Length])) && extension is "" or ".txt" or ".md" or ".html" or ".rtf")
                return true;
        if (DocumentNameRanking.IsGeneratedNoise(title, path)) return true;
        string folders = path.Replace('/', '\\');
        int below = Below(folders, root);
        ReadOnlySpan<char> tell = folders.AsSpan(below);
        foreach (string folder in ProgramFolders)
            if (tell.Contains(folder, StringComparison.OrdinalIgnoreCase) && !(folder == "\\appdata\\" && WasReceived(tell))) return true;
        if (below > 0) return false;
        return folders.Length > 11 && folders[1] == ':' && folders.AsSpan(2).StartsWith("\\windows\\", StringComparison.OrdinalIgnoreCase);
    }

    static bool WasReceived(ReadOnlySpan<char> folders)
    {
        foreach (string folder in Received)
            if (folders.Contains(folder, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>Where the part of the path below the root begins, at its separator. A whole drive leaves everything to look at.</summary>
    static int Below(string path, string? root)
    {
        if (string.IsNullOrEmpty(root)) return 0;
        string chosen = root.Replace('/', '\\').TrimEnd('\\');
        if (chosen.Length == 0 || chosen.EndsWith(':')) return 0;
        if (chosen.Contains('\\')) return path.StartsWith(chosen + "\\", StringComparison.OrdinalIgnoreCase) ? chosen.Length : 0;
        int at = path.IndexOf("\\" + chosen + "\\", StringComparison.OrdinalIgnoreCase);
        return at < 0 ? 0 : at + 1 + chosen.Length;
    }

    /// <summary>Whether <paramref name="query"/> asks for this kind of file, so that it competes like any other.</summary>
    public static bool AskedFor(string query) => DocumentNameRanking.QueryMentionsExtension(query) || DocumentNameRanking.QueryTargetsCode(query);

    /// <summary>A program's file that <paramref name="query"/> did not ask for: it goes after everything else. Typing its
    /// whole name counts as asking; one loose word does not ("agua" for agua.json).</summary>
    public static bool GoesLast(string title, string path, string? root, string query, bool askedFor)
        => !askedFor && IsProgramFile(path, root) && (!Named(title, query) || DocumentNameRanking.IsGeneratedNoise(title, path));

    static bool Named(string title, string query)
    {
        string typed = query.Trim();
        return title.Equals(typed, StringComparison.OrdinalIgnoreCase)
            || typed.AsSpan().IndexOfAny(" _-") > 0 && !DocumentNameRanking.IsObscureExtension(title) && DocumentNameRanking.ExactAsTyped(title, typed);
    }

    /// <summary>Keeps the places of a search by meaning for what a person keeps: a program's file is still found by its
    /// name and its words. It also saves opening each of those files to check permissions.</summary>
    public static Func<string, bool> Meant(string query, bool filtered, Func<string, bool> canAdmit, Func<string, string?>? rootOf = null)
        => filtered || AskedFor(query) ? canAdmit : path => !IsProgramFile(path, rootOf?.Invoke(path)) && canAdmit(path);
}
