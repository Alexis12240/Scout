using System.Globalization;
using System.Text.RegularExpressions;

namespace Scout.Core;

public enum AssistantIntentKind
{
    Command,
    QuickToggle,
    AppLaunch
}

public enum DesiredToggleState
{
    Toggle,
    On,
    Off
}

/// <summary>
/// Structured resolution of a conversational Spanish or English OS assistant request.
/// Pure classification only: never executes actions, weakens confirmation dialogs, or
/// hijacks filtered file queries. For <see cref="QuickToggles.Theme"/>,
/// <see cref="DesiredToggleState.On"/> denotes Light mode (<see cref="TargetValue"/> = <c>"light"</c>)
/// and <see cref="DesiredToggleState.Off"/> denotes Dark mode (<see cref="TargetValue"/> = <c>"dark"</c>).
/// </summary>
public sealed record AssistantIntent(
    AssistantIntentKind Kind,
    string? CommandId = null,
    DesiredToggleState DesiredState = DesiredToggleState.Toggle,
    string? AppQuery = null,
    bool IsDestructive = false,
    string? TargetValue = null)
{
    /// <summary>True when the resolved intent is non-destructive and safe for non-destructive flows.</summary>
    public bool IsSafeForAutoExecution => !IsDestructive;
}

/// <summary>
/// Deterministic natural-language OS assistant intent engine for Spanish and English queries.
/// </summary>
public static partial class AssistantIntentResolver
{
    const int MaxQueryLength = 160;

    [GeneratedRegex(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex WordRegex();

    [GeneratedRegex(@"(?:^|\s)(?:don't|doesn't|can't|won't|shouldn't|wouldn't)\b", RegexOptions.CultureInvariant)]
    private static partial Regex EnglishNegatedContractionRegex();

    [GeneratedRegex(
        @"^(?:(?:por\s+favor|porfa|puedes|podr[ií]as|quiero|quisiera|necesito|please|can\s+you|could\s+you)\s+)*" +
        @"(?<verb>[aá]breme|abrirme|abre|abrir|l[aá]nzame|lanza|lanzar|in[ií]ciame|inicia|iniciar|ejec[uú]tame|ejecuta|ejecutar|arranca|arrancar|open|launch|start|run)\s+" +
        @"(?:(?:la\s+app(?:\s+de)?|la\s+aplicaci[oó]n(?:\s+de)?|el\s+programa(?:\s+de)?|the\s+app|the\s+application|app|el|la|the)\s+)?" +
        @"(?<target>.+?)(?:\s+(?:por\s+favor|porfa|please))?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex AppLaunchRegex();

    static readonly HashSet<string> NegationWords = new(StringComparer.Ordinal)
    {
        "no", "not", "nunca", "never", "sin", "without", "dont", "cant", "wont", "ne", "nicht", "nao", "non"
    };

    static readonly HashSet<string> ConversationalFillers = new(StringComparer.Ordinal)
    {
        "por", "favor", "porfa", "puedes", "podrias", "quiero", "quisiera", "necesito",
        "please", "can", "could", "would", "you", "me", "el", "la", "los", "las",
        "un", "una", "unos", "unas", "de", "del", "a", "al", "en", "para", "the", "to", "on", "mi", "mis", "my"
    };

    static readonly HashSet<string> EnableVerbs = new(StringComparer.Ordinal)
    {
        "activa", "activar", "activame", "enciende", "encender", "enciendeme",
        "prende", "prender", "prendeme", "pon", "poner", "ponme", "habilita", "habilitar",
        "enable", "set"
    };

    static readonly HashSet<string> DisableVerbs = new(StringComparer.Ordinal)
    {
        "desactiva", "desactivar", "desactivame", "apaga", "apagar", "apagame",
        "deshabilita", "deshabilitar", "quita", "quitar", "quitame", "disable"
    };

    static readonly HashSet<string> SwitchVerbs = new(StringComparer.Ordinal)
    {
        "cambia", "cambiar", "cambiame", "alterna", "alternar", "toggle", "switch", "change"
    };

    static readonly HashSet<string> OpenVerbs = new(StringComparer.Ordinal)
    {
        "abreme", "abrirme", "abre", "abrir", "muestra", "mostrar", "muestrame",
        "ir", "ve", "llevame", "open", "show", "go"
    };

    static readonly HashSet<string> LaunchVerbs = new(StringComparer.Ordinal)
    {
        "abreme", "abrirme", "abre", "abrir", "lanzame", "lanza", "lanzar",
        "iniciame", "inicia", "iniciar", "ejecutame", "ejecuta", "ejecutar",
        "arranca", "arrancar", "open", "launch", "start", "run"
    };

    static readonly HashSet<string> DeviceNouns = new(StringComparer.Ordinal)
    {
        "computadora", "compu", "equipo", "pc", "ordenador", "laptop", "maquina", "sistema", "windows",
        "computer", "machine", "system", "workstation"
    };

    static readonly HashSet<string> WindowNouns = new(StringComparer.Ordinal)
    {
        "ventana", "window", "app", "aplicacion", "pantalla", "screen"
    };

    static readonly HashSet<string> BlockedAppTargetWords = new(StringComparer.Ordinal)
    {
        "archivo", "archivos", "fichero", "ficheros", "file", "files",
        "carpeta", "carpetas", "folder", "folders",
        "documento", "documentos", "document", "documents",
        "pdf", "pdfs", "imagen", "imagenes", "foto", "fotos", "image", "images", "photo", "photos",
        "video", "videos", "audio", "audios", "musica", "music", "nota", "notas", "note", "notes",
        "que", "cual", "cuales", "donde", "como", "cuando", "what", "which", "where", "how", "when"
    };

    static readonly HashSet<string> DestructiveCommandIds = new(StringComparer.Ordinal)
    {
        "restart", "shutdown", "sleep", "hibernate", "signout",
        "close-active", "close-all", "close-others", "clipboard-clear", "recycle-empty", "scout-exit"
    };

    static readonly HashSet<int> SupportedVolumeLevels = [0, 25, 50, 75, 100];
    static readonly HashSet<int> SupportedBrightnessLevels = [25, 50, 75, 100];

    /// <summary>Returns true when a command ID is destructive and must never be auto-executed without confirmation.</summary>
    public static bool IsDestructiveCommand(string commandId) =>
        DestructiveCommandIds.Contains(commandId);

    /// <summary>Resolves the target boolean state for an idempotent OS toggle or mute command,
    /// honoring <see cref="AssistantIntent.DesiredState"/> when the intent matches <paramref name="commandId"/>
    /// and falling back to toggling <paramref name="currentState"/> otherwise.</summary>
    public static bool ResolveDesiredBooleanState(AssistantIntent? intent, string commandId, bool currentState)
    {
        if (intent is null || !string.Equals(intent.CommandId, commandId, StringComparison.Ordinal))
        {
            return !currentState;
        }

        return intent.DesiredState switch
        {
            DesiredToggleState.On => true,
            DesiredToggleState.Off => false,
            _ => !currentState
        };
    }

    /// <summary>Resolves the target Windows theme (<c>true</c> = Light, <c>false</c> = Dark)
    /// from an intent's <see cref="AssistantIntent.TargetValue"/> and <see cref="AssistantIntent.DesiredState"/>,
    /// falling back to toggling <paramref name="currentlyLight"/> when unspecified.</summary>
    public static bool ResolveDesiredLightTheme(AssistantIntent? intent, bool currentlyLight)
    {
        if (intent is null || !string.Equals(intent.CommandId, QuickToggles.Theme, StringComparison.Ordinal))
        {
            return !currentlyLight;
        }

        return ResolveDesiredLightTheme(intent.DesiredState, intent.TargetValue, currentlyLight);
    }

    /// <summary>Resolves the target Windows theme (<c>true</c> = Light, <c>false</c> = Dark)
    /// from explicit <paramref name="desiredState"/> and <paramref name="targetValue"/>.</summary>
    public static bool ResolveDesiredLightTheme(DesiredToggleState desiredState, string? targetValue, bool currentlyLight)
    {
        if (string.Equals(targetValue, "light", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(targetValue, "dark", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return desiredState switch
        {
            DesiredToggleState.On => true,
            DesiredToggleState.Off => false,
            _ => !currentlyLight
        };
    }

    /// <summary>Resolves a conversational Spanish or English query into a structured OS assistant intent, or null.</summary>
    public static AssistantIntent? Resolve(string? query, SearchQuery? parsedFilter = null)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return null;
        }
        string trimmed = query.Trim();
        if (trimmed.Length == 0 || trimmed.Length > MaxQueryLength)
        {
            return null;
        }
        if (trimmed.StartsWith("web:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var filter = parsedFilter ?? SearchQuery.Parse(trimmed);
        if (filter.HasFilters || filter.HasSoftHints)
        {
            return null;
        }

        trimmed = OrderText.Plain(trimmed);
        string normalized = Ranking.Normalize(trimmed);
        if (EnglishNegatedContractionRegex().IsMatch(normalized))
        {
            return null;
        }

        var tokens = ExtractNormalizedTokens(normalized);
        if (tokens.Count == 0 || HasNegation(tokens))
        {
            return null;
        }

        // Preserve Scout's own settings/actions when the user explicitly addresses Scout.
        if (tokens.Contains("scout"))
        {
            return null;
        }

        // What is of Scout goes before the page of Windows with the same name.
        if (ScoutPlaces.Find(trimmed) is { } place)
        {
            return new AssistantIntent(AssistantIntentKind.Command, place.Command);
        }

        if (TryResolveQuickToggle(tokens) is { } toggleIntent)
        {
            return toggleIntent;
        }

        if (TryResolveAudioAndMedia(trimmed, tokens) is { } audioIntent)
        {
            return audioIntent;
        }

        if (TryResolveWindowManagement(tokens) is { } windowIntent)
        {
            return windowIntent;
        }

        if (TryResolvePowerAndSession(tokens) is { } powerIntent)
        {
            return powerIntent;
        }

        if (TryResolveSettingsAndFolders(tokens) is { } settingsIntent)
        {
            return settingsIntent;
        }

        if (TryResolveWindowsTool(trimmed, tokens) is { } toolIntent)
        {
            return toolIntent;
        }

        // Do not hijack Scout's own intent vocabulary as an app launch.
        if (ScoutActions.Intent(trimmed) is not null)
        {
            return null;
        }

        if (TryResolveAppLaunch(trimmed) is { } appIntent)
        {
            return appIntent;
        }

        return null;
    }

    static readonly string[] TypoTolerantCommandKeywords =
    [
        "bluetooth", "volumen", "brillo", "silencio", "silencia", "silenciar",
        "reinicia", "reiniciar", "bloquea", "bloquear", "suspende", "suspender",
        "hiberna", "hibernar", "configuracion", "ajustes", "pantalla", "ventana",
        "maximiza", "maximizar", "minimiza", "minimizar", "restaura", "restaurar",
        "escritorio", "descargas", "documentos", "explorador", "bateria", "almacenamiento",
        "notificaciones", "hotspot", "brightness", "volume", "settings", "restart",
        "shutdown", "hibernate", "suspend", "maximize", "minimize", "restore", "desktop"
    ];

    static readonly HashSet<string> ExactCommandKeywords = new(TypoTolerantCommandKeywords, StringComparer.Ordinal);

    static string NormalizeCommandToken(string token)
    {
        if (token.Length < Ranking.MinTypoTermLength || ExactCommandKeywords.Contains(token))
        {
            return token;
        }

        for (int i = 0; i < TypoTolerantCommandKeywords.Length; i++)
        {
            string candidate = TypoTolerantCommandKeywords[i];
            if (Math.Abs(candidate.Length - token.Length) <= 1 && Ranking.IsWithinOneTypo(candidate, token))
            {
                return candidate;
            }
        }

        return token;
    }

    static List<string> ExtractNormalizedTokens(string normalized)
    {
        var raw = new List<string>();
        foreach (var match in WordRegex().EnumerateMatches(normalized.AsSpan()))
        {
            raw.Add(normalized.Substring(match.Index, match.Length));
        }

        // Collapse "wi fi" (from "Wi-Fi" or "wi fi") into a single canonical "wifi" token
        // and repair 1-edit typos on command keywords (>= 5 chars).
        var merged = new List<string>(raw.Count);
        for (int i = 0; i < raw.Count; i++)
        {
            if (raw[i] == "wi" && i + 1 < raw.Count && raw[i + 1] == "fi")
            {
                merged.Add("wifi");
                i++;
            }
            else
            {
                merged.Add(NormalizeCommandToken(raw[i]));
            }
        }
        return merged;
    }

    static bool HasNegation(List<string> tokens)
    {
        for (int i = 0; i < tokens.Count; i++)
        {
            if (NegationWords.Contains(tokens[i]))
            {
                return true;
            }
        }
        return false;
    }

    static bool TryExtractToggleAction(List<string> tokens, out DesiredToggleState state, out List<string> remaining)
    {
        state = DesiredToggleState.Toggle;
        bool hasAction = false;
        remaining = new List<string>(tokens.Count);

        for (int i = 0; i < tokens.Count; i++)
        {
            string token = tokens[i];
            if (token is "turn" or "switch" && i + 1 < tokens.Count && tokens[i + 1] is "on" or "off")
            {
                state = tokens[i + 1] == "on" ? DesiredToggleState.On : DesiredToggleState.Off;
                hasAction = true;
                i++;
                continue;
            }
            if (token is "on" or "off" && i > 0 && remaining.Count > 0)
            {
                state = token == "on" ? DesiredToggleState.On : DesiredToggleState.Off;
                hasAction = true;
                continue;
            }
            if (EnableVerbs.Contains(token))
            {
                state = DesiredToggleState.On;
                hasAction = true;
                continue;
            }
            if (DisableVerbs.Contains(token))
            {
                state = DesiredToggleState.Off;
                hasAction = true;
                continue;
            }
            if (SwitchVerbs.Contains(token))
            {
                if (!hasAction)
                {
                    state = DesiredToggleState.Toggle;
                    hasAction = true;
                }
                continue;
            }
            if (ConversationalFillers.Contains(token))
            {
                continue;
            }
            remaining.Add(token);
        }

        return hasAction;
    }

    static AssistantIntent? TryResolveQuickToggle(List<string> tokens)
    {
        bool hasAction = TryExtractToggleAction(tokens, out var actionState, out var remaining);
        if (remaining.Count == 0)
        {
            return null;
        }

        // 1. System Theme (Light / Dark mode)
        bool hasModeOrThemeWord = remaining.Any(t => t is "modo" or "tema" or "mode" or "theme" or "apariencia");
        bool hasLightWord = remaining.Any(t => t is "claro" or "clara" or "light");
        bool hasDarkWord = remaining.Any(t => t is "oscuro" or "oscura" or "dark");
        bool allThemeTokens = remaining.All(t => t is "modo" or "tema" or "mode" or "theme" or "apariencia" or "claro" or "clara" or "light" or "oscuro" or "oscura" or "dark" or "windows" or "sistema" or "system");

        if (allThemeTokens && (hasLightWord ^ hasDarkWord) && (hasModeOrThemeWord || hasAction))
        {
            bool wantsLight;
            if (hasLightWord)
            {
                wantsLight = actionState != DesiredToggleState.Off;
            }
            else
            {
                wantsLight = actionState == DesiredToggleState.Off;
            }
            return new AssistantIntent(
                AssistantIntentKind.QuickToggle,
                QuickToggles.Theme,
                wantsLight ? DesiredToggleState.On : DesiredToggleState.Off,
                TargetValue: wantsLight ? "light" : "dark");
        }

        if (allThemeTokens && hasAction && !hasLightWord && !hasDarkWord && remaining.Any(t => t is "tema" or "theme"))
        {
            return new AssistantIntent(AssistantIntentKind.QuickToggle, QuickToggles.Theme, DesiredToggleState.Toggle);
        }

        // 2. Wi-Fi (requires explicit toggle/on/off verb; plain "wifi" or "abre wifi" handled elsewhere)
        if (hasAction && remaining.All(t => t is "wifi" or "wireless" or "red" or "inalambrica") && remaining.Any(t => t is "wifi" or "wireless" or "inalambrica"))
        {
            return new AssistantIntent(AssistantIntentKind.QuickToggle, QuickToggles.Wifi, actionState);
        }

        // 3. Bluetooth (requires explicit toggle/on/off verb; "abre bluetooth" opens win:bluetooth)
        if (hasAction && remaining.Count == 1 && remaining[0] is "bluetooth" or "bt")
        {
            return new AssistantIntent(AssistantIntentKind.QuickToggle, QuickToggles.Bluetooth, actionState);
        }

        // 4. Mobile Hotspot
        if (hasAction && IsHotspotTarget(remaining))
        {
            return new AssistantIntent(AssistantIntentKind.QuickToggle, QuickToggles.Hotspot, actionState);
        }

        // 5. Screen projection & Cast
        var meaningful = StripFillers(tokens);
        if (meaningful.Count > 0)
        {
            string joined = string.Join(' ', meaningful);
            if (joined is "duplicar pantalla" or "duplica pantalla" or "duplicate screen" or "duplicate display" or "clonar pantalla" or "clona pantalla")
            {
                return new AssistantIntent(AssistantIntentKind.QuickToggle, QuickToggles.ProjectDuplicate);
            }
            if (joined is "extender pantalla" or "extiende pantalla" or "extend screen" or "extend display")
            {
                return new AssistantIntent(AssistantIntentKind.QuickToggle, QuickToggles.ProjectExtend);
            }
            if (joined is "solo pantalla pc" or "pc screen only")
            {
                return new AssistantIntent(AssistantIntentKind.QuickToggle, QuickToggles.ProjectPc);
            }
            if (joined is "solo segunda pantalla" or "second screen only" or "solo monitor externo")
            {
                return new AssistantIntent(AssistantIntentKind.QuickToggle, QuickToggles.ProjectSecond);
            }
            if (joined is "proyectar pantalla" or "proyecta pantalla" or "proyectar" or "project screen" or "project display")
            {
                return new AssistantIntent(AssistantIntentKind.QuickToggle, QuickToggles.ProjectExtend);
            }
            if (joined is "transmitir pantalla" or "transmite pantalla" or "cast screen" or "wireless display")
            {
                return new AssistantIntent(AssistantIntentKind.QuickToggle, QuickToggles.Cast);
            }
        }

        return null;
    }

    static bool IsHotspotTarget(List<string> remaining)
    {
        if (remaining.Count == 0)
        {
            return false;
        }
        bool hasCore = remaining.Any(t => t is "hotspot" or "tethering" or "cobertura" or "acceso" or "compartir");
        if (!hasCore)
        {
            return false;
        }
        return remaining.All(t => t is "hotspot" or "mobile" or "movil" or "tethering" or "zona" or "con" or "cobertura" or "inalambrica" or "punto" or "acceso" or "compartir" or "internet");
    }

    static AssistantIntent? TryResolveAudioAndMedia(string text, List<string> tokens)
    {
        var meaningful = StripFillers(tokens);
        if (meaningful.Count == 0)
        {
            return null;
        }
        string joined = string.Join(' ', meaningful);

        // Unmute
        if (joined is "quita silencio" or "quitar silencio" or "quitame silencio" or "desactiva silencio" or "desactivar silencio"
            or "desilencia" or "desilenciar" or "unmute" or "unmute audio" or "unmute sound" or "unmute volume"
            or "activa sonido" or "activar sonido" or "activa audio" or "activar audio")
        {
            return new AssistantIntent(AssistantIntentKind.Command, "mute", DesiredToggleState.Off);
        }

        // Mute
        if (joined is "silencia" or "silenciar" or "silenciame" or "silencia sonido" or "silencia audio" or "silencia volumen"
            or "silenciar sonido" or "silenciar audio" or "silenciar volumen" or "pon silencio" or "poner silencio"
            or "ponlo silencio" or "ponle silencio" or "activa silencio" or "activar silencio"
            or "quita sonido" or "quitar sonido" or "quitale sonido" or "quita volumen" or "quitar volumen" or "quitale volumen" or "apaga sonido" or "apagar sonido" or "sin sonido"
            or "mute" or "mute audio" or "mute sound" or "mute volume")
        {
            return new AssistantIntent(AssistantIntentKind.Command, "mute", DesiredToggleState.On);
        }

        // Volume up
        if (joined is "sube volumen" or "subir volumen" or "subeme volumen" or "subele volumen" or "subele sonido" or "aumenta volumen" or "aumentar volumen"
            or "mas volumen" or "volume up" or "turn up volume" or "turn volume up" or "increase volume" or "raise volume")
        {
            return new AssistantIntent(AssistantIntentKind.Command, "volume-up");
        }

        // Volume down
        if (joined is "baja volumen" or "bajar volumen" or "bajame volumen" or "bajale volumen" or "bajale sonido" or "disminuye volumen" or "disminuir volumen"
            or "menos volumen" or "volume down" or "turn down volume" or "turn volume down" or "decrease volume" or "lower volume")
        {
            return new AssistantIntent(AssistantIntentKind.Command, "volume-down");
        }

        // Exact volume percentage (0, 25, 50, 75, 100)
        if (meaningful.Any(t => t is "volumen" or "volume") && meaningful.Count <= 4)
        {
            foreach (var token in meaningful)
            {
                if (int.TryParse(token, out int level) && SupportedVolumeLevels.Contains(level)
                    && meaningful.All(t => t == token || t is "volumen" or "volume" or "pon" or "poner" or "ponme" or "set" or "cambia" or "cambiar" or "porciento" or "percent"))
                {
                    return new AssistantIntent(AssistantIntentKind.Command, $"volume-{level}");
                }
            }
        }

        // The same levels said in words, «sube el brillo al cien por ciento», show the same row.
        if (SpokenLevel.Parse(text) is { } spoken && int.TryParse(spoken.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int said)
            && (spoken.Brightness ? SupportedBrightnessLevels : SupportedVolumeLevels).Contains(said))
        {
            return new AssistantIntent(AssistantIntentKind.Command, $"{(spoken.Brightness ? "brightness" : "volume")}-{said}");
        }

        // Exact brightness percentage (25, 50, 75, 100)
        if (meaningful.Any(t => t is "brillo" or "brightness") && meaningful.Count <= 4)
        {
            foreach (var token in meaningful)
            {
                if (int.TryParse(token, out int level) && SupportedBrightnessLevels.Contains(level)
                    && meaningful.All(t => t == token || t is "brillo" or "brightness" or "pon" or "poner" or "ponme" or "set" or "cambia" or "cambiar" or "porciento" or "percent"))
                {
                    return new AssistantIntent(AssistantIntentKind.Command, $"brightness-{level}");
                }
            }
        }

        // Media playback
        if (joined is "pausa musica" or "pausar musica" or "pon pausa" or "reproduce musica" or "reanuda musica"
            or "pause music" or "play music" or "resume music" or "play pause")
        {
            return new AssistantIntent(AssistantIntentKind.Command, "play-pause");
        }
        if (joined is "siguiente cancion" or "pasa cancion" or "cambia cancion" or "next track" or "next song" or "skip song" or "skip track")
        {
            return new AssistantIntent(AssistantIntentKind.Command, "media-next");
        }
        if (joined is "cancion anterior" or "regresa cancion" or "previous track" or "previous song")
        {
            return new AssistantIntent(AssistantIntentKind.Command, "media-prev");
        }

        return null;
    }

    static AssistantIntent? TryResolveWindowManagement(List<string> tokens)
    {
        var meaningful = StripFillers(tokens);
        if (meaningful.Count == 0 || meaningful.Count > 5)
        {
            return null;
        }
        string joined = string.Join(' ', meaningful);

        // Snap left / right
        bool hasLeft = meaningful.Contains("izquierda") || meaningful.Contains("left");
        bool hasRight = meaningful.Contains("derecha") || meaningful.Contains("right");
        if (hasLeft ^ hasRight)
        {
            bool validSnap = meaningful.All(t =>
                t is "izquierda" or "derecha" or "left" or "right"
                or "pon" or "poner" or "ponme" or "mueve" or "mover" or "acopla" or "acoplar"
                or "mitad" or "half" or "snap" or "move" or "put" or "split" or "lado" or "side"
                || WindowNouns.Contains(t));
            bool hasSnapCue = meaningful.Any(t =>
                t is "ventana" or "window" or "mitad" or "half" or "acopla" or "acoplar" or "snap" or "split");
            if (validSnap && hasSnapCue)
            {
                return new AssistantIntent(
                    AssistantIntentKind.Command,
                    hasLeft ? "window-snap-left" : "window-snap-right");
            }
        }

        if (joined is "maximiza" or "maximizar" or "maximiza ventana" or "maximizar ventana" or "maximize" or "maximize window")
        {
            return new AssistantIntent(AssistantIntentKind.Command, "window-maximize");
        }
        if (joined is "minimiza" or "minimizar" or "minimiza ventana" or "minimizar ventana" or "minimize" or "minimize window")
        {
            return new AssistantIntent(AssistantIntentKind.Command, "window-minimize");
        }
        if (joined is "restaura" or "restaurar" or "restaura ventana" or "restaurar ventana" or "restore" or "restore window")
        {
            return new AssistantIntent(AssistantIntentKind.Command, "window-restore");
        }
        if (joined is "muestra escritorio" or "mostrar escritorio" or "ir escritorio" or "show desktop")
        {
            return new AssistantIntent(AssistantIntentKind.Command, "desktop");
        }

        return null;
    }

    static AssistantIntent? TryResolvePowerAndSession(List<string> tokens)
    {
        var meaningful = StripFillers(tokens);
        if (meaningful.Count == 0 || meaningful.Count > 4)
        {
            return null;
        }
        string joined = string.Join(' ', meaningful);

        // Lock (non-destructive)
        if (joined is "bloquea" or "bloquear" or "bloquea pantalla" or "bloquear pantalla" or "bloquea sesion" or "bloquear sesion"
            or "lock" or "lock screen" or "lock workstation"
            || (meaningful.Count == 2 && meaningful[0] is "bloquea" or "bloquear" or "lock" && DeviceNouns.Contains(meaningful[1])))
        {
            return new AssistantIntent(AssistantIntentKind.Command, "lock", IsDestructive: false);
        }

        // Sleep (destructive)
        if (joined is "suspende" or "suspender" or "sleep" or "suspend" or "pon dormir" or "put sleep" or "put computer sleep"
            || (meaningful.Count == 2 && meaningful[0] is "suspende" or "suspender" or "duerme" or "dormir" or "sleep" or "suspend" && DeviceNouns.Contains(meaningful[1]))
            || (meaningful.Count == 3 && meaningful[0] is "pon" or "poner" && meaningful[1] == "dormir" && DeviceNouns.Contains(meaningful[2])))
        {
            return new AssistantIntent(AssistantIntentKind.Command, "sleep", IsDestructive: true);
        }

        // Hibernate (destructive)
        if (joined is "hiberna" or "hibernar" or "hibernate"
            || (meaningful.Count == 2 && meaningful[0] is "hiberna" or "hibernar" or "hibernate" && DeviceNouns.Contains(meaningful[1])))
        {
            return new AssistantIntent(AssistantIntentKind.Command, "hibernate", IsDestructive: true);
        }

        // Shutdown (destructive — requires device noun or explicit shutdown/power-off phrase)
        if (joined is "shutdown" or "shut down" or "power off" or "shut down computer" or "shut down pc" or "turn off computer" or "turn off pc" or "power off computer"
            || (meaningful.Count == 2 && meaningful[0] is "apaga" or "apagar" or "shutdown" && DeviceNouns.Contains(meaningful[1])))
        {
            return new AssistantIntent(AssistantIntentKind.Command, "shutdown", IsDestructive: true);
        }

        // Restart (destructive)
        if (joined is "reinicia" or "reiniciar" or "restart" or "reboot"
            || (meaningful.Count == 2 && meaningful[0] is "reinicia" or "reiniciar" or "restart" or "reboot" && DeviceNouns.Contains(meaningful[1])))
        {
            return new AssistantIntent(AssistantIntentKind.Command, "restart", IsDestructive: true);
        }

        // Sign out (destructive)
        if (joined is "cierra sesion" or "cerrar sesion" or "sign out" or "log out" or "signout" or "logout")
        {
            return new AssistantIntent(AssistantIntentKind.Command, "signout", IsDestructive: true);
        }

        return null;
    }

    static AssistantIntent? TryResolveSettingsAndFolders(List<string> tokens)
    {
        var meaningful = StripFillers(tokens);
        // That is how Windows calls its own.
        if (meaningful is ["configuracion"] or ["settings"])
        {
            return new AssistantIntent(AssistantIntentKind.Command, "settings");
        }
        if (meaningful.Count < 2 || meaningful.Count > 4)
        {
            return null;
        }
        if (!OpenVerbs.Contains(meaningful[0]))
        {
            return null;
        }

        var target = meaningful.GetRange(1, meaningful.Count - 1);
        string subject = string.Join(' ', target);

        return subject switch
        {
            "configuracion" or "settings" or "configuracion windows" or "ajustes windows" or "windows settings"
                => new AssistantIntent(AssistantIntentKind.Command, "settings"),
            "bluetooth" or "configuracion bluetooth" or "ajustes bluetooth" or "bluetooth settings"
                => new AssistantIntent(AssistantIntentKind.Command, "win:bluetooth"),
            "pantalla" or "display" or "configuracion pantalla" or "ajustes pantalla" or "display settings" or "screen settings"
                => new AssistantIntent(AssistantIntentKind.Command, "win:display"),
            "sonido" or "audio" or "sound" or "configuracion sonido" or "ajustes sonido" or "sound settings" or "audio settings"
                => new AssistantIntent(AssistantIntentKind.Command, "win:sound"),
            "wifi" or "configuracion wifi" or "ajustes wifi" or "wifi settings"
                => new AssistantIntent(AssistantIntentKind.Command, "win:wifi"),
            "red" or "redes" or "network" or "network settings" or "configuracion red"
                => new AssistantIntent(AssistantIntentKind.Command, "win:network"),
            "energia" or "bateria" or "power" or "battery" or "power settings" or "battery settings"
                => new AssistantIntent(AssistantIntentKind.Command, "win:power"),
            "aplicaciones" or "apps settings" or "installed apps"
                => new AssistantIntent(AssistantIntentKind.Command, "win:apps"),
            "notificaciones" or "notifications" or "notification settings"
                => new AssistantIntent(AssistantIntentKind.Command, "win:notifications"),
            "windows update" or "actualizaciones windows"
                => new AssistantIntent(AssistantIntentKind.Command, "win:update"),
            "descargas" or "downloads"
                => new AssistantIntent(AssistantIntentKind.Command, "downloads"),
            "documentos" or "documents"
                => new AssistantIntent(AssistantIntentKind.Command, "documents"),
            "explorador" or "explorador archivos" or "file explorer" or "explorer"
                => new AssistantIntent(AssistantIntentKind.Command, "explorer"),
            _ => null
        };
    }

    static AssistantIntent? TryResolveWindowsTool(string trimmed, List<string> tokens)
    {
        if (WindowsSystemCommands.IsSettingsIntent(trimmed))
        {
            return null;
        }

        if (WindowsSystemCommands.SuggestedIntent(trimmed) is { } directTool)
        {
            return new AssistantIntent(AssistantIntentKind.Command, directTool);
        }

        // Also support conversational launch verbs not in ActionLanguageCatalog.invocation (e.g. "inicia", "start", "arranca").
        var meaningful = StripFillers(tokens);
        if (meaningful.Count >= 2 && LaunchVerbs.Contains(meaningful[0]))
        {
            string stripped = string.Join(' ', meaningful.GetRange(1, meaningful.Count - 1));
            if (WindowsSystemCommands.SuggestedIntent(stripped) is { } strippedTool)
            {
                return new AssistantIntent(AssistantIntentKind.Command, strippedTool);
            }
        }

        return null;
    }

    static AssistantIntent? TryResolveAppLaunch(string trimmed)
    {
        var match = AppLaunchRegex().Match(trimmed);
        if (!match.Success)
        {
            return null;
        }

        string target = match.Groups["target"].Value.Trim().TrimEnd('.', '!', '?').Trim();
        if (target.Length < 2)
        {
            return null;
        }

        // Never treat paths, file names with extensions, or URI-like tokens as app launches.
        if (target.IndexOfAny(['.', '\\', '/', ':', '*', '?', '"']) >= 0)
        {
            return null;
        }

        if (WindowsSystemCommands.IsSettingsIntent(target) || SettingsCatalog.IsCategoryQuery(target))
        {
            return null;
        }

        var targetTokens = ExtractNormalizedTokens(Ranking.Normalize(target));
        if (targetTokens.Count is 0 or > 5)
        {
            return null;
        }

        int firstContentIndex = 0;
        while (firstContentIndex < targetTokens.Count
            && targetTokens[firstContentIndex] is "mi" or "mis" or "my" or "los" or "las" or "unos" or "unas" or "estos" or "estas" or "some" or "these" or "those")
        {
            firstContentIndex++;
        }
        if (firstContentIndex >= targetTokens.Count || BlockedAppTargetWords.Contains(targetTokens[firstContentIndex]))
        {
            return null;
        }

        for (int i = 0; i < targetTokens.Count; i++)
        {
            if (NegationWords.Contains(targetTokens[i]))
            {
                return null;
            }
        }

        return new AssistantIntent(AssistantIntentKind.AppLaunch, AppQuery: target);
    }

    static List<string> StripFillers(List<string> tokens)
    {
        var result = new List<string>(tokens.Count);
        for (int i = 0; i < tokens.Count; i++)
        {
            if (!ConversationalFillers.Contains(tokens[i]))
            {
                result.Add(tokens[i]);
            }
        }
        return result;
    }
}
