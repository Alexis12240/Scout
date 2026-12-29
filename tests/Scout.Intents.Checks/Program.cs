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

// 10. Three-level VoiceIntentEngine (Rules -> Semantic 256D -> GBNF-constrained LLM) + safety policy
{
    var rulesOnly = new VoiceIntentEngine();

    // Bare wake phrase must NEVER execute an action
    foreach (string bare in new[] { "Scout", "scout.", "Hey Scout", "Oye Scout!", "Hola Scout" })
    {
        var r = rulesOnly.ResolveAsync(bare).GetAwaiter().GetResult();
        Check(r.Action == VoiceActionKind.None && !r.IsActionable && !r.CanExecuteDirectly,
            $"bare wake phrase '{bare}' resolves to None");
    }

    // Leading wake phrase + reversible command executes directly via Level 1
    var openCmd = rulesOnly.ResolveAsync("Scout, abre Spotify").GetAwaiter().GetResult();
    Check(openCmd.Action == VoiceActionKind.OpenApp
        && openCmd.Target == "Spotify"
        && openCmd.Level == VoiceIntentLevel.Rule
        && openCmd.CanExecuteDirectly
        && !openCmd.RequiresConfirmation,
        "voice Level 1 'Scout, abre Spotify' -> OpenApp direct");
    foreach (var (phrase, expectedAction) in new[]
    {
        ("Scout, sube el volumen al 60", VoiceActionKind.SetVolume),
        ("Oye Scout, baja el volumen", VoiceActionKind.SetVolume),
        ("Scout, sube el brillo al 80", VoiceActionKind.SetBrightness),
        ("Oye Scout, pausa la música", VoiceActionKind.MediaPlayPause),
        ("Scout, ventana a la izquierda", VoiceActionKind.WindowSnap)
    })
    {
        var r = rulesOnly.ResolveAsync(phrase).GetAwaiter().GetResult();
        Check(r.Action == expectedAction && r.Level == VoiceIntentLevel.Rule && r.CanExecuteDirectly && !r.RequiresConfirmation,
            $"voice Level 1 '{phrase}' -> {expectedAction} direct");
    }

    // Destructive / high-risk commands ALWAYS require confirmation
    foreach (string risky in new[] { "Hey Scout, apaga la computadora", "Scout, cierra esta ventana", "Oye Scout, borra ese archivo", "Scout, envía un mensaje a Juan" })
    {
        var r = rulesOnly.ResolveAsync(risky).GetAwaiter().GetResult();
        Check(r.IsActionable && r.RequiresConfirmation && !r.CanExecuteDirectly,
            $"high-risk voice command '{risky}' requires confirmation ({r.Action})");
    }

    // Natural spoken file/video search resolves directly to SearchFiles with clean Value
    var voiceSearchVideo = rulesOnly.ResolveAsync("Oye Scout, búscame el video donde salimos en la playa").GetAwaiter().GetResult();
    Check(voiceSearchVideo.Action == VoiceActionKind.SearchFiles
        && voiceSearchVideo.CanExecuteDirectly
        && !voiceSearchVideo.RequiresConfirmation
        && voiceSearchVideo.Value == "salimos en la playa",
        "voice Level 1 resolves spoken video search to SearchFiles with clean encoder text");

    var voiceSearchDate = rulesOnly.ResolveAsync("Scout, encuentra el pdf de marzo 2025").GetAwaiter().GetResult();
    Check(voiceSearchDate.Action == VoiceActionKind.SearchFiles
        && voiceSearchDate.CanExecuteDirectly,
        "voice Level 1 resolves spoken date+type file search to SearchFiles");

    var voiceSearchNegated = rulesOnly.ResolveAsync("Scout, no busques eso").GetAwaiter().GetResult();
    Check(voiceSearchNegated.Action == VoiceActionKind.None,
        "voice Level 1 does not hijack negated search phrasing");

    // Typed vague file/video requests starting with 'abre' must NOT be hijacked as AppLaunch by AssistantIntentResolver
    Check(AssistantIntentResolver.Resolve("abre el video donde salimos en la playa") is null
        && AssistantIntentResolver.Resolve("abre el archivo de excel donde tengo mis gastos") is null
        && AssistantIntentResolver.Resolve("abre el trabajo de la escuela hace unos meses") is null,
        "AssistantIntentResolver does not hijack vague file/video/memory queries as AppLaunch");

    // Typo-tolerant commands & colloquial Spanish variants
    Check(AssistantIntentResolver.Resolve("desactiva el blutooth") is { CommandId: QuickToggles.Bluetooth, DesiredState: DesiredToggleState.Off }
        && AssistantIntentResolver.Resolve("sube el volmen") is { CommandId: "volume-up" }
        && AssistantIntentResolver.Resolve("pon el brilo al 75") is { CommandId: "brightness-75" }
        && AssistantIntentResolver.Resolve("bloqea la pantalla") is { CommandId: "lock" }
        && AssistantIntentResolver.Resolve("abre configurcion") is { CommandId: "settings" }
        && AssistantIntentResolver.Resolve("bájale al volumen") is { CommandId: "volume-down" }
        && AssistantIntentResolver.Resolve("ponlo en silencio") is { CommandId: "mute", DesiredState: DesiredToggleState.On },
        "AssistantIntentResolver handles 1-edit command typos and colloquial Spanish volume/mute phrasing");

    // Level 2 semantic fallback when Level 1 does not match
    int llmCalls = 0;
    var semanticEngine = new VoiceIntentEngine(
        embedText: (text, _) =>
        {
            // Deterministic 4D unit test vectors: dark-theme cluster vs wifi cluster
            bool dark = text.Contains("oscuro", StringComparison.OrdinalIgnoreCase) || text.Contains("noche", StringComparison.OrdinalIgnoreCase);
            return Task.FromResult<float[]?>(dark ? [1f, 0f, 0f, 0f] : [0f, 1f, 0f, 0f]);
        },
        runConstrainedLlm: (_, _, _) => { llmCalls++; return Task.FromResult<string?>(null); });
    var semHit = semanticEngine.ResolveAsync("Scout, me lastima la luz de noche").GetAwaiter().GetResult();
    Check(semHit.Action == VoiceActionKind.ToggleTheme && semHit.Level == VoiceIntentLevel.Semantic && semHit.CanExecuteDirectly && llmCalls == 0,
        "voice Level 2 resolves semantic variant without calling Level 3 LLM");

    // Level 3 GBNF-constrained LLM fallback only when Level 1 & Level 2 both doubt
    var llmEngine = new VoiceIntentEngine(
        embedText: (_, _) => Task.FromResult<float[]?>([0f, 0f, 0f, 0f]),
        runConstrainedLlm: (_, grammar, _) =>
        {
            Check(grammar == VoiceIntentGrammar.Gbnf && grammar.Contains("\\\"OpenApp\\\""), "Level 3 passes closed GBNF grammar");
            return Task.FromResult<string?>("""{"action":"OpenApp","target":"Spotify","value":null,"confidence":0.88}""");
        });
    var llmHit = llmEngine.ResolveAsync("Scout, ponme algo para escuchar música").GetAwaiter().GetResult();
    Check(llmHit.Action == VoiceActionKind.OpenApp && llmHit.Target == "Spotify" && llmHit.Level == VoiceIntentLevel.Llm && llmHit.CanExecuteDirectly,
        "voice Level 3 parses GBNF JSON into closed VoiceActionKind");

    // What each order ends in: done, asked, not done by voice, or left as a search
    VoiceIntentResult Hear(string phrase) => rulesOnly.ResolveAsync(phrase).GetAwaiter().GetResult();
    foreach (var (phrase, outcome, action) in new[]
    {
        ("Scout, abre la calculadora.", VoiceOutcome.Run, VoiceActionKind.OpenApp), ("Pon Spotify", VoiceOutcome.Run, VoiceActionKind.OpenApp),
        ("Por favor, baja el brillo.", VoiceOutcome.Run, VoiceActionKind.SetBrightness), ("Súbele un poco al brillo", VoiceOutcome.Run, VoiceActionKind.SetBrightness),
        ("Para la música", VoiceOutcome.Run, VoiceActionKind.MediaPlayPause), ("Siguiente canción", VoiceOutcome.Run, VoiceActionKind.MediaNext),
        ("Pon el modo oscuro", VoiceOutcome.Run, VoiceActionKind.ToggleTheme), ("Apaga el wifi", VoiceOutcome.Run, VoiceActionKind.ToggleWifi),
        ("Ventana a la izquierda", VoiceOutcome.Run, VoiceActionKind.WindowSnap), ("Bloquea la pantalla", VoiceOutcome.Run, VoiceActionKind.LockScreen),
        ("Vacía la papelera", VoiceOutcome.Ask, VoiceActionKind.EmptyRecycleBin), ("Limpia el portapapeles", VoiceOutcome.Ask, VoiceActionKind.ClearClipboard),
        ("Borra el portapapeles", VoiceOutcome.Ask, VoiceActionKind.ClearClipboard), ("Cierra Scout", VoiceOutcome.Ask, VoiceActionKind.ExitScout),
        ("Apaga la computadora", VoiceOutcome.Ask, VoiceActionKind.Shutdown), ("Reinicia la computadora", VoiceOutcome.Ask, VoiceActionKind.Restart),
        ("Suspende la computadora", VoiceOutcome.Ask, VoiceActionKind.Sleep), ("Hiberna", VoiceOutcome.Ask, VoiceActionKind.Hibernate), ("Cierra sesión", VoiceOutcome.Ask, VoiceActionKind.SignOut),
        ("Cierra esta ventana", VoiceOutcome.Ask, VoiceActionKind.CloseWindow), ("Cierra todas las aplicaciones", VoiceOutcome.Ask, VoiceActionKind.CloseAllWindows),
        ("Borra ese archivo", VoiceOutcome.Decline, VoiceActionKind.DeleteFile), ("Envía un mensaje a Juan", VoiceOutcome.Decline, VoiceActionKind.SendMessage),
        ("Búscame el pdf de marzo", VoiceOutcome.Leave, VoiceActionKind.SearchFiles), ("Presupuesto 2026", VoiceOutcome.Leave, VoiceActionKind.None),
        ("Papelera de reciclaje", VoiceOutcome.Leave, VoiceActionKind.None), ("No vacíes la papelera", VoiceOutcome.Leave, VoiceActionKind.None), ("Cierra", VoiceOutcome.Leave, VoiceActionKind.None)
    })
    {
        var heard = Hear(phrase);
        Check(heard.Action == action && VoiceOrders.Outcome(heard) == outcome, $"voice order '{phrase}' -> {outcome} {action} (was {VoiceOrders.Outcome(heard)} {heard.Action})");
    }
    Check(Hear("cierra la app Wallpaper").Action == VoiceActionKind.CloseWindow, "'all' inside a name does not close every window");
    Check(Hear("cierra esta ventana").CommandId == "close-active" && Hear("cierra todas las ventanas").CommandId == "close-all", "closing windows by voice has its command");
    Check(Hear("pausa la música").Value == "pause" && Hear("reanuda la música").Value == "play", "pause and play are told apart");
    int? Asked(string phrase, int now) => VoiceOrders.Level(Hear(phrase), now);
    Check(Asked("volumen al 60", 20) == 60 && Hear("volumen al 60").CommandId is null && Asked("volumen al 50", 20) == 50 && Asked("brillo al 0", 20) == 0, "the level is the one asked for, not the nearest command");
    Check(Asked("sube el volumen", 20) == 30 && Asked("sube el volumen", 95) == 100 && Asked("baja el volumen", 4) == 0 && Asked("baja el brillo", 60) == 50, "up and down move one step and stop at the ends");

    // The level in words, the ways of asking and the ends that the dictation loses
    foreach (var (phrase, level) in new[]
    {
        ("Sube el brillo al cien por ciento", 100), ("Sube el brillo al cien por cien.", 100), ("Baja el brillo a la mitad", 50), ("Pon el brillo al setenta y cinco por ciento", 75), ("Sube el brillo al máximo", 100),
        ("Baja el brillo al mínimo", 0), ("Baja el brillo, a la mita", 50), ("Súbele el brillo al máxi", 100), ("Con el brillo al setenta y cinco por ciento", 75), ("Baja el volumen a veinte", 20),
        ("Pon el volumen a treinta y cinco", 35), ("Pone el volumen a treinta y", 30), ("Sube el volumen un veinte por ciento", 60), ("Quiero que subas el brillo", 50), ("Baja el brío a la mitad", 50), ("Sube el bri", 50), ("Baja el bolumen al veinte", 20), ("¿Puedes subirle al brillo?", 50),
        ("Más brillo, por favor", 50), ("Baja un poco el volumen", 30), ("Sube todo el brillo", 100), ("Set the brightness to fifty percent", 50), ("Turn the volume up", 50), ("Oye Scout, me subes el volumen", 50)
    })
        Check(VoiceOrders.Outcome(Hear(phrase)) == VoiceOutcome.Run && Asked(phrase, 40) == level, $"the level of '{phrase}' is {level} (was {Asked(phrase, 40)})");
    foreach (var (phrase, outcome, action) in new[]
    {
        ("Quiero que abras Spotify", VoiceOutcome.Run, VoiceActionKind.OpenApp), ("¿Me abres Spotify, por favor?", VoiceOutcome.Run, VoiceActionKind.OpenApp), ("¿Puedes apagar el wifi?", VoiceOutcome.Run, VoiceActionKind.ToggleWifi),
        ("Quiero que pongas el modo oscuro", VoiceOutcome.Run, VoiceActionKind.ToggleTheme), ("Abra Spotify", VoiceOutcome.Run, VoiceActionKind.OpenApp), ("Quita el sonido", VoiceOutcome.Run, VoiceActionKind.ToggleMute), ("Por favor bloquea la pantalla", VoiceOutcome.Run, VoiceActionKind.LockScreen),
        ("Quiero que apagues la computadora", VoiceOutcome.Ask, VoiceActionKind.Shutdown), ("Necesito que cierres esta ventana", VoiceOutcome.Ask, VoiceActionKind.CloseWindow)
    })
        Check(Hear(phrase).Action == action && VoiceOrders.Outcome(Hear(phrase)) == outcome, $"asked another way '{phrase}' -> {outcome} {action} (was {Hear(phrase).Action})");
    // Text to look for, even with the same words
    foreach (string phrase in new[] { "Manga volumen 3", "Harry Potter volumen 7", "Informe del brillo", "Brillo solar", "Cierre de mes", "Subir de nivel", "Por qué baja el volumen", "Cómo subir el brillo", "Qué es el brillo",
        "Quiero aprender a cocinar", "Baja el volumen de ventas", "El volumen de un cilindro", "Volumen y brillo", "Más allá del brillo", "No subas el brillo", "Busca el brillo de las estrellas", "Sube el archivo al drive", "Baja el video", "Sube el vino al cuarto", "Tarea para mañana" })
        Check(VoiceOrders.Outcome(Hear(phrase)) == VoiceOutcome.Leave, $"'{phrase}' stays as a search (was {Hear(phrase).Action})");
    Check(AssistantIntentResolver.Resolve("sube el brillo al cien por ciento")?.CommandId == "brightness-100" && AssistantIntentResolver.Resolve("baja el volumen a la mitad")?.CommandId == "volume-50", "written in words, the level has its row");

    // Folders and tools of Windows are opened, not looked for as an application
    foreach (var (phrase, command) in new[] { ("Puedes abrir documentos", "documents"), ("Abre documentos", "documents"), ("¿Puedes abrir mis descargas?", "downloads"), ("Abre descargas", "downloads"), ("Abre el administrador de tareas", "taskmgr") })
        Check(Hear(phrase) is { Action: VoiceActionKind.OpenSettings } opened && opened.CommandId == command && VoiceOrders.Outcome(opened) == VoiceOutcome.Run, $"'{phrase}' opens {command} (was {Hear(phrase).Action} {Hear(phrase).Target})");

    // «Al» is misheard more than any other word
    foreach (string phrase in new[] { "Sube el volumen de setenta", "Sube el volumen del setenta", "Pon el volumen hay setenta", "Sube el volumen al setenta", "Sube el volumen asetenta", "Con el volumen del setenta por ciento" })
        Check(VoiceOrders.Outcome(Hear(phrase)) == VoiceOutcome.Run && VoiceOrders.Level(Hear(phrase), 40) == 70, $"'{phrase}' sets the volume to 70 (was {Hear(phrase).Value})");
    foreach (string phrase in new[] { "Calcula el volumen de 20", "Sube el volumen de 20 archivos", "El volumen de 20", "Sube el volumen no setenta" })
        Check(VoiceOrders.Outcome(Hear(phrase)) == VoiceOutcome.Leave, $"'{phrase}' is not a level");

    // A resemblance is not enough to do something, and never to turn off what was not named
    VoiceOutcome Near(VoiceActionKind action, float likeness, string? value = null) => VoiceOrders.Outcome(new(action, null, value, likeness, VoiceIntentLevel.Semantic, VoiceIntentPolicy.RequiresConfirmation(action, likeness), VoiceIntentPolicy.DefaultCommandId(action, value)));
    Check(Near(VoiceActionKind.Shutdown, .7f) == VoiceOutcome.Leave && Near(VoiceActionKind.Shutdown, .9f) == VoiceOutcome.Ask && Near(VoiceActionKind.DeleteFile, .7f) == VoiceOutcome.Leave, "a distant resemblance stays as a search");
    Check(Near(VoiceActionKind.ToggleWifi, .9f) == VoiceOutcome.Leave && Near(VoiceActionKind.SetVolume, .9f) == VoiceOutcome.Leave && Near(VoiceActionKind.ToggleTheme, .9f, "dark") == VoiceOutcome.Run, "without knowing which way, nothing is changed");
    foreach (var kind in Enum.GetValues<VoiceActionKind>().Where(VoiceIntentPolicy.IsDestructive))
        Check(VoiceOrders.Outcome(new(kind, null, null, 1f, VoiceIntentLevel.Rule, false)) is VoiceOutcome.Ask or VoiceOutcome.Decline, $"{kind} never runs by itself");

    Hit App(string title) => new(title, "C:/" + title + ".lnk", "", "", HitKinds.App);
    var installed = new[] { App("Visual Studio Code"), App("Visual Studio"), App("Google Chrome"), App("Calculadora") };
    Check(VoiceOrders.Application("visual studio", installed)?.Title == "Visual Studio" && VoiceOrders.Application("Chrome", installed)?.Title == "Google Chrome"
        && VoiceOrders.Application("chrom", installed) is null && VoiceOrders.Application("archivo tarea", installed) is null, "only an installed application that was named is opened");
    Hit[] split = [App("Antigravity"), App("Power BI")];
    Check(new[] { "Antigravity", "anti gravity", "anti-gravity", "Anti Gravity." }.All(name => VoiceOrders.Application(name.TrimEnd('.'), split)?.Title == "Antigravity") && VoiceOrders.Application("gravity", split) is null, "a name heard in two words opens the same application");

    Hit[] similar = [App("Word"), App("WordPad"), App("Visual Studio"), App("Visual Studio Code"), App("Google Chrome"), App("Antigravity")];
    foreach (var (heard, pause) in new[]
    {
        ("Abre Antigravity", VoiceOrders.WholePause), ("Abre Chrome", VoiceOrders.WholePause), ("Sube el brillo al cien por ciento", VoiceOrders.WholePause), ("Siguiente canción", VoiceOrders.WholePause), ("Apaga el wifi", VoiceOrders.WholePause),
        ("Abre Word", VoiceOrders.OpenEndedPause), ("Abre Visual Studio", VoiceOrders.OpenEndedPause), ("Abre Google", VoiceOrders.OpenEndedPause), ("Sube el brillo", VoiceOrders.OpenEndedPause), ("Sube el volumen al dos", VoiceOrders.OpenEndedPause),
        ("Abre Antig", VoiceOrders.SearchPause), ("Busca fotos de cocodrilo", VoiceOrders.SearchPause), ("Presupuesto 2026", VoiceOrders.SearchPause), ("Apaga la computadora", VoiceOrders.SearchPause)
    })
        Check(VoiceOrders.Pause(Hear(heard), similar) == pause, $"after '{heard}' the silence that ends it is {pause} ms (was {VoiceOrders.Pause(Hear(heard), similar)})");

    foreach (string heard in new[] { "Abre", "Abre.", "Busca.", "Oye, busca", "Hey Scout, abre", "Pon", "¿Puedes abrir", "Anota que", "Anota que..", "Apunta", "Recuérdame", "Recuérdame que", "Sube el volumen al", "Abre la carpeta de", "Pon música de", "Pon pausa y", "Muéstrame las" })
        Check(OrderText.Halfway(heard), $"'{heard}' was left halfway");
    foreach (string heard in new[] { "", "Scout", "Pausa", "Pon pausa", "Silencia", "Sigue", "Para", "Baja el volumen", "Baja el volumen al veinte", "Pon música de Caifanes", "Abre Word", "Siguiente canción", "Anota comprar pan", "Mejor a las 9", "Más", "No", "Sí", "Por qué", "Presupuesto para", "Contrato de la casa", "Apaga la computadora", "Cierra", "Maximiza" })
        Check(!OrderText.Halfway(heard), $"'{heard}' is not left halfway");

    // Low confidence or unknown action from LLM must require confirmation or be rejected
    Check(VoiceIntentGrammar.TryParseLlmJson("""{"action":"OpenApp","target":"Spotify","value":null,"confidence":0.52}""", out var lowConf)
        && lowConf.RequiresConfirmation && !lowConf.CanExecuteDirectly,
        "low-confidence LLM intent requires confirmation");
    Check(!VoiceIntentGrammar.TryParseLlmJson("""{"action":"FormatHardDrive","target":"C:","value":null,"confidence":0.99}""", out _),
        "unknown action outside closed enum is rejected");
}

if (args.Contains("--benchmark", StringComparer.OrdinalIgnoreCase))
{
    static string Stats(List<double> ms)
    {
        ms.Sort();
        double p50 = ms[(int)Math.Floor((ms.Count - 1) * 0.50)];
        double p95 = ms[(int)Math.Floor((ms.Count - 1) * 0.95)];
        return $"p50={p50:F3} ms | p95={p95:F3} ms | max={ms[^1]:F3} ms (n={ms.Count})";
    }

    var sw = new System.Diagnostics.Stopwatch();
    // Stage 1: AcousticWakeWordEngine CPU frame (20 ms chunk) with speech-like formant envelope
    int sr = PcmAudioResampler.TargetSampleRate;
    float[] synth = new float[(int)(sr * 0.72)];
    var rng = new Random(42);
    for (int i = 0; i < synth.Length; i++)
    {
        double u = (double)i / synth.Length, t = (double)i / sr;
        double env = Math.Sin(Math.PI * u);
        double sig = env * (0.45 * Math.Sin(2 * Math.PI * 520 * t) + 0.35 * Math.Sin(2 * Math.PI * 1750 * t) + 0.20 * Math.Sin(2 * Math.PI * 2600 * t));
        synth[i] = Math.Clamp((float)(sig * 0.22 + ((rng.NextDouble() * 2.0) - 1.0) * 0.002), -1f, 1f);
    }
    var enroll = new VoiceProfileEnrollmentSession("hey scout");
    var now = DateTimeOffset.UtcNow;
    enroll.TryAddSample(synth, now, out _);
    enroll.TryAddSample(synth, now.AddSeconds(1), out _);
    enroll.TryAddSample(synth, now.AddSeconds(2), out _);
    var wakeEngine = new AcousticWakeWordEngine(enroll.BuildProfile(now.AddSeconds(3)));
    float[] chunk = synth[..320];
    var s1 = new List<double>(200);
    for (int i = 0; i < 200; i++) { sw.Restart(); wakeEngine.EvaluateFrame(chunk); sw.Stop(); s1.Add(sw.Elapsed.TotalMilliseconds); }

    // Stage 3: Text -> Intent (Level 1 Rules)
    string[] corpus =
    [
        "Scout, abre Spotify", "Oye Scout, ábreme Chrome", "Hey Scout, desactiva el wifi", "Scout, pon modo oscuro",
        "Scout, sube el volumen al 50", "Oye Scout, silencia el audio", "Hey Scout, apaga el equipo", "Scout, bloquea la pantalla",
        "Scout, baja el brillo al 25", "Oye Scout, pausa la música", "Scout, siguiente canción", "Scout, cierra esta ventana",
        "Scout, abre configuración", "Scout, enciende el bluetooth", "Scout, pon modo claro", "Scout, reinicia la computadora"
    ];
    var voiceEngine = new VoiceIntentEngine();
    var s3 = new List<double>(corpus.Length * 50);
    for (int iter = 0; iter < 50; iter++)
    {
        foreach (string q in corpus)
        {
            sw.Restart();
            _ = voiceEngine.ResolveAsync(q).GetAwaiter().GetResult();
            sw.Stop();
            s3.Add(sw.Elapsed.TotalMilliseconds);
        }
    }

    // Stage 4: Intent -> Action target resolution (BestMatch)
    var s4 = new List<double>(200);
    string[] actionQueries = ["abre Spotify", "desactiva el wifi", "pon modo oscuro", "sube el volumen al 50"];
    for (int iter = 0; iter < 50; iter++)
    {
        foreach (string q in actionQueries)
        {
            sw.Restart();
            _ = LauncherSelection.BestMatch(q, [], sampleApps, activeCommands, competingDocs);
            sw.Stop();
            s4.Add(sw.Elapsed.TotalMilliseconds);
        }
    }

    Console.WriteLine($"BENCH Stage1_WakeFrame_CPU: {Stats(s1)}");
    Console.WriteLine($"BENCH Stage3_TextToIntent_L1: {Stats(s3)}");
    Console.WriteLine($"BENCH Stage4_IntentToAction: {Stats(s4)}");
}

Console.WriteLine($"{checks} assistant intent checks passed.");
