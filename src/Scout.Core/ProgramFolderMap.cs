namespace Scout.Core;

/// <summary>Learns, from the names already in the catalog, which folders belong to programs wherever they were
/// installed: a readme or a page of help says nothing by itself, but the files around it do.</summary>
public sealed class ProgramFolderMap
{
    public static readonly ProgramFolderMap Empty = new([], []);
    const int InstalledLibraries = 3, MinimumFiles = 12;
    const double ProgramShare = 0.7;

    // What can be of either: a text, a page, a table or a drawing without a camera behind it.
    static readonly HashSet<string> Unclear = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".rst", ".html", ".htm", ".mht", ".csv", ".rtf", ".url", ".js", ".mjs", ".css", ".scss",
        ".svg", ".ico", ".png", ".gif", ".bmp", ".webp", ".wav", ".ogg", ".srt", ".vtt"
    };
    // Folders where a person leaves everything together, installers included.
    static readonly HashSet<string> Shelves = new(StringComparer.OrdinalIgnoreCase)
    {
        "downloads", "descargas", "desktop", "escritorio", "documents", "documentos", "pictures", "imágenes", "imagenes",
        "videos", "vídeos", "music", "música", "musica", "onedrive"
    };
    static readonly HashSet<string> Projects = new(StringComparer.OrdinalIgnoreCase)
    { ".csproj", ".sln", ".slnx", ".vcxproj", ".fsproj", ".vbproj", ".sldprt", ".sldasm", ".ino", ".slx", ".ipynb", ".py", ".tex" };

    readonly HashSet<string> installed, mostly;
    ProgramFolderMap(HashSet<string> installed, HashSet<string> mostly) => (this.installed, this.mostly) = (installed, mostly);

    public int Count => installed.Count + mostly.Count;

    /// <summary>Counts the files of each folder. <paramref name="roots"/> are the folders the person chose to search in:
    /// they and whatever is directly on a shelf are never a program's.</summary>
    public static ProgramFolderMap From(IEnumerable<string> paths, IReadOnlyCollection<string> roots)
    {
        ArgumentNullException.ThrowIfNull(paths);ArgumentNullException.ThrowIfNull(roots);
        var chosen = new HashSet<string>(roots.Select(Clean), StringComparer.OrdinalIgnoreCase);
        var folders = new Dictionary<string, Tally>(StringComparer.OrdinalIgnoreCase);
        var byName = folders.GetAlternateLookup<ReadOnlySpan<char>>();
        foreach (string path in paths)
        {
            int cut = path.LastIndexOfAny(['\\', '/']);
            if (cut <= 0) continue;
            var folder = path.AsSpan(0, cut);
            if (!byName.TryGetValue(folder, out var tally)) byName[folder] = tally = new();
            string extension = Path.GetExtension(path);
            tally.Files++;
            if (FileUse.IsDataOfProgram(path.AsSpan(cut + 1), extension)) tally.Data++;
            if (extension.Equals(".dll", StringComparison.OrdinalIgnoreCase)) tally.Libraries++;
            else if (extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)) tally.Programs++;
            else if (Projects.Contains(extension)) tally.Project = true;
        }
        var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var mostly = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, tally) in folders)
        {
            string folder = Clean(name);
            if (tally.Project || chosen.Contains(folder) || Shelves.Contains(folder[(folder.LastIndexOf('\\') + 1)..]) || folder.EndsWith(':')) continue;
            if (tally.Programs > 0 && tally.Libraries >= InstalledLibraries) installed.Add(folder);
            else if (tally.Files >= MinimumFiles && tally.Data >= ProgramShare * tally.Files) mostly.Add(folder);
        }
        return new(installed, mostly);
    }

    /// <summary>Whether a file that could be anybody's lives with a program: in a folder full of its data, or anywhere
    /// below the folder where it was installed. Letters, spreadsheets, PDF and camera photos are never judged by this.</summary>
    public bool Holds(string path)
    {
        if (Count == 0 || !Unclear.Contains(Path.GetExtension(path))) return false;
        string folder = Clean(path);
        int cut = folder.LastIndexOf('\\');
        if (cut <= 0) return false;
        var near = mostly.GetAlternateLookup<ReadOnlySpan<char>>();
        var above = installed.GetAlternateLookup<ReadOnlySpan<char>>();
        if (near.Contains(folder.AsSpan(0, cut))) return true;
        for (; cut > 0; cut = folder.LastIndexOf('\\', cut - 1))
            if (above.Contains(folder.AsSpan(0, cut))) return true;
        return false;
    }

    static string Clean(string path) => path.Replace('/', '\\').TrimEnd('\\');

    sealed class Tally { public int Files, Data, Libraries, Programs; public bool Project; }
}
