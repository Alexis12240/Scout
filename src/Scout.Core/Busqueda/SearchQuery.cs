using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Scout.Core;

/// <summary>Locale-independent search contract. Aliases are syntax, never encoder input.
/// Unknown prefixes and quoted tokens remain literal; multiple filters intersect.</summary>
public sealed partial record SearchQuery(string Text, IReadOnlyList<SearchFilter> Filters)
{
    const int MaxQueryLength = 16_384;
    const int MaxRelativeDays = 3_650;

    [GeneratedRegex("(?:[^\\s\"]|\"[^\"]*\")+", RegexOptions.CultureInvariant)]
    private static partial Regex TokenRegex();

    [GeneratedRegex(@"^\.?[\p{L}\p{N}_+\-#]{1,32}(?:\.[\p{L}\p{N}_+\-#]{1,16})*$", RegexOptions.CultureInvariant)]
    private static partial Regex ExtensionTypeRegex();

    [GeneratedRegex(@"^(?<amount>\d+(?:[.,]\d+)?)\s*(?<unit>B|KB|MB|GB|TB|KiB|MiB|GiB|TiB)?$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SizeRegex();

    [GeneratedRegex(@"^(?:(?:los-)?ultim(?:o|os)-(\d+)-dias?|(?:the-)?(?:last|past)-(\d+)-days?)$", RegexOptions.CultureInvariant)]
    private static partial Regex LastDaysStructuredRegex();

    [GeneratedRegex(@"^(?:hace-(\d+)-dias?|(\d+)-days?-ago)$", RegexOptions.CultureInvariant)]
    private static partial Regex DaysAgoStructuredRegex();

    static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["after"] = "after",
        ["despues"] = "after",
        ["después"] = "after",
        ["before"] = "before",
        ["antes"] = "before",
        ["date"] = "modified",
        ["fecha"] = "modified",
        ["modified"] = "modified",
        ["modificado"] = "modified",
        ["modificada"] = "modified",
        ["size"] = "size",
        ["tamano"] = "size",
        ["tamaño"] = "size",
        ["minsize"] = "minsize",
        ["tammin"] = "minsize",
        ["maxsize"] = "maxsize",
        ["tammax"] = "maxsize",
        ["type"] = "type",
        ["tipo"] = "type",
        ["typ"] = "type",
        ["ext"] = "ext",
        ["extension"] = "ext",
        ["extensión"] = "ext",
        ["erweiterung"] = "ext",
        ["in"] = "in",
        ["en"] = "in",
        ["dans"] = "in",
        ["em"] = "in",
        ["code"] = "code",
        ["codigo"] = "code",
        ["código"] = "code",
        ["codice"] = "code",
        ["image"] = "image",
        ["imagen"] = "image",
        ["imagem"] = "image",
        ["bild"] = "image",
        ["text"] = "text",
        ["texto"] = "text",
        ["texte"] = "text",
        ["audio"] = "audio",
        ["sonido"] = "audio",
        ["son"] = "audio",
        ["video"] = "video",
        ["vídeo"] = "video",
        ["document"] = "document",
        ["documento"] = "document",
        ["dokument"] = "document",
        ["pdf"] = "pdf",
        ["word"] = "word",
        ["excel"] = "excel",
        ["powerpoint"] = "powerpoint",
        ["ppt"] = "powerpoint",
        ["markdown"] = "markdown",
        ["recent"] = "recent",
        ["reciente"] = "recent",
        ["recientes"] = "recent",
        ["app"] = "apps",
        ["apps"] = "apps",
        ["aplicacion"] = "apps",
        ["aplicación"] = "apps",
        ["application"] = "apps",
        ["command"] = "system",
        ["comando"] = "system",
        ["commande"] = "system",
        ["befehl"] = "system",
        ["web"] = "web",
        ["internet"] = "web",
        ["file"] = "files",
        ["archivo"] = "files",
        ["fichier"] = "files",
        ["datei"] = "files"
    };

    static readonly Dictionary<string, string[]> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        ["code"] = [".cs", ".rs", ".cpp", ".c", ".h", ".hpp", ".py", ".js", ".jsx", ".ts", ".tsx", ".java", ".kt", ".go", ".swift", ".ps1", ".sh", ".sql", ".ipynb", ".html", ".css", ".xaml", ".vue", ".svelte", ".rb", ".php", ".m", ".ino"],
        ["image"] = [".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff", ".gif", ".webp", ".heic"],
        ["text"] = [".txt", ".md", ".rst", ".log", ".csv"],
        ["audio"] = [".wav", ".mp3", ".m4a", ".flac", ".ogg", ".aac", ".wma", ".opus"],
        ["video"] = [".mp4", ".mkv", ".mov", ".avi", ".webm", ".wmv", ".m4v"],
        ["document"] = [".pdf", ".txt", ".doc", ".docx", ".rtf", ".odt", ".md", ".tex", ".csv", ".xls", ".xlsx", ".ods", ".ppt", ".pptx", ".odp", ".epub", ".docm", ".dotx", ".xlsm", ".pptm", ".ppsx", ".pps", ".markdown", ".eml", ".msg"],
        ["pdf"] = [".pdf"],
        ["word"] = [".doc", ".docx", ".odt", ".rtf", ".docm", ".dotx"],
        ["excel"] = [".xls", ".xlsx", ".ods", ".csv", ".xlsm", ".xltx"],
        ["powerpoint"] = [".ppt", ".pptx", ".odp", ".pptm", ".ppsx", ".pps"],
        ["markdown"] = [".md", ".markdown"]
    };

    static readonly Dictionary<string, string> NaturalTypeNouns = new(StringComparer.Ordinal)
    {
        ["pdf"] = "pdf",
        ["pdfs"] = "pdf",
        ["word"] = "word",
        ["docx"] = "word",
        ["excel"] = "excel",
        ["xlsx"] = "excel",
        ["powerpoint"] = "powerpoint",
        ["ppt"] = "powerpoint",
        ["pptx"] = "powerpoint",
        ["presentacion"] = "powerpoint",
        ["presentaciones"] = "powerpoint",
        ["diapositiva"] = "powerpoint",
        ["diapositivas"] = "powerpoint",
        ["slides"] = "powerpoint",
        ["slide"] = "powerpoint",
        ["deck"] = "powerpoint",
        ["spreadsheet"] = "excel",
        ["spreadsheets"] = "excel",
        ["planilla"] = "excel",
        ["markdown"] = "markdown",
        ["documento"] = "document",
        ["documentos"] = "document",
        ["doc"] = "document",
        ["docs"] = "document",
        ["document"] = "document",
        ["documents"] = "document",
        ["imagen"] = "image",
        ["imagenes"] = "image",
        ["foto"] = "image",
        ["fotos"] = "image",
        ["captura"] = "image",
        ["capturas"] = "image",
        ["screenshot"] = "image",
        ["screenshots"] = "image",
        ["pantallazo"] = "image",
        ["image"] = "image",
        ["images"] = "image",
        ["photo"] = "image",
        ["photos"] = "image",
        ["picture"] = "image",
        ["pictures"] = "image",
        ["img"] = "image",
        ["codigo"] = "code",
        ["code"] = "code",
        ["audio"] = "audio",
        ["audios"] = "audio",
        ["sonido"] = "audio",
        ["sonidos"] = "audio",
        ["musica"] = "audio",
        ["sound"] = "audio",
        ["video"] = "video",
        ["videos"] = "video",
        ["clip"] = "video",
        ["clips"] = "video",
        ["grabacion"] = "video",
        ["grabaciones"] = "video",
        ["recording"] = "video",
        ["recordings"] = "video",
        ["pelicula"] = "video",
        ["texto"] = "text",
        ["textos"] = "text",
        ["text"] = "text"
    };

    static readonly HashSet<string> NaturalScopeNouns = new(StringComparer.Ordinal)
    {
        "archivo",
        "archivos",
        "fichero",
        "ficheros",
        "file",
        "files"
    };

    static readonly HashSet<string> NaturalModificationVerbs = new(StringComparer.Ordinal)
    {
        "modificado",
        "modificada",
        "modificados",
        "modificadas",
        "actualizado",
        "actualizada",
        "actualizados",
        "actualizadas",
        "creado",
        "creada",
        "creados",
        "creadas",
        "modified",
        "updated",
        "edited",
        "changed"
    };

    static readonly HashSet<string> ExactConnectors = new(StringComparer.Ordinal)
    {
        "de",
        "del",
        "en",
        "el",
        "la",
        "los",
        "from",
        "of",
        "in",
        "on",
        "during",
        "within"
    };

    readonly record struct QueryToken(string Raw, string Normalized, bool Quoted);

    readonly record struct DateWindow(long StartTicks, long EndTicks);

    enum DateRelation
    {
        Exact,
        Since,
        After,
        Before
    }

    public bool HasFilters => Filters.Count != 0;

    public bool HasMetadataFilters => Filters.Any(f => IsMetadataFilter(f.Kind));

    public bool HasDateFilters => Filters.Any(f => f.Kind is "modified-from" or "modified-before");

    static bool IsMetadataFilter(string kind) =>
        kind is "modified-from" or "modified-before" or "size-eq" or "size-min" or "size-max" or "size-above" or "size-below";

    public string? Target => Filters.LastOrDefault(f => f.Kind == "target")?.Value;

    public bool RecentOnly => Filters.Any(f => f.Kind == "recent");

    public bool CodeOnly => Filters.Any(f => f.Kind == "type" && f.Value == "code");

    public static bool IsCode(string path) =>
        Types["code"].Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static SearchQuery Parse(string input) =>
        Parse(input, DateTime.UtcNow, TimeZoneInfo.Local);

    /// <summary>With the days of the user. In Mexico the UTC day changes at six in the evening: from then on, «archivos de hoy»
    /// left out everything done during the day.</summary>
    public static SearchQuery Parse(string input, DateTime nowUtc, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var parsed = Parse(input, DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone)));
        long Utc(long ticks)
        {
            if (ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks) return ticks;
            return Math.Clamp(ticks - zone.GetUtcOffset(new DateTime(ticks, DateTimeKind.Unspecified)).Ticks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks);
        }
        if (parsed.HasDateFilters)
        {
            parsed = parsed with
            {
                Filters = parsed.Filters.Select(filter => filter.Kind is "modified-from" or "modified-before" && long.TryParse(filter.Value, NumberStyles.None, CultureInfo.InvariantCulture, out long ticks)
                    ? filter with { Value = Utc(ticks).ToString(CultureInfo.InvariantCulture) } : filter).ToList().AsReadOnly()
            };
        }
        return parsed.SoftHints.ApproximateDate is { } near
            ? parsed with { SoftHints = parsed.SoftHints with { ApproximateDate = near with { CenterUtcTicks = Utc(near.CenterUtcTicks) } } }
            : parsed;
    }

    /// <summary>Parses structured filters and unambiguous Spotlight-style natural queries against a fixed UTC calendar day.</summary>
    public static SearchQuery Parse(string input, DateOnly todayUtc)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Length > MaxQueryLength)
        {
            throw new ArgumentException("Consulta demasiado larga.", nameof(input));
        }

        var filters = new List<SearchFilter>();
        var remaining = new List<QueryToken>();

        // Quoted values may contain spaces. A fully quoted token is always literal.
        foreach (var match in TokenRegex().EnumerateMatches(input.AsSpan()))
        {
            string token = input.Substring(match.Index, match.Length);
            int colon = token.IndexOf(':');
            if (!token.StartsWith('"') && colon > 1 && Aliases.TryGetValue(token[..colon], out var kind))
            {
                string rawValue = token[(colon + 1)..];
                if (kind is "after" or "before" or "modified" or "size" or "minsize" or "maxsize")
                {
                    if (!rawValue.Contains('"') && TryMetadata(kind, rawValue, todayUtc, out var parsed))
                    {
                        filters.AddRange(parsed);
                        continue;
                    }
                    // Quoted or invalid structured metadata values stay literal. They never
                    // silently become a different filter or disappear from encoder text.
                }
                else if (kind is "type" or "ext" or "in")
                {
                    string value = rawValue.Trim('"');
                    if (value.Length > 0)
                    {
                        if (kind == "type")
                        {
                            value = CanonicalType(value);
                        }
                        if (kind != "type" || Types.ContainsKey(value) || ExtensionTypeRegex().IsMatch(value))
                        {
                            filters.Add(new(kind, value));
                            continue;
                        }
                    }
                }
                else
                {
                    string value = rawValue.Trim('"');
                    string filterKind = kind switch
                    {
                        "apps" or "system" or "web" or "files" => "target",
                        "recent" => "recent",
                        _ => "type"
                    };
                    filters.Add(new(filterKind, kind == "recent" ? "opened" : kind));
                    if (value.Length > 0)
                    {
                        bool valueQuoted = rawValue.Contains('"');
                        remaining.Add(new(value, valueQuoted ? "" : NormalizeNaturalToken(value), valueQuoted));
                    }
                    continue;
                }
            }

            if (TryParseStructuredExclusion(token, out var excludedFilter))
            {
                filters.Add(excludedFilter);
                continue;
            }

            bool quoted = token.Contains('"');
            remaining.Add(new(token, quoted ? "" : NormalizeNaturalToken(token), quoted));
        }

        var preferredTypes = new List<string>();
        var asked = MediaQueryIntent.None;
        remaining = TakeRequest(remaining, todayUtc, filters, preferredTypes, ref asked, out string? askedMode);
        List<string>? preferredFolders = null;
        List<string>? excludedTerms = null;
        SoftDateHint? approximateDate = null;
        var mediaIntent = asked;

        var text = new StringBuilder();
        int index = 0;

        // First, let unambiguous Spotlight natural clauses (e.g. "¿Cuáles fueron los últimos archivos que abrí?")
        // match from index 0; otherwise, strip conversational/voice request wrappers when meaningful content remains.
        bool leadingNaturalClause = remaining.Count > 0
            && !remaining[0].Quoted
            && TryConsumeNaturalClause(remaining, 0, todayUtc, out _, out _);

        if (!leadingNaturalClause)
        {
            index = StripConversationalRequestPrefix(remaining, preferredTypes, ref mediaIntent);
        }

        while (index < remaining.Count)
        {
            var token = remaining[index];
            if (!token.Quoted)
            {
                if (TryConsumeNaturalClause(remaining, index, todayUtc, out int consumed, out var naturalFilters))
                {
                    filters.AddRange(naturalFilters);
                    index += consumed;
                    continue;
                }

                if (TryMatchNaturalNegation(remaining, index, out int negConsumed, out var negFilter))
                {
                    filters.Add(negFilter);
                    index += negConsumed;
                    continue;
                }

                if (TryMatchNegatedContentTerm(remaining, index, text.Length > 0, out int negTermConsumed, out var negTerm))
                {
                    excludedTerms ??= new List<string>();
                    if (!excludedTerms.Contains(negTerm, StringComparer.Ordinal))
                    {
                        excludedTerms.Add(negTerm);
                    }
                    index += negTermConsumed;
                    continue;
                }

                if (TryMatchSoftFolderHint(remaining, index, out int folderConsumed, out var folderAliases))
                {
                    preferredFolders ??= new List<string>();
                    for (int f = 0; f < folderAliases.Length; f++)
                    {
                        if (!preferredFolders.Contains(folderAliases[f], StringComparer.Ordinal))
                        {
                            preferredFolders.Add(folderAliases[f]);
                        }
                    }
                    index += folderConsumed;
                    continue;
                }

                if (TryMatchTentativeTypeHint(remaining, index, out int tentConsumed, out var tentType))
                {
                    AddPreferredType(preferredTypes, tentType, ref mediaIntent);
                    index += tentConsumed;
                    // If a natural date immediately follows a tentative type ("creo que era un pdf de la semana pasada"),
                    // absorb it as a soft date hint so it doesn't pollute the encoder text.
                    if (index < remaining.Count && !remaining[index].Quoted
                        && TryMatchConnectorAndDate(remaining, index, todayUtc, allowBareNaturalDate: false, out int tentDateConsumed, out var tentDateFilters)
                        && TryConvertDateFiltersToSoftHint(tentDateFilters, out var tentSoftDate))
                    {
                        approximateDate ??= tentSoftDate;
                        index += tentDateConsumed;
                    }
                    // Also skip trailing topic connector ("sobre", "acerca de", "about") right after tentative clause.
                    if (index < remaining.Count && !remaining[index].Quoted && remaining[index].Normalized is "sobre" or "about" && index + 1 < remaining.Count)
                    {
                        index++;
                    }
                    continue;
                }

                if (TryMatchSoftVagueDate(remaining, index, todayUtc, out int softDateConsumed, out var softHint))
                {
                    approximateDate ??= softHint;
                    index += softDateConsumed;
                    continue;
                }

                if ((text.Length > 0 || filters.Count > 0) && TryMatchInlineVagueFiller(remaining, index, out int fillerConsumed))
                {
                    index += fillerConsumed;
                    continue;
                }
            }

            if (text.Length > 0)
            {
                text.Append(' ');
            }
            text.Append(token.Raw);
            index++;
        }

        string cleanedText = text.ToString().Trim();
        string? ambientStripped = null;
        if (approximateDate is null && !filters.Any(f => f.Kind.StartsWith("modified-", StringComparison.Ordinal)))
        {
            approximateDate = TryDetectAmbientSoftDate(remaining, todayUtc, out ambientStripped);
        }

        mediaIntent = InferMediaIntentFromFilters(filters, mediaIntent);
        var softHints = approximateDate is null
            && preferredTypes.Count == 0
            && mediaIntent == MediaQueryIntent.None
            && preferredFolders is null
            && excludedTerms is null
            ? QuerySoftHints.Empty
            : new QuerySoftHints(
                approximateDate,
                preferredTypes.AsReadOnly(),
                mediaIntent,
                ambientStripped,
                preferredFolders?.AsReadOnly(),
                excludedTerms?.AsReadOnly());

        return new(cleanedText, filters.AsReadOnly()) { SoftHints = softHints, AskedMode = askedMode };
    }

    // Calendar dates describe UTC days, independent of machine locale/time zone.
    // after/before exclude the given day or range; modified/date alone select that day or range.
    // modified:>=YYYY-MM-DD includes its start, <= includes the whole given day.
    static bool TryMetadata(string kind, string value, DateOnly todayUtc, out IReadOnlyList<SearchFilter> parsed)
    {
        parsed = [];
        if (value.Length is < 1 or > 96)
        {
            return false;
        }

        string operation = "=";
        foreach (string candidate in new[] { ">=", "<=", ">", "<", "=" })
        {
            if (value.StartsWith(candidate, StringComparison.Ordinal))
            {
                operation = candidate;
                value = value[candidate.Length..];
                break;
            }
        }

        if (kind is "after" or "before" or "modified")
        {
            if (kind != "modified" && operation != "=")
            {
                return false;
            }
            if (!TryParseDateWindow(value, todayUtc, out var window))
            {
                return false;
            }

            parsed = BuildDateFilters(kind, operation, window);
            return true;
        }

        if (kind != "size" && operation != "=")
        {
            return false;
        }

        var match = SizeRegex().Match(value);
        if (!match.Success || !decimal.TryParse(match.Groups["amount"].Value.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal amount))
        {
            return false;
        }

        long multiplier = match.Groups["unit"].Value.ToUpperInvariant() switch
        {
            "KB" => 1000L,
            "MB" => 1000000L,
            "GB" => 1000000000L,
            "TB" => 1000000000000L,
            "KIB" => 1024L,
            "MIB" => 1048576L,
            "GIB" => 1073741824L,
            "TIB" => 1099511627776L,
            _ => 1L
        };

        decimal bytes;
        try
        {
            bytes = amount * multiplier;
        }
        catch (OverflowException)
        {
            return false;
        }

        if (bytes > long.MaxValue || bytes != decimal.Truncate(bytes))
        {
            return false;
        }

        string filterKind = kind switch
        {
            "minsize" => "size-min",
            "maxsize" => "size-max",
            _ => operation switch
            {
                ">=" => "size-min",
                "<=" => "size-max",
                ">" => "size-above",
                "<" => "size-below",
                _ => "size-eq"
            }
        };
        parsed = [new(filterKind, ((long)bytes).ToString(CultureInfo.InvariantCulture))];
        return true;
    }

    static bool TryParseDateWindow(string value, DateOnly todayUtc, out DateWindow window)
    {
        window = default;
        if (DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            window = SingleDayWindow(date);
            return true;
        }

        string key = Ranking.Normalize(value).Replace('_', '-');
        if (key.Length == 0)
        {
            return false;
        }

        if (key is "hoy" or "today")
        {
            window = SingleDayWindow(todayUtc);
            return true;
        }
        if (key is "ayer" or "yesterday")
        {
            return TrySingleDayOffset(todayUtc, -1, out window);
        }
        if (key is "anteayer" or "day-before-yesterday")
        {
            return TrySingleDayOffset(todayUtc, -2, out window);
        }

        var agoMatch = DaysAgoStructuredRegex().Match(key);
        if (agoMatch.Success)
        {
            string digits = agoMatch.Groups[1].Success ? agoMatch.Groups[1].Value : agoMatch.Groups[2].Value;
            return TryParsePositiveDays(digits, out int days) && TrySingleDayOffset(todayUtc, -days, out window);
        }

        var lastDaysMatch = LastDaysStructuredRegex().Match(key);
        if (lastDaysMatch.Success)
        {
            string digits = lastDaysMatch.Groups[1].Success ? lastDaysMatch.Groups[1].Value : lastDaysMatch.Groups[2].Value;
            return TryParsePositiveDays(digits, out int days) && TryLastDaysWindow(todayUtc, days, out window);
        }

        return TryNamedRangeWindow(key, todayUtc, out window);
    }

    static bool TryNamedRangeWindow(string key, DateOnly todayUtc, out DateWindow window)
    {
        window = default;
        DateOnly weekStart = StartOfIsoWeek(todayUtc);
        if (key is "esta-semana" or "this-week")
        {
            return TryRangeFromStart(weekStart, 7, out window);
        }
        if (key is "semana-pasada" or "la-semana-pasada" or "ultima-semana" or "la-ultima-semana" or "last-week" or "the-last-week" or "past-week" or "the-past-week")
        {
            return TryAddDays(weekStart, -7, out var lastWeekStart) && TryRangeFromDates(lastWeekStart, weekStart, out window);
        }

        var monthStart = new DateOnly(todayUtc.Year, todayUtc.Month, 1);
        if (key is "este-mes" or "this-month")
        {
            return TryAddMonths(monthStart, 1, out var nextMonth) && TryRangeFromDates(monthStart, nextMonth, out window);
        }
        if (key is "mes-pasado" or "el-mes-pasado" or "ultimo-mes" or "el-ultimo-mes" or "last-month" or "the-last-month" or "past-month" or "the-past-month")
        {
            return TryAddMonths(monthStart, -1, out var lastMonthStart) && TryRangeFromDates(lastMonthStart, monthStart, out window);
        }

        var yearStart = new DateOnly(todayUtc.Year, 1, 1);
        if (key is "este-ano" or "this-year")
        {
            return TryAddYears(yearStart, 1, out var nextYear) && TryRangeFromDates(yearStart, nextYear, out window);
        }
        if (key is "ano-pasado" or "el-ano-pasado" or "ultimo-ano" or "el-ultimo-ano" or "last-year" or "the-last-year" or "past-year" or "the-past-year")
        {
            return TryAddYears(yearStart, -1, out var lastYearStart) && TryRangeFromDates(lastYearStart, yearStart, out window);
        }

        return false;
    }

    static string NormalizeNaturalToken(string token) =>
        Ranking.Normalize(token.Trim('?', '¿', '!', '¡', ',', '.', ';', ':'));

    static bool TryConsumeNaturalClause(
        IReadOnlyList<QueryToken> tokens,
        int index,
        DateOnly todayUtc,
        out int consumed,
        out IReadOnlyList<SearchFilter> filters)
    {
        if (TryConsumeNaturalClauseCore(tokens, index, todayUtc, out consumed, out filters))
        {
            return true;
        }

        // Only consume conversational lead-ins (e.g. "¿cuáles fueron los ...", "los ...", "muéstrame los ...")
        // when immediately followed by an unambiguous natural filter/recency clause.
        if (index == 0 && TryMatchConversationalLeadIn(tokens, index, out int leadIn)
            && index + leadIn < tokens.Count
            && !tokens[index + leadIn].Quoted
            && TryConsumeNaturalClauseCore(tokens, index + leadIn, todayUtc, out int innerConsumed, out filters))
        {
            consumed = leadIn + innerConsumed;
            return true;
        }

        consumed = 0;
        filters = [];
        return false;
    }

    static bool TryMatchConversationalLeadIn(IReadOnlyList<QueryToken> tokens, int index, out int consumed)
    {
        consumed = 0;
        int cursor = index;
        if (cursor < tokens.Count && !tokens[cursor].Quoted)
        {
            if (HasWords(tokens, cursor, "cuales", "fueron")
                || HasWords(tokens, cursor, "cuales", "son")
                || HasWords(tokens, cursor, "dime", "cuales")
                || HasWords(tokens, cursor, "show", "me")
                || HasWords(tokens, cursor, "what", "are")
                || HasWords(tokens, cursor, "what", "were")
                || HasWords(tokens, cursor, "find", "my")
                || HasWords(tokens, cursor, "open", "my"))
            {
                cursor += 2;
            }
            else if (tokens[cursor].Normalized is "muestrame" or "ensename" or "busca" or "buscar" or "dime" or "abre" or "abrir" or "ver" or "find" or "show" or "open")
            {
                cursor += 1;
            }
        }

        if (cursor < tokens.Count
            && !tokens[cursor].Quoted
            && tokens[cursor].Normalized is "los" or "las" or "el" or "la" or "mis" or "mi" or "the" or "my")
        {
            cursor += 1;
        }

        consumed = cursor - index;
        return consumed > 0;
    }

    static bool TryMatchRecentClause(
        IReadOnlyList<QueryToken> tokens,
        int index,
        DateOnly todayUtc,
        out int consumed,
        out IReadOnlyList<SearchFilter> filters)
    {
        consumed = 0;
        filters = [];
        if (index >= tokens.Count || tokens[index].Quoted)
        {
            return false;
        }

        int cursor = index;
        string w0 = tokens[cursor].Normalized;
        bool hasRecentPrefix = false;
        if (w0 is "ultimo" or "ultimos" or "ultima" or "ultimas" or "reciente" or "recientes" or "recent" or "recently" or "latest" or "last")
        {
            hasRecentPrefix = true;
            cursor++;
            if (cursor < tokens.Count && !tokens[cursor].Quoted && tokens[cursor].Normalized is "abierto" or "abiertos" or "abierta" or "abiertas" or "opened")
            {
                cursor++;
            }
        }

        if (!hasRecentPrefix || cursor >= tokens.Count || tokens[cursor].Quoted)
        {
            return false;
        }

        if (!TryMatchTypeOrScope(tokens, cursor, out int typeConsumed, out var primaryFilter, out _))
        {
            return false;
        }

        cursor += typeConsumed;
        if (TryMatchOpenedQualifier(tokens, cursor, out int openedConsumed))
        {
            cursor += openedConsumed;
        }

        var combined = new List<SearchFilter> { primaryFilter, new("recent", "opened") };
        if (TryMatchConnectorAndDate(tokens, cursor, todayUtc, allowBareNaturalDate: true, out int dateConsumed, out var dateFilters))
        {
            combined.AddRange(dateFilters);
            cursor += dateConsumed;
        }

        consumed = cursor - index;
        filters = combined;
        return true;
    }

    static bool TryMatchOpenedQualifier(IReadOnlyList<QueryToken> tokens, int index, out int consumed)
    {
        consumed = 0;
        if (index >= tokens.Count || tokens[index].Quoted)
        {
            return false;
        }

        string w0 = tokens[index].Normalized;
        if (w0 is "reciente" or "recientes" or "abierto" or "abiertos" or "abierta" or "abiertas" or "recent" or "opened")
        {
            consumed = 1;
            if (index + 1 < tokens.Count && !tokens[index + 1].Quoted && tokens[index + 1].Normalized is "recientemente" or "recently")
            {
                consumed = 2;
            }
            return true;
        }

        if (HasWords(tokens, index, "que", "abri")
            || HasWords(tokens, index, "que", "abrimos")
            || HasWords(tokens, index, "i", "opened"))
        {
            consumed = 2;
            return true;
        }

        if (HasWords(tokens, index, "que", "he", "abierto")
            || HasWords(tokens, index, "that", "i", "opened"))
        {
            consumed = 3;
            return true;
        }

        return false;
    }

    static bool TryConsumeNaturalClauseCore(
        IReadOnlyList<QueryToken> tokens,
        int index,
        DateOnly todayUtc,
        out int consumed,
        out IReadOnlyList<SearchFilter> filters)
    {
        consumed = 0;
        filters = [];

        if (TryMatchRecentClause(tokens, index, todayUtc, out int recentConsumed, out var recentFilters))
        {
            consumed = recentConsumed;
            filters = recentFilters;
            return true;
        }

        if (TryMatchTypeOrScope(tokens, index, out int typeConsumed, out var primaryFilter, out bool isScopeAndType))
        {
            int afterType = index + typeConsumed;
            if (TryMatchOpenedQualifier(tokens, afterType, out int openedConsumed))
            {
                var combined = new List<SearchFilter> { primaryFilter, new("recent", "opened") };
                int afterOpened = afterType + openedConsumed;
                if (TryMatchConnectorAndDate(tokens, afterOpened, todayUtc, allowBareNaturalDate: true, out int openedDateConsumed, out var openedDateFilters))
                {
                    combined.AddRange(openedDateFilters);
                    consumed = typeConsumed + openedConsumed + openedDateConsumed;
                }
                else
                {
                    consumed = typeConsumed + openedConsumed;
                }
                filters = combined;
                return true;
            }
            if (TryMatchConnectorAndDate(tokens, afterType, todayUtc, allowBareNaturalDate: true, out int dateConsumed, out var dateFilters))
            {
                var combined = new List<SearchFilter>(1 + dateFilters.Count) { primaryFilter };
                combined.AddRange(dateFilters);
                consumed = typeConsumed + dateConsumed;
                filters = combined;
                return true;
            }
            if (isScopeAndType)
            {
                consumed = typeConsumed;
                filters = [primaryFilter];
                return true;
            }
        }

        // Allow explicit modification verbs without a type/scope noun (e.g. "presupuesto modificado ayer"),
        // while keeping ambiguous "<title> de ayer" phrases literal.
        if (NaturalModificationVerbs.Contains(tokens[index].Normalized)
            && TryMatchConnectorAndDate(tokens, index, todayUtc, allowBareNaturalDate: false, out int modDateConsumed, out var modDateFilters))
        {
            consumed = modDateConsumed;
            filters = modDateFilters;
            return true;
        }

        return false;
    }

    static bool TryMatchTypeOrScope(
        IReadOnlyList<QueryToken> tokens,
        int index,
        out int consumed,
        out SearchFilter filter,
        out bool isScopeAndType)
    {
        consumed = 0;
        filter = default!;
        isScopeAndType = false;
        var first = tokens[index];
        if (first.Quoted)
        {
            return false;
        }

        // "<scope> <type>" (e.g. "archivos pdf", "files pdf") or "<scope> de <type>" (e.g. "archivos de codigo")
        if (NaturalScopeNouns.Contains(first.Normalized))
        {
            if (index + 1 < tokens.Count && !tokens[index + 1].Quoted && NaturalTypeNouns.TryGetValue(tokens[index + 1].Normalized, out var directType))
            {
                consumed = 2;
                filter = new("type", directType);
                isScopeAndType = true;
                return true;
            }
            if (index + 2 < tokens.Count
                && !tokens[index + 1].Quoted
                && tokens[index + 1].Normalized is "de" or "of"
                && !tokens[index + 2].Quoted
                && NaturalTypeNouns.TryGetValue(tokens[index + 2].Normalized, out var prepType))
            {
                consumed = 3;
                filter = new("type", prepType);
                isScopeAndType = true;
                return true;
            }

            consumed = 1;
            filter = new("target", "files");
            return true;
        }

        if (NaturalTypeNouns.TryGetValue(first.Normalized, out var typeName))
        {
            // "<document-noun> [de|of] <specific-subtype>" (e.g. "documentos de Word", "Word documents")
            if (typeName == "document")
            {
                if (index + 1 < tokens.Count
                    && !tokens[index + 1].Quoted
                    && NaturalTypeNouns.TryGetValue(tokens[index + 1].Normalized, out var directSub)
                    && directSub != "document")
                {
                    consumed = 2;
                    isScopeAndType = true;
                    filter = new("type", directSub);
                    return true;
                }
                if (index + 2 < tokens.Count
                    && !tokens[index + 1].Quoted
                    && tokens[index + 1].Normalized is "de" or "of"
                    && !tokens[index + 2].Quoted
                    && NaturalTypeNouns.TryGetValue(tokens[index + 2].Normalized, out var prepSub)
                    && prepSub != "document")
                {
                    consumed = 3;
                    isScopeAndType = true;
                    filter = new("type", prepSub);
                    return true;
                }
            }
            // "<specific-subtype> <document-noun>" (e.g. "word documents", "excel spreadsheets")
            if (typeName != "document"
                && index + 1 < tokens.Count
                && !tokens[index + 1].Quoted
                && NaturalTypeNouns.TryGetValue(tokens[index + 1].Normalized, out var trailingDoc)
                && trailingDoc == "document")
            {
                consumed = 2;
                isScopeAndType = true;
                filter = new("type", typeName);
                return true;
            }
            if (index + 1 < tokens.Count && !tokens[index + 1].Quoted && NaturalScopeNouns.Contains(tokens[index + 1].Normalized))
            {
                consumed = 2;
                isScopeAndType = true;
            }
            else
            {
                consumed = 1;
            }
            filter = new("type", typeName);
            return true;
        }

        // "hoja(s) de calculo" -> type:excel
        if (first.Normalized is "hoja" or "hojas"
            && index + 2 < tokens.Count
            && !tokens[index + 1].Quoted && tokens[index + 1].Normalized == "de"
            && !tokens[index + 2].Quoted && tokens[index + 2].Normalized == "calculo")
        {
            consumed = 3;
            isScopeAndType = true;
            filter = new("type", "excel");
            return true;
        }

        if (first.Normalized == "source"
            && index + 1 < tokens.Count
            && !tokens[index + 1].Quoted
            && tokens[index + 1].Normalized == "code")
        {
            bool hasScope = index + 2 < tokens.Count && !tokens[index + 2].Quoted && NaturalScopeNouns.Contains(tokens[index + 2].Normalized);
            consumed = hasScope ? 3 : 2;
            isScopeAndType = hasScope;
            filter = new("type", "code");
            return true;
        }

        return false;
    }

    static bool TryMatchConnectorAndDate(
        IReadOnlyList<QueryToken> tokens,
        int index,
        DateOnly todayUtc,
        bool allowBareNaturalDate,
        out int consumed,
        out IReadOnlyList<SearchFilter> filters)
    {
        consumed = 0;
        filters = [];
        if (index >= tokens.Count || tokens[index].Quoted)
        {
            return false;
        }

        int cursor = index;
        bool hasConnector = false;
        var relation = DateRelation.Exact;

        if (NaturalModificationVerbs.Contains(tokens[cursor].Normalized))
        {
            hasConnector = true;
            cursor++;
        }

        if (cursor < tokens.Count && !tokens[cursor].Quoted)
        {
            string word = tokens[cursor].Normalized;
            if (word is "desde" or "since")
            {
                relation = DateRelation.Since;
                hasConnector = true;
                cursor++;
            }
            else if (word is "despues" or "after")
            {
                relation = DateRelation.After;
                hasConnector = true;
                cursor++;
                if (word == "despues" && cursor < tokens.Count && !tokens[cursor].Quoted && tokens[cursor].Normalized == "de")
                {
                    cursor++;
                }
            }
            else if (word is "antes" or "before")
            {
                // Keep "antes de ayer" intact when it is the date phrase itself after a connector (e.g. "pdf de antes de ayer").
                bool dayBeforeYesterday = word == "antes"
                    && cursor + 2 < tokens.Count
                    && !tokens[cursor + 1].Quoted
                    && tokens[cursor + 1].Normalized == "de"
                    && !tokens[cursor + 2].Quoted
                    && tokens[cursor + 2].Normalized == "ayer"
                    && hasConnector;

                if (!dayBeforeYesterday)
                {
                    relation = DateRelation.Before;
                    hasConnector = true;
                    cursor++;
                    if (word == "antes" && cursor < tokens.Count && !tokens[cursor].Quoted && tokens[cursor].Normalized == "de")
                    {
                        cursor++;
                    }
                }
            }
            else if (ExactConnectors.Contains(word))
            {
                // Preserve "la semana pasada" / "los ultimos 7 dias" / "el mes pasado" when bare natural dates are allowed.
                bool startsArticulatedDate = word is "el" or "la" or "los";
                if (!startsArticulatedDate)
                {
                    hasConnector = true;
                    cursor++;
                }
            }
        }

        if (!hasConnector && !allowBareNaturalDate)
        {
            return false;
        }

        if (!TryMatchNaturalDatePhrase(tokens, cursor, todayUtc, allowIsoDate: hasConnector, out int dateTokens, out var window)
            && !TryMatchCalendarMonthOrYearDate(tokens, cursor, todayUtc, hasTemporalConnector: hasConnector, out dateTokens, out window))
        {
            return false;
        }

        filters = BuildNaturalDateFilters(relation, window);
        consumed = (cursor - index) + dateTokens;
        return true;
    }

    static bool TryMatchNaturalDatePhrase(
        IReadOnlyList<QueryToken> tokens,
        int index,
        DateOnly todayUtc,
        bool allowIsoDate,
        out int consumed,
        out DateWindow window)
    {
        consumed = 0;
        window = default;
        if (index >= tokens.Count || tokens[index].Quoted)
        {
            return false;
        }

        string w0 = tokens[index].Normalized;
        if (allowIsoDate && DateOnly.TryParseExact(tokens[index].Raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var isoDate))
        {
            consumed = 1;
            window = SingleDayWindow(isoDate);
            return true;
        }

        if (w0 is "hoy" or "today")
        {
            consumed = 1;
            window = SingleDayWindow(todayUtc);
            return true;
        }
        if (w0 is "ayer" or "yesterday")
        {
            consumed = 1;
            return TrySingleDayOffset(todayUtc, -1, out window);
        }
        if (w0 == "anteayer")
        {
            consumed = 1;
            return TrySingleDayOffset(todayUtc, -2, out window);
        }

        if (HasWords(tokens, index, "antes", "de", "ayer") || HasWords(tokens, index, "day", "before", "yesterday"))
        {
            consumed = 3;
            return TrySingleDayOffset(todayUtc, -2, out window);
        }

        if (HasWords(tokens, index, "esta", "semana") || HasWords(tokens, index, "this", "week"))
        {
            consumed = 2;
            return TryNamedRangeWindow("this-week", todayUtc, out window);
        }
        if (HasWords(tokens, index, "este", "mes") || HasWords(tokens, index, "this", "month"))
        {
            consumed = 2;
            return TryNamedRangeWindow("this-month", todayUtc, out window);
        }
        if (HasWords(tokens, index, "este", "ano") || HasWords(tokens, index, "this", "year"))
        {
            consumed = 2;
            return TryNamedRangeWindow("this-year", todayUtc, out window);
        }

        int articleOffset = w0 is "la" or "el" or "the" ? 1 : 0;
        if (articleOffset == 1 && index + 1 < tokens.Count && tokens[index + 1].Quoted)
        {
            return false;
        }

        if (HasWords(tokens, index + articleOffset, "semana", "pasada")
            || HasWords(tokens, index + articleOffset, "ultima", "semana")
            || HasWords(tokens, index + articleOffset, "last", "week")
            || HasWords(tokens, index + articleOffset, "past", "week"))
        {
            consumed = articleOffset + 2;
            return TryNamedRangeWindow("last-week", todayUtc, out window);
        }

        if (HasWords(tokens, index + articleOffset, "mes", "pasado")
            || HasWords(tokens, index + articleOffset, "ultimo", "mes")
            || HasWords(tokens, index + articleOffset, "last", "month")
            || HasWords(tokens, index + articleOffset, "past", "month"))
        {
            consumed = articleOffset + 2;
            return TryNamedRangeWindow("last-month", todayUtc, out window);
        }

        if (HasWords(tokens, index + articleOffset, "ano", "pasado")
            || HasWords(tokens, index + articleOffset, "ultimo", "ano")
            || HasWords(tokens, index + articleOffset, "last", "year")
            || HasWords(tokens, index + articleOffset, "past", "year"))
        {
            consumed = articleOffset + 2;
            return TryNamedRangeWindow("last-year", todayUtc, out window);
        }

        // "(los) ultimos N dias" / "(the) last N days" / "(the) past N days"
        int listArticle = w0 is "los" or "the" ? 1 : 0;
        if (index + listArticle + 2 < tokens.Count
            && !tokens[index + listArticle].Quoted
            && !tokens[index + listArticle + 1].Quoted
            && !tokens[index + listArticle + 2].Quoted)
        {
            string marker = tokens[index + listArticle].Normalized;
            string countText = tokens[index + listArticle + 1].Normalized;
            string unit = tokens[index + listArticle + 2].Normalized;
            if (marker is "ultimos" or "ultimo" or "last" or "past"
                && unit is "dias" or "dia" or "days" or "day"
                && TryParsePositiveDays(countText, out int days)
                && TryLastDaysWindow(todayUtc, days, out window))
            {
                consumed = listArticle + 3;
                return true;
            }
        }

        // "hace N dias" / "N days ago"
        if (index + 2 < tokens.Count && !tokens[index + 1].Quoted && !tokens[index + 2].Quoted)
        {
            string w1 = tokens[index + 1].Normalized;
            string w2 = tokens[index + 2].Normalized;
            if (w0 == "hace" && w2 is "dias" or "dia" && TryParsePositiveDays(w1, out int esDays))
            {
                consumed = 3;
                return TrySingleDayOffset(todayUtc, -esDays, out window);
            }
            if (w1 is "days" or "day" && w2 == "ago" && TryParsePositiveDays(w0, out int enDays))
            {
                consumed = 3;
                return TrySingleDayOffset(todayUtc, -enDays, out window);
            }
        }

        return false;
    }

    static bool HasWords(IReadOnlyList<QueryToken> tokens, int start, string first, string second) =>
        start + 1 < tokens.Count
        && !tokens[start].Quoted
        && !tokens[start + 1].Quoted
        && tokens[start].Normalized == first
        && tokens[start + 1].Normalized == second;

    static bool HasWords(IReadOnlyList<QueryToken> tokens, int start, string first, string second, string third) =>
        start + 2 < tokens.Count
        && !tokens[start].Quoted
        && !tokens[start + 1].Quoted
        && !tokens[start + 2].Quoted
        && tokens[start].Normalized == first
        && tokens[start + 1].Normalized == second
        && tokens[start + 2].Normalized == third;

    static bool TryParsePositiveDays(string text, out int days) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out days) && days is >= 1 and <= MaxRelativeDays;

    static DateOnly StartOfIsoWeek(DateOnly date)
    {
        int offset = ((int)date.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7;
        return date.AddDays(-offset);
    }

    static DateWindow SingleDayWindow(DateOnly date)
    {
        long start = date.ToDateTime(TimeOnly.MinValue).Ticks;
        return new(start, start + TimeSpan.TicksPerDay);
    }

    static bool TrySingleDayOffset(DateOnly anchor, int offsetDays, out DateWindow window)
    {
        if (!TryAddDays(anchor, offsetDays, out var target))
        {
            window = default;
            return false;
        }
        window = SingleDayWindow(target);
        return true;
    }

    static bool TryLastDaysWindow(DateOnly todayUtc, int days, out DateWindow window)
    {
        if (!TryAddDays(todayUtc, -(days - 1), out var startDate))
        {
            window = default;
            return false;
        }
        long startTicks = startDate.ToDateTime(TimeOnly.MinValue).Ticks;
        long endTicks = todayUtc.ToDateTime(TimeOnly.MinValue).Ticks + TimeSpan.TicksPerDay;
        window = new(startTicks, endTicks);
        return true;
    }

    static bool TryRangeFromStart(DateOnly startDate, int spanDays, out DateWindow window)
    {
        if (!TryAddDays(startDate, spanDays - 1, out var lastDay))
        {
            window = default;
            return false;
        }
        long startTicks = startDate.ToDateTime(TimeOnly.MinValue).Ticks;
        long endTicks = lastDay.ToDateTime(TimeOnly.MinValue).Ticks + TimeSpan.TicksPerDay;
        window = new(startTicks, endTicks);
        return true;
    }

    static bool TryRangeFromDates(DateOnly startInclusive, DateOnly endExclusive, out DateWindow window)
    {
        long startTicks = startInclusive.ToDateTime(TimeOnly.MinValue).Ticks;
        long endTicks = endExclusive.ToDateTime(TimeOnly.MinValue).Ticks;
        window = new(startTicks, endTicks);
        return true;
    }

    static bool TryAddDays(DateOnly date, int deltaDays, out DateOnly result)
    {
        int dayNumber = date.DayNumber + deltaDays;
        if (dayNumber < DateOnly.MinValue.DayNumber || dayNumber > DateOnly.MaxValue.DayNumber)
        {
            result = default;
            return false;
        }
        result = DateOnly.FromDayNumber(dayNumber);
        return true;
    }

    static bool TryAddMonths(DateOnly date, int deltaMonths, out DateOnly result)
    {
        try
        {
            result = date.AddMonths(deltaMonths);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            result = default;
            return false;
        }
    }

    static bool TryAddYears(DateOnly date, int deltaYears, out DateOnly result)
    {
        try
        {
            result = date.AddYears(deltaYears);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            result = default;
            return false;
        }
    }

    static IReadOnlyList<SearchFilter> BuildDateFilters(string kind, string operation, DateWindow window)
    {
        static string Number(long ticks) => ticks.ToString(CultureInfo.InvariantCulture);

        return kind switch
        {
            "after" => [new("modified-from", Number(window.EndTicks))],
            "before" => [new("modified-before", Number(window.StartTicks))],
            _ => operation switch
            {
                ">=" => [new("modified-from", Number(window.StartTicks))],
                ">" => [new("modified-from", Number(window.EndTicks))],
                "<=" => [new("modified-before", Number(window.EndTicks))],
                "<" => [new("modified-before", Number(window.StartTicks))],
                _ => [new("modified-from", Number(window.StartTicks)), new("modified-before", Number(window.EndTicks))]
            }
        };
    }

    static IReadOnlyList<SearchFilter> BuildNaturalDateFilters(DateRelation relation, DateWindow window)
    {
        static string Number(long ticks) => ticks.ToString(CultureInfo.InvariantCulture);

        return relation switch
        {
            DateRelation.Since => [new("modified-from", Number(window.StartTicks))],
            DateRelation.After => [new("modified-from", Number(window.EndTicks))],
            DateRelation.Before => [new("modified-before", Number(window.StartTicks))],
            _ => [new("modified-from", Number(window.StartTicks)), new("modified-before", Number(window.EndTicks))]
        };
    }

    static string CanonicalType(string value)
    {
        value = value.ToLowerInvariant();
        return Aliases.TryGetValue(value, out var canonical) && Types.ContainsKey(canonical) ? canonical : value;
    }

    public bool Matches(string path)
    {
        foreach (var filter in Filters)
        {
            if (filter.Kind is "target" or "recent" || IsMetadataFilter(filter.Kind))
            {
                continue;
            }
            // Whether it is a folder is known by whoever looks for them.
            if (filter.Kind is FoldersOnly or Newest)
            {
                continue;
            }
            if (filter.Kind == Within)
            {
                if (!IsWithin(path, filter.Value))
                {
                    return false;
                }
                continue;
            }
            if (filter.Kind == "exclude-type")
            {
                if (MatchesCanonicalType(path, filter.Value))
                {
                    return false;
                }
                continue;
            }
            if (filter.Kind == "exclude-ext")
            {
                string targetExt = "." + filter.Value.TrimStart('.');
                bool matched = targetExt.Length > 1 && targetExt.IndexOf('.', 1) > 0
                    ? Path.GetFileName(path).EndsWith(targetExt, StringComparison.OrdinalIgnoreCase)
                    : Path.GetExtension(path).Equals(targetExt, StringComparison.OrdinalIgnoreCase);
                if (matched)
                {
                    return false;
                }
                continue;
            }
            if (filter.Kind == "in")
            {
                // Absolute roots use path boundaries; relative fragments use directory segments.
                if (Path.IsPathFullyQualified(filter.Value))
                {
                    if (!ContentAccessPolicy.IsWithin(path, filter.Value))
                    {
                        return false;
                    }
                }
                else if (!(Path.GetDirectoryName(path) ?? "")
                    .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    .Contains(filter.Value, StringComparer.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            else
            {
                var extension = Path.GetExtension(path);
                if (filter.Kind == "type" && Types.TryGetValue(filter.Value, out var extensions))
                {
                    if (!extensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }
                else
                {
                    string targetExt = "." + filter.Value.TrimStart('.');
                    bool matched = targetExt.Length > 1 && targetExt.IndexOf('.', 1) > 0
                        ? Path.GetFileName(path).EndsWith(targetExt, StringComparison.OrdinalIgnoreCase)
                        : extension.Equals(targetExt, StringComparison.OrdinalIgnoreCase);
                    if (!matched)
                    {
                        return false;
                    }
                }
            }
        }
        return true;
    }

    /// <summary>Evaluate captured catalogue metadata, never open an original to
    /// decide a filter. Date stamps are DateTime UTC ticks, sizes are exact bytes.</summary>
    public bool MatchesMetadata(long stampUtcTicks, long bytes)
    {
        foreach (var filter in Filters)
        {
            if (!IsMetadataFilter(filter.Kind))
            {
                continue;
            }
            if (!long.TryParse(filter.Value, NumberStyles.None, CultureInfo.InvariantCulture, out long bound))
            {
                return false;
            }

            bool date = filter.Kind.StartsWith("modified-", StringComparison.Ordinal);
            if (date && (stampUtcTicks < DateTime.MinValue.Ticks || stampUtcTicks > DateTime.MaxValue.Ticks) || !date && bytes < 0)
            {
                return false;
            }

            bool valid = filter.Kind switch
            {
                "modified-from" => stampUtcTicks >= bound,
                "modified-before" => stampUtcTicks < bound,
                "size-eq" => bytes == bound,
                "size-min" => bytes >= bound,
                "size-max" => bytes <= bound,
                "size-above" => bytes > bound,
                "size-below" => bytes < bound,
                _ => true
            };
            if (!valid)
            {
                return false;
            }
        }
        return true;
    }

    /// <param name="bytes">Below zero for a folder, which has no size.</param>
    public bool Matches(string path, long stampUtcTicks, long bytes) =>
        (bytes < 0 || !OnlyFolders) && Matches(path) && MatchesMetadata(stampUtcTicks, bytes);

    public bool Matches(IndexedDocument document) =>
        Matches(document.Path, document.Stamp, document.Bytes);
}

public sealed record SearchFilter(string Kind, string Value);
