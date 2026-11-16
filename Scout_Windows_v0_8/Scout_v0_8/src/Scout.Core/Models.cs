using System.Text.Json;
namespace Scout.Core;
public record Hit(string Title, string Path, string Project, string Preview, string Kind);
public record IndexProgress(int Scanned, int Updated, int Errors, string Current);
public sealed class ScoutSettings
{
    public List<Favorite> Favorites { get; set; } = [];
    public bool UseWindowsKey { get; set; }
    public bool StartWithWindows { get; set; }
    public string SemanticMode { get; set; } = "Economico";
    public string SemanticScope { get; set; } = "Todo";
    public string SemanticDevice { get; set; } = "Auto";
    public bool AutomaticFavorites { get; set; } = true;
    public List<UsageItem> UsageHistory { get; set; } = [];
    public List<string> HiddenSuggestions { get; set; } = [];
    public string MonitorMode { get; set; } = "Cursor";
    public double WindowLeft { get; set; } = -100000;
    public double WindowTop { get; set; } = -100000;
    public double WindowWidth { get; set; } = 750;
    public double WindowHeight { get; set; } = 510;
    public List<string> ExcludedFolders { get; set; } = [];
    public List<string> Roots { get; set; } = [];
    public uint HotkeyModifiers { get; set; } = 3;
    public uint HotkeyKey { get; set; } = 32;
    public string Typeface { get; set; } = "Inter";
    public string IconPack { get; set; } = "Lucide";
    public string BrandShape { get; set; } = "Destello";
    public string BrandColor { get; set; } = "ShellCyan";
    public Dictionary<string,string> IconOverrides { get; set; } = new();
    public bool SemanticEnabled { get; set; } = false;
    public bool UseBackdrop { get; set; } = false;
    public int BackdropTint { get; set; } = 50;
    public bool CompactLauncher { get; set; } = true;
    public bool SmoothScrolling { get; set; } = true;
    public List<string> RecentPaths { get; set; } = [];
    public Dictionary<string,int> UseCounts { get; set; } = new();
    public static string DataDirectory => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Scout");
    public static ScoutSettings Load()
    {
        Directory.CreateDirectory(DataDirectory);
        var file = System.IO.Path.Combine(DataDirectory, "settings.json");
        return File.Exists(file) ? JsonSerializer.Deserialize<ScoutSettings>(File.ReadAllText(file)) ?? new() : new();
    }
    public void Save()
    {
        Directory.CreateDirectory(DataDirectory);
        var file = System.IO.Path.Combine(DataDirectory, "settings.json");
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(file + ".tmp", file, true);
    }
}
public static class Queries
{
    public static string? ToFts(string input)
    {
        var words = System.Text.RegularExpressions.Regex.Matches(input, @"[\p{L}\p{N}_]+")
            .Select(m => m.Value).Take(16).ToArray();
        return words.Length == 0 ? null : string.Join(" AND ", words.Select(w => "\"" + w + "\"*"));
    }
    public static string Google(string input) => "https://www.google.com/search?hl=es&q=" + Uri.EscapeDataString(input.Trim());
    public static bool IsWeb(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == "https" || uri.Scheme == "http");
}
