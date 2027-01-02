using System.Text.RegularExpressions;

namespace Scout.Core;

/// <summary>Ranks and excerpts retain their source; Score combines RRF with a bounded calibrated semantic contribution.</summary>
public sealed record HybridSearchHit(
    Hit Hit,
    double Score,
    int? LexicalRank,
    int? NameRank,
    int? SemanticRank,
    string LexicalPreview,
    string SemanticPreview,
    string PreviewSource = "none",
    double RrfScore = 0,
    double SemanticScore = 0,
    float? RawSemanticScore = null,
    int EvidenceTier = 0)
{
    public bool HasSemanticEvidence => SemanticRank.HasValue;
}

/// <summary>Document-only fusion. Applications, commands and eligibility belong to the caller.</summary>
public static partial class HybridSearch
{
    public const int MaximumResults = 100;
    public const int RankConstant = 60;
    public const double NaturalLanguageNameWeight = 0.5;
    public const double LiteralNameWeight = 1.0;
    public const double SemanticScoreFloor = 0.25;
    public const double SemanticScoreCeiling = 0.90;
    public const double MaxSemanticScoreContribution = 0.005;
    public const double MaxSoftDateContribution = 0.0045;
    public const double MaxSoftTypeContribution = 0.0040;
    public const double MaxSoftFolderContribution = 0.0035;
    public const double ExcludedTermPenalty = 0.030;
    public const double SemanticAbsoluteWeight = 0.70;
    public const double SemanticRelativeWeight = 0.30;
    public const float WeakSemanticNoiseThreshold = 0.24f;
    public const float StrongSemanticEvidenceThreshold = 0.45f;
    public const int MinResultsBeforeSemanticPruning = 5;
    public const double Tier1EvidenceBonus = 0.032;
    public const double Tier2EvidenceBonus = 0.038;
    /// <summary>One standard deviation of meaning, on the scale the other adjustments use.</summary>
    const double MeaningUnit = 0.006;
    /// <summary>What finding every word asked for is worth, in the same deviations. The formula (meaning + words^1.5)
    /// and this weight come from DigUp (MIT, Copyright 2026 Abdur Rahim).</summary>
    const double MeaningWordWeight = 2.0;
    const double BeginningOnly = 0.4, LongBeginning = 0.8;
    const int LongTerm = 5;
    /// <summary>How many documents may appear for their meaning alone, and how much they must stand out.</summary>
    const int NearestByMeaning = 12;
    const double MinimumStandout = 0.5;
    /// <summary>A file called just "cfe" or "hinojosa", when hardly any other result has that word.</summary>
    const double RareNameWeight = 1.5;
    const double OneWordNameWeight = 2.5;
    const int RareTermDocuments = 2;
    const int MinSemanticWordLength = 2;
    const int MinSingleTermSemanticLength = 4;
    const int MinPrefixEvidenceTermLength = 3;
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
            || (hasSystemIntent ?? (WindowsSystemCommands.SuggestedIntent(effective) is not null)))
        {
            return false;
        }

        string normalized = Ranking.Normalize(effective);
        string? singleTerm = null;
        foreach (var match in WordRegex().EnumerateMatches(normalized.AsSpan()))
        {
            if (match.Length < MinSemanticWordLength)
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
                return !(hasScoutIntent ?? (ScoutActions.Intent(effective) is not null));
            }
        }
        // One word on its own ("mascota", "color", "fondo") can open a page of Scout and be in the person's files too.
        return singleTerm is not null && singleTerm.Length >= MinSingleTermSemanticLength;
    }

    public static List<Hit> Merge(string query,IReadOnlyList<Hit> names,IReadOnlyList<Hit> lexical,IReadOnlyList<Hit> semantic,int limit=MaximumResults)
    {
        ArgumentNullException.ThrowIfNull(semantic);
        return Fuse(query,lexical,names,semantic.Select(h=>new SemanticHit(h,0)).ToArray(),limit).Select(h=>h.Hit).ToList();
    }

    /// <summary>Input lists must already be ranked and filtered to the same eligible documents.</summary>
    public static IReadOnlyList<HybridSearchHit> Fuse(string query,IReadOnlyList<Hit> lexical,IReadOnlyList<Hit> names,IReadOnlyList<SemanticHit>? semantic=null,int limit=MaximumResults,bool? naturalLanguage=null,QuerySoftHints? softHints=null,IReadOnlyDictionary<string,double>? contextBoosts=null)
    {
        ArgumentNullException.ThrowIfNull(query);ArgumentNullException.ThrowIfNull(lexical);ArgumentNullException.ThrowIfNull(names);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);if(limit==0)return [];
        ExtractQueryTerms(query, out int termCount, out string[] evidenceTerms);
        bool natural = naturalLanguage ?? (Queries.IsQuestion(query) || termCount >= 2);
        // One plain word can be a name or an idea: its meaning counts too, and a file named after it still leads.
        bool oneWord = !natural && naturalLanguage is null && termCount == 1;
        bool askedFor = FileUse.AskedFor(query);
        double nameWeight = natural ? NaturalLanguageNameWeight : LiteralNameWeight;
        var candidates = new Dictionary<string, Candidate>(
            Math.Max(16, lexical.Count + names.Count + (semantic?.Count ?? 0)),
            StringComparer.OrdinalIgnoreCase);

        Candidate GetOrCreate(Hit hit)
        {
            if (!candidates.TryGetValue(hit.Path, out var candidate))
            {
                candidate = new Candidate(hit);
                candidates.Add(hit.Path, candidate);
            }
            return candidate;
        }

        void Add(IReadOnlyList<Hit> list, bool isName)
        {
            if (list.Count == 0) return;
            var seen = new HashSet<string>(list.Count, StringComparer.OrdinalIgnoreCase);
            int rank = 0;
            foreach (var hit in list)
            {
                if (string.IsNullOrWhiteSpace(hit.Path) || !seen.Add(hit.Path)) continue;
                var candidate = GetOrCreate(hit);
                rank++;
                if (isName)
                {
                    candidate.NameRank = rank;
                    candidate.Score += nameWeight / (RankConstant + rank);
                    if (candidate.Hit.StampUtcTicks <= 0 && hit.StampUtcTicks > 0)
                    {
                        candidate.Hit = candidate.Hit with { StampUtcTicks = hit.StampUtcTicks };
                    }
                }
                else
                {
                    candidate.LexicalRank = rank;
                    candidate.Score += 1.0 / (RankConstant + rank);
                    candidate.LexicalPreview = hit.Preview;
                    candidate.LexicalMedia = hit.Media;
                    long preservedStamp = hit.StampUtcTicks > 0 ? hit.StampUtcTicks : candidate.Hit.StampUtcTicks;
                    candidate.Hit = preservedStamp != hit.StampUtcTicks ? hit with { StampUtcTicks = preservedStamp } : hit;
                }
            }
        }

        // Read lexical metadata first, so a case-only alias from another list
        // cannot discard its title or matching excerpt.
        Add(lexical, isName: false);
        Add(names, isName: true);

        double minAboveFloor = double.PositiveInfinity;
        double maxAboveFloor = double.NegativeInfinity;
        if (semantic is not null && semantic.Count > 0)
        {
            var seen = new HashSet<string>(semantic.Count, StringComparer.OrdinalIgnoreCase);
            int rank = 0;
            foreach (var item in semantic)
            {
                var hit = item.Hit;
                if (string.IsNullOrWhiteSpace(hit.Path) || !seen.Add(hit.Path)) continue;
                var candidate = GetOrCreate(hit);
                rank++;
                candidate.SemanticRank = rank;
                candidate.RawSemanticScore = item.Score;
                candidate.Standout = item.Standout;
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
                if (candidate.Hit.StampUtcTicks <= 0 && hit.StampUtcTicks > 0)
                {
                    candidate.Hit = candidate.Hit with { StampUtcTicks = hit.StampUtcTicks };
                }
                candidate.Score += 1.0 / (RankConstant + rank);
                candidate.SemanticPreview = hit.Preview;
                candidate.SemanticMedia = hit.Media;

                if (float.IsFinite(item.Score) && item.Score > 0f)
                {
                    double clamped = Math.Clamp((double)item.Score, 0.0, 1.0);
                    if (clamped > SemanticScoreFloor)
                    {
                        if (clamped < minAboveFloor) minAboveFloor = clamped;
                        if (clamped > maxAboveFloor) maxAboveFloor = clamped;
                    }
                }
            }
        }

        if (candidates.Count == 0) return [];

        // With a scale for this query's meaning, order by how much each file stands out plus the words it has, and not
        // by adding up positions: position 1 and position 2 are worth almost the same, however far apart they are.
        bool meaningLed = (natural || oneWord) && SettleStandouts(candidates.Values);

        // Precompute in-pool term document frequency (IDF proxy) for natural multi-term queries so
        // rare/distinctive proper nouns ("cfe", "telmex", "hinojosa") keep full name weight regardless
        // of casing, while saturated common words ("motor", "recibo") in 2+ word queries do not inflate.
        Dictionary<string, int>? termDocFreq = null;
        if (natural && evidenceTerms.Length >= 2 && candidates.Count >= 2)
        {
            termDocFreq = new Dictionary<string, int>(evidenceTerms.Length, StringComparer.Ordinal);
            foreach (var c in candidates.Values)
            {
                var words = c.GetEvidenceWords();
                foreach (var term in evidenceTerms)
                {
                    if (MatchesWordOrStem(words, term, allowPrefix: true))
                        termDocFreq[term] = termDocFreq.TryGetValue(term, out int n) ? n + 1 : 1;
                }
            }
        }

        // Calibrate finite positive semantic scores above the noise floor using a smooth
        // blend of floor-to-ceiling margin and within-batch normalized range, bounded to
        // MaxSemanticScoreContribution so multi-signal and EvidenceTier matches stay protected.
        bool hasCalibratedSemantic = maxAboveFloor > SemanticScoreFloor;
        double semanticSpan = hasCalibratedSemantic ? maxAboveFloor - minAboveFloor : 0.0;
        bool hasStrongerEvidence = false;
        int prunableNoiseCount = 0;
        int nonNoiseCount = 0;

        foreach (var candidate in candidates.Values)
        {
            candidate.RrfScore = candidate.Score;
            if (meaningLed)
            {
                double covered = evidenceTerms.Length == 0
                    ? 0.0
                    : MatchedStrength(candidate.GetEvidenceWords(), evidenceTerms) / evidenceTerms.Length;
                candidate.MeaningLed = true;
                candidate.Score = MeaningUnit * (Math.Max(candidate.Standout ?? 0.0, 0.0) + MeaningWordWeight * Math.Pow(covered, 1.5)
                    + (NamedAfterRareTerm(candidate.Hit.Title, evidenceTerms, termDocFreq) ? RareNameWeight : 0.0)
                    + (oneWord && candidate.NameRank.HasValue && CountMatchedTerms(ExtractWordSet(Path.GetFileNameWithoutExtension(candidate.Hit.Title)), evidenceTerms, out _) > 0 ? OneWordNameWeight : 0.0));
            }
            else if (hasCalibratedSemantic && candidate.RawSemanticScore is float raw && float.IsFinite(raw) && raw > 0f)
            {
                double clamped = Math.Clamp((double)raw, 0.0, 1.0);
                if (clamped > SemanticScoreFloor)
                {
                    double absMargin = Math.Clamp((clamped - SemanticScoreFloor) / (SemanticScoreCeiling - SemanticScoreFloor), 0.0, 1.0);
                    double relMargin = semanticSpan > 1e-6 ? Math.Clamp((clamped - minAboveFloor) / semanticSpan, 0.0, 1.0) : absMargin;
                    double calibrated = SemanticAbsoluteWeight * absMargin + SemanticRelativeWeight * relMargin;
                    candidate.SemanticScore = calibrated * MaxSemanticScoreContribution;
                    candidate.Score += candidate.SemanticScore;
                }
            }

            // Soft evidence from vague queries (approximate date, tentative type/media intent):
            // strictly additive and bounded; missing metadata stays neutral (0.0), never penalizing.
            if (softHints is { HasAny: true })
            {
                if (softHints.ApproximateDate is { } dateHint && candidate.Hit.StampUtcTicks > 0)
                {
                    double temporalScore = dateHint.ScoreFor(candidate.Hit.StampUtcTicks);
                    if (temporalScore > 0.0)
                    {
                        candidate.Score += temporalScore * MaxSoftDateContribution;
                    }
                }

                if (softHints.MatchesPreferredType(candidate.Hit.Path))
                {
                    candidate.Score += MaxSoftTypeContribution;
                }

                if (softHints.MatchesPreferredFolder(candidate.Hit.Path))
                {
                    candidate.Score += MaxSoftFolderContribution;
                }

                if (softHints.NegatedTerms.Count > 0)
                {
                    var evidenceWords = candidate.GetEvidenceWords();
                    string normTitleAndPreview = Ranking.Normalize(candidate.Hit.Title + " " + candidate.LexicalPreview + " " + candidate.SemanticPreview);
                    for (int n = 0; n < softHints.NegatedTerms.Count; n++)
                    {
                        string neg = softHints.NegatedTerms[n];
                        // Never penalize a document that explicitly states "sin <term>" / "without <term>"
                        if (normTitleAndPreview.Contains("sin " + neg, StringComparison.Ordinal)
                            || normTitleAndPreview.Contains("without " + neg, StringComparison.Ordinal))
                        {
                            continue;
                        }
                        if (MatchesWordOrStem(evidenceWords, neg, allowPrefix: false))
                        {
                            candidate.Score = Math.Max(0.0, candidate.Score - ExcludedTermPenalty);
                            break;
                        }
                    }
                }
            }

            if (contextBoosts is { Count: > 0 }
                && contextBoosts.TryGetValue(candidate.Hit.Path, out double ctxBoost)
                && double.IsFinite(ctxBoost)
                && ctxBoost > 0.0)
            {
                candidate.Score += Math.Min(ctxBoost, LocalContextGraph.DefaultMaxSoftBoost);
            }

            // E05 weighted multi-term query coverage (BUSQUEDA §2): C = Sum(w_i * m_i) / Sum(w_i).
            // Rewards partial/full concept coverage on multi-term queries while keeping missing
            // evidence neutral (0) and bounded so RRF / exact-match / phrase tiers stay intact.
            if (!meaningLed && evidenceTerms.Length >= 2)
            {
                double cov = ComputeWeightedTermCoverage(candidate.GetEvidenceWords(), evidenceTerms, out int matchedTerms);
                if (matchedTerms >= 2 && cov > 0.0)
                {
                    candidate.Score += MaxWeightedCoverageContribution * cov;
                }
            }

            // Literal filename/stem equality is direct evidence even when punctuation
            // splits the name into several tokens (music-library-respaldo), or the
            // filename contains spaces. Natural-language inference must not erase it.
            // Obscure/internal extensions (e.g. .msg, .dat, .mui, .tmp, .log) and generated
            // artifacts (lockfiles, *.g.cs, obj/, bin/, node_modules/) do not receive exact-stem
            // Tier 3 override unless the user explicitly asked for an extension.
            bool queryMentionsExt = DocumentNameRanking.QueryMentionsExtension(query);
            var codeIntent = DocumentNameRanking.ClassifyCodeIntent(query);
            // A mail saved from Outlook that was found by what it says is what was looked for, not an internal file.
            bool savedMail = candidate.LexicalRank.HasValue && candidate.Hit.Title.EndsWith(".msg", StringComparison.OrdinalIgnoreCase);
            bool obscureUnrequested = !queryMentionsExt && !savedMail && DocumentNameRanking.IsObscureExtension(candidate.Hit.Title);
            bool generatedNoise = !queryMentionsExt && DocumentNameRanking.IsGeneratedNoise(candidate.Hit.Title, candidate.Hit.Path);
            if (obscureUnrequested)
            {
                candidate.Score = Math.Max(0.0, candidate.Score - 0.012);
            }
            if (generatedNoise)
            {
                candidate.Score = Math.Max(0.0, candidate.Score - 0.018);
            }

            // DigUp-inspired conceptual semantic prominence & multimodal parity on natural queries:
            // strong semantic cosine (>= 0.55) lifts conceptual hits over weak single-word lexical hits,
            // and native multimodal evidence (photos, PDF pages, audio/video) competes evenly with text.
            if (natural && !obscureUnrequested && !generatedNoise)
            {
                // Single-term saturation adjustment: on 3+ word queries, or 2-word queries where the
                // only matched term is saturated (>= 3 candidates share it, e.g. "enfriar motor"),
                // attenuate single-word lexical & non-distinctive name votes while preserving rare/proper-noun
                // filenames (100% stem match like "cfe.pdf"/"telmex.pdf" or unique in-pool term).
                if (!meaningLed && evidenceTerms.Length >= 2 && (candidate.LexicalRank.HasValue || candidate.NameRank.HasValue))
                {
                    var evWords = candidate.GetEvidenceWords();
                    int evMatches = CountMatchedTerms(evWords, evidenceTerms, out string? singleMatchedTerm);
                    bool termSaturated = singleMatchedTerm is not null
                        && termDocFreq is not null
                        && termDocFreq.TryGetValue(singleMatchedTerm, out int df)
                        && df >= 3;
                    bool applySingleTermAttenuation = evMatches <= 1
                        && (evidenceTerms.Length >= 3 || termSaturated);

                    if (applySingleTermAttenuation)
                    {
                        if (candidate.LexicalRank is int lexRank && !candidate.Hit.PhraseMatch)
                        {
                            candidate.Score = Math.Max(0.0, candidate.Score - (0.65 / (RankConstant + lexRank)));
                        }
                        if (candidate.NameRank is int nameRank && !DocumentNameRanking.Exact(candidate.Hit.Title, query))
                        {
                            var stemWords = ExtractWordSet(Path.GetFileNameWithoutExtension(candidate.Hit.Title));
                            int titleMatches = CountMatchedTerms(stemWords, evidenceTerms, out string? titleTerm);
                            bool fullStemMatch = stemWords.Count > 0 && titleMatches >= stemWords.Count;
                            bool rareTitleTerm = titleTerm is not null
                                && termDocFreq is not null
                                && candidates.Count >= 3
                                && termDocFreq.TryGetValue(titleTerm, out int tdf)
                                && tdf == 1;
                            if (titleMatches <= 1 && !fullStemMatch && !rareTitleTerm)
                            {
                                double targetWeight = candidate.LexicalRank.HasValue ? 0.12 : 0.25;
                                double reduction = Math.Max(0.0, nameWeight - targetWeight);
                                candidate.Score = Math.Max(0.0, candidate.Score - (reduction / (RankConstant + nameRank)));
                            }
                        }
                    }
                }

                if (candidate.RawSemanticScore is float rawSem && float.IsFinite(rawSem))
                {
                    if (!meaningLed && rawSem >= 0.55f)
                    {
                        double margin = Math.Clamp((rawSem - 0.45) / 0.40, 0.0, 1.0);
                        candidate.Score += 0.0028 * margin;
                    }
                    bool hasSaturatedPool = evidenceTerms.Length >= 3 || candidates.Count >= 4;
                    if (!meaningLed && evidenceTerms.Length >= 2 && hasSaturatedPool && hasCalibratedSemantic && candidate.SemanticRank is int semRank)
                    {
                        // Smoothly attenuate trailing semantic RRF votes as cosine gap grows past 0.08
                        // on 2+ word conceptual queries, avoiding both a hard cliff and rank-adjacency flattening.
                        double cosineGap = maxAboveFloor - rawSem;
                        if (cosineGap > 0.08)
                        {
                            double attenuation = Math.Clamp((cosineGap - 0.08) / 0.22, 0.0, 0.65);
                            candidate.Score = Math.Max(0.0, candidate.Score - (attenuation / (RankConstant + semRank)));
                        }
                    }
                    if (candidate.Hit.Media is not null && rawSem >= StrongSemanticEvidenceThreshold)
                    {
                        double mediaMargin = Math.Clamp((rawSem - 0.40) / 0.45, 0.0, 1.0);
                        candidate.Score += 0.006 * mediaMargin;
                    }
                }
                if (!queryMentionsExt && DocumentNameRanking.IsCodeFile(candidate.Hit.Title))
                {
                    if (codeIntent == CodeQueryIntent.Explicit)
                    {
                        candidate.Score += 0.006;
                    }
                    else if (codeIntent == CodeQueryIntent.None)
                    {
                        // The user's own file that has every word asked for is an answer, whatever its extension.
                        bool answers = evidenceTerms.Length >= 2 && ContainsAllTerms(candidate.GetEvidenceWords(), evidenceTerms);
                        if (!answers)
                            candidate.Score = Math.Max(0.0, candidate.Score - 0.009);
                    }
                }
            }

            // Source code has a bit of every word: for one plain word it answers only when it is named after it.
            if (oneWord && meaningLed && codeIntent == CodeQueryIntent.None && !queryMentionsExt && !candidate.NameRank.HasValue
                && DocumentNameRanking.IsCodeFile(candidate.Hit.Title))
            {
                candidate.Score = Math.Max(0.0, candidate.Score - 0.009);
            }

            candidate.GoesLast = candidate.Hit.Kind == HitKinds.File && FileUse.GoesLast(candidate.Hit.Title, candidate.Hit.Path, candidate.Hit.Project, query, askedFor);
            bool exact = !candidate.GoesLast && !obscureUnrequested && !generatedNoise && candidate.NameRank.HasValue && DocumentNameRanking.ExactAsTyped(candidate.Hit.Title, query);
            candidate.EvidenceTier = exact
                ? 3
                : natural && candidate.Hit.PhraseMatch
                    ? 2
                    : natural && evidenceTerms.Length >= 2 && ContainsAllTerms(candidate.GetEvidenceWords(), evidenceTerms)
                        ? 1
                        : 0;

            bool isPrunableNoise = IsPrunableSemanticNoise(candidate);
            candidate.IsPrunableNoise = isPrunableNoise;
            if (isPrunableNoise)
            {
                prunableNoiseCount++;
            }
            else
            {
                nonNoiseCount++;
                if (candidate.LexicalRank.HasValue
                    || candidate.NameRank.HasValue
                    || candidate.EvidenceTier > 0
                    || candidate.Hit.Media is not null
                    || (candidate.RawSemanticScore is float sem && float.IsFinite(sem) && sem >= StrongSemanticEvidenceThreshold))
                {
                    hasStrongerEvidence = true;
                }
            }
        }

        bool pruneNoise = prunableNoiseCount > 0 && hasStrongerEvidence && nonNoiseCount >= Math.Min(limit, MinResultsBeforeSemanticPruning);
        var remaining = new List<Candidate>(pruneNoise ? nonNoiseCount : candidates.Count);
        List<Candidate>? mediaCandidates = null;
        // Source code is near everything, so it does not use up these places.
        int lastNear = !meaningLed ? 0 : candidates.Values
            .Where(c => c.SemanticRank.HasValue && !c.GoesLast && (askedFor || !DocumentNameRanking.IsCodeFile(c.Hit.Title)))
            .Select(c => c.SemanticRank!.Value).Order().Take(NearestByMeaning).LastOrDefault();
        foreach (var candidate in candidates.Values)
        {
            if (pruneNoise && candidate.IsPrunableNoise) continue;
            if (meaningLed && IsFarFromMeaning(candidate, lastNear)) continue;
            remaining.Add(candidate);
            if (candidate.Hit.Media is not null)
            {
                (mediaCandidates ??= new List<Candidate>()).Add(candidate);
            }
        }

        if (remaining.Count == 0) return [];

        (string Text, string Source) Preview(Candidate c)
        {
            bool hasLexical = !string.IsNullOrWhiteSpace(c.LexicalPreview);
            bool hasSemantic = !string.IsNullOrWhiteSpace(c.SemanticPreview);
            // Choose presentation evidence independently of document rank. A lexical
            // match for one term must not hide a semantic passage containing both.
            // No format/path penalty: a user's own source code remains eligible.
            // A page of a PDF found by its words is the place to show, unless what was understood has its own page.
            bool onlyLexicalHasPage = hasLexical && c.LexicalMedia?.Page is not null && c.SemanticMedia is null;
            if (hasSemantic && !onlyLexicalHasPage && (!hasLexical || CountMatches(c.GetSemanticWords(), evidenceTerms) > CountMatches(c.GetLexicalWords(), evidenceTerms)))
            {
                return (c.SemanticPreview, "semantic");
            }
            if (hasLexical)
            {
                return (c.LexicalPreview, "lexical");
            }
            return (c.Hit.Preview, string.IsNullOrWhiteSpace(c.Hit.Preview) ? "none" : "metadata");
        }

        // Preserve independent retrieval heads across explicitly labelled versions.
        // Agreement can otherwise put one version first and penalize the best
        // semantic sibling as if it were another location of the same file.
        // Revision numbers are labels, never a recency boost. Same-name copies
        // cannot escape the existing diversity penalty through this exception.
        var sourceHeads = BuildSourceHeads(remaining);
        var ordered = new List<Candidate>(Math.Min(limit, remaining.Count));

        if (remaining.Count == 1)
        {
            ordered.Add(remaining[0]);
        }
        else
        {
            var displayed = new Dictionary<string, int>(StringComparer.Ordinal);
            var displayedNames = sourceHeads is null ? null : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var queue = new PriorityQueue<Candidate, CandidatePriority>(remaining.Count, CandidatePriorityComparer.Instance);
            foreach (var candidate in remaining)
            {
                bool headActive = sourceHeads is not null && sourceHeads.Contains(candidate);
                candidate.EnqueuedFamilyCount = 0;
                candidate.EnqueuedHeadActive = headActive;
                queue.Enqueue(candidate, new CandidatePriority(candidate.EvidenceTier == 3, candidate.GoesLast, ComputeDiverseScore(candidate, 0, headActive), candidate.Hit.Path));
            }

            bool hasMedia = false;
            while (ordered.Count < limit && queue.TryDequeue(out var next, out _))
            {
                if (next.Selected) continue;

                displayed.TryGetValue(next.Family, out int famCount);
                bool headActive = sourceHeads is not null && sourceHeads.Contains(next) && !displayedNames!.Contains(next.Hit.Title);
                if (famCount != next.EnqueuedFamilyCount || headActive != next.EnqueuedHeadActive)
                {
                    next.EnqueuedFamilyCount = famCount;
                    next.EnqueuedHeadActive = headActive;
                    queue.Enqueue(next, new CandidatePriority(next.EvidenceTier == 3, next.GoesLast, ComputeDiverseScore(next, famCount, headActive), next.Hit.Path));
                    continue;
                }

                if (ordered.Count == limit - 1 && limit >= 2 && !hasMedia && next.EvidenceTier != 3 && mediaCandidates is not null)
                {
                    Candidate? mediaHead = null;
                    double mediaScore = double.NegativeInfinity;
                    foreach (var candidate in mediaCandidates)
                    {
                        if (candidate.Selected) continue;
                        displayed.TryGetValue(candidate.Family, out int mFamCount);
                        bool mHeadActive = sourceHeads is not null && sourceHeads.Contains(candidate) && !displayedNames!.Contains(candidate.Hit.Title);
                        double score = ComputeDiverseScore(candidate, mFamCount, mHeadActive);
                        if (mediaHead is null || score > mediaScore || (score == mediaScore && StringComparer.OrdinalIgnoreCase.Compare(candidate.Hit.Path, mediaHead.Hit.Path) < 0))
                        {
                            mediaHead = candidate;
                            mediaScore = score;
                        }
                    }
                    if (mediaHead is not null) next = mediaHead;
                }

                next.Selected = true;
                ordered.Add(next);
                if (next.Hit.Media is not null) hasMedia = true;
                displayed.TryGetValue(next.Family, out int prior);
                displayed[next.Family] = prior + 1;
                displayedNames?.Add(next.Hit.Title);
            }
        }

        // The page or the moment belongs to the passage that is shown. The one that was understood is on another page, so it
        // is not lent to the text: without a page of its own, the document is opened looking for the words.
        static MediaEvidence? Place(Candidate c, string source) => source switch
        {
            "lexical" when c.LexicalMedia is not null => c.LexicalMedia,
            "lexical" when c.SemanticMedia?.Page is not null || c.SemanticMedia?.StartSeconds is not null => null,
            _ => c.Hit.Media
        };

        var results = new HybridSearchHit[ordered.Count];
        for (int i = 0; i < ordered.Count; i++)
        {
            var c = ordered[i];
            var preview = Preview(c);
            results[i] = new HybridSearchHit(
                c.Hit with { Preview = preview.Text, Media = Place(c, preview.Source) },
                c.Score,
                c.LexicalRank,
                c.NameRank,
                c.SemanticRank,
                c.LexicalPreview,
                c.SemanticPreview,
                preview.Source,
                c.RrfScore,
                c.SemanticScore,
                c.RawSemanticScore,
                c.EvidenceTier);
        }
        return results;
    }

    static bool NamedAfterRareTerm(string title, string[] terms, Dictionary<string, int>? frequency)
    {
        if (frequency is null) return false;
        var name = ExtractWordSet(Path.GetFileNameWithoutExtension(title));
        return name.Count == 1
            && CountMatchedTerms(name, terms, out string? term) == 1
            && term is not null
            && name.Contains(term)
            && frequency.TryGetValue(term, out int documents)
            && documents <= RareTermDocuments;
    }

    /// <summary>Photos, audio and video come from another store, without a scale of their own: each takes the value of
    /// the text next to it, so the place the media lane gave it holds. False when no hit has a scale.</summary>
    static bool SettleStandouts(IEnumerable<Candidate> candidates)
    {
        var ranked = candidates.Where(c => c.SemanticRank.HasValue).OrderBy(c => c.SemanticRank).ToArray();
        double? next = null;
        for (int i = ranked.Length - 1; i >= 0; i--)
        {
            if (ranked[i].Standout is { } own && double.IsFinite(own)) next = own;
            else ranked[i].Standout = next;
        }
        if (next is null) return false;
        for (int i = 1; i < ranked.Length; i++) ranked[i].Standout ??= ranked[i - 1].Standout;
        return true;
    }

    /// <summary>The search by meaning always returns something: it orders every document, near or not. A document without
    /// one of the words is shown only when it is among the nearest. Pictures, audio and video have no words to match, so
    /// they are left out of this.</summary>
    static bool IsFarFromMeaning(Candidate c, int lastNear)
        => !c.LexicalRank.HasValue
           && !c.NameRank.HasValue
           && c.SemanticRank is int rank
           && (c.SemanticMedia is null || c.SemanticMedia.Page is not null)
           && c.EvidenceTier == 0
           && (rank > lastNear || c.Standout < MinimumStandout);

    static bool IsPrunableSemanticNoise(Candidate c)
        => !c.LexicalRank.HasValue
           && !c.NameRank.HasValue
           && c.SemanticRank.HasValue
           && c.EvidenceTier == 0
           && c.Hit.Media is null
           && c.RawSemanticScore is float raw
           && (!float.IsFinite(raw) || (raw != 0f && raw < WeakSemanticNoiseThreshold));

    static double ComputeDiverseScore(Candidate c, int familyDisplayCount, bool sourceHeadActive)
    {
        double evidenceBonus = c.EvidenceTier switch
        {
            2 => c.MeaningLed ? MeaningUnit : Tier2EvidenceBonus,
            1 => c.MeaningLed ? 0.0 : Tier1EvidenceBonus, // already counted by the words it has
            _ => 0.0
        };
        double total = c.Score + evidenceBonus;
        if (sourceHeadActive) return total;
        double denom = familyDisplayCount + 1.0;
        return total / (denom * denom);
    }

    static HashSet<Candidate>? BuildSourceHeads(List<Candidate> remaining)
    {
        Dictionary<string, FamilyHeadTracker>? families = null;
        foreach (var c in remaining)
        {
            if (c.Version is null) continue;
            families ??= new Dictionary<string, FamilyHeadTracker>(StringComparer.Ordinal);
            if (!families.TryGetValue(c.Family, out var tracker))
            {
                tracker = new FamilyHeadTracker(c.Version);
                families.Add(c.Family, tracker);
            }
            else if (!tracker.HasMultipleVersions && !string.Equals(tracker.FirstVersion, c.Version, StringComparison.Ordinal))
            {
                tracker.HasMultipleVersions = true;
            }

            if (c.LexicalRank.HasValue && IsBetterRankHead(c, c.LexicalRank.Value, tracker.LexicalHead, tracker.LexicalRank))
            {
                tracker.LexicalHead = c;
                tracker.LexicalRank = c.LexicalRank.Value;
            }
            if (c.SemanticRank.HasValue && IsBetterRankHead(c, c.SemanticRank.Value, tracker.SemanticHead, tracker.SemanticRank))
            {
                tracker.SemanticHead = c;
                tracker.SemanticRank = c.SemanticRank.Value;
            }
        }

        if (families is null) return null;

        HashSet<Candidate>? sourceHeads = null;
        foreach (var tracker in families.Values)
        {
            if (!tracker.HasMultipleVersions || tracker.LexicalHead is null || tracker.SemanticHead is null) continue;
            if (!string.Equals(tracker.LexicalHead.Version, tracker.SemanticHead.Version, StringComparison.Ordinal))
            {
                sourceHeads ??= [];
                sourceHeads.Add(tracker.LexicalHead);
                sourceHeads.Add(tracker.SemanticHead);
            }
        }
        return sourceHeads;
    }

    static bool IsBetterRankHead(Candidate candidate, int candidateRank, Candidate? current, int currentRank)
    {
        if (current is null || candidateRank < currentRank) return true;
        if (candidateRank > currentRank) return false;
        int cmp = StringComparer.OrdinalIgnoreCase.Compare(candidate.Hit.Path, current.Hit.Path);
        if (cmp != 0) return cmp < 0;
        return StringComparer.Ordinal.Compare(candidate.Hit.Path, current.Hit.Path) < 0;
    }

    sealed class FamilyHeadTracker(string firstVersion)
    {
        public readonly string FirstVersion = firstVersion;
        public bool HasMultipleVersions;
        public Candidate? LexicalHead;
        public int LexicalRank = int.MaxValue;
        public Candidate? SemanticHead;
        public int SemanticRank = int.MaxValue;
    }

    readonly record struct CandidatePriority(bool IsExactTier3, bool GoesLast, double DiverseScore, string Path);

    sealed class CandidatePriorityComparer : IComparer<CandidatePriority>
    {
        public static readonly CandidatePriorityComparer Instance = new();
        public int Compare(CandidatePriority x, CandidatePriority y)
        {
            int cmp = y.IsExactTier3.CompareTo(x.IsExactTier3);
            if (cmp != 0) return cmp;
            cmp = x.GoesLast.CompareTo(y.GoesLast);
            if (cmp != 0) return cmp;
            cmp = y.DiverseScore.CompareTo(x.DiverseScore);
            if (cmp != 0) return cmp;
            cmp = StringComparer.OrdinalIgnoreCase.Compare(x.Path, y.Path);
            if (cmp != 0) return cmp;
            return StringComparer.Ordinal.Compare(x.Path, y.Path);
        }
    }

    static void ExtractQueryTerms(string text, out int termCount, out string[] evidenceTerms)
    {
        var normalized = Ranking.Normalize(text);
        termCount = 0;
        List<string>? evidenceList = null;
        HashSet<string>? seenEvidence = null;
        foreach (var match in WordRegex().EnumerateMatches(normalized.AsSpan()))
        {
            termCount++;
            string term = normalized.Substring(match.Index, match.Length);
            if (!StopWords.Contains(term))
            {
                seenEvidence ??= new HashSet<string>(StringComparer.Ordinal);
                if (seenEvidence.Add(term))
                {
                    (evidenceList ??= new List<string>(4)).Add(term);
                }
            }
        }
        evidenceTerms = evidenceList is null ? [] : evidenceList.ToArray();
    }

    static HashSet<string> ExtractWordSet(string text)
    {
        var words = new HashSet<string>(StringComparer.Ordinal);
        AddWords(words, text, splitUnderscores: true);
        return words;
    }

    static void AddWords(HashSet<string> target, string text, bool splitUnderscores)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        // Split camelCase / PascalCase / snake_case identifiers on the raw text before lowercasing
        // so code symbols like "computeMotorSpeed" or "pid_controller" match natural query terms.
        foreach (var match in WordRegex().EnumerateMatches(text.AsSpan()))
        {
            string rawWord = text.Substring(match.Index, match.Length);
            string normalized = Ranking.Normalize(rawWord);
            if (normalized.Length == 0) continue;
            target.Add(normalized);

            if (splitUnderscores && rawWord.Contains('_', StringComparison.Ordinal))
            {
                int start = 0;
                for (int i = 0; i <= rawWord.Length; i++)
                {
                    if (i == rawWord.Length || rawWord[i] == '_')
                    {
                        if (i > start)
                        {
                            AddCamelCaseParts(target, rawWord.AsSpan(start, i - start));
                        }
                        start = i + 1;
                    }
                }
            }
            else
            {
                AddCamelCaseParts(target, rawWord.AsSpan());
            }
        }
    }

    static void AddCamelCaseParts(HashSet<string> target, ReadOnlySpan<char> segment)
    {
        if (segment.Length == 0) return;
        string full = Ranking.Normalize(segment.ToString());
        if (full.Length > 0) target.Add(full);

        int start = 0;
        for (int i = 1; i < segment.Length; i++)
        {
            bool prevLower = char.IsLower(segment[i - 1]);
            bool currUpper = char.IsUpper(segment[i]);
            bool acronymEnd = char.IsUpper(segment[i - 1]) && currUpper && i + 1 < segment.Length && char.IsLower(segment[i + 1]);
            bool digitBoundary = char.IsDigit(segment[i - 1]) != char.IsDigit(segment[i]);
            if ((prevLower && currUpper) || acronymEnd || digitBoundary)
            {
                if (i > start)
                {
                    string part = Ranking.Normalize(segment.Slice(start, i - start).ToString());
                    if (part.Length >= 2) target.Add(part);
                }
                start = i;
            }
        }
        if (start > 0 && start < segment.Length)
        {
            string tail = Ranking.Normalize(segment.Slice(start).ToString());
            if (tail.Length >= 2) target.Add(tail);
        }
    }

    static bool MatchesWordOrStem(HashSet<string> words, string term, bool allowPrefix)
    {
        if (words.Contains(term))
        {
            return true;
        }

        string? stem = TrySingularStem(term);
        if (stem is not null && words.Contains(stem))
        {
            return true;
        }

        // Deterministic ES-MX <-> EN-US concept synonyms (e.g. presupuesto <-> budget, factura <-> invoice)
        var synonyms = SearchQuery.BilingualSynonyms(stem ?? term);
        for (int s = 0; s < synonyms.Count; s++)
        {
            if (words.Contains(synonyms[s]))
            {
                return true;
            }
        }

        if (allowPrefix)
        {
            string prefix = stem is not null && stem.Length >= MinPrefixEvidenceTermLength ? stem : term;
            if (prefix.Length >= MinPrefixEvidenceTermLength)
            {
                foreach (var word in words)
                {
                    if (word.StartsWith(prefix, StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    /// <summary>Lightweight deterministic ES/EN singular stemmer for evidence matching (never mutates queries).</summary>
    static string? TrySingularStem(string term)
    {
        if (term.Length < 4) return null;
        if (term.Length >= 5 && term.EndsWith("ces", StringComparison.Ordinal))
        {
            return term[..^3] + "z"; // luces -> luz, veces -> vez
        }
        if (term.Length >= 5 && term.EndsWith("ies", StringComparison.Ordinal))
        {
            return term[..^3] + "y"; // queries -> query, entries -> entry
        }
        if (term.Length >= 5 && term.EndsWith("es", StringComparison.Ordinal)
            && term[^3] is 'r' or 'l' or 'n' or 'd' or 's' or 'x' or 'z' or 'j')
        {
            return term[..^2]; // motores -> motor, papeles -> papel, aviones -> avion
        }
        if (term.EndsWith('s') && !term.EndsWith("ss", StringComparison.Ordinal) && !term.EndsWith("is", StringComparison.Ordinal))
        {
            return term[..^1]; // facturas -> factura, controllers -> controller
        }
        return null;
    }

    static int CountMatches(HashSet<string> words, string[] terms)
    {
        int count = 0;
        foreach (var term in terms)
        {
            if (MatchesWordOrStem(words, term, allowPrefix: false))
            {
                count++;
            }
        }
        return count;
    }

    const double MaxWeightedCoverageContribution = 0.0045;

    static double ComputeWeightedTermCoverage(HashSet<string> words, string[] terms, out int matchedTerms)
    {
        matchedTerms = 0;
        if (terms.Length == 0 || words.Count == 0) return 0.0;
        double matchedWeight = 0.0;
        double totalWeight = 0.0;
        foreach (var term in terms)
        {
            double w = Math.Log(1.0 + term.Length);
            totalWeight += w;
            if (MatchesWordOrStem(words, term, allowPrefix: true))
            {
                matchedTerms++;
                matchedWeight += w;
            }
        }
        return totalWeight > 0.0 ? matchedWeight / totalWeight : 0.0;
    }

    /// <summary>How many of the words asked for are there. A longer word that only begins the same ("molestia" for "mole")
    /// counts for less than the word itself or one of its endings.</summary>
    static double MatchedStrength(HashSet<string> words, string[] terms)
    {
        double total = 0;
        foreach (var term in terms)
        {
            if (!MatchesWordOrStem(words, term, allowPrefix: true)) continue;
            total += MatchesWordOrStem(words, term, allowPrefix: false) || words.Any(word => WordEvidence.IsInflection(word, term)) ? 1.0
                : term.Length >= LongTerm ? LongBeginning : BeginningOnly;
        }
        return total;
    }

    static int CountMatchedTerms(HashSet<string> words, string[] terms, out string? singleMatchedTerm)
    {
        int count = 0;
        singleMatchedTerm = null;
        if (words.Count == 0 || terms.Length == 0) return 0;
        foreach (var term in terms)
        {
            if (MatchesWordOrStem(words, term, allowPrefix: true))
            {
                count++;
                singleMatchedTerm = count == 1 ? term : null;
            }
        }
        return count;
    }

    static bool ContainsAllTerms(HashSet<string> words, string[] terms)
    {
        foreach (var term in terms)
        {
            if (!MatchesWordOrStem(words, term, allowPrefix: true))
            {
                return false;
            }
        }
        return true;
    }

    sealed class Candidate(Hit hit)
    {
        public readonly string Family = DocumentNameRanking.Family(hit.Title);
        public readonly string? Version = DocumentNameRanking.Version(hit.Title);
        public Hit Hit = hit;
        public double Score;
        public double RrfScore;
        public double SemanticScore;
        public float? RawSemanticScore;
        public double? Standout;
        public bool MeaningLed;
        public int EvidenceTier;
        public bool IsPrunableNoise;
        public bool GoesLast;
        public bool Selected;
        public int EnqueuedFamilyCount;
        public bool EnqueuedHeadActive;
        public int? LexicalRank, NameRank, SemanticRank;
        public string LexicalPreview = "", SemanticPreview = "";
        public MediaEvidence? LexicalMedia, SemanticMedia;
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
            AddWords(combined, Hit.Title, splitUnderscores: true);
            if (!string.IsNullOrWhiteSpace(LexicalPreview))
            {
                AddWords(combined, LexicalPreview, splitUnderscores: true);
            }
            if (!string.IsNullOrWhiteSpace(SemanticPreview))
            {
                AddWords(combined, SemanticPreview, splitUnderscores: true);
            }
            return evidenceWords = combined;
        }
    }
}
