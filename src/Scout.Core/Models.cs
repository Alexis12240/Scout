using System.Text.Json;
namespace Scout.Core;
public record Hit(string Title, string Path, string Project, string Preview, string Kind);
public record IndexProgress(int Scanned, int Updated, int Errors, string Current);
public sealed class ScoutSettings
{
    public Dictionary<string,PdfViewPosition> PdfPositions { get; set; } = new();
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
    public string BrandShape { get; set; } = "Scout";
    public int IdentityVersion { get; set; }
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
    public static ScoutSettings Load(string? directory=null)
    {
        directory??=DataDirectory;
        Directory.CreateDirectory(directory);
        var file = System.IO.Path.Combine(directory, "settings.json");
        ScoutSettings value;
        try{value=File.Exists(file)?JsonSerializer.Deserialize<ScoutSettings>(File.ReadAllText(file))??new():new();}
        catch(JsonException){
            File.Copy(file,file+".invalid-"+DateTime.UtcNow.ToString("yyyyMMddHHmmss"),true);
            var backup=file+".bak";try{value=File.Exists(backup)?JsonSerializer.Deserialize<ScoutSettings>(File.ReadAllText(backup))??new():new();}catch(JsonException){value=new();}
            File.WriteAllText(file,JsonSerializer.Serialize(value));
        }
        if(value.IdentityVersion<1){value.BrandShape="Scout";value.IdentityVersion=1;}
        return value;
    }
    public void Save(string? directory=null)
    {
        directory??=DataDirectory;
        Directory.CreateDirectory(directory);
        var file = System.IO.Path.Combine(directory, "settings.json");
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        if(File.Exists(file))File.Copy(file,file+".bak",true);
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
    public static bool IsQuestion(string input)
    {
        var value=Ranking.Normalize(input.Trim()).TrimStart('¿','?');
        return new[]{"que es ","que significa ","que son ","como ","por que ","cuando ","donde ","what is ","what does ","how ","why ","where ","who is "}.Any(value.StartsWith);
    }
    public static string? ToContentFts(string input)
    {
        var words=System.Text.RegularExpressions.Regex.Matches(input,@"[\p{L}\p{N}_]+").Select(m=>m.Value).Take(16).ToArray();
        return words.Length==0?null:string.Join(" AND ",words.Select(w=>"\""+w+"\""+(w.Length>=4?"*":"")));
    }
    public static string? ToHybridFts(string input)
    {
        var words=System.Text.RegularExpressions.Regex.Matches(input,@"[\p{L}\p{N}_]+").Select(m=>m.Value).Take(16).ToArray();
        return words.Length==0?null:string.Join(" AND ",words.Select(w=>"(({name path} : ("+ToFts(w)+")) OR (body : ("+ToContentFts(w)+")))"));
    }
    public static string Google(string input) => "https://www.google.com/search?hl=es&q=" + Uri.EscapeDataString(input.Trim());
    public static bool IsWeb(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == "https" || uri.Scheme == "http");
}
