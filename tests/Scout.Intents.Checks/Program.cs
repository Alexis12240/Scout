using Scout;
using Scout.Core;

int checks = 0;
void Check(bool condition, string message)
{
    if (!condition)
    {
        throw new Exception("FAIL: " + message);
    }
    checks++;
    Console.WriteLine("PASS " + message);
}

var activity = new LauncherActivity(false, false, false, false, false, false, SemanticModes.Balanced);
var emptyUses = new Dictionary<string, int>();
var allCommandIds = new HashSet<string>(CommandCatalog.All.Select(c => c.Id), StringComparer.Ordinal);
var activeCommands = LauncherSelection.Commands("", SearchModes.System, false, activity, emptyUses);

Hit[] sampleApps =
[
    new("Google Chrome", "C:/Apps/chrome.exe", "", "", HitKinds.App),
    new("Spotify", "C:/Apps/spotify.exe", "", "", HitKinds.App),
    new("Visual Studio Code", "C:/Apps/code.exe", "", "", HitKinds.App),
    new("Discord", "C:/Apps/discord.exe", "", "", HitKinds.App),
    new("Steam", "C:/Apps/steam.exe", "", "", HitKinds.App),
    new("Notepad", "C:/Apps/notepad.exe", "", "", HitKinds.App)
];

Hit[] competingDocs =
[
    new("modo_claro_guia.pdf", "C:/Docs/modo_claro_guia.pdf", "Docs", "", HitKinds.File),
    new("wifi_config.txt", "C:/Docs/wifi_config.txt", "Docs", "", HitKinds.File),
    new("bluetooth_notes.md", "C:/Docs/bluetooth_notes.md", "Docs", "", HitKinds.File),
    new("volumen_reporte.docx", "C:/Docs/volumen_reporte.docx", "Docs", "", HitKinds.File),
    new("ventana_diseno.pdf", "C:/Docs/ventana_diseno.pdf", "Docs", "", HitKinds.File),
    new("chrome_bookmarks.html", "C:/Docs/chrome_bookmarks.html", "Docs", "", HitKinds.File),
    new("spotify_playlist.txt", "C:/Docs/spotify_playlist.txt", "Docs", "", HitKinds.File)
];

// 1. Explicit ON/OFF Quick Toggles & System Theme
foreach (var (query, expectedId, expectedState, expectedTarget) in new (string, string, DesiredToggleState, string?)[]
{
    ("actívame el modo claro", QuickToggles.Theme, DesiredToggleState.On, "light"),
    ("pon modo claro", QuickToggles.Theme, DesiredToggleState.On, "light"),
    ("cambia a tema oscuro", QuickToggles.Theme, DesiredToggleState.Off, "dark"),
    ("activa el modo oscuro", QuickToggles.Theme, DesiredToggleState.Off, "dark"),
    ("switch to dark mode", QuickToggles.Theme, DesiredToggleState.Off, "dark"),
    ("enable light mode", QuickToggles.Theme, DesiredToggleState.On, "light"),
    ("desactiva el modo oscuro", QuickToggles.Theme, DesiredToggleState.On, "light"),
    ("turn off light mode", QuickToggles.Theme, DesiredToggleState.Off, "dark"),
    ("cambia el tema", QuickToggles.Theme, DesiredToggleState.Toggle, null),
    ("desactívame el Wi-Fi", QuickToggles.Wifi, DesiredToggleState.Off, null),
    ("apaga el wifi", QuickToggles.Wifi, DesiredToggleState.Off, null),
    ("enciende el wifi", QuickToggles.Wifi, DesiredToggleState.On, null),
    ("turn on wifi", QuickToggles.Wifi, DesiredToggleState.On, null),
    ("turn off wi-fi", QuickToggles.Wifi, DesiredToggleState.Off, null),
    ("activa el bluetooth", QuickToggles.Bluetooth, DesiredToggleState.On, null),
    ("desactiva el bluetooth", QuickToggles.Bluetooth, DesiredToggleState.Off, null),
    ("disable bluetooth", QuickToggles.Bluetooth, DesiredToggleState.Off, null),
    ("enable bluetooth", QuickToggles.Bluetooth, DesiredToggleState.On, null),
    ("apaga el hotspot", QuickToggles.Hotspot, DesiredToggleState.Off, null),
    ("activa el hotspot", QuickToggles.Hotspot, DesiredToggleState.On, null),
    ("proyectar pantalla", QuickToggles.ProjectExtend, DesiredToggleState.Toggle, null),
    ("duplicar pantalla", QuickToggles.ProjectDuplicate, DesiredToggleState.Toggle, null),
    ("extender pantalla", QuickToggles.ProjectExtend, DesiredToggleState.Toggle, null),
    ("transmitir pantalla", QuickToggles.Cast, DesiredToggleState.Toggle, null)
})
{
    var intent = AssistantIntentResolver.Resolve(query);
    Check(intent is { Kind: AssistantIntentKind.QuickToggle }
        && intent.CommandId == expectedId
        && intent.DesiredState == expectedState
        && intent.TargetValue == expectedTarget
        && intent.IsSafeForAutoExecution
        && allCommandIds.Contains(expectedId),
        $"quick toggle '{query}' -> {expectedId} ({expectedState})");

    var topCommand = LauncherSelection.Commands(query, SearchModes.All, false, activity, emptyUses).FirstOrDefault();
    Check(topCommand?.Id == expectedId, $"LauncherSelection.Commands ranks {expectedId} first for '{query}'");

    var best = LauncherSelection.BestMatch(query, [], sampleApps, activeCommands, competingDocs);
    Check(best is { Source: BestMatchSource.Command } && best.Hit.Path == "cmd:" + expectedId,
        $"BestMatch selects cmd:{expectedId} for '{query}'");

    var plan = LauncherQueryPlan.Resolve(query, SearchModes.All);
    Check(plan.LocalUtility && !plan.ShouldUseSemantic && plan.AssistantIntent?.CommandId == expectedId,
        $"LauncherQueryPlan skips semantic inference for toggle '{query}'");
}

// 2. Natural App Launching
foreach (var (query, expectedCleanApp, expectedTitle) in new[]
{
    ("ábreme Chrome", "Chrome", "Google Chrome"),
    ("abre Spotify", "Spotify", "Spotify"),
    ("lanza Visual Studio Code", "Visual Studio Code", "Visual Studio Code"),
    ("inicia Discord", "Discord", "Discord"),
    ("launch Steam", "Steam", "Steam"),
    ("por favor abre Spotify", "Spotify", "Spotify"),
    ("open Discord", "Discord", "Discord"),
    ("run Chrome", "Chrome", "Google Chrome")
})
{
    var intent = AssistantIntentResolver.Resolve(query);
    Check(intent is { Kind: AssistantIntentKind.AppLaunch } && intent.AppQuery == expectedCleanApp,
        $"app launch '{query}' extracts clean AppQuery '{expectedCleanApp}'");

    var plan = LauncherQueryPlan.Resolve(query, SearchModes.All);
    Check(plan.Mode == SearchModes.Apps && plan.Query == expectedCleanApp && plan.Applications && !plan.Documents && !plan.ShouldUseSemantic,
        $"LauncherQueryPlan routes '{query}' to SearchModes.Apps with Query='{expectedCleanApp}'");

    var matchedApps = LauncherSelection.Applications(sampleApps, query, SearchModes.All, emptyUses, []);
    Check(matchedApps.FirstOrDefault()?.Title == expectedTitle,
        $"LauncherSelection.Applications resolves '{query}' to '{expectedTitle}'");

    var best = LauncherSelection.BestMatch(query, [], sampleApps, activeCommands, competingDocs);
    Check(best is { Source: BestMatchSource.Application } && best.Hit.Title == expectedTitle,
        $"BestMatch resolves '{query}' to app '{expectedTitle}'");
}

// Explicit Files mode must never be overridden by AppLaunch
var filesModeAppQuery = LauncherQueryPlan.Resolve("ábreme Chrome", SearchModes.Files);
Check(filesModeAppQuery.Mode == SearchModes.Files && filesModeAppQuery.Documents && !filesModeAppQuery.Applications,
    "explicit Files mode is not hijacked by AppLaunch routing");

// "open Notepad" resolves cleanly to the built-in notepad command without breaking tool routing
var openNotepadIntent = AssistantIntentResolver.Resolve("open Notepad");
Check(openNotepadIntent is { Kind: AssistantIntentKind.Command, CommandId: "notepad" },
    "'open Notepad' resolves to built-in command 'notepad'");
var openNotepadBest = LauncherSelection.BestMatch("open Notepad", [], sampleApps, activeCommands, competingDocs);
Check(openNotepadBest is { Source: BestMatchSource.Command } && openNotepadBest.Hit.Path == "cmd:notepad",
    "BestMatch routes 'open Notepad' to cmd:notepad");

// 3. Do NOT hijack file/filter queries
foreach (string fileQuery in new[]
{
    "abre los PDFs de esta semana",
    "abre documentos de ayer",
    "open recent word documents",
    "tipo:pdf presupuesto",
    "archivos pdf de hoy",
    "quiero abrir configuracion.py",
    "abre informe.pdf",
    "abre mis archivos",
    "open my folders"
})
{
    var intent = AssistantIntentResolver.Resolve(fileQuery);
    Check(intent is null, $"file/filter query is never hijacked: '{fileQuery}'");
}

var pdfWeekPlan = LauncherQueryPlan.Resolve("abre los PDFs de esta semana", SearchModes.All);
Check(pdfWeekPlan.Filter.HasFilters && pdfWeekPlan.Mode == SearchModes.Files && pdfWeekPlan.Documents,
    "'abre los PDFs de esta semana' stays in Files mode with parsed filters");

// 4. System Controls & Window Management
foreach (var (query, expectedId, expectedState) in new[]
{
    ("sube el volumen", "volume-up", DesiredToggleState.Toggle),
    ("súbeme el volumen", "volume-up", DesiredToggleState.Toggle),
    ("turn up the volume", "volume-up", DesiredToggleState.Toggle),
    ("baja el volumen", "volume-down", DesiredToggleState.Toggle),
    ("volume down", "volume-down", DesiredToggleState.Toggle),
    ("silencia", "mute", DesiredToggleState.On),
    ("mute", "mute", DesiredToggleState.On),
    ("quita el silencio", "mute", DesiredToggleState.Off),
    ("unmute", "mute", DesiredToggleState.Off),
    ("pon el volumen al 50", "volume-50", DesiredToggleState.Toggle),
    ("set brightness to 75", "brightness-75", DesiredToggleState.Toggle),
    ("pon la ventana a la izquierda", "window-snap-left", DesiredToggleState.Toggle),
    ("pon la ventana a la derecha", "window-snap-right", DesiredToggleState.Toggle),
    ("mitad izquierda", "window-snap-left", DesiredToggleState.Toggle),
    ("mitad derecha", "window-snap-right", DesiredToggleState.Toggle),
    ("snap window left", "window-snap-left", DesiredToggleState.Toggle),
    ("put window on the right", "window-snap-right", DesiredToggleState.Toggle),
    ("maximiza la ventana", "window-maximize", DesiredToggleState.Toggle),
    ("minimiza la ventana", "window-minimize", DesiredToggleState.Toggle),
    ("restaura la ventana", "window-restore", DesiredToggleState.Toggle),
    ("muestra el escritorio", "desktop", DesiredToggleState.Toggle)
})
{
    var intent = AssistantIntentResolver.Resolve(query);
    Check(intent is { Kind: AssistantIntentKind.Command }
        && intent.CommandId == expectedId
        && intent.DesiredState == expectedState
        && intent.IsSafeForAutoExecution
        && allCommandIds.Contains(expectedId),
        $"system control '{query}' -> {expectedId} ({expectedState})");

    var best = LauncherSelection.BestMatch(query, [], sampleApps, activeCommands, competingDocs);
    Check(best is { Source: BestMatchSource.Command } && best.Hit.Path == "cmd:" + expectedId,
        $"BestMatch selects cmd:{expectedId} for '{query}'");
}

// 5. Power & Lock (preserving safety: destructive commands never auto-execute)
foreach (var (query, expectedId, expectedDestructive) in new[]
{
    ("bloquea la pantalla", "lock", false),
    ("bloquea la compu", "lock", false),
    ("lock screen", "lock", false),
    ("suspende la computadora", "sleep", true),
    ("hiberna", "hibernate", true),
    ("apaga la computadora", "shutdown", true),
    ("reinicia la computadora", "restart", true),
    ("shut down pc", "shutdown", true),
    ("restart computer", "restart", true),
    ("cierra sesión", "signout", true)
})
{
    var intent = AssistantIntentResolver.Resolve(query);
    Check(intent is { Kind: AssistantIntentKind.Command }
        && intent.CommandId == expectedId
        && intent.IsDestructive == expectedDestructive
        && intent.IsSafeForAutoExecution == !expectedDestructive,
        $"power/lock '{query}' -> {expectedId} (destructive={expectedDestructive})");

    var cmdSpec = CommandCatalog.All.Single(c => c.Id == expectedId);
    Check(!expectedDestructive || cmdSpec.Confirm,
        $"destructive command '{expectedId}' retains Confirm=true in CommandCatalog");

    var best = LauncherSelection.BestMatch(query, [], sampleApps, activeCommands, competingDocs);
    Check(best is { Source: BestMatchSource.Command } && best.Hit.Path == "cmd:" + expectedId,
        $"BestMatch selects cmd:{expectedId} for '{query}'");
}

// 6. System Tools & Settings
foreach (var (query, expectedId) in new[]
{
    ("abre el administrador de tareas", "taskmgr"),
    ("ábreme el administrador de tareas", "taskmgr"),
    ("inicia el administrador de tareas", "taskmgr"),
    ("abre configuración", "settings"),
    ("open settings", "settings"),
    ("abre bluetooth", "win:bluetooth"),
    ("abre pantalla", "win:display"),
    ("abre sonido", "win:sound"),
    ("open display settings", "win:display"),
    ("open sound settings", "win:sound")
})
{
    var intent = AssistantIntentResolver.Resolve(query);
    Check(intent is { Kind: AssistantIntentKind.Command } && intent.CommandId == expectedId && allCommandIds.Contains(expectedId),
        $"system tool/settings '{query}' -> {expectedId}");

    var topCommand = LauncherSelection.Commands(query, SearchModes.All, false, activity, emptyUses).FirstOrDefault();
    Check(topCommand?.Id == expectedId, $"LauncherSelection.Commands ranks '{expectedId}' first for '{query}'");

    var best = LauncherSelection.BestMatch(query, [], sampleApps, activeCommands, competingDocs);
    Check(best is { Source: BestMatchSource.Command } && best.Hit.Path == "cmd:" + expectedId,
        $"BestMatch selects cmd:{expectedId} for '{query}'");
}

// 7. Negations, Scout-specific queries, and unrelated prose must return null
foreach (string ignored in new[]
{
    "",
    "   ",
    "no apagues el wifi",
    "no desactives el bluetooth",
    "no abras Chrome",
    "don't open Spotify",
    "not dark mode",
    "no bloquees la pantalla",
    "no reinicies la computadora",
    "cambiar tema de Edge",
    "configurar lupa",
    "acerca de scout",
    "ajustes de scout",
    "informe anual",
    "presupuesto trimestral"
})
{
    Check(AssistantIntentResolver.Resolve(ignored) is null, $"negated/unrelated query ignored: '{ignored}'");
}

// 8. Idempotent DesiredState & TargetValue resolution (Theme, Radios, Hotspot, Mute)
{
    var darkIntent = AssistantIntentResolver.Resolve("activa el modo oscuro");
    Check(darkIntent is { CommandId: QuickToggles.Theme, DesiredState: DesiredToggleState.Off, TargetValue: "dark" },
        "idempotent dark intent resolves DesiredState=Off TargetValue=dark");
    Check(!AssistantIntentResolver.ResolveDesiredLightTheme(darkIntent, currentlyLight: true),
        "idempotent dark intent switches Light -> Dark");
    Check(!AssistantIntentResolver.ResolveDesiredLightTheme(darkIntent, currentlyLight: false),
        "idempotent dark intent keeps Dark -> Dark (no blind toggle)");

    var lightIntent = AssistantIntentResolver.Resolve("modo claro");
    Check(lightIntent is { CommandId: QuickToggles.Theme, DesiredState: DesiredToggleState.On, TargetValue: "light" },
        "idempotent light intent resolves DesiredState=On TargetValue=light");
    Check(AssistantIntentResolver.ResolveDesiredLightTheme(lightIntent, currentlyLight: false),
        "idempotent light intent switches Dark -> Light");
    Check(AssistantIntentResolver.ResolveDesiredLightTheme(lightIntent, currentlyLight: true),
        "idempotent light intent keeps Light -> Light (no blind toggle)");

    var toggleThemeIntent = AssistantIntentResolver.Resolve("cambia el tema");
    Check(!AssistantIntentResolver.ResolveDesiredLightTheme(toggleThemeIntent, currentlyLight: true)
        && AssistantIntentResolver.ResolveDesiredLightTheme(toggleThemeIntent, currentlyLight: false),
        "explicit toggle theme intent flips current state");

    var wifiOff = AssistantIntentResolver.Resolve("desactiva el wifi");
    Check(!AssistantIntentResolver.ResolveDesiredBooleanState(wifiOff, QuickToggles.Wifi, currentState: true)
        && !AssistantIntentResolver.ResolveDesiredBooleanState(wifiOff, QuickToggles.Wifi, currentState: false),
        "idempotent wifi off stays false regardless of current state");

    var wifiOn = AssistantIntentResolver.Resolve("activa el wifi");
    Check(AssistantIntentResolver.ResolveDesiredBooleanState(wifiOn, QuickToggles.Wifi, currentState: false)
        && AssistantIntentResolver.ResolveDesiredBooleanState(wifiOn, QuickToggles.Wifi, currentState: true),
        "idempotent wifi on stays true regardless of current state");

    var btOff = AssistantIntentResolver.Resolve("apaga bluetooth");
    Check(!AssistantIntentResolver.ResolveDesiredBooleanState(btOff, QuickToggles.Bluetooth, currentState: true)
        && !AssistantIntentResolver.ResolveDesiredBooleanState(btOff, QuickToggles.Bluetooth, currentState: false),
        "idempotent bluetooth off stays false regardless of current state");

    var muteOn = AssistantIntentResolver.Resolve("silencia volumen");
    var muteOnAlt = AssistantIntentResolver.Resolve("activa silencio");
    var muteOff = AssistantIntentResolver.Resolve("quita silencio");
    Check(muteOn is { CommandId: "mute", DesiredState: DesiredToggleState.On }
        && muteOnAlt is { CommandId: "mute", DesiredState: DesiredToggleState.On }
        && muteOff is { CommandId: "mute", DesiredState: DesiredToggleState.Off },
        "mute/unmute intents carry explicit DesiredState");
    Check(AssistantIntentResolver.ResolveDesiredBooleanState(muteOn, "mute", currentState: false)
        && AssistantIntentResolver.ResolveDesiredBooleanState(muteOn, "mute", currentState: true),
        "idempotent mute keeps muted=true");
    Check(!AssistantIntentResolver.ResolveDesiredBooleanState(muteOff, "mute", currentState: true)
        && !AssistantIntentResolver.ResolveDesiredBooleanState(muteOff, "mute", currentState: false),
        "idempotent unmute keeps muted=false");

    // Mismatched command ID or null intent must fall back cleanly to toggle
    Check(AssistantIntentResolver.ResolveDesiredBooleanState(wifiOff, QuickToggles.Bluetooth, currentState: false)
        && !AssistantIntentResolver.ResolveDesiredBooleanState(null, QuickToggles.Wifi, currentState: true),
        "mismatched command ID or null intent falls back to toggle");
}

// 9. IsDestructiveCommand safety contract & CommandCatalog alignment
{
    var expectedDestructiveIds = new[]
    {
        "restart", "shutdown", "sleep", "hibernate", "signout",
        "close-active", "close-all", "close-others", "clipboard-clear", "recycle-empty", "scout-exit"
    };
    var customConfirmedIds = new HashSet<string>(StringComparer.Ordinal)
    {
        // Window-close commands confirm with dynamic counts, scout-exit is handled in ScoutCommands,
        // and recycle-empty delegates to Windows' native SHEmptyRecycleBin confirmation dialog.
        "close-active", "close-all", "close-others", "recycle-empty", "scout-exit"
    };
    foreach (string id in expectedDestructiveIds)
    {
        Check(AssistantIntentResolver.IsDestructiveCommand(id), $"IsDestructiveCommand flags '{id}'");
        var spec = CommandCatalog.All.SingleOrDefault(c => c.Id == id);
        Check(spec is not null && (spec.Confirm || customConfirmedIds.Contains(id)),
            $"destructive command '{id}' exists in CommandCatalog and requires confirmation");
    }
    foreach (string safeId in new[] { "lock", "mute", "volume-50", "taskmgr", "settings", QuickToggles.Wifi, QuickToggles.Theme })
    {
        Check(!AssistantIntentResolver.IsDestructiveCommand(safeId), $"IsDestructiveCommand leaves safe command '{safeId}' unflagged");
    }
}

Console.WriteLine($"{checks} assistant intent checks passed.");
