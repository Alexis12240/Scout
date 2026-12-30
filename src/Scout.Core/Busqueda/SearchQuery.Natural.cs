using System.Globalization;

namespace Scout.Core;

public enum MediaQueryIntent
{
    None = 0,
    Audio,
    Video,
    Image
}

/// <summary>Approximate/uncertain temporal hint. Never discards results; scores nearby timestamps in [0, 1].</summary>
public sealed record SoftDateHint(long CenterUtcTicks, long HalfWidthTicks)
{
    const double Ln2 = 0.6931471805599453;

    public double ScoreFor(long stampUtcTicks)
    {
        if (stampUtcTicks <= 0 || HalfWidthTicks <= 0)
        {
            return 0.0;
        }

        double distance = Math.Abs(stampUtcTicks - CenterUtcTicks) / (double)HalfWidthTicks;
        if (distance > 6.0)
        {
            return 0.0;
        }

        // Smooth Gaussian decay: 1.0 at center, 0.5 at 1 half-width, ~0.06 at 2 half-widths; never negative.
        return Math.Exp(-Ln2 * distance * distance);
    }
}

/// <summary>Non-excluding soft evidence extracted from vague, conversational, or spoken queries.</summary>
public sealed record QuerySoftHints(
    SoftDateHint? ApproximateDate,
    IReadOnlyList<string> PreferredTypes,
    MediaQueryIntent MediaIntent,
    string? AmbientDateStrippedText = null,
    IReadOnlyList<string>? PreferredFolders = null,
    IReadOnlyList<string>? ExcludedTerms = null)
{
    public static QuerySoftHints Empty { get; } = new(null, [], MediaQueryIntent.None, null, null, null);

    public IReadOnlyList<string> Folders => PreferredFolders ?? [];
    public IReadOnlyList<string> NegatedTerms => ExcludedTerms ?? [];

    public bool HasAny =>
        ApproximateDate is not null
        || PreferredTypes.Count > 0
        || MediaIntent != MediaQueryIntent.None
        || (PreferredFolders is { Count: > 0 })
        || (ExcludedTerms is { Count: > 0 });

    public bool MatchesPreferredType(string path)
    {
        if (PreferredTypes.Count == 0 || string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        for (int i = 0; i < PreferredTypes.Count; i++)
        {
            if (SearchQuery.MatchesCanonicalType(path, PreferredTypes[i]))
            {
                return true;
            }
        }

        return false;
    }

    public bool MatchesPreferredFolder(string path)
    {
        if (PreferredFolders is null || PreferredFolders.Count == 0 || string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string? directory = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(directory))
        {
            return false;
        }

        foreach (string segment in directory.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            if (segment.Length == 0) continue;
            string norm = Ranking.Normalize(segment);
            for (int i = 0; i < PreferredFolders.Count; i++)
            {
                if (string.Equals(norm, PreferredFolders[i], StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }
}

public sealed partial record SearchQuery
{
    static readonly Dictionary<string, int> MonthNames = new(StringComparer.Ordinal)
    {
        ["enero"] = 1, ["ene"] = 1, ["january"] = 1, ["jan"] = 1,
        ["febrero"] = 2, ["feb"] = 2, ["february"] = 2,
        ["marzo"] = 3, ["mar"] = 3, ["march"] = 3,
        ["abril"] = 4, ["abr"] = 4, ["april"] = 4, ["apr"] = 4,
        ["mayo"] = 5, ["may"] = 5,
        ["junio"] = 6, ["jun"] = 6, ["june"] = 6,
        ["julio"] = 7, ["jul"] = 7, ["july"] = 7,
        ["agosto"] = 8, ["ago"] = 8, ["august"] = 8, ["aug"] = 8,
        ["septiembre"] = 9, ["setiembre"] = 9, ["sep"] = 9, ["sept"] = 9, ["september"] = 9,
        ["octubre"] = 10, ["oct"] = 10, ["october"] = 10,
        ["noviembre"] = 11, ["nov"] = 11, ["november"] = 11,
        ["diciembre"] = 12, ["dic"] = 12, ["december"] = 12, ["dec"] = 12
    };

    static readonly Dictionary<string, string[]> SoftFolderAliases = new(StringComparer.Ordinal)
    {
        ["descargas"] = ["downloads", "descargas"],
        ["downloads"] = ["downloads", "descargas"],
        ["escritorio"] = ["desktop", "escritorio"],
        ["desktop"] = ["desktop", "escritorio"],
        ["documentos"] = ["documents", "documentos"],
        ["documents"] = ["documents", "documentos"],
        ["imagenes"] = ["pictures", "imagenes", "fotos"],
        ["pictures"] = ["pictures", "imagenes", "fotos"],
        ["fotos"] = ["pictures", "imagenes", "fotos"],
        ["videos"] = ["videos"],
        ["musica"] = ["music", "musica"],
        ["music"] = ["music", "musica"]
    };

    static readonly Dictionary<string, string[]> BilingualConceptAliases = new(StringComparer.Ordinal)
    {
        ["cv"] = ["curriculum", "resume"],
        ["curriculum"] = ["cv", "resume"],
        ["resume"] = ["cv", "curriculum"],
        ["factura"] = ["invoice"],
        ["invoice"] = ["factura"],
        ["presupuesto"] = ["budget"],
        ["budget"] = ["presupuesto"],
        ["contrato"] = ["contract"],
        ["contract"] = ["contrato"],
        ["recibo"] = ["receipt"],
        ["receipt"] = ["recibo"],
        ["tesis"] = ["thesis"],
        ["thesis"] = ["tesis"],
        ["horario"] = ["schedule"],
        ["schedule"] = ["horario"],
        ["contrasena"] = ["password"],
        ["password"] = ["contrasena"],
        ["captura"] = ["screenshot"],
        ["screenshot"] = ["captura"],
        ["informe"] = ["report"],
        ["report"] = ["informe"],
        ["presentacion"] = ["presentation"],
        ["presentation"] = ["presentacion"],
        ["gastos"] = ["expenses"],
        ["expenses"] = ["gastos"],
        ["impuestos"] = ["taxes"],
        ["taxes"] = ["impuestos"],
        ["nomina"] = ["payroll"],
        ["payroll"] = ["nomina"],
        ["notas"] = ["notes"],
        ["notes"] = ["notas"],
        ["tarea"] = ["homework", "assignment"],
        ["homework"] = ["tarea"],
        ["examen"] = ["exam"],
        ["exam"] = ["examen"],
        ["motor"] = ["engine"],
        ["engine"] = ["motor"],
        ["grafica"] = ["chart", "graph"],
        ["chart"] = ["grafica"],
        ["graph"] = ["grafica"],
        ["plano"] = ["schematic", "blueprint"],
        ["schematic"] = ["plano"],
        ["blueprint"] = ["plano"]
    };

    public static IReadOnlyList<string> BilingualSynonyms(string normalizedTerm) =>
        BilingualConceptAliases.TryGetValue(normalizedTerm, out var list) ? list : [];

    static readonly HashSet<string> VagueClauseFillerVerbs = new(StringComparer.Ordinal)
    {
        "habia", "viene", "vienen", "tengo", "tenemos",
        "explican", "explicabamos", "habla", "hablamos", "dice", "muestra", "aparece",
        "was", "were", "have", "has", "shows", "explains", "mentions"
    };

    static readonly HashSet<string> VoiceStopBridgeWords = new(StringComparer.Ordinal)
    {
        "donde", "que", "sobre", "acerca", "con", "de", "del", "en",
        "where", "that", "about", "with", "of", "from", "in"
    };

    public QuerySoftHints SoftHints { get; init; } = QuerySoftHints.Empty;

    public bool HasSoftHints => SoftHints.HasAny;

    public static bool MatchesCanonicalType(string path, string canonicalType)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(canonicalType))
        {
            return false;
        }

        string extension = Path.GetExtension(path);
        if (Types.TryGetValue(canonicalType, out var extensions))
        {
            return extensions.Contains(extension, StringComparer.OrdinalIgnoreCase);
        }

        string targetExt = "." + canonicalType.TrimStart('.');
        return targetExt.Length > 1 && targetExt.IndexOf('.', 1) > 0
            ? Path.GetFileName(path).EndsWith(targetExt, StringComparison.OrdinalIgnoreCase)
            : extension.Equals(targetExt, StringComparison.OrdinalIgnoreCase);
    }

    static bool TryParseStructuredExclusion(string token, out SearchFilter filter)
    {
        filter = default!;
        if (token.Length < 3 || token[0] != '-' || token.Contains('"'))
        {
            return false;
        }

        string body = token[1..];
        int colon = body.IndexOf(':');
        if (colon > 1 && Aliases.TryGetValue(body[..colon], out var kind))
        {
            string value = body[(colon + 1)..].Trim();
            if (value.Length == 0)
            {
                return false;
            }

            if (kind == "type")
            {
                string canonical = CanonicalType(value);
                if (Types.ContainsKey(canonical))
                {
                    filter = new("exclude-type", canonical);
                    return true;
                }
                if (ExtensionTypeRegex().IsMatch(value))
                {
                    filter = new("exclude-ext", value.TrimStart('.'));
                    return true;
                }
                return false;
            }

            if (kind == "ext" && ExtensionTypeRegex().IsMatch(value))
            {
                filter = new("exclude-ext", value.TrimStart('.'));
                return true;
            }
        }

        string norm = NormalizeNaturalToken(body);
        if (NaturalTypeNouns.TryGetValue(norm, out var directType))
        {
            filter = new("exclude-type", directType);
            return true;
        }

        return false;
    }

    static bool TryMatchNaturalNegation(
        IReadOnlyList<QueryToken> tokens,
        int index,
        out int consumed,
        out SearchFilter filter)
    {
        consumed = 0;
        filter = default!;
        if (index >= tokens.Count || tokens[index].Quoted)
        {
            return false;
        }

        int cursor = index;
        string w0 = tokens[cursor].Normalized;

        if (HasWords(tokens, cursor, "que", "no", "sea")
            || HasWords(tokens, cursor, "que", "no", "sean"))
        {
            cursor += 3;
        }
        else if (w0 is "sin" or "menos" or "excepto" or "without" or "exclude" or "excluding")
        {
            cursor += 1;
        }
        else if (w0 is "no" or "not")
        {
            // Only treat "no <type>" / "not <type>" as an exclusion filter when immediately followed
            // by an article/type noun (never eating ordinary prose like "no funciona").
            cursor += 1;
        }
        else
        {
            return false;
        }

        if (cursor < tokens.Count && !tokens[cursor].Quoted
            && tokens[cursor].Normalized is "un" or "una" or "el" or "la" or "los" or "las" or "a" or "an" or "the" or "ningun" or "ninguna" or "any")
        {
            cursor++;
        }

        if (cursor >= tokens.Count || tokens[cursor].Quoted)
        {
            return false;
        }

        if (TryMatchTypeOrScope(tokens, cursor, out int typeConsumed, out var typeFilter, out _)
            && typeFilter.Kind == "type")
        {
            consumed = (cursor - index) + typeConsumed;
            filter = new("exclude-type", typeFilter.Value);
            return true;
        }

        return false;
    }

    /// <summary>Matches explicit content-term negations (e.g. "laguna excepto mar", "playa, no mar",
    /// "motor que no tenga arduino", "beach excluding crowd") without falsely negating ordinary
    /// positive attribute phrases like "receta sin gluten" or "contrato sin firma".</summary>
    static bool TryMatchNegatedContentTerm(
        IReadOnlyList<QueryToken> tokens,
        int index,
        bool hasPriorContent,
        out int consumed,
        out string negatedTerm)
    {
        consumed = 0;
        negatedTerm = "";
        if (!hasPriorContent || index >= tokens.Count || tokens[index].Quoted)
        {
            return false;
        }

        int cursor = index;
        string w0 = tokens[cursor].Normalized;
        bool explicitExclusion = false;

        if (HasWords(tokens, cursor, "que", "no", "tenga")
            || HasWords(tokens, cursor, "que", "no", "diga")
            || HasWords(tokens, cursor, "que", "no", "contenga"))
        {
            cursor += 3;
            explicitExclusion = true;
        }
        else if (HasWords(tokens, cursor, "not", "containing"))
        {
            cursor += 2;
            explicitExclusion = true;
        }
        else if (w0 is "excepto" or "menos" or "excluding" or "exclude")
        {
            cursor += 1;
            explicitExclusion = true;
        }
        else if (w0 is "no" or "not" && index > 0 && tokens[index - 1].Raw.EndsWith(','))
        {
            cursor += 1;
            explicitExclusion = true;
        }

        if (!explicitExclusion)
        {
            return false;
        }

        if (cursor < tokens.Count && !tokens[cursor].Quoted
            && tokens[cursor].Normalized is "el" or "la" or "los" or "las" or "un" or "una" or "the" or "a" or "an")
        {
            cursor++;
        }

        if (cursor >= tokens.Count || tokens[cursor].Quoted)
        {
            return false;
        }

        string term = tokens[cursor].Normalized;
        if (term.Length < 3 || NaturalTypeNouns.ContainsKey(term) || NaturalScopeNouns.Contains(term) || VoiceStopBridgeWords.Contains(term))
        {
            return false;
        }

        consumed = (cursor - index) + 1;
        negatedTerm = term;
        return true;
    }

    /// <summary>Matches soft folder clues (e.g. "en descargas", "en el escritorio", "in downloads") as non-excluding boosts.</summary>
    static bool TryMatchSoftFolderHint(
        IReadOnlyList<QueryToken> tokens,
        int index,
        out int consumed,
        out string[] folderAliases)
    {
        consumed = 0;
        folderAliases = [];
        if (index >= tokens.Count || tokens[index].Quoted)
        {
            return false;
        }

        int cursor = index;
        if (tokens[cursor].Normalized is not ("en" or "de" or "del" or "in" or "on" or "from"))
        {
            return false;
        }
        cursor++;

        if (cursor < tokens.Count && !tokens[cursor].Quoted
            && tokens[cursor].Normalized is "el" or "la" or "los" or "las" or "mi" or "mis" or "the" or "my")
        {
            cursor++;
        }

        if (cursor < tokens.Count && !tokens[cursor].Quoted
            && tokens[cursor].Normalized is "carpeta" or "folder"
            && cursor + 1 < tokens.Count && !tokens[cursor + 1].Quoted
            && tokens[cursor + 1].Normalized is "de" or "of")
        {
            cursor += 2;
        }

        if (cursor >= tokens.Count || tokens[cursor].Quoted)
        {
            return false;
        }

        if (SoftFolderAliases.TryGetValue(tokens[cursor].Normalized, out var aliases))
        {
            consumed = (cursor - index) + 1;
            folderAliases = aliases;
            return true;
        }

        return false;
    }

    /// <summary>Strips mid-sentence vague relative filler ("donde había", "donde viene", "donde tengo", "where there was")
    /// when meaningful content follows so the embedding focuses on the actual topic.</summary>
    static bool TryMatchInlineVagueFiller(IReadOnlyList<QueryToken> tokens, int index, out int consumed)
    {
        consumed = 0;
        if (index + 1 >= tokens.Count || tokens[index].Quoted || tokens[index + 1].Quoted)
        {
            return false;
        }

        string w0 = tokens[index].Normalized;
        if (w0 is "donde" or "where")
        {
            int cursor = index + 1;
            if (w0 == "where" && tokens[cursor].Normalized is "there" or "i" && cursor + 1 < tokens.Count && !tokens[cursor + 1].Quoted)
            {
                cursor++;
            }
            if (cursor < tokens.Count && !tokens[cursor].Quoted && VagueClauseFillerVerbs.Contains(tokens[cursor].Normalized))
            {
                int next = cursor + 1;
                if (next < tokens.Count && !tokens[next].Quoted && tokens[next].Normalized is "un" or "una" or "el" or "la" or "los" or "las" or "mi" or "mis" or "a" or "an" or "the" or "my")
                {
                    next++;
                }
                if (next < tokens.Count)
                {
                    consumed = next - index;
                    return true;
                }
            }
        }

        return false;
    }

    static bool TryMatchCalendarMonthOrYearDate(
        IReadOnlyList<QueryToken> tokens,
        int index,
        DateOnly todayUtc,
        bool hasTemporalConnector,
        out int consumed,
        out DateWindow window)
    {
        consumed = 0;
        window = default;
        if (index >= tokens.Count || tokens[index].Quoted)
        {
            return false;
        }

        int cursor = index;
        // Optional "el mes de <mes>" / "mes de <mes>"
        if (HasWords(tokens, cursor, "el", "mes", "de"))
        {
            cursor += 3;
            hasTemporalConnector = true;
        }
        else if (HasWords(tokens, cursor, "mes", "de"))
        {
            cursor += 2;
            hasTemporalConnector = true;
        }

        if (cursor >= tokens.Count || tokens[cursor].Quoted)
        {
            return false;
        }

        string w0 = tokens[cursor].Normalized;

        // Month name + optional [de|del] YYYY
        if (MonthNames.TryGetValue(w0, out int month))
        {
            int next = cursor + 1;
            int year = month <= todayUtc.Month ? todayUtc.Year : todayUtc.Year - 1;
            int yearConsumed = 0;

            if (next < tokens.Count && !tokens[next].Quoted && tokens[next].Normalized is "de" or "del" or "of")
            {
                if (next + 1 < tokens.Count && !tokens[next + 1].Quoted && TryParseCalendarYear(tokens[next + 1].Normalized, out int explicitYear))
                {
                    year = explicitYear;
                    yearConsumed = 2;
                }
            }
            else if (next < tokens.Count && !tokens[next].Quoted && TryParseCalendarYear(tokens[next].Normalized, out int directYear))
            {
                year = directYear;
                yearConsumed = 1;
            }

            if (hasTemporalConnector || yearConsumed > 0)
            {
                var start = new DateOnly(year, month, 1);
                if (TryAddMonths(start, 1, out var end) && TryRangeFromDates(start, end, out window))
                {
                    consumed = (next - index) + yearConsumed;
                    return true;
                }
            }
        }

        // Explicit year when introduced by a temporal connector (e.g. "pdf de 2024", "archivos antes de 2025")
        if (hasTemporalConnector && TryParseCalendarYear(w0, out int onlyYear))
        {
            var start = new DateOnly(onlyYear, 1, 1);
            if (TryAddYears(start, 1, out var end) && TryRangeFromDates(start, end, out window))
            {
                consumed = (cursor - index) + 1;
                return true;
            }
        }

        // "(los/las) ultimos/ultimas N semanas/meses" or "(the) last/past N weeks/months"
        int listArticle = w0 is "los" or "las" or "the" ? 1 : 0;
        if (cursor + listArticle + 2 < tokens.Count
            && !tokens[cursor + listArticle].Quoted
            && !tokens[cursor + listArticle + 1].Quoted
            && !tokens[cursor + listArticle + 2].Quoted)
        {
            string marker = tokens[cursor + listArticle].Normalized;
            string countText = tokens[cursor + listArticle + 1].Normalized;
            string unit = tokens[cursor + listArticle + 2].Normalized;
            if (marker is "ultimos" or "ultimas" or "ultimo" or "ultima" or "last" or "past"
                && int.TryParse(countText, NumberStyles.None, CultureInfo.InvariantCulture, out int n)
                && n is >= 1 and <= 120)
            {
                if (unit is "semanas" or "semana" or "weeks" or "week"
                    && TryLastDaysWindow(todayUtc, Math.Min(n * 7, MaxRelativeDays), out window))
                {
                    consumed = (cursor - index) + listArticle + 3;
                    return true;
                }
                if (unit is "meses" or "mes" or "months" or "month"
                    && TryAddMonths(todayUtc, -n, out var startMonth))
                {
                    long startTicks = startMonth.ToDateTime(TimeOnly.MinValue).Ticks;
                    long endTicks = todayUtc.ToDateTime(TimeOnly.MinValue).Ticks + TimeSpan.TicksPerDay;
                    window = new(startTicks, endTicks);
                    consumed = (cursor - index) + listArticle + 3;
                    return true;
                }
            }
        }

        // "hace N semanas/meses" or "N weeks/months ago"
        if (cursor + 2 < tokens.Count && !tokens[cursor + 1].Quoted && !tokens[cursor + 2].Quoted)
        {
            string w1 = tokens[cursor + 1].Normalized;
            string w2 = tokens[cursor + 2].Normalized;
            if (w0 == "hace" && int.TryParse(w1, NumberStyles.None, CultureInfo.InvariantCulture, out int esN) && esN is >= 1 and <= 120)
            {
                if (w2 is "semanas" or "semana" && TryAddDays(todayUtc, -(esN * 7), out var weekAnchor))
                {
                    var weekStart = StartOfIsoWeek(weekAnchor);
                    if (TryRangeFromStart(weekStart, 7, out window))
                    {
                        consumed = (cursor - index) + 3;
                        return true;
                    }
                }
                if (w2 is "meses" or "mes" && TryAddMonths(todayUtc, -esN, out var monthAnchor))
                {
                    var monthStart = new DateOnly(monthAnchor.Year, monthAnchor.Month, 1);
                    if (TryAddMonths(monthStart, 1, out var nextMonth) && TryRangeFromDates(monthStart, nextMonth, out window))
                    {
                        consumed = (cursor - index) + 3;
                        return true;
                    }
                }
            }
            if (w2 == "ago" && int.TryParse(w0, NumberStyles.None, CultureInfo.InvariantCulture, out int enN) && enN is >= 1 and <= 120)
            {
                if (w1 is "weeks" or "week" && TryAddDays(todayUtc, -(enN * 7), out var weekAnchor))
                {
                    var weekStart = StartOfIsoWeek(weekAnchor);
                    if (TryRangeFromStart(weekStart, 7, out window))
                    {
                        consumed = (cursor - index) + 3;
                        return true;
                    }
                }
                if (w1 is "months" or "month" && TryAddMonths(todayUtc, -enN, out var monthAnchor))
                {
                    var monthStart = new DateOnly(monthAnchor.Year, monthAnchor.Month, 1);
                    if (TryAddMonths(monthStart, 1, out var nextMonth) && TryRangeFromDates(monthStart, nextMonth, out window))
                    {
                        consumed = (cursor - index) + 3;
                        return true;
                    }
                }
            }
        }

        return false;
    }

    static bool TryParseCalendarYear(string text, out int year)
    {
        year = 0;
        return text.Length == 4
            && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out year)
            && year is >= 1990 and <= 2100;
    }

    static bool TryMatchSoftVagueDate(
        IReadOnlyList<QueryToken> tokens,
        int index,
        DateOnly todayUtc,
        out int consumed,
        out SoftDateHint hint)
    {
        consumed = 0;
        hint = default!;
        if (index >= tokens.Count || tokens[index].Quoted)
        {
            return false;
        }

        int cursor = index;
        // Optional leading preposition ("de hace unos meses", "from a few months ago")
        if (tokens[cursor].Normalized is "de" or "from")
        {
            cursor++;
            if (cursor >= tokens.Count || tokens[cursor].Quoted)
            {
                return false;
            }
        }

        SoftDateHint MakeHint(int daysAgo, int halfWidthDays)
        {
            long todayTicks = todayUtc.ToDateTime(new TimeOnly(12, 0)).Ticks;
            long center = Math.Max(DateTime.MinValue.Ticks, todayTicks - daysAgo * TimeSpan.TicksPerDay);
            return new SoftDateHint(center, halfWidthDays * TimeSpan.TicksPerDay);
        }

        if (HasWords(tokens, cursor, "hace", "unos", "dias")
            || HasWords(tokens, cursor, "hace", "pocos", "dias")
            || HasWords(tokens, cursor, "hace", "varios", "dias")
            || HasWords(tokens, cursor, "few", "days", "ago"))
        {
            consumed = (cursor - index) + 3;
            hint = MakeHint(4, 7);
            return true;
        }

        if (HasWords(tokens, cursor, "a", "few", "days") && cursor + 3 < tokens.Count && !tokens[cursor + 3].Quoted && tokens[cursor + 3].Normalized == "ago")
        {
            consumed = (cursor - index) + 4;
            hint = MakeHint(4, 7);
            return true;
        }

        if (HasWords(tokens, cursor, "hace", "poco"))
        {
            consumed = (cursor - index) + 2;
            hint = MakeHint(5, 10);
            return true;
        }

        if (HasWords(tokens, cursor, "hace", "unas", "semanas")
            || HasWords(tokens, cursor, "hace", "varias", "semanas")
            || HasWords(tokens, cursor, "few", "weeks", "ago"))
        {
            consumed = (cursor - index) + 3;
            hint = MakeHint(21, 21);
            return true;
        }

        if (HasWords(tokens, cursor, "a", "few", "weeks") && cursor + 3 < tokens.Count && !tokens[cursor + 3].Quoted && tokens[cursor + 3].Normalized == "ago")
        {
            consumed = (cursor - index) + 4;
            hint = MakeHint(21, 21);
            return true;
        }

        if (HasWords(tokens, cursor, "hace", "como", "un") && cursor + 3 < tokens.Count && !tokens[cursor + 3].Quoted)
        {
            string unit = tokens[cursor + 3].Normalized;
            if (unit == "mes")
            {
                consumed = (cursor - index) + 4;
                hint = MakeHint(30, 25);
                return true;
            }
            if (unit == "ano")
            {
                consumed = (cursor - index) + 4;
                hint = MakeHint(365, 180);
                return true;
            }
        }

        if (HasWords(tokens, cursor, "hace", "unos", "meses")
            || HasWords(tokens, cursor, "hace", "varios", "meses")
            || HasWords(tokens, cursor, "few", "months", "ago")
            || HasWords(tokens, cursor, "some", "months", "ago"))
        {
            consumed = (cursor - index) + 3;
            hint = MakeHint(90, 60);
            return true;
        }

        if (HasWords(tokens, cursor, "a", "few", "months") && cursor + 3 < tokens.Count && !tokens[cursor + 3].Quoted && tokens[cursor + 3].Normalized == "ago")
        {
            consumed = (cursor - index) + 4;
            hint = MakeHint(90, 60);
            return true;
        }

        if (HasWords(tokens, cursor, "hace", "unos", "anos")
            || HasWords(tokens, cursor, "hace", "varios", "anos")
            || HasWords(tokens, cursor, "few", "years", "ago")
            || HasWords(tokens, cursor, "some", "years", "ago"))
        {
            consumed = (cursor - index) + 3;
            hint = MakeHint(730, 540);
            return true;
        }

        if (HasWords(tokens, cursor, "a", "few", "years") && cursor + 3 < tokens.Count && !tokens[cursor + 3].Quoted && tokens[cursor + 3].Normalized == "ago")
        {
            consumed = (cursor - index) + 4;
            hint = MakeHint(730, 540);
            return true;
        }

        if (HasWords(tokens, cursor, "hace", "tiempo")
            || HasWords(tokens, cursor, "some", "time", "ago")
            || HasWords(tokens, cursor, "a", "while", "ago"))
        {
            consumed = (cursor - index) + (tokens[cursor].Normalized == "hace" ? 2 : 3);
            hint = MakeHint(180, 150);
            return true;
        }

        return false;
    }

    static bool TryMatchTentativeTypeHint(
        IReadOnlyList<QueryToken> tokens,
        int index,
        out int consumed,
        out string canonicalType)
    {
        consumed = 0;
        canonicalType = "";
        if (index >= tokens.Count || tokens[index].Quoted)
        {
            return false;
        }

        int cursor = index;
        if (HasWords(tokens, cursor, "creo", "que", "era")
            || HasWords(tokens, cursor, "creo", "que", "es"))
        {
            cursor += 3;
        }
        else if (HasWords(tokens, cursor, "creo", "que")
            || HasWords(tokens, cursor, "tal", "vez")
            || HasWords(tokens, cursor, "i", "think"))
        {
            cursor += 2;
            if (HasWords(tokens, cursor, "it", "was") || HasWords(tokens, cursor, "it", "is"))
            {
                cursor += 2;
            }
        }
        else if (tokens[cursor].Normalized is "quizas" or "quiza" or "probablemente" or "probably" or "maybe")
        {
            cursor += 1;
            if (cursor < tokens.Count && !tokens[cursor].Quoted && tokens[cursor].Normalized is "era" or "es")
            {
                cursor++;
            }
        }
        else
        {
            return false;
        }

        if (cursor < tokens.Count && !tokens[cursor].Quoted
            && tokens[cursor].Normalized is "un" or "una" or "el" or "la" or "a" or "an" or "the")
        {
            cursor++;
        }

        if (cursor >= tokens.Count || tokens[cursor].Quoted)
        {
            return false;
        }

        if (TryMatchTypeOrScope(tokens, cursor, out int typeConsumed, out var filter, out _) && filter.Kind == "type")
        {
            consumed = (cursor - index) + typeConsumed;
            canonicalType = filter.Value;
            return true;
        }

        return false;
    }

    static bool TryConvertDateFiltersToSoftHint(IReadOnlyList<SearchFilter> dateFilters, out SoftDateHint hint)
    {
        hint = default!;
        if (dateFilters.Count >= 2
            && long.TryParse(dateFilters[0].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long fromTicks)
            && long.TryParse(dateFilters[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long beforeTicks)
            && beforeTicks > fromTicks)
        {
            long center = fromTicks + (beforeTicks - fromTicks) / 2;
            long halfWidth = Math.Max(TimeSpan.TicksPerDay, beforeTicks - fromTicks);
            hint = new SoftDateHint(center, halfWidth);
            return true;
        }

        return false;
    }

    /// <summary>Strips leading conversational/voice request wrappers (e.g. "oye scout búscame el video donde ...")
    /// ONLY when meaningful content remains, extracting soft media/type hints cleanly for the encoder.</summary>
    static int StripConversationalRequestPrefix(
        IReadOnlyList<QueryToken> tokens,
        List<string> preferredTypes,
        ref MediaQueryIntent mediaIntent)
    {
        if (tokens.Count < 2 || tokens[0].Quoted)
        {
            return 0;
        }

        int cursor = 0;

        // 1. Optional wake prefix: "oye scout", "hey scout", "hola scout", "scout"
        if (HasWords(tokens, cursor, "oye", "scout")
            || HasWords(tokens, cursor, "hey", "scout")
            || HasWords(tokens, cursor, "hola", "scout")
            || HasWords(tokens, cursor, "ok", "scout"))
        {
            cursor += 2;
        }
        else if (tokens[cursor].Normalized == "scout"
            && cursor + 1 < tokens.Count
            && (tokens[cursor].Raw.EndsWith(',') || tokens[cursor].Raw.EndsWith(':'))
            && !tokens[cursor + 1].Quoted)
        {
            cursor += 1;
        }

        // 2. Optional polite wrapper: "por favor" / "please"
        if (HasWords(tokens, cursor, "por", "favor"))
        {
            cursor += 2;
        }
        else if (cursor < tokens.Count && !tokens[cursor].Quoted && tokens[cursor].Normalized == "please")
        {
            cursor += 1;
        }

        int beforeVerb = cursor;
        bool matchedVerb = false;

        // 3. Request verbs & interrogative file-location wrappers ("¿dónde guardé el ...", "where did i save ...", "where is my ...")
        if (HasWords(tokens, cursor, "where", "did", "i")
            && cursor + 3 < tokens.Count && !tokens[cursor + 3].Quoted
            && tokens[cursor + 3].Normalized is "save" or "put" or "store" or "leave" or "download")
        {
            cursor += 4;
            matchedVerb = true;
        }
        else if (HasWords(tokens, cursor, "donde", "guarde")
            || HasWords(tokens, cursor, "donde", "puse")
            || HasWords(tokens, cursor, "donde", "deje")
            || HasWords(tokens, cursor, "donde", "esta")
            || HasWords(tokens, cursor, "donde", "estan")
            || HasWords(tokens, cursor, "donde", "tengo")
            || HasWords(tokens, cursor, "where", "is")
            || HasWords(tokens, cursor, "where", "are")
            || HasWords(tokens, cursor, "necesito", "encontrar")
            || HasWords(tokens, cursor, "necesito", "buscar")
            || HasWords(tokens, cursor, "necesito", "ver")
            || HasWords(tokens, cursor, "quiero", "encontrar")
            || HasWords(tokens, cursor, "quiero", "buscar")
            || HasWords(tokens, cursor, "quiero", "ver")
            || HasWords(tokens, cursor, "puedes", "buscar")
            || HasWords(tokens, cursor, "puedes", "encontrar")
            || HasWords(tokens, cursor, "can", "you", "find")
            || HasWords(tokens, cursor, "i", "need", "to"))
        {
            if (HasWords(tokens, cursor, "can", "you", "find"))
            {
                cursor += 3;
            }
            else if (HasWords(tokens, cursor, "i", "need", "to"))
            {
                cursor += 3;
                if (cursor < tokens.Count && !tokens[cursor].Quoted && tokens[cursor].Normalized is "find" or "see" or "open")
                {
                    cursor++;
                }
            }
            else
            {
                cursor += 2;
            }
            matchedVerb = true;
        }
        else if (HasWords(tokens, cursor, "find", "me")
            || HasWords(tokens, cursor, "search", "for")
            || HasWords(tokens, cursor, "look", "for")
            || HasWords(tokens, cursor, "looking", "for")
            || HasWords(tokens, cursor, "show", "me"))
        {
            cursor += 2;
            matchedVerb = true;
        }
        else if (cursor < tokens.Count && !tokens[cursor].Quoted
            && tokens[cursor].Normalized is "buscame" or "encuentrame" or "muestrame" or "ensename"
                or "busca" or "buscar" or "encuentra" or "encontrar" or "find" or "search")
        {
            cursor += 1;
            matchedVerb = true;
        }

        // 4. Optional bridge noun + connector ("el video donde ...", "un documento sobre ...", "algo de ...")
        // Also allowed right at index 0 when an explicit media/file noun is followed by a relative bridge ("el video donde ...").
        int afterVerb = cursor;
        if (cursor < tokens.Count && !tokens[cursor].Quoted)
        {
            int probe = cursor;
            if (tokens[probe].Normalized is "el" or "la" or "los" or "las" or "un" or "una" or "unos" or "unas" or "mi" or "mis" or "ese" or "esa" or "the" or "a" or "an" or "my" or "that")
            {
                probe++;
            }

            if (probe < tokens.Count && !tokens[probe].Quoted)
            {
                string noun = tokens[probe].Normalized;
                if (noun is "algo" or "something" or "anything")
                {
                    if (probe + 1 < tokens.Count && !tokens[probe + 1].Quoted && VoiceStopBridgeWords.Contains(tokens[probe + 1].Normalized))
                    {
                        cursor = probe + 2;
                        matchedVerb = true;
                    }
                }
                else if (NaturalScopeNouns.Contains(noun) || NaturalTypeNouns.TryGetValue(noun, out _))
                {
                    // Handle "<scope> de <subtype>" before bridge (e.g. "el archivo de excel donde tengo mis gastos")
                    int bridgePos = probe + 1;
                    string? detectedType = NaturalTypeNouns.TryGetValue(noun, out var directCanonical) ? directCanonical : null;
                    if (NaturalScopeNouns.Contains(noun)
                        && probe + 2 < tokens.Count
                        && !tokens[probe + 1].Quoted && tokens[probe + 1].Normalized is "de" or "of"
                        && !tokens[probe + 2].Quoted && NaturalTypeNouns.TryGetValue(tokens[probe + 2].Normalized, out var subCanonical))
                    {
                        detectedType = subCanonical;
                        bridgePos = probe + 3;
                    }

                    if (bridgePos < tokens.Count && !tokens[bridgePos].Quoted
                        && tokens[bridgePos].Normalized is "donde" or "sobre" or "acerca" or "where" or "about"
                            or "que" or "that" or "with" or "con" or "de" or "of")
                    {
                        // Only strip "<noun> <bridge>" when either a request verb preceded it OR it is a clear relative clause ("donde"/"where"/"sobre"/"about")
                        bool isStrongBridge = tokens[bridgePos].Normalized is "donde" or "where" or "sobre" or "about" or "acerca";
                        // «El código de barras» and «el texto de la canción» are the thing itself, not a kind of file.
                        bool itself = !isStrongBridge && detectedType is "code" or "text" && !NaturalScopeNouns.Contains(noun);
                        if (!itself && (matchedVerb || isStrongBridge))
                        {
                            int nextCursor = bridgePos + 1;
                            if (tokens[bridgePos].Normalized == "acerca" && nextCursor < tokens.Count && !tokens[nextCursor].Quoted && tokens[nextCursor].Normalized == "de")
                            {
                                nextCursor++;
                            }
                            // Also skip vague bridge verb right after "donde"/"where" (e.g. "donde tengo mis", "donde explicábamos el", "donde viene la")
                            if (tokens[bridgePos].Normalized is "donde" or "where"
                                && nextCursor < tokens.Count && !tokens[nextCursor].Quoted
                                && VagueClauseFillerVerbs.Contains(tokens[nextCursor].Normalized))
                            {
                                nextCursor++;
                                if (nextCursor < tokens.Count && !tokens[nextCursor].Quoted
                                    && tokens[nextCursor].Normalized is "el" or "la" or "los" or "las" or "un" or "una" or "mi" or "mis" or "the" or "a" or "an" or "my")
                                {
                                    nextCursor++;
                                }
                            }

                            if (detectedType is not null)
                            {
                                AddPreferredType(preferredTypes, detectedType, ref mediaIntent);
                            }

                            cursor = nextCursor;
                            matchedVerb = true;
                        }
                    }
                }
            }
        }

        // Strip trailing leading article right after a matched request/location verb ("donde guarde el contrato" -> "contrato", "where is my resume" -> "resume")
        if (matchedVerb && cursor < tokens.Count && !tokens[cursor].Quoted
            && tokens[cursor].Normalized is "el" or "la" or "los" or "las" or "un" or "una" or "mi" or "mis" or "the" or "my" or "a" or "an"
            && cursor + 1 < tokens.Count)
        {
            // Only advance if we didn't already consume a bridge clause above.
            if (cursor == afterVerb)
            {
                cursor++;
            }
        }

        // Never strip if we didn't match a conversational wrapper or if nothing meaningful remains.
        if (!matchedVerb && cursor == beforeVerb)
        {
            return 0;
        }

        // If stripping would leave 0 remaining tokens, abort and keep the original query literal.
        if (cursor >= tokens.Count)
        {
            return 0;
        }

        // If only a single stopword would remain, keep original afterVerb or 0.
        if (cursor == tokens.Count - 1 && VoiceStopBridgeWords.Contains(tokens[cursor].Normalized))
        {
            return afterVerb < tokens.Count ? afterVerb : 0;
        }

        return cursor;
    }

    static void AddPreferredType(List<string> preferredTypes, string canonicalType, ref MediaQueryIntent mediaIntent)
    {
        if (!preferredTypes.Contains(canonicalType, StringComparer.OrdinalIgnoreCase))
        {
            preferredTypes.Add(canonicalType);
        }

        if (mediaIntent == MediaQueryIntent.None)
        {
            mediaIntent = canonicalType switch
            {
                "video" => MediaQueryIntent.Video,
                "audio" => MediaQueryIntent.Audio,
                "image" => MediaQueryIntent.Image,
                _ => MediaQueryIntent.None
            };
        }
    }

    static MediaQueryIntent InferMediaIntentFromFilters(IReadOnlyList<SearchFilter> filters, MediaQueryIntent current)
    {
        if (current != MediaQueryIntent.None)
        {
            return current;
        }

        for (int i = 0; i < filters.Count; i++)
        {
            if (filters[i].Kind == "type")
            {
                if (filters[i].Value == "video") return MediaQueryIntent.Video;
                if (filters[i].Value == "audio") return MediaQueryIntent.Audio;
                if (filters[i].Value == "image") return MediaQueryIntent.Image;
            }
        }

        return MediaQueryIntent.None;
    }

    /// <summary>Checks whether a query has an ambiguous trailing date (e.g. "notas de ayer") that must stay
    /// literal in Text/Filters while still providing a non-excluding soft temporal hint for ranking.</summary>
    static SoftDateHint? TryDetectAmbientSoftDate(IReadOnlyList<QueryToken> tokens, DateOnly todayUtc, out string? strippedTopic)
    {
        strippedTopic = null;
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Quoted) continue;
            if (TryMatchConnectorAndDate(tokens, i, todayUtc, allowBareNaturalDate: false, out int consumed, out var dateFilters)
                && dateFilters.Count >= 2
                && long.TryParse(dateFilters[0].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long fromTicks)
                && long.TryParse(dateFilters[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long beforeTicks)
                && beforeTicks > fromTicks)
            {
                long center = fromTicks + (beforeTicks - fromTicks) / 2;
                long halfWidth = Math.Max(TimeSpan.TicksPerDay, (beforeTicks - fromTicks));
                var sb = new System.Text.StringBuilder();
                for (int j = 0; j < tokens.Count; j++)
                {
                    if (j >= i && j < i + consumed) continue;
                    if (sb.Length > 0) sb.Append(' ');
                    sb.Append(tokens[j].Raw);
                }
                string candidate = sb.ToString().Trim();
                if (candidate.Length > 0)
                {
                    strippedTopic = candidate;
                }
                return new SoftDateHint(center, halfWidth);
            }
        }

        return null;
    }
}
