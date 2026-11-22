using System.Text.RegularExpressions;

namespace Scout.Core;

/// <summary>Ranks and excerpts retain their source; Score is RRF, never cosine or BM25.</summary>
public sealed record HybridSearchHit(Hit Hit,double Score,int? LexicalRank,int? NameRank,int? SemanticRank,string LexicalPreview,string SemanticPreview,string PreviewSource="none")
{
    public bool HasSemanticEvidence=>SemanticRank.HasValue;
}

/// <summary>Document-only fusion. Applications, commands and eligibility belong to the caller.</summary>
public static partial class HybridSearch
{
    public const int MaximumResults=100;
    public const int RankConstant=60;
    static readonly HashSet<string> StopWords=new(StringComparer.Ordinal)
    {
        "a","al","de","del","el","la","las","los","un","una","unos","unas","en","por","para","con","sin","y","o","que","es","son","se","me","mi","mis","su","sus","lo","como","donde","cual","cuando","sobre",
        "the","a","an","and","or","of","to","in","on","for","with","is","are","what","how","where","when","my"
    };

    [GeneratedRegex(@"^[a-zA-Z]:", RegexOptions.CultureInvariant)]
    private static partial Regex DrivePrefixRegex();

    [GeneratedRegex(@"^[\w-]+\.[a-zA-Z]{2,}(?:\s|$)", RegexOptions.CultureInvariant)]
    private static partial Regex DomainRegex();

    [GeneratedRegex(@"[\p{L}\p{N}_]+", RegexOptions.CultureInvariant)]
    private static partial Regex WordRegex();

    /// <summary>Conservative inference gate, not an intent classifier or a lexical query rewrite.</summary>
    public static bool ShouldUseSemantic(string query) =>
        ShouldUseSemantic(query, parsedQuery: null, isCalculatorExpression: null, hasSystemIntent: null, hasScoutIntent: null);

    /// <summary>Inference gate that reuses already-parsed query, calculator, and intent signals when supplied.</summary>
    public static bool ShouldUseSemantic(
        string query,
        SearchQuery? parsedQuery,
        bool? isCalculatorExpression = null,
        bool? hasSystemIntent = null,
        bool? hasScoutIntent = null)
    {
        ArgumentNullException.ThrowIfNull(query);
        var text = query.Trim();
        if (text.Length == 0
            || text.StartsWith('.')
            || Queries.IsWeb(text)
            || text.Contains('/')
            || text.Contains('\\')
            || DrivePrefixRegex().IsMatch(text)
            || DomainRegex().IsMatch(text))
        {
            return false;
        }

        // Filter-only or non-document target queries (e.g. "tipo:pdf", "pdf de la semana pasada",
        // "web: ...") are already answered without semantic retrieval.
        var parsed = parsedQuery ?? SearchQuery.Parse(text);
        if (parsed.Target is "apps" or "system" or "web")
        {
            return false;
        }

        var effective = parsed.Text.Trim();
        if (effective.Length == 0
            || (isCalculatorExpression ?? QuickCalculator.Evaluate(effective).IsExpression)
            || (hasSystemIntent ?? (WindowsSystemCommands.SuggestedIntent(effective) is not null))
            || (hasScoutIntent ?? (ScoutActions.Intent(effective) is not null)))
        {
            return false;
        }

        string normalized = Ranking.Normalize(effective);
        string? singleTerm = null;
        foreach (var match in WordRegex().EnumerateMatches(normalized.AsSpan()))
        {
            if (match.Length < 2)
            {
                continue;
            }
            string term = normalized.Substring(match.Index, match.Length);
            if (StopWords.Contains(term))
            {
                continue;
            }
            if (singleTerm is null)
            {
                singleTerm = term;
            }
            else if (!string.Equals(singleTerm, term, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return singleTerm is not null && singleTerm.Length >= 4;
    }

    public static List<Hit> Merge(string query,IReadOnlyList<Hit> names,IReadOnlyList<Hit> lexical,IReadOnlyList<Hit> semantic,int limit=MaximumResults)
    {
        ArgumentNullException.ThrowIfNull(semantic);
        return Fuse(query,lexical,names,semantic.Select(h=>new SemanticHit(h,0)).ToArray(),limit).Select(h=>h.Hit).ToList();
    }

    /// <summary>Input lists must already be ranked and filtered to the same eligible documents.</summary>
    public static IReadOnlyList<HybridSearchHit> Fuse(string query,IReadOnlyList<Hit> lexical,IReadOnlyList<Hit> names,IReadOnlyList<SemanticHit>? semantic=null,int limit=MaximumResults,bool? naturalLanguage=null)
    {
        ArgumentNullException.ThrowIfNull(query);ArgumentNullException.ThrowIfNull(lexical);ArgumentNullException.ThrowIfNull(names);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);if(limit==0)return [];
        var terms=Terms(query).ToArray();bool natural=naturalLanguage??(Queries.IsQuestion(query)||terms.Length>=2);
        double nameWeight=natural?0.5:1.0;
        var candidates=new Dictionary<string,Candidate>(StringComparer.OrdinalIgnoreCase);
        Candidate Get(Hit hit)
        {
            if(!candidates.TryGetValue(hit.Path,out var candidate))candidates.Add(hit.Path,candidate=new(hit));
            return candidate;
        }
        void Add(IReadOnlyList<Hit> list,bool name)
        {
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);int rank=0;
            foreach(var hit in list)
            {
                if(string.IsNullOrWhiteSpace(hit.Path)||!seen.Add(hit.Path))continue;
                var candidate=Get(hit);rank++;
                if(name){candidate.NameRank=rank;candidate.Score+=nameWeight/(RankConstant+rank);}
                else
                {
                    candidate.LexicalRank=rank;candidate.Score+=1.0/(RankConstant+rank);candidate.LexicalPreview=hit.Preview;
                    candidate.Hit=hit;
                }
            }
        }
        // Read lexical metadata first, so a case-only alias from another list
        // cannot discard its title or matching excerpt.
        Add(lexical,false);Add(names,true);
        if(semantic is not null)
        {
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);int rank=0;
            foreach(var item in semantic)
            {
                var hit=item.Hit;if(string.IsNullOrWhiteSpace(hit.Path)||!seen.Add(hit.Path))continue;
                var candidate=Get(hit);rank++;candidate.SemanticRank=rank;
                if (hit.Media is not null)
                {
                    // Preserve any existing code location while propagating media evidence.
                    candidate.Hit = candidate.Hit with
                    {
                        Media = hit.Media,
                        Code = candidate.Hit.Code ?? hit.Code
                    };
                }
                else if (candidate.Hit.Code is null && hit.Code is not null)
                {
                    candidate.Hit = candidate.Hit with
                    {
                        Code = hit.Code
                    };
                }
                candidate.Score+=1.0/(RankConstant+rank);candidate.SemanticPreview=hit.Preview;
                // item.Score is deliberately unused: it belongs to another scale.
            }
        }
        // Literal filename/stem equality is direct evidence even when punctuation
        // splits the name into several tokens (music-library-respaldo), or the
        // filename contains spaces. Natural-language inference must not erase it.
        bool Exact(Candidate c)=>c.NameRank.HasValue&&DocumentNameRanking.Exact(c.Hit.Title,query);
        var evidenceTerms=terms.Where(t=>!StopWords.Contains(t)).Distinct(StringComparer.Ordinal).ToArray();
        (string Text, string Source) Preview(Candidate c)
        {
            bool lexical = !string.IsNullOrWhiteSpace(c.LexicalPreview);
            bool semantic = !string.IsNullOrWhiteSpace(c.SemanticPreview);
            // Choose presentation evidence independently of document rank. A lexical
            // match for one term must not hide a semantic passage containing both.
            // No format/path penalty: a user's own source code remains eligible.
            if (semantic && (!lexical || CountMatches(c.GetSemanticWords(), evidenceTerms) > CountMatches(c.GetLexicalWords(), evidenceTerms)))
            {
                return (c.SemanticPreview, "semantic");
            }
            if (lexical)
            {
                return (c.LexicalPreview, "lexical");
            }
            return (c.Hit.Preview, string.IsNullOrWhiteSpace(c.Hit.Preview) ? "none" : "metadata");
        }
        // Presentation diversity is separate from evidence: never merge/delete
        // different paths or claim equal names imply identical contents. Repeated
        // names compete at Score/(1+alreadyDisplayed)^2. Exact-name and verified
        // phrase proof contributes a bounded bonus; exact-name intent keeps precedence.
        var remaining=candidates.Values.ToList();var displayed=new Dictionary<string,int>(StringComparer.Ordinal);
        // Preserve independent retrieval heads across explicitly labelled versions.
        // Agreement can otherwise put one version first and penalize the best
        // semantic sibling as if it were another location of the same file.
        // Revision numbers are labels, never a recency boost. Same-name copies
        // cannot escape the existing diversity penalty through this exception.
        var sourceHeads=new HashSet<Candidate>();
        foreach(var family in remaining.GroupBy(c=>c.Family))
        {
            var versions=family.Where(c=>c.Version is not null).ToList();
            if(versions.Select(c=>c.Version).Distinct(StringComparer.Ordinal).Take(2).Count()<2)continue;
            Candidate? Head(Func<Candidate,int?> rank)=>versions.Where(c=>rank(c).HasValue)
                .OrderBy(c=>rank(c)).ThenBy(c=>c.Hit.Path,StringComparer.OrdinalIgnoreCase).ThenBy(c=>c.Hit.Path,StringComparer.Ordinal).FirstOrDefault();
            var lexicalHead=Head(c=>c.LexicalRank);var semanticHead=Head(c=>c.SemanticRank);
            if(lexicalHead is not null&&semanticHead is not null&&lexicalHead.Version!=semanticHead.Version)
            {sourceHeads.Add(lexicalHead);sourceHeads.Add(semanticHead);}
        }
        var displayedNames=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Broad FTS recall may match only one query term. Verified lexical
        // coverage of every meaningful term is stronger evidence for a phrase
        // query than incidental agreement of weak name/semantic candidates.
        foreach (var candidate in remaining)
        {
            candidate.EvidenceTier = Exact(candidate)
                ? 3
                : natural && candidate.Hit.PhraseMatch
                    ? 2
                    : natural && evidenceTerms.Length >= 2 && ContainsAllTerms(candidate.GetEvidenceWords(), evidenceTerms)
                        ? 1
                        : 0;
        }
        var ordered=new List<Candidate>();
        bool hasMedia=false;
        while(remaining.Count>0&&ordered.Count<limit)
        {
            double DiverseScore(Candidate c)
            {
                double evidenceBonus=c.EvidenceTier switch{2=>.0255,1=>.025,_=>0};
                if(sourceHeads.Count>0&&sourceHeads.Contains(c)&&!displayedNames.Contains(c.Hit.Title))return c.Score+evidenceBonus;
                displayed.TryGetValue(c.Family,out int count);return (c.Score+evidenceBonus)/((count+1.0)*(count+1.0));
            }
            var next=remaining[0];double bestScore=DiverseScore(next);
            for(int index=1;index<remaining.Count;index++)
            {
                var candidate=remaining[index];if(next.EvidenceTier==3&&candidate.EvidenceTier!=3)continue;
                double score=DiverseScore(candidate);
                int compare=(candidate.EvidenceTier==3?1:0).CompareTo(next.EvidenceTier==3?1:0);
                if(compare==0)compare=score.CompareTo(bestScore);
                if(compare==0)compare=-StringComparer.OrdinalIgnoreCase.Compare(candidate.Hit.Path,next.Hit.Path);
                if(compare==0)compare=-StringComparer.Ordinal.Compare(candidate.Hit.Path,next.Hit.Path);
                if(compare>0){next=candidate;bestScore=score;}
            }
            if(ordered.Count==limit-1&&limit>=2&&!hasMedia&&next.EvidenceTier!=3)
            {
                Candidate? mediaHead=null;double mediaScore=double.NegativeInfinity;
                for(int index=0;index<remaining.Count;index++)
                {
                    var candidate=remaining[index];
                    if(candidate.Hit.Media is null)continue;
                    double score=DiverseScore(candidate);
                    if(mediaHead is null||score>mediaScore||(score==mediaScore&&StringComparer.OrdinalIgnoreCase.Compare(candidate.Hit.Path,mediaHead.Hit.Path)<0))
                    {mediaHead=candidate;mediaScore=score;}
                }
                if(mediaHead is not null)next=mediaHead;
            }
            remaining.Remove(next);ordered.Add(next);if(next.Hit.Media is not null)hasMedia=true;displayed.TryGetValue(next.Family,out int prior);displayed[next.Family]=prior+1;displayedNames.Add(next.Hit.Title);
        }
        return ordered
            .Select(c=>{var preview=Preview(c);return new HybridSearchHit(c.Hit with{Preview=preview.Text},
                c.Score,c.LexicalRank,c.NameRank,c.SemanticRank,c.LexicalPreview,c.SemanticPreview,preview.Source);}).ToList();
    }

    static List<string> Terms(string text)
    {
        var normalized = Ranking.Normalize(text);
        var terms = new List<string>();
        foreach (var match in WordRegex().EnumerateMatches(normalized.AsSpan()))
        {
            terms.Add(normalized.Substring(match.Index, match.Length));
        }
        return terms;
    }

    static HashSet<string> ExtractWordSet(string text)
    {
        var normalized = Ranking.Normalize(text);
        var words = new HashSet<string>(StringComparer.Ordinal);
        foreach (var match in WordRegex().EnumerateMatches(normalized.AsSpan()))
        {
            words.Add(normalized.Substring(match.Index, match.Length));
        }
        return words;
    }

    static int CountMatches(HashSet<string> words, string[] terms)
    {
        int count = 0;
        foreach (var term in terms)
        {
            if (words.Contains(term))
            {
                count++;
            }
        }
        return count;
    }

    static bool ContainsAllTerms(HashSet<string> words, string[] terms)
    {
        foreach (var term in terms)
        {
            if (words.Contains(term))
            {
                continue;
            }
            if (term.Length >= 3)
            {
                bool prefixMatch = false;
                foreach (var word in words)
                {
                    if (word.StartsWith(term, StringComparison.Ordinal))
                    {
                        prefixMatch = true;
                        break;
                    }
                }
                if (prefixMatch)
                {
                    continue;
                }
            }
            return false;
        }
        return true;
    }

    sealed class Candidate(Hit hit)
    {
        public readonly string Family = DocumentNameRanking.Family(hit.Title);
        public readonly string? Version = DocumentNameRanking.Version(hit.Title);
        public Hit Hit = hit;
        public double Score;
        public int EvidenceTier;
        public int? LexicalRank, NameRank, SemanticRank;
        public string LexicalPreview = "", SemanticPreview = "";
        HashSet<string>? lexicalWords;
        HashSet<string>? semanticWords;
        HashSet<string>? evidenceWords;

        public HashSet<string> GetLexicalWords() => lexicalWords ??= ExtractWordSet(LexicalPreview);
        public HashSet<string> GetSemanticWords() => semanticWords ??= ExtractWordSet(SemanticPreview);
        public HashSet<string> GetEvidenceWords()
        {
            if (evidenceWords is not null)
            {
                return evidenceWords;
            }
            var combined = new HashSet<string>(StringComparer.Ordinal);
            AddWordsWithUnderscoreSplit(combined, Hit.Title);
            if (!string.IsNullOrWhiteSpace(LexicalPreview))
            {
                AddWordsWithUnderscoreSplit(combined, LexicalPreview);
            }
            if (!string.IsNullOrWhiteSpace(SemanticPreview))
            {
                AddWordsWithUnderscoreSplit(combined, SemanticPreview);
            }
            return evidenceWords = combined;

            static void AddWordsWithUnderscoreSplit(HashSet<string> target, string text)
            {
                foreach (var word in ExtractWordSet(text))
                {
                    target.Add(word);
                    if (word.Contains('_', StringComparison.Ordinal))
                    {
                        foreach (var part in word.Split('_', StringSplitOptions.RemoveEmptyEntries))
                        {
                            target.Add(part);
                        }
                    }
                }
            }
        }
    }
}
