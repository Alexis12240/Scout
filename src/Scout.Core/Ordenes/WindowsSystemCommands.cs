using System.Text.RegularExpressions;

namespace Scout.Core;

public sealed record WindowsCommandLaunch(string FileName, IReadOnlyList<string> Arguments, bool UseShellExecute = true);

/// <summary>Allowlisted Windows tool destinations. Search text never becomes a
/// command line, executable name, shell script, elevation verb or MMC argument.</summary>
public static partial class WindowsSystemCommands
{
    sealed record Tool(CommandSpec Command, string Executable, string? Console = null, bool UserAlias = false);

    [GeneratedRegex(@"\b(configurar|configuracion|configuraciones|ajuste|ajustes|settings|setting|configure|configuration|preferences|preferencias)\b", RegexOptions.CultureInvariant)]
    private static partial Regex SettingsIntentRegex();

    static readonly Tool[] tools =
    [
        // CommandSpec.Aliases stay byte-identical to golden.tsv; expanded runtime synonyms
        // live in supplementalAliases below and are consulted by ScoutActions.Score.
        new(new("magnifier", UiStrings.CommandMagnifierTitle, CommandCategories.Tools, "\uE71E", UiStrings.CommandMagnifierDetail, "lupa magnifier magnify magnify.exe ampliar zoom abrir open"), "Magnify.exe"),
        new(new("on-screen-keyboard", UiStrings.CommandOnScreenKeyboardTitle, CommandCategories.Tools, "\uE765", UiStrings.CommandOnScreenKeyboardDetail, "teclado pantalla virtual on screen keyboard onscreen keyboard osk osk.exe abrir open"), "osk.exe"),
        new(new("narrator", UiStrings.CommandNarratorTitle, CommandCategories.Tools, "\uE8D4", UiStrings.CommandNarratorDetail, "narrador narrator narrator.exe lector pantalla screen reader abrir open"), "Narrator.exe"),
        new(new("character-map", UiStrings.CommandCharacterMapTitle, CommandCategories.Tools, "\uE8D2", UiStrings.CommandCharacterMapDetail, "mapa caracteres character map charmap charmap.exe simbolos symbols abrir open"), "charmap.exe"),
        new(new("windows-calculator", UiStrings.CommandWindowsCalculatorTitle, CommandCategories.Tools, "\uE8EF", UiStrings.CommandWindowsCalculatorDetail, "calculadora calculator calc calc.exe abrir open"), "calc.exe"),
        new(new("notepad", UiStrings.CommandNotepadTitle, CommandCategories.Tools, "\uE70B", UiStrings.CommandNotepadDetail, "bloc notas bloc de notas notepad notepad.exe abrir open"), "notepad.exe"),
        new(new("disk-cleanup", UiStrings.CommandDiskCleanupTitle, CommandCategories.Tools, "\uE7F1", UiStrings.CommandDiskCleanupDetail, "liberador espacio disco limpieza disk cleanup cleanmgr cleanmgr.exe abrir open"), "cleanmgr.exe"),
        new(new("device-manager", UiStrings.CommandDeviceManagerTitle, CommandCategories.Tools, "\uE772", UiStrings.CommandDeviceManagerDetail, "device manager device mgr devmgmt devmgmt.msc dispositivos controladores drivers hardware abrir open show"), "mmc.exe", "devmgmt.msc"),
        new(new("disk-management", UiStrings.CommandDiskManagementTitle, CommandCategories.Tools, "\uEDA2", UiStrings.CommandDiskManagementDetail, "disk management disk manager diskmgmt diskmgmt.msc particiones partition partitions discos abrir open show"), "mmc.exe", "diskmgmt.msc"),
        new(new("event-viewer", UiStrings.CommandEventViewerTitle, CommandCategories.Tools, "\uE9D9", UiStrings.CommandEventViewerDetail, "event viewer event logs eventvwr eventvwr.msc registros eventos logs abrir open show"), "mmc.exe", "eventvwr.msc"),
        new(new("services", UiStrings.CommandServicesTitle, CommandCategories.Tools, "\uE713", UiStrings.CommandServicesDetail, "services services.msc servicios windows abrir open show"), "mmc.exe", "services.msc"),
        new(new("computer-management", UiStrings.CommandComputerManagementTitle, CommandCategories.Tools, "\uE770", UiStrings.CommandComputerManagementDetail, "computer management compmgmt compmgmt.msc administracion equipos equipo abrir open show"), "mmc.exe", "compmgmt.msc"),
        new(new("system-information", UiStrings.CommandSystemInformationTitle, CommandCategories.Tools, "\uE946", UiStrings.CommandSystemInformationDetail, "system information msinfo32 msinfo32.exe informacion sistema hardware especificaciones abrir open show"), "msinfo32.exe"),
        new(new("resource-monitor", UiStrings.CommandResourceMonitorTitle, CommandCategories.Tools, "\uE9D9", UiStrings.CommandResourceMonitorDetail, "resource monitor resmon resmon.exe monitor recursos rendimiento abrir open show"), "resmon.exe"),
        new(new("control-panel", UiStrings.CommandControlPanelTitle, CommandCategories.Tools, "\uE713", UiStrings.CommandControlPanelDetail, "control panel control.exe panel control clasico abrir open show"), "control.exe"),
        new(new("windows-terminal", UiStrings.CommandWindowsTerminalTitle, CommandCategories.Tools, "\uE756", UiStrings.CommandWindowsTerminalDetail, "windows terminal wt wt.exe terminal windows abrir open show"), "wt.exe", UserAlias: true)
    ];

    static readonly Dictionary<string, string> supplementalAliases = new(StringComparer.Ordinal)
    {
        ["magnifier"] = "pantalla screen magnifier",
        ["on-screen-keyboard"] = "digital virtual keyboard touch keyboard",
        ["narrator"] = "windows narrator",
        ["character-map"] = "simbolos especiales special characters",
        ["windows-calculator"] = "windows calculator",
        ["notepad"] = "block de notas editor notas",
        ["disk-cleanup"] = "limpiar disco disk clean",
        ["device-manager"] = "gestor dispositivos",
        ["disk-management"] = "gestor discos administrador discos",
        ["event-viewer"] = "visor eventos sucesos",
        ["services"] = "gestor servicios service manager",
        ["computer-management"] = "administrador gestion equipos",
        ["system-information"] = "system info info sistema msinfo",
        ["control-panel"] = "classic control panel",
        ["windows-terminal"] = "consola windows console"
    };

    internal static string SupplementalSearchAliases(string id) =>
        supplementalAliases.TryGetValue(id, out var extra) ? extra : "";

    public static IReadOnlyList<CommandSpec> Commands { get; } = Array.AsReadOnly(tools.Select(t => t.Command).ToArray());

    static readonly (string Id, string[] Queries)[] exactQueries =
    [
        ("magnifier", ["lupa", "ampliador de pantalla", "zoom de pantalla", "magnifier", "screen magnifier", "magnify", "magnify.exe"]),
        ("on-screen-keyboard", ["teclado en pantalla", "teclado virtual", "teclado digital", "on screen keyboard", "on-screen keyboard", "virtual keyboard", "touch keyboard", "osk", "osk.exe"]),
        ("narrator", ["narrador", "narrador de windows", "narrator", "windows narrator", "narrator.exe", "lector de pantalla", "screen reader"]),
        ("character-map", ["mapa de caracteres", "simbolos especiales", "character map", "special characters", "charmap", "charmap.exe"]),
        ("windows-calculator", ["calculadora", "calculadora de Windows", "calculadora windows", "calculator", "windows calculator", "calc", "calc.exe"]),
        ("notepad", ["bloc de notas", "block de notas", "editor de notas", "notepad", "notepad.exe"]),
        ("disk-cleanup", ["liberador de espacio en disco", "liberador de espacio", "limpiar disco", "limpieza de disco", "disk cleanup", "disk clean", "cleanmgr", "cleanmgr.exe"]),
        ("device-manager", ["device manager", "device mgr", "administrador de dispositivos", "gestor de dispositivos", "devmgmt", "devmgmt.msc"]),
        ("disk-management", ["disk management", "disk manager", "administración de discos", "gestor de discos", "particiones de disco", "diskmgmt", "diskmgmt.msc"]),
        ("event-viewer", ["event viewer", "event logs", "visor de eventos", "visor de sucesos", "registro de eventos", "eventvwr", "eventvwr.msc"]),
        ("services", ["windows services", "servicios de Windows", "gestor de servicios", "service manager", "services.msc"]),
        ("computer-management", ["computer management", "administración de equipos", "administrador de equipos", "gestion de equipos", "compmgmt", "compmgmt.msc"]),
        ("system-information", ["system information", "system info", "información del sistema", "info del sistema", "especificaciones del sistema", "msinfo", "msinfo32", "msinfo32.exe"]),
        ("resource-monitor", ["resource monitor", "monitor de recursos", "resmon", "resmon.exe"]),
        ("control-panel", ["control panel", "classic control panel", "panel de control", "panel de control clasico", "control.exe"]),
        ("windows-terminal", ["windows terminal", "terminal Windows", "consola windows", "windows console", "wt", "wt.exe"]),
        ("screenshot", ["captura de pantalla", "recorte de pantalla", "capturar pantalla", "herramienta recortes", "herramienta de recortes", "recortes", "pantallazo", "tomar captura", "hacer captura", "screenshot", "snipping tool", "screen capture", "snip and sketch"]),
        ("taskmgr", ["task manager", "task mgr", "administrador de tareas", "gestor de tareas", "admin de tareas", "taskmgr", "taskmgr.exe"]),
        ("terminal", ["powershell", "windows powershell", "powershell 7", "pwsh", "pwsh.exe"])
    ];

    readonly record struct PreparedExactQuery(string Id, string[] Words);

    static readonly Dictionary<string, Tool> toolsById = tools.ToDictionary(t => t.Command.Id, StringComparer.Ordinal);
    static readonly Dictionary<string, string> exactSubjectToId;
    static readonly PreparedExactQuery[][] preparedByWordCount;
    static readonly string[] preparedSubjects;

    static WindowsSystemCommands()
    {
        exactSubjectToId = new Dictionary<string, string>(StringComparer.Ordinal);
        var byWordCount = new List<PreparedExactQuery>[7];
        for (int i = 0; i < byWordCount.Length; i++)
        {
            byWordCount[i] = [];
        }
        var subjects = new List<string>();
        var seenSubjects = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in exactQueries)
        {
            foreach (var alias in entry.Queries)
            {
                string rawSubject = ActionLanguageCatalog.Subject(alias);
                string normalizedSubject = Ranking.Normalize(rawSubject).Trim();
                if (normalizedSubject.Length > 0)
                {
                    exactSubjectToId.TryAdd(normalizedSubject, entry.Id);
                    if (seenSubjects.Add(normalizedSubject))
                    {
                        subjects.Add(normalizedSubject);
                    }
                }
                string[] words = rawSubject.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (words.Length is >= 1 and <= 6)
                {
                    byWordCount[words.Length].Add(new(entry.Id, words));
                }
            }
        }
        preparedByWordCount = new PreparedExactQuery[byWordCount.Length][];
        for (int i = 0; i < byWordCount.Length; i++)
        {
            preparedByWordCount[i] = byWordCount[i].ToArray();
        }
        preparedSubjects = subjects.ToArray();
    }

    [GeneratedRegex(@"^(?:inicia|iniciar|iniciame|lanzame|ejecutame|arranca|arrancar|start)\s+", RegexOptions.CultureInvariant)]
    private static partial Regex ExtraLaunchPrefixRegex();

    static string ExtractToolSubject(string query)
    {
        string raw = ActionLanguageCatalog.Subject(query);
        if (raw.Length == 0)
        {
            return raw;
        }
        return ExtraLaunchPrefixRegex().Replace(raw, string.Empty);
    }

    /// <summary>Only explicit tool phrases suppress unnecessary inference. This
    /// is an intent hint, never permission to execute or hide file/FTS matches.</summary>
    public static string? ExactIntent(string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        // Explicit configuration queries must keep their Settings destination.
        if (IsSettingsIntent(query))
        {
            return null;
        }
        string subject = Ranking.Normalize(ExtractToolSubject(query)).Trim();
        return subject.Length > 0 && exactSubjectToId.TryGetValue(subject, out var id) ? id : null;
    }

    public static bool IsSettingsIntent(string query) =>
        SettingsIntentRegex().IsMatch(Ranking.Normalize(query));

    // Typo tolerance belongs to the small tool vocabulary, not file ranking or
    // arbitrary shell input. Every subject token must match; extra words and
    // explicit Settings requests retain their ordinary search behavior.
    public static string? SuggestedIntent(string query)
    {
        if (query.Length > 120 || IsSettingsIntent(query))
        {
            return null;
        }
        string rawSubject = ExtractToolSubject(query);
        string subject = Ranking.Normalize(rawSubject).Trim();
        return SuggestedIntentCore(rawSubject, subject);
    }

    static string? SuggestedIntentCore(string rawSubject, string subject)
    {
        if (subject.Length > 0 && exactSubjectToId.TryGetValue(subject, out var exact))
        {
            return exact;
        }
        var words = rawSubject.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length is 0 or > 6)
        {
            return null;
        }
        foreach (var entry in preparedByWordCount[words.Length])
        {
            var target = entry.Words;
            int errors = 0;
            bool valid = true;
            for (int i = 0; i < words.Length; i++)
            {
                if (target[i].StartsWith(words[i], StringComparison.Ordinal) && words[i].Length >= 3)
                {
                    continue;
                }
                if (target[i] == words[i])
                {
                    continue;
                }
                int limit = words[i].Length >= 9 ? 2 : words[i].Length >= 5 ? 1 : 0;
                if (limit == 0 || Math.Abs(target[i].Length - words[i].Length) > limit)
                {
                    valid = false;
                    break;
                }
                int distance = EditDistance(words[i], target[i]);
                errors += distance;
                if (distance > limit || errors > 2)
                {
                    valid = false;
                    break;
                }
            }
            if (valid)
            {
                return entry.Id;
            }
        }
        return null;
    }

    static int EditDistance(string a, string b)
    {
        int width = b.Length + 1;
        Span<int> buffer = width <= 128 ? stackalloc int[width * 2] : new int[width * 2];
        Span<int> previous = buffer[..width];
        Span<int> next = buffer[width..];
        for (int j = 0; j < width; j++)
        {
            previous[j] = j;
        }
        for (int i = 1; i <= a.Length; i++)
        {
            next[0] = i;
            for (int j = 1; j < width; j++)
            {
                next[j] = Math.Min(
                    Math.Min(next[j - 1] + 1, previous[j] + 1),
                    previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            }
            var temp = previous;
            previous = next;
            next = temp;
        }
        return previous[b.Length];
    }

    // While typing a known utility, avoid loading a model for an unfinished name.
    // This is a search hint only; execution still requires selecting a command.
    public static bool IsToolQuery(string query) => IsToolQuery(query, out _);

    public static bool IsToolQuery(string query, out string? suggestedIntent)
    {
        suggestedIntent = null;
        if (IsSettingsIntent(query))
        {
            return false;
        }
        string rawSubject = ExtractToolSubject(query);
        string subject = Ranking.Normalize(rawSubject).Trim();
        if (query.Length <= 120)
        {
            suggestedIntent = SuggestedIntentCore(rawSubject, subject);
        }
        if (subject.Length < 3)
        {
            return false;
        }
        if (suggestedIntent is not null)
        {
            return true;
        }
        for (int i = 0; i < preparedSubjects.Length; i++)
        {
            if (preparedSubjects[i].StartsWith(subject, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    public static bool TryCreateLaunch(string id, string systemDirectory, string localAppData, out WindowsCommandLaunch? launch)
    {
        launch = null;
        toolsById.TryGetValue(id, out var tool);
        // Existing task manager keeps its ID and catalogue entry, but gains a
        // fixed system-directory destination instead of a PATH search.
        if (tool is null && id == "taskmgr")
        {
            ValidateDirectory(systemDirectory);
            launch = new(Path.Combine(systemDirectory, "taskmgr.exe"), Array.Empty<string>());
            return true;
        }
        if (tool is null)
        {
            return false;
        }
        ValidateDirectory(systemDirectory);
        if (tool.UserAlias)
        {
            ValidateDirectory(localAppData);
        }
        string executable = tool.UserAlias
            ? Path.Combine(localAppData, "Microsoft", "WindowsApps", tool.Executable)
            : Path.Combine(systemDirectory, tool.Executable);
        var arguments = tool.Console is null
            ? Array.Empty<string>()
            : new[] { Path.Combine(systemDirectory, tool.Console) };
        launch = new(executable, Array.AsReadOnly(arguments));
        return true;
    }

    static void ValidateDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException("Se requiere un directorio absoluto del sistema.", nameof(path));
        }
    }
}
