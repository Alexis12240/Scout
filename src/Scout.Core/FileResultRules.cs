namespace Scout.Core;

/// <summary>Presentation relevance only. These rules never change what is indexed.</summary>
public static class FileResultRules
{
    public static bool IsLibrary(string path)
    {
        var normalized=path.Replace('\\','/').ToLowerInvariant();
        return new[]{"/site-packages/","/node_modules/","/.venv/","/venv/","/lib/encodings/","/lib/importlib/","/lib/test/"}.Any(normalized.Contains)
            ||System.Text.RegularExpressions.Regex.IsMatch(normalized,@"/lib/python\d+(?:\.\d+)?/");
    }
    public static string NameGroup(Hit hit,string query)
    {
        var title=Ranking.Normalize(hit.Title);
        var terms=System.Text.RegularExpressions.Regex.Matches(Ranking.Normalize(query),@"[\p{L}\p{N}]+").Select(m=>m.Value).ToArray();
        var words=System.Text.RegularExpressions.Regex.Matches(title,@"[\p{L}\p{N}]+").Select(m=>m.Value).ToArray();
        return query.StartsWith('.')||terms.All(t=>words.Any(w=>w.StartsWith(t,StringComparison.Ordinal)))?"Archivos · nombre":"Archivos · ruta";
    }
    public static string ContentGroup(Hit hit)=>IsLibrary(hit.Path)?"Contenido · bibliotecas":"Coincidencias de contenido";
    public static IEnumerable<Hit> OrderContent(IEnumerable<Hit> hits)=>hits.OrderBy(h=>IsLibrary(h.Path));
}
