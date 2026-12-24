using System.Text;
using System.Text.RegularExpressions;

namespace Scout.Core;

public enum ReleaseNoteCategory
{
    New,
    Improved,
    Fixed,
    Other
}

public sealed record ReleaseNoteEntry(ReleaseNoteCategory Category, string Text);

public sealed record ReleaseNotesDocument(
    string Version,
    string Title,
    string Summary,
    IReadOnlyList<ReleaseNoteEntry> Entries);

/// <summary>
/// Parses Markdown release notes into categorized entries, provides built-in bilingual
/// (ES/EN) release notes for Scout versions, and determines whether the post-update
/// "What's New" view should be presented.
/// </summary>
public static partial class ReleaseNotesCatalog
{
    public const string CurrentBuiltInVersion = "0.14.0";

    [GeneratedRegex(@"^#{1,6}\s+(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownHeadingRegex();

    [GeneratedRegex(@"^(?:[-*•–—]|\d+[.)])\s+(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex BulletLineRegex();

    [GeneratedRegex(@"\*\*(.+?)\*\*|__(.+?)__", RegexOptions.CultureInvariant)]
    private static partial Regex BoldMarkdownRegex();

    [GeneratedRegex(@"`([^`]+)`", RegexOptions.CultureInvariant)]
    private static partial Regex InlineCodeRegex();

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]+\)", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownLinkRegex();

    /// <summary>
    /// Parses raw Markdown release notes into a structured <see cref="ReleaseNotesDocument"/>.
    /// Falls back to <see cref="BuiltInForVersion"/> when <paramref name="rawNotes"/> is empty
    /// or contains no parseable entries for a known built-in version.
    /// </summary>
    public static ReleaseNotesDocument Parse(string version, string? rawNotes, string? language = null)
    {
        string normalizedVersion = NormalizeVersion(version);
        string lang = ScoutLocalization.NormalizeLanguage(language);
        bool isEnglish = lang == "en-US";

        if (string.IsNullOrWhiteSpace(rawNotes))
            return BuiltInForVersion(normalizedVersion, lang);

        string? parsedTitle = null;
        var summaryLines = new List<string>();
        var entries = new List<ReleaseNoteEntry>();
        ReleaseNoteCategory currentCategory = ReleaseNoteCategory.Other;
        bool seenAnySectionOrBullet = false;

        string[] lines = rawNotes.Replace("\r\n", "\n", StringComparison.Ordinal)
                                 .Replace('\r', '\n')
                                 .Split('\n');

        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (line.Length == 0)
                continue;

            var headingMatch = MarkdownHeadingRegex().Match(line);
            if (headingMatch.Success)
            {
                string headingText = CleanInlineMarkdown(headingMatch.Groups[1].Value);
                if (string.IsNullOrWhiteSpace(headingText))
                    continue;

                if (TryMapCategoryHeading(headingText, out ReleaseNoteCategory mapped))
                {
                    currentCategory = mapped;
                    seenAnySectionOrBullet = true;
                }
                else if (parsedTitle is null && line.StartsWith("# ", StringComparison.Ordinal))
                {
                    parsedTitle = headingText;
                }
                else if (parsedTitle is null && !seenAnySectionOrBullet && line.StartsWith("## ", StringComparison.Ordinal))
                {
                    parsedTitle = headingText;
                }
                else
                {
                    currentCategory = ReleaseNoteCategory.Other;
                    seenAnySectionOrBullet = true;
                }
                continue;
            }

            // Support standalone bold or colon-suffixed category lines (e.g., "**Novedades**" or "Fixed:")
            if (!line.StartsWith('-') && !line.StartsWith('*') && !line.StartsWith('•'))
            {
                string stripped = CleanInlineMarkdown(line).TrimEnd(':').Trim();
                if (TryMapCategoryHeading(stripped, out ReleaseNoteCategory standaloneCategory))
                {
                    currentCategory = standaloneCategory;
                    seenAnySectionOrBullet = true;
                    continue;
                }
            }

            var bulletMatch = BulletLineRegex().Match(line);
            if (bulletMatch.Success)
            {
                string text = CleanInlineMarkdown(bulletMatch.Groups[1].Value);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    entries.Add(new ReleaseNoteEntry(currentCategory, text));
                    seenAnySectionOrBullet = true;
                }
                continue;
            }

            // Plain paragraph text before the first section/bullet is treated as summary.
            if (!seenAnySectionOrBullet)
            {
                string cleaned = CleanInlineMarkdown(line);
                if (!string.IsNullOrWhiteSpace(cleaned))
                    summaryLines.Add(cleaned);
            }
            else if (entries.Count > 0)
            {
                // Continuation line for the previous bullet.
                string continuation = CleanInlineMarkdown(line);
                if (!string.IsNullOrWhiteSpace(continuation))
                {
                    var last = entries[^1];
                    entries[^1] = last with { Text = $"{last.Text} {continuation}" };
                }
            }
        }

        if (entries.Count == 0)
        {
            if (HasBuiltInNotes(normalizedVersion))
                return BuiltInForVersion(normalizedVersion, lang);

            string fallbackSummary = summaryLines.Count > 0
                ? string.Join(" ", summaryLines)
                : (isEnglish
                    ? $"Scout {normalizedVersion} is ready."
                    : $"Scout {normalizedVersion} está listo.");
            string fallbackTitle = parsedTitle ?? DefaultTitle(normalizedVersion, isEnglish);
            return new ReleaseNotesDocument(normalizedVersion, fallbackTitle, fallbackSummary, []);
        }

        string title = parsedTitle ?? DefaultTitle(normalizedVersion, isEnglish);
        string summary = summaryLines.Count > 0
            ? string.Join(" ", summaryLines)
            : DefaultSummary(normalizedVersion, isEnglish);

        return new ReleaseNotesDocument(normalizedVersion, title, summary, entries);
    }

    /// <summary>
    /// Returns the curated built-in release notes for <paramref name="version"/> in the requested language.
    /// </summary>
    public static ReleaseNotesDocument BuiltInForVersion(string version, string? language = null)
    {
        string normalizedVersion = NormalizeVersion(version);
        string lang = ScoutLocalization.NormalizeLanguage(language);
        bool isEnglish = lang == "en-US";

        if (IsVersion0140(normalizedVersion))
            return isEnglish ? Build0140English(normalizedVersion) : Build0140Spanish(normalizedVersion);

        string displayVersion = string.IsNullOrEmpty(normalizedVersion) ? CurrentBuiltInVersion : normalizedVersion;
        return new ReleaseNotesDocument(
            Version: displayVersion,
            Title: DefaultTitle(displayVersion, isEnglish),
            Summary: DefaultSummary(displayVersion, isEnglish),
            Entries: []);
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="currentVersion"/> represents a newer
    /// (or distinct, when non-SemVer) release than a non-empty <paramref name="lastSeenVersion"/>.
    /// Never throws on malformed version strings.
    /// </summary>
    public static bool ShouldShowWhatsNew(string? lastSeenVersion, string? currentVersion)
    {
        string current = NormalizeVersion(currentVersion);
        string lastSeen = NormalizeVersion(lastSeenVersion);

        if (string.IsNullOrEmpty(current) || string.IsNullOrEmpty(lastSeen))
            return false;

        if (string.Equals(lastSeen, current, StringComparison.OrdinalIgnoreCase))
            return false;

        if (ScoutUpdateVersion.TryParse(lastSeen, out var parsedLast)
            && ScoutUpdateVersion.TryParse(current, out var parsedCurrent))
        {
            return parsedCurrent!.CompareTo(parsedLast!) > 0;
        }

        if (Version.TryParse(lastSeen, out var sysLast)
            && Version.TryParse(current, out var sysCurrent))
        {
            return sysCurrent > sysLast;
        }

        // Malformed non-SemVer strings: show if they differ cleanly.
        return true;
    }

    /// <summary>
    /// Overload that also treats an existing upgraded profile (<paramref name="hasExistingProfile"/> = true
    /// with an empty <paramref name="lastSeenVersion"/>) as a fresh upgrade eligible for "What's New".
    /// </summary>
    public static bool ShouldShowWhatsNew(string? lastSeenVersion, string? currentVersion, bool hasExistingProfile)
    {
        string current = NormalizeVersion(currentVersion);
        if (string.IsNullOrEmpty(current))
            return false;

        string lastSeen = NormalizeVersion(lastSeenVersion);
        if (string.IsNullOrEmpty(lastSeen))
            return hasExistingProfile;

        return ShouldShowWhatsNew(lastSeen, current);
    }

    /// <summary>Returns a localized display label for a <see cref="ReleaseNoteCategory"/>.</summary>
    public static string CategoryLabel(ReleaseNoteCategory category, string? language = null)
    {
        bool isEnglish = ScoutLocalization.NormalizeLanguage(language) == "en-US";
        return category switch
        {
            ReleaseNoteCategory.New => isEnglish ? "New" : "Novedades",
            ReleaseNoteCategory.Improved => isEnglish ? "Improved" : "Mejoras",
            ReleaseNoteCategory.Fixed => isEnglish ? "Fixed" : "Correcciones",
            _ => isEnglish ? "Other" : "Otros"
        };
    }

    static bool HasBuiltInNotes(string normalizedVersion) => IsVersion0140(normalizedVersion);

    static bool IsVersion0140(string normalizedVersion)
    {
        if (string.IsNullOrEmpty(normalizedVersion))
            return false;

        if (string.Equals(normalizedVersion, CurrentBuiltInVersion, StringComparison.OrdinalIgnoreCase))
            return true;

        return normalizedVersion.StartsWith("0.14.0-", StringComparison.OrdinalIgnoreCase)
            || normalizedVersion.StartsWith("0.14.0+", StringComparison.OrdinalIgnoreCase);
    }

    static string NormalizeVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
            return "";

        string trimmed = version.Trim();
        if (trimmed.Length > 1 && (trimmed[0] == 'v' || trimmed[0] == 'V') && char.IsAsciiDigit(trimmed[1]))
            trimmed = trimmed[1..];

        return trimmed;
    }

    static string DefaultTitle(string version, bool isEnglish) =>
        string.IsNullOrEmpty(version)
            ? (isEnglish ? "What's New in Scout" : "Novedades de Scout")
            : (isEnglish ? $"What's New in Scout {version}" : $"Novedades de Scout {version}");

    static string DefaultSummary(string version, bool isEnglish) =>
        isEnglish
            ? $"Scout {version} brings new capabilities, performance gains, and reliability fixes."
            : $"Scout {version} incluye nuevas funciones, mejoras de rendimiento y correcciones de estabilidad.";

    static bool TryMapCategoryHeading(string heading, out ReleaseNoteCategory category)
    {
        string normalized = StripDiacriticsAndLower(heading);

        if (normalized is "novedades" or "nuevo" or "nuevas funciones" or "new" or "added"
            or "features" or "new features" or "whats new" or "what's new" or "highlights")
        {
            category = ReleaseNoteCategory.New;
            return true;
        }

        if (normalized is "mejoras" or "mejorado" or "optimizaciones" or "rendimiento"
            or "improved" or "improvements" or "changed" or "enhanced" or "performance" or "updated")
        {
            category = ReleaseNoteCategory.Improved;
            return true;
        }

        if (normalized is "correcciones" or "corregido" or "arreglos" or "errores"
            or "fixed" or "fixes" or "bug fixes" or "bugfixes" or "resolved")
        {
            category = ReleaseNoteCategory.Fixed;
            return true;
        }

        if (normalized is "otros" or "other" or "notes" or "notas" or "misc")
        {
            category = ReleaseNoteCategory.Other;
            return true;
        }

        category = ReleaseNoteCategory.Other;
        return false;
    }

    static string CleanInlineMarkdown(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";

        string result = text.Trim();
        result = MarkdownLinkRegex().Replace(result, "$1");
        result = BoldMarkdownRegex().Replace(result, m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
        result = InlineCodeRegex().Replace(result, "$1");
        return result.Trim();
    }

    static string StripDiacriticsAndLower(string input)
    {
        string normalized = input.Trim().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (char c in normalized)
        {
            var cat = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c);
            if (cat != System.Globalization.UnicodeCategory.NonSpacingMark)
                sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    static ReleaseNotesDocument Build0140Spanish(string version) => new(
        Version: version,
        Title: $"Novedades de Scout {version}",
        Summary: "Diseño Liquid Glass, dictado y activación por voz «Hey Scout», asistente natural de Windows, widgets multimedia y búsqueda semántica turbo.",
        Entries:
        [
            new(ReleaseNoteCategory.New, "Diseño Liquid Glass con relieve normal-mapped, físicas de resorte y refracción óptica opcional (opt-in) respetuosa con alto contraste y movimiento reducido."),
            new(ReleaseNoteCategory.New, "Dictado por voz aislado (--dictation-worker), entrenamiento «Hey Scout» en 3 muestras sin guardar audio crudo y supresión de ruido local con fast-dpdfnet."),
            new(ReleaseNoteCategory.New, "Asistente natural del sistema operativo para acciones rápidas de Windows y consultas por fecha o archivos recientes."),
            new(ReleaseNoteCategory.New, "Barra Now Playing (SMTC) con controles multimedia, deslizadores de volumen y brillo, y widgets web opcionales (opt-in) como WhatsApp Web o Spotify."),
            new(ReleaseNoteCategory.New, "Asesor de coexistencia con Windows Search (WSearch) de solo lectura con planes reversibles y bajo confirmación explícita."),
            new(ReleaseNoteCategory.Improved, "Semantic Turbo: caché cuantizada incremental (.sq8.cache delta), búsqueda paralela y aceleración SIMD (3.83x / 1.33x) para respuestas instantáneas."),
            new(ReleaseNoteCategory.Improved, "Atajos globales personalizados sin depender de la tecla Windows y resolución directa al pegar rutas de archivos o carpetas."),
            new(ReleaseNoteCategory.Fixed, "Copia de archivos con Ctrl+C desde los resultados, estabilidad del panel de acciones (ActionPanel) y preservación de foco y selección.")
        ]);

    static ReleaseNotesDocument Build0140English(string version) => new(
        Version: version,
        Title: $"What's New in Scout {version}",
        Summary: "Liquid Glass design, local voice dictation & \"Hey Scout\" wake word, natural OS assistant intents, media & web widgets, and Semantic Turbo.",
        Entries:
        [
            new(ReleaseNoteCategory.New, "Liquid Glass visual system with normal-mapped edge relief, spring physics, and opt-in optical refraction that respects High Contrast and Reduced Motion."),
            new(ReleaseNoteCategory.New, "Isolated voice dictation (--dictation-worker), 3-sample \"Hey Scout\" wake-word enrollment without storing raw audio, and local fast-dpdfnet noise suppression."),
            new(ReleaseNoteCategory.New, "Natural OS assistant intents for quick Windows actions plus recent-file and date-based queries."),
            new(ReleaseNoteCategory.New, "Now Playing (SMTC) media bar with hardware Volume & Brightness sliders, plus curated opt-in Web Widgets such as WhatsApp Web and Spotify."),
            new(ReleaseNoteCategory.New, "Read-only Windows Search (WSearch) coexistence advisor with auditable, reversible opt-in disable and restore plans."),
            new(ReleaseNoteCategory.Improved, "Semantic Turbo: incremental quantized cache (.sq8.cache delta), parallel search execution, and 3.83x/1.33x SIMD acceleration."),
            new(ReleaseNoteCategory.Improved, "Custom non-Windows global hotkey presets and instant resolution for directly pasted file or folder paths."),
            new(ReleaseNoteCategory.Fixed, "Ctrl+C file copy from search results, ActionPanel reliability, and consistent focus and selection handling.")
        ]);
    public static ReleaseNotesDocument Summary0140Spanish(string version) => new(
        Version: version,
        Title: $"Novedades de Scout {version}",
        Summary: "Diseño Liquid Glass, dictado y activación por voz «Hey Scout», asistente natural de Windows, widgets multimedia y búsqueda semántica turbo.",
        Entries:
        [
            new(ReleaseNoteCategory.New, "Ajusta el relieve del cristal y la refracción por separado. Con la intensidad a cero, el fondo queda esmerilado."),
            new(ReleaseNoteCategory.New, "Entrena «Hey Scout» con tres muestras de voz. El perfil se guarda en tu equipo."),
            new(ReleaseNoteCategory.New, "Busca archivos por fecha o escribe una acción de Windows."),
            new(ReleaseNoteCategory.New, "Escribe «vo» o «br» para ajustar el volumen o el brillo. Pulsa el icono para llevarlo a cero."),
            new(ReleaseNoteCategory.New, "Revisa las opciones de Windows Search antes de aplicar cambios."),
            new(ReleaseNoteCategory.Improved, "La búsqueda por significado reutiliza los datos ya procesados."),
            new(ReleaseNoteCategory.Improved, "Usa tus propios atajos y pega rutas para abrir archivos o carpetas."),
            new(ReleaseNoteCategory.Fixed, "Mejoras al copiar archivos, abrir Acciones y mantener la selección.")
        ]);

    public static ReleaseNotesDocument Summary0140English(string version) => new(
        Version: version,
        Title: $"What's New in Scout {version}",
        Summary: "Liquid Glass design, local voice dictation & \"Hey Scout\" wake word, natural OS assistant intents, media & web widgets, and Semantic Turbo.",
        Entries:
        [
            new(ReleaseNoteCategory.New, "Adjust edge depth and refraction separately. Set intensity to zero for frosted glass."),
            new(ReleaseNoteCategory.New, "Train “Hey Scout” with three voice samples. Your profile stays on this device."),
            new(ReleaseNoteCategory.New, "Find files by date or type a Windows action."),
            new(ReleaseNoteCategory.New, "Type “vo” or “br” to adjust volume or brightness. Click the icon to set it to zero."),
            new(ReleaseNoteCategory.New, "Review Windows Search options before changing them."),
            new(ReleaseNoteCategory.Improved, "Semantic search reuses previously processed data."),
            new(ReleaseNoteCategory.Improved, "Customize shortcuts and paste file or folder paths."),
            new(ReleaseNoteCategory.Fixed, "Improved copying, opening Actions and keeping your selection.")
        ]);
}
