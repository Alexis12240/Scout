namespace Scout.Core;

/// <summary>Independently bounded lexical sources vote by rank before the final
/// document cap. Full-query phrase proof stays separate from broad token recall.</summary>
public static class ContentCandidateFusion
{
    public static string? PhraseQuery(string text)
    {
        var terms=System.Text.RegularExpressions.Regex.Matches(text,@"[\p{L}\p{N}_]+").Take(17).Select(m=>m.Value).ToArray();
        return terms.Length is >=2 and <=16?"\""+string.Join(" ",terms)+"\"":null;
    }
    public static List<Hit> Merge(IReadOnlyList<Hit> body,IReadOnlyList<Hit> pages,int limit=HybridSearch.MaximumResults)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        var candidates=new Dictionary<string,(Hit Hit,double Score)>(StringComparer.OrdinalIgnoreCase);
        foreach(var source in new[]{body,pages})
        {
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);int rank=0;
            foreach(var hit in source)
            {
                if(!seen.Add(hit.Path))continue;rank++;
                candidates.TryGetValue(hit.Path,out var previous);
                var evidence=previous.Hit is null||!previous.Hit.PhraseMatch||hit.PhraseMatch?hit:previous.Hit;
                candidates[hit.Path]=(evidence,previous.Score+1.0/(HybridSearch.RankConstant+rank));
            }
        }
        return candidates.Values.OrderByDescending(c=>c.Hit.PhraseMatch).ThenByDescending(c=>c.Score)
            .ThenBy(c=>c.Hit.Path,StringComparer.OrdinalIgnoreCase).ThenBy(c=>c.Hit.Path,StringComparer.Ordinal)
            .Take(Math.Min(limit,HybridSearch.MaximumResults)).Select(c=>c.Hit).ToList();
    }
}
