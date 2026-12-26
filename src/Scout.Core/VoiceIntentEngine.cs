using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Scout.Core;

/// <summary>Closed list of actions that the local voice pipeline is allowed to resolve.
/// Both the semantic prototype matcher (Level 2) and the GBNF-constrained LLM (Level 3)
/// are strictly bounded to this enum.</summary>
public enum VoiceActionKind
{
    None = 0,
    OpenApp,
    ToggleWifi,
    ToggleBluetooth,
    ToggleHotspot,
    ToggleTheme,
    ProjectScreen,
    CastScreen,
    SetVolume,
    ToggleMute,
    SetBrightness,
    MediaPlayPause,
    MediaNext,
    MediaPrevious,
    WindowSnap,
    OpenSettings,
    SearchFiles,
    LockScreen,
    // Irreversible or high-impact actions: ALWAYS require explicit user confirmation.
    Sleep,
    Hibernate,
    Shutdown,
    Restart,
    SignOut,
    CloseWindow,
    CloseAllWindows,
    ClearClipboard,
    EmptyRecycleBin,
    DeleteFile,
    SendMessage,
    ExitScout
}

public enum VoiceIntentLevel
{
    None = 0,
    Rule = 1,
    Semantic = 2,
    Llm = 3
}

/// <summary>Structured, confidence-scored intent returned by the 3-level voice intent engine.</summary>
public sealed record VoiceIntentResult(
    VoiceActionKind Action,
    string? Target,
    string? Value,
    float Confidence,
    VoiceIntentLevel Level,
    bool RequiresConfirmation,
    string? CommandId = null,
    AssistantIntent? LegacyIntent = null,
    double ElapsedMs = 0)
{
    public bool IsActionable => Action != VoiceActionKind.None;
    public bool CanExecuteDirectly => IsActionable && !RequiresConfirmation;

    public static VoiceIntentResult Empty(double elapsedMs = 0) =>
        new(VoiceActionKind.None, null, null, 0f, VoiceIntentLevel.None, false, ElapsedMs: elapsedMs);
}

/// <summary>GBNF grammar and strict JSON parser for Level-3 local LLM intent classification
/// (1B–3B Q4 on llama.cpp). Constrains output exclusively to the closed <see cref="VoiceActionKind"/> list.</summary>
public static class VoiceIntentGrammar
{
    public const string Gbnf = """
        root   ::= "{" ws "\"action\":" ws action "," ws "\"target\":" ws nullable-string "," ws "\"value\":" ws nullable-string "," ws "\"confidence\":" ws confidence ws "}"
        action ::= "\"None\"" | "\"OpenApp\"" | "\"ToggleWifi\"" | "\"ToggleBluetooth\"" | "\"ToggleHotspot\"" | "\"ToggleTheme\"" | "\"ProjectScreen\"" | "\"CastScreen\"" | "\"SetVolume\"" | "\"ToggleMute\"" | "\"SetBrightness\"" | "\"MediaPlayPause\"" | "\"MediaNext\"" | "\"MediaPrevious\"" | "\"WindowSnap\"" | "\"OpenSettings\"" | "\"SearchFiles\"" | "\"LockScreen\"" | "\"Sleep\"" | "\"Hibernate\"" | "\"Shutdown\"" | "\"Restart\"" | "\"SignOut\"" | "\"CloseWindow\"" | "\"CloseAllWindows\"" | "\"ClearClipboard\"" | "\"EmptyRecycleBin\"" | "\"DeleteFile\"" | "\"SendMessage\"" | "\"ExitScout\""
        nullable-string ::= "null" | "\"" [^"\\\r\n]{0,80} "\""
        confidence ::= "0." [0-9] [0-9]? | "1.0" | "0" | "1"
        ws     ::= [ \t\n]*
        """;

    public static string BuildPrompt(string utterance) =>
        "Clasifica la orden de voz en español o inglés en una acción de Windows en JSON.\n" +
        "Acciones: None, OpenApp, ToggleWifi, ToggleBluetooth, ToggleHotspot, ToggleTheme, ProjectScreen, CastScreen, " +
        "SetVolume, ToggleMute, SetBrightness, MediaPlayPause, MediaNext, MediaPrevious, WindowSnap, OpenSettings, " +
        "SearchFiles, LockScreen, Sleep, Hibernate, Shutdown, Restart, SignOut, CloseWindow, CloseAllWindows, " +
        "ClearClipboard, EmptyRecycleBin, DeleteFile, SendMessage, ExitScout.\n" +
        "Ejemplos:\n" +
        "\"ponlo oscuro\" -> {\"action\":\"ToggleTheme\",\"target\":null,\"value\":\"dark\",\"confidence\":0.95}\n" +
        "\"baja el brillo\" -> {\"action\":\"SetBrightness\",\"target\":null,\"value\":\"down\",\"confidence\":0.92}\n" +
        "\"pon Spotify\" -> {\"action\":\"OpenApp\",\"target\":\"Spotify\",\"value\":null,\"confidence\":0.95}\n" +
        "\"pausa la canción\" -> {\"action\":\"MediaPlayPause\",\"target\":null,\"value\":null,\"confidence\":0.95}\n" +
        "\"apaga la compu\" -> {\"action\":\"Shutdown\",\"target\":null,\"value\":null,\"confidence\":0.95}\n" +
        "\"hola qué tal\" -> {\"action\":\"None\",\"target\":null,\"value\":null,\"confidence\":0.95}\n" +
        "Orden: \"" + utterance.Replace("\"", "'").Trim() + "\"\nJSON:";

    public static bool TryParseLlmJson(string? rawJson, out VoiceIntentResult result, double elapsedMs = 0)
    {
        result = VoiceIntentResult.Empty(elapsedMs);
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(rawJson.Trim());
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (!root.TryGetProperty("action", out var actionProp) || actionProp.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            if (!Enum.TryParse<VoiceActionKind>(actionProp.GetString(), ignoreCase: true, out var action))
            {
                return false;
            }

            string? target = root.TryGetProperty("target", out var tProp) && tProp.ValueKind == JsonValueKind.String
                ? NormalizeOptional(tProp.GetString())
                : null;
            string? value = root.TryGetProperty("value", out var vProp) && vProp.ValueKind == JsonValueKind.String
                ? NormalizeOptional(vProp.GetString())
                : null;

            float confidence = 0f;
            if (root.TryGetProperty("confidence", out var cProp) && cProp.ValueKind == JsonValueKind.Number && cProp.TryGetSingle(out float parsed))
            {
                confidence = float.IsFinite(parsed) ? Math.Clamp(parsed, 0f, 1f) : 0f;
            }

            if (action == VoiceActionKind.None)
            {
                result = VoiceIntentResult.Empty(elapsedMs);
                return true;
            }

            bool confirm = VoiceIntentPolicy.RequiresConfirmation(action, confidence);
            result = new VoiceIntentResult(
                Action: action,
                Target: target,
                Value: value,
                Confidence: confidence,
                Level: VoiceIntentLevel.Llm,
                RequiresConfirmation: confirm,
                CommandId: VoiceIntentPolicy.DefaultCommandId(action, value),
                ElapsedMs: elapsedMs);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>Safety and wake-phrase stripping rules for voice intents.</summary>
public static partial class VoiceIntentPolicy
{
    public const float DefaultDirectExecutionConfidence = 0.75f;

    static readonly HashSet<VoiceActionKind> DestructiveActions =
    [
        VoiceActionKind.Sleep,
        VoiceActionKind.Hibernate,
        VoiceActionKind.Shutdown,
        VoiceActionKind.Restart,
        VoiceActionKind.SignOut,
        VoiceActionKind.CloseWindow,
        VoiceActionKind.CloseAllWindows,
        VoiceActionKind.ClearClipboard,
        VoiceActionKind.EmptyRecycleBin,
        VoiceActionKind.DeleteFile,
        VoiceActionKind.SendMessage,
        VoiceActionKind.ExitScout
    ];

    [GeneratedRegex(@"^(?:(?:hey|oye|ok|okay|hola|ey|ei)\s+)?(?:scout|escaut|scaut|skaut|escot|escout)(?:[\s,.;:!?¡¿]*)$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex BareWakeRegex();

    [GeneratedRegex(@"^(?:(?:hey|oye|ok|okay|hola|ey|ei)\s+)?(?:scout|escaut|scaut|skaut|escot|escout)[\s,.;:!?¡¿]+(?<rest>.+)$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex LeadingWakeRegex();

    [GeneratedRegex(@"\b(?:borra|borrar|elimina|eliminar|suprime|delete|remove|erase)\b",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex DeleteVerbRegex();

    [GeneratedRegex(@"\b(?:env[ií]a|enviar|manda|mandar|send)\b",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SendVerbRegex();

    [GeneratedRegex(@"\b(?:cierra|cerrar|close)\b.*\b(?:ventana|ventanas|window|windows|app|aplicaci[oó]n)\b",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex CloseWindowRegex();

    public static bool IsDestructive(VoiceActionKind action) => DestructiveActions.Contains(action);

    public static bool RequiresConfirmation(
        VoiceActionKind action,
        float confidence,
        float directExecutionThreshold = DefaultDirectExecutionConfidence)
    {
        if (action == VoiceActionKind.None)
        {
            return false;
        }

        if (IsDestructive(action))
        {
            return true;
        }

        return !float.IsFinite(confidence) || confidence < directExecutionThreshold;
    }

    /// <summary>Returns true when the utterance is only the wake word ("Scout", "Hey Scout", "Oye Scout")
    /// with no actionable command following it.</summary>
    public static bool IsBareWakePhrase(string? utterance)
    {
        if (string.IsNullOrWhiteSpace(utterance))
        {
            return true;
        }

        return BareWakeRegex().IsMatch(utterance.Trim());
    }

    /// <summary>Strips a leading wake phrase ("Scout, abre Spotify" -> "abre Spotify").
    /// Returns empty when only the bare wake phrase was spoken.</summary>
    public static string ExtractCommandAfterWakePhrase(string? utterance)
    {
        if (string.IsNullOrWhiteSpace(utterance))
        {
            return string.Empty;
        }

        string trimmed = utterance.Trim();
        if (BareWakeRegex().IsMatch(trimmed))
        {
            return string.Empty;
        }

        var match = LeadingWakeRegex().Match(trimmed);
        if (match.Success)
        {
            return match.Groups["rest"].Value.Trim(' ', '.', ',', ';', ':', '¡', '!', '¿', '?');
        }

        return trimmed.Trim(' ', '.', ',', ';', ':', '¡', '!', '¿', '?');
    }

    internal static VoiceActionKind? DetectExplicitHighRiskVerb(string command)
    {
        if (DeleteVerbRegex().IsMatch(command)) return VoiceActionKind.DeleteFile;
        if (SendVerbRegex().IsMatch(command)) return VoiceActionKind.SendMessage;
        if (CloseWindowRegex().IsMatch(command))
        {
            return command.Contains("todas", StringComparison.OrdinalIgnoreCase)
                || command.Contains("all", StringComparison.OrdinalIgnoreCase)
                ? VoiceActionKind.CloseAllWindows
                : VoiceActionKind.CloseWindow;
        }
        return null;
    }

    public static string? DefaultCommandId(VoiceActionKind action, string? value = null) => action switch
    {
        VoiceActionKind.ToggleWifi => QuickToggles.Wifi,
        VoiceActionKind.ToggleBluetooth => QuickToggles.Bluetooth,
        VoiceActionKind.ToggleHotspot => QuickToggles.Hotspot,
        VoiceActionKind.ToggleTheme => QuickToggles.Theme,
        VoiceActionKind.ProjectScreen => string.Equals(value, "duplicate", StringComparison.OrdinalIgnoreCase)
            ? QuickToggles.ProjectDuplicate
            : QuickToggles.ProjectExtend,
        VoiceActionKind.CastScreen => QuickToggles.Cast,
        VoiceActionKind.ToggleMute => "mute",
        VoiceActionKind.MediaPlayPause => "play-pause",
        VoiceActionKind.MediaNext => "media-next",
        VoiceActionKind.MediaPrevious => "media-prev",
        VoiceActionKind.OpenSettings => "settings",
        VoiceActionKind.LockScreen => "lock",
        VoiceActionKind.Sleep => "sleep",
        VoiceActionKind.Hibernate => "hibernate",
        VoiceActionKind.Shutdown => "shutdown",
        VoiceActionKind.Restart => "restart",
        VoiceActionKind.SignOut => "signout",
        VoiceActionKind.CloseWindow => "close-active",
        VoiceActionKind.CloseAllWindows => "close-all",
        VoiceActionKind.ClearClipboard => "clipboard-clear",
        VoiceActionKind.EmptyRecycleBin => "recycle-empty",
        VoiceActionKind.ExitScout => "scout-exit",
        _ => null
    };
}

/// <summary>Three-level local intent resolver:
/// Level 1 (Rules, &lt;1 ms) -> Level 2 (Semantic 256D cosine prototypes) -> Level 3 (GBNF-constrained local LLM).
/// Each slower tier runs only when earlier tiers cannot resolve with sufficient confidence.</summary>
public sealed class VoiceIntentEngine
{
    public const float DefaultSemanticHighConfidence = 0.78f;
    public const float DefaultSemanticMinimumConfidence = 0.62f;

    public sealed record PrototypeSpec(VoiceActionKind Action, string Phrase, string? Value = null);

    static readonly PrototypeSpec[] DefaultPrototypes =
    [
        new(VoiceActionKind.ToggleTheme, "pon el modo oscuro o tema oscuro", "dark"),
        new(VoiceActionKind.ToggleTheme, "cambia a modo claro o tema claro", "light"),
        new(VoiceActionKind.ToggleWifi, "activar o desactivar el wifi internet inalámbrico", null),
        new(VoiceActionKind.ToggleBluetooth, "prender o apagar el bluetooth", null),
        new(VoiceActionKind.ToggleHotspot, "activar o apagar zona con cobertura móvil hotspot", null),
        new(VoiceActionKind.ToggleMute, "silenciar quitar el sonido mute audio", null),
        new(VoiceActionKind.SetVolume, "subir o bajar el volumen del sonido", null),
        new(VoiceActionKind.SetBrightness, "subir o bajar el brillo de la pantalla", null),
        new(VoiceActionKind.MediaPlayPause, "pausar o reanudar la música reproducción", null),
        new(VoiceActionKind.MediaNext, "siguiente canción pasar pista", null),
        new(VoiceActionKind.MediaPrevious, "canción anterior regresar pista", null),
        new(VoiceActionKind.OpenSettings, "abrir configuración preferencias ajustes de windows", null),
        new(VoiceActionKind.LockScreen, "bloquear la pantalla del equipo", null),
        new(VoiceActionKind.Sleep, "suspender poner a dormir la computadora", null),
        new(VoiceActionKind.Hibernate, "hibernar el equipo", null),
        new(VoiceActionKind.Shutdown, "apagar la computadora equipo pc", null),
        new(VoiceActionKind.Restart, "reiniciar la computadora equipo pc", null),
        new(VoiceActionKind.CloseWindow, "cerrar la ventana actual", null),
        new(VoiceActionKind.EmptyRecycleBin, "vaciar la papelera de reciclaje", null),
        new(VoiceActionKind.ClearClipboard, "limpiar borrar el portapapeles", null),
        new(VoiceActionKind.DeleteFile, "borrar eliminar un archivo o carpeta", null),
        new(VoiceActionKind.SendMessage, "enviar mandar un mensaje o correo", null),
        new(VoiceActionKind.SearchFiles, "buscar encontrar un archivo documento video foto o nota en la computadora", null)
    ];

    readonly Func<string, CancellationToken, Task<float[]?>>? embedText;
    readonly Func<string, string, CancellationToken, Task<string?>>? runConstrainedLlm;
    readonly float semanticHighThreshold;
    readonly float semanticMinThreshold;
    readonly SemaphoreSlim prototypeGate = new(1, 1);
    (PrototypeSpec Spec, float[] Vector)[]? cachedPrototypes;

    public VoiceIntentEngine(
        Func<string, CancellationToken, Task<float[]?>>? embedText = null,
        Func<string, string, CancellationToken, Task<string?>>? runConstrainedLlm = null,
        float semanticHighThreshold = DefaultSemanticHighConfidence,
        float semanticMinThreshold = DefaultSemanticMinimumConfidence)
    {
        this.embedText = embedText;
        this.runConstrainedLlm = runConstrainedLlm;
        this.semanticHighThreshold = Math.Clamp(semanticHighThreshold, 0.5f, 0.99f);
        this.semanticMinThreshold = Math.Clamp(semanticMinThreshold, 0.3f, this.semanticHighThreshold);
    }

    public async Task<VoiceIntentResult> ResolveAsync(string? utterance, CancellationToken ct = default)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        double Elapsed() => System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;

        string command = VoiceIntentPolicy.ExtractCommandAfterWakePhrase(utterance);
        if (string.IsNullOrWhiteSpace(command))
        {
            return VoiceIntentResult.Empty(Elapsed());
        }

        // Level 1: deterministic rules (< 1 ms)
        if (TryResolveLevel1(command, Elapsed(), out var ruleResult))
        {
            return ruleResult;
        }

        // Level 2: semantic 256D prototype similarity (only when rules doubt)
        VoiceIntentResult? semanticCandidate = null;
        if (embedText is not null)
        {
            semanticCandidate = await TryResolveLevel2Async(command, ct).ConfigureAwait(false);
            if (semanticCandidate is not null && semanticCandidate.Confidence >= semanticHighThreshold)
            {
                return semanticCandidate with { ElapsedMs = Elapsed() };
            }
        }

        // Level 3: small local LLM with GBNF grammar (only when Level 1 & Level 2 both doubt)
        if (runConstrainedLlm is not null)
        {
            string prompt = VoiceIntentGrammar.BuildPrompt(command);
            string? rawJson = await runConstrainedLlm(prompt, VoiceIntentGrammar.Gbnf, ct).ConfigureAwait(false);
            if (VoiceIntentGrammar.TryParseLlmJson(rawJson, out var llmResult, Elapsed()))
            {
                return llmResult;
            }
        }

        // If Level 2 had a medium-confidence match and Level 3 was absent or inconclusive,
        // return it with RequiresConfirmation = true.
        if (semanticCandidate is not null)
        {
            return semanticCandidate with { RequiresConfirmation = true, ElapsedMs = Elapsed() };
        }

        return VoiceIntentResult.Empty(Elapsed());
    }

    static bool TryResolveLevel1(string command, double elapsedMs, out VoiceIntentResult result)
    {
        var legacy = AssistantIntentResolver.Resolve(command);
        if (legacy is not null)
        {
            var action = MapLegacyAction(legacy);
            if (action != VoiceActionKind.None)
            {
                string? target = legacy.Kind == AssistantIntentKind.AppLaunch ? legacy.AppQuery : legacy.CommandId;
                string? value = legacy.TargetValue ?? (legacy.DesiredState switch
                {
                    DesiredToggleState.On => "on",
                    DesiredToggleState.Off => "off",
                    _ => null
                });
                const float confidence = 0.95f;
                bool confirm = legacy.IsDestructive || VoiceIntentPolicy.RequiresConfirmation(action, confidence);
                result = new VoiceIntentResult(
                    Action: action,
                    Target: target,
                    Value: value,
                    Confidence: confidence,
                    Level: VoiceIntentLevel.Rule,
                    RequiresConfirmation: confirm,
                    CommandId: legacy.CommandId,
                    LegacyIntent: legacy,
                    ElapsedMs: elapsedMs);
                return true;
            }
        }

        // Catch explicit numeric volume/brightness voice commands ("sube el volumen al 60", "baja el brillo al 80").
        if (TryParseNumericLevelCommand(command, elapsedMs, out result))
        {
            return true;
        }

        // Catch explicit high-risk delete/send phrasing so it never silently executes or misroutes.
        if (VoiceIntentPolicy.DetectExplicitHighRiskVerb(command) is { } riskAction)
        {
            result = new VoiceIntentResult(
                Action: riskAction,
                Target: command,
                Value: null,
                Confidence: 0.85f,
                Level: VoiceIntentLevel.Rule,
                RequiresConfirmation: true,
                ElapsedMs: elapsedMs);
            return true;
        }

        // Catch explicit natural search requests ("búscame el video de...", "encuentra el pdf de marzo", "find files from last week")
        // so spoken searches resolve directly to SearchFiles with a cleaned query target.
        if (TryResolveSearchFilesRule(command, elapsedMs, out result))
        {
            return true;
        }

        result = VoiceIntentResult.Empty(elapsedMs);
        return false;
    }

    static bool TryResolveSearchFilesRule(string command, double elapsedMs, out VoiceIntentResult result)
    {
        result = VoiceIntentResult.Empty(elapsedMs);
        string normalized = Ranking.Normalize(command);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return false;
        }

        // Do not intercept negated phrasing ("no busques...").
        if (normalized.StartsWith("no ", StringComparison.Ordinal)
            || normalized.StartsWith("dont ", StringComparison.Ordinal)
            || normalized.StartsWith("don't ", StringComparison.Ordinal))
        {
            return false;
        }

        string[] prefixes =
        [
            "buscame ", "busca ", "buscar ", "encuentrame ", "encuentra ", "encontrar ",
            "muestrame ", "ensename ", "necesito encontrar ", "necesito buscar ", "quiero encontrar ",
            "find me ", "search for ", "look for ", "looking for ", "find "
        ];

        bool matchedPrefix = false;
        for (int i = 0; i < prefixes.Length; i++)
        {
            if (normalized.StartsWith(prefixes[i], StringComparison.Ordinal) && normalized.Length > prefixes[i].Length)
            {
                matchedPrefix = true;
                break;
            }
        }

        if (!matchedPrefix)
        {
            return false;
        }

        var parsed = SearchQuery.Parse(command);
        if (string.IsNullOrWhiteSpace(parsed.Text) && !parsed.HasFilters && !parsed.HasSoftHints)
        {
            return false;
        }

        result = new VoiceIntentResult(
            Action: VoiceActionKind.SearchFiles,
            Target: command.Trim(),
            Value: parsed.Text.Length > 0 ? parsed.Text : null,
            Confidence: 0.90f,
            Level: VoiceIntentLevel.Rule,
            RequiresConfirmation: false,
            ElapsedMs: elapsedMs);
        return true;
    }

    async Task<VoiceIntentResult?> TryResolveLevel2Async(string command, CancellationToken ct)
    {
        if (embedText is null) return null;
        var prototypes = await EnsurePrototypesAsync(ct).ConfigureAwait(false);
        if (prototypes.Length == 0) return null;

        float[]? queryVec = await embedText(command, ct).ConfigureAwait(false);
        if (queryVec is null || queryVec.Length == 0) return null;

        PrototypeSpec? bestSpec = null;
        float bestScore = -1f;
        for (int i = 0; i < prototypes.Length; i++)
        {
            float score = CosineSimilarity(queryVec, prototypes[i].Vector);
            if (score > bestScore)
            {
                bestScore = score;
                bestSpec = prototypes[i].Spec;
            }
        }

        if (bestSpec is null || bestScore < semanticMinThreshold)
        {
            return null;
        }

        float confidence = Math.Clamp(bestScore, 0f, 1f);
        bool confirm = VoiceIntentPolicy.RequiresConfirmation(bestSpec.Action, confidence);
        return new VoiceIntentResult(
            Action: bestSpec.Action,
            Target: null,
            Value: bestSpec.Value,
            Confidence: confidence,
            Level: VoiceIntentLevel.Semantic,
            RequiresConfirmation: confirm,
            CommandId: VoiceIntentPolicy.DefaultCommandId(bestSpec.Action, bestSpec.Value));
    }

    async Task<(PrototypeSpec Spec, float[] Vector)[]> EnsurePrototypesAsync(CancellationToken ct)
    {
        var existing = Volatile.Read(ref cachedPrototypes);
        if (existing is not null) return existing;

        await prototypeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (cachedPrototypes is not null) return cachedPrototypes;
            var built = new List<(PrototypeSpec, float[])>(DefaultPrototypes.Length);
            foreach (var spec in DefaultPrototypes)
            {
                float[]? vec = await embedText!(spec.Phrase, ct).ConfigureAwait(false);
                if (vec is { Length: > 0 })
                {
                    built.Add((spec, vec));
                }
            }

            var array = built.ToArray();
            Volatile.Write(ref cachedPrototypes, array);
            return array;
        }
        finally
        {
            prototypeGate.Release();
        }
    }

    static bool TryParseNumericLevelCommand(string command, double elapsedMs, out VoiceIntentResult result)
    {
        result = VoiceIntentResult.Empty(elapsedMs);
        var match = System.Text.RegularExpressions.Regex.Match(
            command,
            @"\b(?<kind>volumen|volume|brillo|brightness)\b(?:\s+(?:a|al|to|at))?\s+(?<val>\d{1,3})\s*%?\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        if (!match.Success || !int.TryParse(match.Groups["val"].Value, out int rawLevel) || rawLevel < 0 || rawLevel > 100)
        {
            return false;
        }

        // Ignore negated commands ("no pongas el volumen al 80").
        if (System.Text.RegularExpressions.Regex.IsMatch(command, @"^\s*(?:no|don't|dont|not|never|nunca)\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant))
        {
            return false;
        }

        bool isBrightness = match.Groups["kind"].Value.StartsWith("brill", StringComparison.OrdinalIgnoreCase)
            || match.Groups["kind"].Value.StartsWith("bright", StringComparison.OrdinalIgnoreCase);
        var action = isBrightness ? VoiceActionKind.SetBrightness : VoiceActionKind.SetVolume;
        int nearest = (int)Math.Round(rawLevel / 25.0) * 25;
        string cmdId = isBrightness ? $"brightness-{Math.Clamp(nearest, 25, 100)}" : $"volume-{Math.Clamp(nearest, 0, 100)}";
        result = new VoiceIntentResult(
            Action: action,
            Target: null,
            Value: rawLevel.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Confidence: 0.93f,
            Level: VoiceIntentLevel.Rule,
            RequiresConfirmation: false,
            CommandId: cmdId,
            ElapsedMs: elapsedMs);
        return true;
    }

    static VoiceActionKind MapLegacyAction(AssistantIntent intent)
    {
        if (intent.Kind == AssistantIntentKind.AppLaunch)
        {
            return VoiceActionKind.OpenApp;
        }

        return intent.CommandId switch
        {
            QuickToggles.Wifi => VoiceActionKind.ToggleWifi,
            QuickToggles.Bluetooth => VoiceActionKind.ToggleBluetooth,
            QuickToggles.Hotspot => VoiceActionKind.ToggleHotspot,
            QuickToggles.Theme => VoiceActionKind.ToggleTheme,
            QuickToggles.ProjectExtend or QuickToggles.ProjectDuplicate => VoiceActionKind.ProjectScreen,
            QuickToggles.Cast => VoiceActionKind.CastScreen,
            "mute" => VoiceActionKind.ToggleMute,
            string id when id.StartsWith("volume-", StringComparison.Ordinal) || id.StartsWith("vol-", StringComparison.Ordinal) => VoiceActionKind.SetVolume,
            string id when id.StartsWith("brightness-", StringComparison.Ordinal) || id.StartsWith("bright-", StringComparison.Ordinal) => VoiceActionKind.SetBrightness,
            "play-pause" or "media-play" => VoiceActionKind.MediaPlayPause,
            "media-next" => VoiceActionKind.MediaNext,
            "media-prev" => VoiceActionKind.MediaPrevious,
            string id when id.StartsWith("window-", StringComparison.Ordinal) || id.StartsWith("snap-", StringComparison.Ordinal) => VoiceActionKind.WindowSnap,
            "lock" => VoiceActionKind.LockScreen,
            "sleep" => VoiceActionKind.Sleep,
            "hibernate" => VoiceActionKind.Hibernate,
            "shutdown" => VoiceActionKind.Shutdown,
            "restart" => VoiceActionKind.Restart,
            "signout" => VoiceActionKind.SignOut,
            "close-active" => VoiceActionKind.CloseWindow,
            "close-all" or "close-others" => VoiceActionKind.CloseAllWindows,
            "clipboard-clear" => VoiceActionKind.ClearClipboard,
            "recycle-empty" => VoiceActionKind.EmptyRecycleBin,
            "scout-exit" => VoiceActionKind.ExitScout,
            string id when id is "settings" or "taskmgr" || id.StartsWith("win:", StringComparison.Ordinal) => VoiceActionKind.OpenSettings,
            _ => VoiceActionKind.None
        };
    }

    static float CosineSimilarity(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.Length != b.Length || a.Length == 0) return 0f;
        double dot = 0, normA = 0, normB = 0;
        for (int i = 0; i < a.Length; i++)
        {
            double va = a[i], vb = b[i];
            dot += va * vb;
            normA += va * va;
            normB += vb * vb;
        }

        double denom = Math.Sqrt(normA) * Math.Sqrt(normB);
        return denom > 1e-12 ? (float)(dot / denom) : 0f;
    }
}
