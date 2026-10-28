using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Scout.Core;

/// <summary>Locale-independent search contract. Aliases are syntax, never encoder input.
/// Unknown prefixes and quoted tokens remain literal; multiple filters intersect.</summary>
public sealed record SearchQuery(string Text, IReadOnlyList<SearchFilter> Filters)
{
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
        ["document"] = [".pdf", ".txt", ".doc", ".docx", ".rtf", ".odt", ".md", ".tex", ".csv", ".xlsx", ".pptx"],
        ["pdf"] = [".pdf"]
    };
    public bool HasFilters => Filters.Count != 0;
    public bool HasMetadataFilters => Filters.Any(f=>IsMetadataFilter(f.Kind));
    static bool IsMetadataFilter(string kind)=>kind is "modified-from" or "modified-before" or "size-eq" or "size-min" or "size-max" or "size-above" or "size-below";
    public string? Target => Filters.LastOrDefault(f => f.Kind == "target")?.Value;
    public bool CodeOnly => Filters.Any(f => f.Kind == "type" && f.Value == "code");
    public static bool IsCode(string path) => Types["code"].Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
    public static SearchQuery Parse(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Length > 16_384) throw new ArgumentException("Consulta demasiado larga.", nameof(input));
        var filters = new List<SearchFilter>(); var text = new StringBuilder();
        // Quoted values may contain spaces. A fully quoted token is always literal.
        foreach (Match match in Regex.Matches(input, "(?:[^\\s\"]|\"[^\"]*\")+", RegexOptions.CultureInvariant))
        {
            string token = match.Value; int colon = token.IndexOf(':');
            if (!token.StartsWith('"') && colon > 1 && Aliases.TryGetValue(token[..colon], out var kind))
            {
                string value = token[(colon + 1)..].Trim('"');
                if(kind is "after" or "before" or "modified" or "size" or "minsize" or "maxsize")
                {
                    if(TryMetadata(kind,value,out var parsed)){filters.AddRange(parsed);continue;}
                    // Invalid structured values stay literal. They never silently
                    // become a different filter or disappear from encoder text.
                }
                else if (kind is "type" or "ext" or "in")
                {
                    if (value.Length > 0)
                    {
                        if (kind == "type") value = CanonicalType(value);
                        if (kind != "type" || Types.ContainsKey(value) || Regex.IsMatch(value, @"^\.?[a-zA-Z0-9]{1,12}$"))
                        { filters.Add(new(kind, value)); continue; }
                    }
                }
                else
                {
                    filters.Add(new(kind is "apps" or "system" or "web" or "files" ? "target" : "type", kind));
                    if (value.Length > 0) { if (text.Length > 0) text.Append(' '); text.Append(value); }
                    continue;
                }
            }
            if (text.Length > 0) text.Append(' '); text.Append(token);
        }
        return new(text.ToString().Trim(), filters.AsReadOnly());
    }
    // Calendar dates describe UTC days, independent of machine locale/time zone.
    // after/before exclude the given day; modified/date alone select that day.
    // modified:>=YYYY-MM-DD includes its start, <= includes the whole given day.
    static bool TryMetadata(string kind,string value,out IReadOnlyList<SearchFilter> parsed)
    {
        parsed=[];if(value.Length is <1 or >96)return false;
        string operation="=";
        foreach(string candidate in new[]{">=","<=",">","<","="})
            if(value.StartsWith(candidate,StringComparison.Ordinal)){operation=candidate;value=value[candidate.Length..];break;}
        if(kind is "after" or "before" or "modified")
        {
            if(kind!="modified"&&operation!="=")return false;
            if(!DateOnly.TryParseExact(value,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date))return false;
            long start=date.ToDateTime(TimeOnly.MinValue).Ticks,end=start+TimeSpan.TicksPerDay;
            string Number(long ticks)=>ticks.ToString(CultureInfo.InvariantCulture);
            parsed=kind switch
            {
                "after"=>[new("modified-from",Number(end))],
                "before"=>[new("modified-before",Number(start))],
                _=>operation switch
                {
                    ">="=>[new("modified-from",Number(start))],
                    ">"=>[new("modified-from",Number(end))],
                    "<="=>[new("modified-before",Number(end))],
                    "<"=>[new("modified-before",Number(start))],
                    _=>[new("modified-from",Number(start)),new("modified-before",Number(end))]
                }
            };
            return true;
        }
        if(kind!="size"&&operation!="=")return false;
        var match=Regex.Match(value,@"^(?<amount>\d+(?:[.,]\d+)?)\s*(?<unit>B|KB|MB|GB|TB|KiB|MiB|GiB|TiB)?$",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
        if(!match.Success||!decimal.TryParse(match.Groups["amount"].Value.Replace(',','.'),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out decimal amount))return false;
        long multiplier=match.Groups["unit"].Value.ToUpperInvariant() switch
        {"KB"=>1000L,"MB"=>1000000L,"GB"=>1000000000L,"TB"=>1000000000000L,"KIB"=>1024L,"MIB"=>1048576L,"GIB"=>1073741824L,"TIB"=>1099511627776L,_=>1L};
        decimal bytes;try{bytes=amount*multiplier;}catch(OverflowException){return false;}
        if(bytes>long.MaxValue||bytes!=decimal.Truncate(bytes))return false;
        string filterKind=kind switch
        {"minsize"=>"size-min","maxsize"=>"size-max",_=>operation switch{">="=>"size-min","<="=>"size-max",">"=>"size-above","<"=>"size-below",_=>"size-eq"}};
        parsed=[new(filterKind,((long)bytes).ToString(CultureInfo.InvariantCulture))];return true;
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
            if (filter.Kind == "target" || IsMetadataFilter(filter.Kind)) continue;
            if (filter.Kind == "in")
            {
                // Absolute roots use path boundaries; relative fragments use directory segments.
                if (Path.IsPathFullyQualified(filter.Value))
                { if (!ContentAccessPolicy.IsWithin(path, filter.Value)) return false; }
                else if (!(Path.GetDirectoryName(path) ?? "").Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    .Contains(filter.Value, StringComparer.OrdinalIgnoreCase)) return false;
            }
            else
            {
                var extension = Path.GetExtension(path);
                if (filter.Kind == "type" && Types.TryGetValue(filter.Value, out var extensions))
                { if (!extensions.Contains(extension, StringComparer.OrdinalIgnoreCase)) return false; }
                else if (!extension.Equals("." + filter.Value.TrimStart('.'), StringComparison.OrdinalIgnoreCase)) return false;
            }
        }
        return true;
    }
    /// <summary>Evaluate captured catalogue metadata, never open an original to
    /// decide a filter. Date stamps are DateTime UTC ticks, sizes are exact bytes.</summary>
    public bool MatchesMetadata(long stampUtcTicks,long bytes)
    {
        foreach(var filter in Filters)
        {
            if(!IsMetadataFilter(filter.Kind))continue;
            if(!long.TryParse(filter.Value,NumberStyles.None,CultureInfo.InvariantCulture,out long bound))return false;
            bool date=filter.Kind.StartsWith("modified-",StringComparison.Ordinal);
            if(date&&(stampUtcTicks<DateTime.MinValue.Ticks||stampUtcTicks>DateTime.MaxValue.Ticks)||!date&&bytes<0)return false;
            bool valid=filter.Kind switch
            {
                "modified-from"=>stampUtcTicks>=bound,
                "modified-before"=>stampUtcTicks<bound,
                "size-eq"=>bytes==bound,
                "size-min"=>bytes>=bound,
                "size-max"=>bytes<=bound,
                "size-above"=>bytes>bound,
                "size-below"=>bytes<bound,
                _=>true
            };
            if(!valid)return false;
        }
        return true;
    }
    public bool Matches(string path,long stampUtcTicks,long bytes)=>Matches(path)&&MatchesMetadata(stampUtcTicks,bytes);
    public bool Matches(IndexedDocument document)=>Matches(document.Path,document.Stamp,document.Bytes);
}
public sealed record SearchFilter(string Kind, string Value);
