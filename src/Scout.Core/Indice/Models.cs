using System.Text.Json;
using System.Text.RegularExpressions;
namespace Scout.Core;
public record Hit(string Title, string Path, string Project, string Preview, string Kind)
{
    // FTS phrase evidence, never inferred from a title or a truncated excerpt.
    public bool PhraseMatch { get; init; }
    public MediaEvidence? Media { get; init; }
    public CodeLocation? Code {get;init;}
    // Optional UTC file timestamp ticks carried from catalog/media stores for soft temporal ranking (0 = unknown/neutral).
    public long StampUtcTicks { get; init; }
}
public record IndexProgress(int Scanned, int Updated, int Errors, string Current, int Completed=0, int Total=0, bool Estimated=false);
/// <summary>A word of the user that does several things.</summary>
public sealed class OrderMode
{
    public string Name { get; set; } = "";
    /// <summary>The orders, as they would be asked for.</summary>
    public string Does { get; set; } = "";
}

public sealed class ScoutSettings
{
    public MediaOptions Media { get; set; } = new();
    /// <summary>Speech model id from <see cref="ModelCatalog"/>, or "auto": the best installed
    /// model the hardware runs well.</summary>
    public string SpeechModel { get; set; } = ModelCatalog.Automatic;
    /// <summary>Where downloaded models live.</summary>
    public static string ModelsDirectory => Path.Combine(DataDirectory, "models");
    /// <summary>Where auto-provisioned native runtimes (CUDA, PDFium) live.</summary>
    public static string RuntimesDirectory => Path.Combine(DataDirectory, "runtimes");
    public bool AutoProvisionCuda { get; set; } = true;
    public Dictionary<string,PdfViewPosition> PdfPositions { get; set; } = new();
    public List<Favorite> Favorites { get; set; } = [];
    public bool UseWindowsKey { get; set; }
    /// <summary>With the Windows key: held, Scout listens.</summary>
    public bool HoldWindowsToTalk { get; set; } = true;
    /// <summary>The copy of Scout that already offered to answer the Windows key over administrator windows.</summary>
    public string KeyBridgeOfferedTo { get; set; } = "";
    public bool StartWithWindows { get; set; }
    public bool NtfsSetupExplained { get; set; }
    public bool NtfsRuntimeAuthorizationAttempted { get; set; }
    public string SemanticMode { get; set; } = SemanticModes.Economy;
    public string SemanticScope { get; set; } = SemanticScopes.All;
    public string SemanticDevice { get; set; } = "Auto";
    public string SemanticBackend { get; set; } = "Pytorch";
    public string SemanticNativeDevice { get; set; } = "Auto";
    public string SemanticNativeRuntimePath { get; set; } = "";
    public string SemanticNativeModelPath { get; set; } = "";
    public bool AutomaticFavorites { get; set; } = true;
    public bool ShowLastOpened { get; set; } = true;
    public List<UsageItem> UsageHistory { get; set; } = [];
    public List<string> HiddenSuggestions { get; set; } = [];
    public string MonitorMode { get; set; } = MonitorModes.Cursor;
    public double WindowLeft { get; set; } = -100000;
    public double WindowTop { get; set; } = -100000;
    public double WindowWidth { get; set; } = 750;
    public double WindowHeight { get; set; } = 510;
    public List<string> ExcludedFolders { get; set; } = [];
    public List<string> Roots { get; set; } = [];
    public uint HotkeyModifiers { get; set; } = 3;
    public uint HotkeyKey { get; set; } = 32;
    /// <summary>Only the shortcuts that the user changed or added; <see cref="ShortcutMap"/> has the rest.</summary>
    public List<ShortcutBinding> Shortcuts { get; set; } = [];
    public List<OrderMode> Modes { get; set; } = [];
    public string Typeface { get; set; } = "Google Sans";
    public string IconPack { get; set; } = "Material Symbols";
    public string BrandShape { get; set; } = "Scout";
    public int IdentityVersion { get; set; }
    public string BrandColor { get; set; } = "ShellCyan";
    public string ThemeMode { get; set; } = ThemeModes.System;
    public string UILanguage { get; set; } = "";
    public string UpdateCheckMode { get; set; } = UpdateModes.Notify;
    public string UpdateChannel { get; set; } = UpdateChannels.All;
    public string LastNotifiedUpdateOffer { get; set; } = "";
    public string LastSeenVersion { get; set; } = "";
    public bool OnboardingCompleted { get; set; } = false;
    public Dictionary<string,string> IconOverrides { get; set; } = new();
    public bool SemanticEnabled { get; set; } = false;
    public bool QueryLearningEnabled { get; set; } = true;
    /// <summary>Written since learning comes on from the start. A file without it said «false» without anybody choosing it.</summary>
    public int LearningVersion { get; set; } = 1;
    public bool SemanticAutomaticPaused { get; set; } = false;
    public bool UseBackdrop { get; set; } = true;
    public int BackdropTint { get; set; } = 60;
    public bool LiquidRefraction { get; set; } = true;
    public bool FrostFromDesktop { get; set; }
    public int GlassRelief { get; set; } = 72;
    public int LiquidGlassIntensity { get; set; } = 90;
    public bool WakeWordEnabled { get; set; } = false;
    /// <summary>Encrypted in the file; see <see cref="VoiceProfileSeal"/>.</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(VoiceProfileSeal))]
    public string WakeWordProfileJson { get; set; } = "";
    public string SpeechLanguage { get; set; } = "auto";
    /// <summary>The last day something was dictated, in UTC. Never what was said.</summary>
    public DateTime? DictatedOn { get; set; }
    public string MicrophoneId { get; set; } = "";
    public bool SpeechEnhancerEnabled { get; set; } = true;
    /// <summary>Where it listens when it is called without its bar on screen; see <see cref="TalkPlaces"/>.</summary>
    public string TalkPlace { get; set; } = TalkPlaces.Capsule;
    /// <summary>The music also goes down while another program uses the microphone; while Scout listens it always does.</summary>
    public bool LowerMusicForOthers { get; set; } = true;
    public List<string> EnabledWebWidgets { get; set; } = [];
    /// <summary>The widgets drawn by Scout that are on. The last texts copied start off.</summary>
    public List<string> EnabledOwnWidgets { get; set; } = ["reading","tasks","machine","timer","agenda"];
    /// <summary>The widgets, own or web, that do not announce anything.</summary>
    public List<string> QuietWidgets { get; set; } = [];
    /// <summary>The web pages whose notices may say what the message says.</summary>
    public List<string> QuotingWidgets { get; set; } = [];
    /// <summary>The order the user gave to the cards of the widgets; empty until they change it.</summary>
    public List<string> WidgetOrder { get; set; } = [];
    /// <summary>What sounds when a timer ends; see <see cref="TimerTones"/>.</summary>
    public string TimerTone { get; set; } = TimerTones.Wood;
    /// <summary>The file of the user's own tone. It stays where they have it.</summary>
    public string TimerToneFile { get; set; } = "";
    /// <summary>The countdown stays on the screen while it runs, also with Scout hidden.</summary>
    public bool TimerOnScreen { get; set; } = true;
    /// <summary>The side of the screen it rests on, and how far down from 0 to 1.</summary>
    public bool TimerLeft { get; set; }
    public double TimerHeight { get; set; } = 0.75;
    /// <summary>How far across, from 0 to 1. Without it, on that side.</summary>
    public double? TimerAcross { get; set; }
    public const string CopiedWidget = "copied", AgendaWidget = "agenda";
    public bool CompactLauncher { get; set; } = true;
    public bool SmoothScrolling { get; set; } = true;
    public bool UseAnimations { get; set; } = true;
    /// <summary>How the window comes and goes; see <see cref="EntranceModes"/>.</summary>
    public string Entrance { get; set; } = EntranceModes.Capsule;
    /// <summary>How much the widgets bounce when they open; see <see cref="WidgetBounces"/>.</summary>
    public string WidgetBounce { get; set; } = WidgetBounces.Soft;
    public List<string> RecentPaths { get; set; } = [];
    public Dictionary<string,int> UseCounts { get; set; } = new();
    static readonly object dataDirectoryGate=new();
    static string? configuredDataDirectory;
    static bool dataDirectoryOpened;
    public static bool UsesCustomDataDirectory {get{lock(dataDirectoryGate)return configuredDataDirectory is not null;}}
    // Explicit process-local profile selection, before any default store is opened.
    public static void ConfigureDataDirectory(string directory)
    {
        if(!System.IO.Path.IsPathFullyQualified(directory))throw new ArgumentException("La carpeta de datos debe ser absoluta.",nameof(directory));
        var full=System.IO.Path.GetFullPath(directory);
        lock(dataDirectoryGate)
        {
            if(dataDirectoryOpened||configuredDataDirectory is not null)throw new InvalidOperationException("La carpeta de datos se fija una sola vez antes de abrir Scout.");
            configuredDataDirectory=full;
        }
    }
    public static string DataDirectory
    {
        get{lock(dataDirectoryGate){dataDirectoryOpened=true;return configuredDataDirectory??System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Scout");}}
    }
    const int LookVersion=2;
    // Before 0.14.0 every value was written, chosen or not, so the look of that version would stay for good. A file that
    // does not know the glass gets the new look once; what is chosen afterwards is kept.
    static ScoutSettings Read(string text)
    {
        var value=JsonSerializer.Deserialize<ScoutSettings>(text)??new();
        using var json=JsonDocument.Parse(text);
        if(json.RootElement.ValueKind!=JsonValueKind.Object)return value;
        // Once: turning it off afterwards writes the version next to it, and stays.
        if(!json.RootElement.TryGetProperty(nameof(LearningVersion),out _))value.QueryLearningEnabled=true;
        if(value.IdentityVersion>=LookVersion||json.RootElement.TryGetProperty(nameof(LiquidRefraction),out _))return value;
        var fresh=new ScoutSettings();
        value.Typeface=fresh.Typeface;value.IconPack=fresh.IconPack;
        value.UseBackdrop=fresh.UseBackdrop;value.BackdropTint=fresh.BackdropTint;
        return value;
    }
    public static ScoutSettings Load(string? directory=null)
    {
        directory??=DataDirectory;
        Directory.CreateDirectory(directory);
        var file = System.IO.Path.Combine(directory, "settings.json");
        ScoutSettings value;
        // New installations start on the native path. Existing preferences,
        // including legacy files without an explicit backend, keep their profile.
        try{value=File.Exists(file)?Read(File.ReadAllText(file)):new(){SemanticBackend="LlamaCpp"};}
        catch(JsonException){
            File.Copy(file,file+".invalid-"+DateTime.UtcNow.ToString("yyyyMMddHHmmss"),true);
            var backup=file+".bak";try{value=File.Exists(backup)?Read(File.ReadAllText(backup)):new();}catch(JsonException){value=new();}
            File.WriteAllText(file,JsonSerializer.Serialize(value));
        }
        if(value.IdentityVersion<1){value.BrandShape="Scout";value.IdentityVersion=1;}
        value.IdentityVersion=Math.Max(value.IdentityVersion,LookVersion);
        value.SemanticBackend??="Pytorch";value.SemanticNativeDevice??="Auto";
        value.SemanticNativeRuntimePath??="";value.SemanticNativeModelPath??="";
        value.Media??=new();value.SpeechModel??=ModelCatalog.Automatic;
        value.WakeWordProfileJson??="";value.SpeechLanguage??="auto";value.MicrophoneId??="";
        value.EnabledWebWidgets??=[];value.EnabledOwnWidgets??=[];value.QuietWidgets??=[];value.QuotingWidgets??=[];value.WidgetOrder??=[];
        value.Modes??=[];value.Modes.RemoveAll(mode=>mode is null);foreach(var mode in value.Modes){mode.Name??="";mode.Does??="";}
        value.TimerTone=TimerTones.Normalize(value.TimerTone);value.TimerToneFile??="";
        value.TimerHeight=double.IsFinite(value.TimerHeight)?Math.Clamp(value.TimerHeight,0,1):0.75;
        if(value.TimerAcross is {} across)value.TimerAcross=double.IsFinite(across)?Math.Clamp(across,0,1):null;
        value.LastSeenVersion??="";
        VoiceProfileSeal.SealFiles(directory);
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
/// <summary>Tokenization and FTS query builders. Caps query width at 16 tokens to keep SQLite FTS bounded.</summary>
public static partial class Queries
{
    const int MaxQueryTokens = 16;

    [GeneratedRegex(@"[\p{L}\p{N}_]+", RegexOptions.CultureInvariant)]
    private static partial Regex WordRegex();

    static readonly string[] QuestionPrefixes =
    [
        "que es ",
        "que significa ",
        "que son ",
        "como ",
        "por que ",
        "cuando ",
        "donde ",
        "what is ",
        "what does ",
        "how ",
        "why ",
        "where ",
        "who is "
    ];

    static readonly HashSet<string> DocumentStopwords = new(StringComparer.Ordinal)
    {
        "un", "una", "unos", "unas", "el", "la", "los", "las", "de", "del", "en", "con", "por", "para", "que", "y", "o", "a",
        "the", "a", "an", "of", "in", "and", "for", "to"
    };

    static List<string> ExtractTokens(string input)
    {
        var words = new List<string>(MaxQueryTokens);
        foreach (var match in WordRegex().EnumerateMatches(input.AsSpan()))
        {
            words.Add(input.Substring(match.Index, match.Length));
            if (words.Count == MaxQueryTokens)
            {
                break;
            }
        }
        return words;
    }

    internal static bool IsDocumentStopword(string normalized) => DocumentStopwords.Contains(normalized);

    /// <summary>The same words as <see cref="ToDocumentFts"/>, but complete: a document with "mole" goes before one that
    /// only has "molestia". Null when that query already asks for complete words.</summary>
    public static string? ToWholeWordFts(string input)
    {
        var words = ExtractTokens(input);
        var useful = words.Where(w => !IsDocumentStopword(Ranking.Normalize(w))).ToList();
        var effective = useful.Count == 0 ? words : useful;
        return effective.Any(w => w.Length >= 4) ? string.Join(" AND ", effective.Select(w => "\"" + w + "\"")) : null;
    }

    static string FormatPrefixToken(string word) => "\"" + word + "\"*";

    static string FormatContentToken(string word) => "\"" + word + "\"" + (word.Length >= 4 ? "*" : "");

    public static string? ToFts(string input)
    {
        var words = ExtractTokens(input);
        if (words.Count == 0)
        {
            return null;
        }
        return string.Join(" AND ", words.Select(FormatPrefixToken));
    }

    public static bool IsQuestion(string input)
    {
        var value = Ranking.Normalize(input.Trim()).TrimStart('¿', '?');
        foreach (var prefix in QuestionPrefixes)
        {
            if (value.StartsWith(prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    public static string? ToContentFts(string input)
    {
        var words = ExtractTokens(input);
        if (words.Count == 0)
        {
            return null;
        }
        return string.Join(" AND ", words.Select(FormatContentToken));
    }

    public static string? ToHybridFts(string input)
    {
        var words = ExtractTokens(input);
        if (words.Count == 0)
        {
            return null;
        }
        return string.Join(" AND ", words.Select(w => "(({name path} : (" + FormatPrefixToken(w) + ")) OR (body : (" + FormatContentToken(w) + ")))"));
    }

    public static string? ToDocumentFts(string input)
    {
        var words = ExtractTokens(input);
        if (words.Count == 0)
        {
            return null;
        }
        var useful = new List<string>(words.Count);
        foreach (var word in words)
        {
            if (!DocumentStopwords.Contains(Ranking.Normalize(word)))
            {
                useful.Add(word);
            }
        }
        // Keep a query consisting only of such words literal instead of returning
        // all documents. This affects content only; filenames keep every token.
        var effective = useful.Count == 0 ? words : useful;
        return string.Join(" AND ", effective.Select(FormatContentToken));
    }

    public static string Google(string input) => "https://www.google.com/search?hl=es&q=" + Uri.EscapeDataString(input.Trim());

    public static bool IsWeb(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == "https" || uri.Scheme == "http");
}
