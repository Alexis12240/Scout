namespace Scout.Core;

// Name relevance must not depend on FTS document length (which includes body).
public static class DocumentNameRanking
{
    const string VersionPattern=@"(?i)[._ -]+(?:v(?:ersion|ersi[oó]n)?|rev(?:ision|isi[oó]n)?)[._ -]?(?<number>\d+(?:[._ -]\d+)*)(?=$|[._ -])";
    static int LiteralScore(string title,string query)
    {
        var score=Ranking.Score(title,query);
        // Launcher-only auxiliary tools penalties do not apply to document names.
        return score==int.MinValue?score:score+Ranking.AuxiliaryPenalty(Ranking.Normalize(title));
    }
    public static int Score(string title,string query)=>Math.Max(LiteralScore(title,query),LiteralScore(Path.GetFileNameWithoutExtension(title),query));
    public static string Family(string title)
    {
        var stem=Path.GetFileNameWithoutExtension(title);
        // A presentation series, not a content identity. Keep every version/path;
        // only avoid filling a broad query with formats and v1/v2 of one basename.
        stem=System.Text.RegularExpressions.Regex.Replace(stem,VersionPattern,"");
        stem=System.Text.RegularExpressions.Regex.Replace(stem,@"[._ -]+","_").Trim('_');
        return (stem.Length>0?stem:title).ToUpperInvariant();
    }
    // Explicit labels only, never dates/mtime or an inferred ordering of releases.
    public static string? Version(string title)
    {
        var match=System.Text.RegularExpressions.Regex.Match(Path.GetFileNameWithoutExtension(title),VersionPattern);
        if(!match.Success)return null;
        return string.Join(".",System.Text.RegularExpressions.Regex.Matches(match.Groups["number"].Value,@"\d+")
            .Select(m=>{var number=m.Value.TrimStart('0');return number.Length==0?"0":number;}));
    }
    public static bool Exact(string title,string query)=>Ranking.Normalize(title)==Ranking.Normalize(query.Trim())||Ranking.Normalize(Path.GetFileNameWithoutExtension(title))==Ranking.Normalize(query.Trim());
}
