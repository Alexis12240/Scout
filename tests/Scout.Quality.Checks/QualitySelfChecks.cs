using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Scout.Core;

static class QualitySelfChecks
{
    internal static async Task Run()
    {
        int checks = 0;
        void Check(bool pass, string name)
        {
            if (!pass) throw new Exception(name);
            checks++;
            Console.WriteLine("PASS " + name);
        }

        Hit H(string name, string preview = "", bool phrase = false)
            => new(name, "C:/quality/" + name, "quality", preview, HitKinds.File) { PhraseMatch = phrase };

        // 1. Calibrated semantic lift over weak tail noise while preserving Tier 3 / Tier 2 / Tier 1.
        {
            var strongConceptual = H("budget_forecast.pdf", "annual financial projection");
            var weakRank1 = H("misc_notes.txt", "random draft");
            var tails = Enumerable.Range(1, 6).Select(i => new SemanticHit(H($"tail_{i}.txt", "unrelated"), 0.16f + i * 0.01f)).ToArray();
            var lexFiller = Enumerable.Range(1, 5).Select(i => H($"partial_{i}.txt", "budget")).ToArray();

            var fused = HybridSearch.Fuse(
                "annual budget projection",
                lexFiller,
                [],
                [new(weakRank1, 0.21f), new(strongConceptual, 0.86f), .. tails]);

            Check(
                fused.Any(h => h.Hit.Path == strongConceptual.Path)
                && fused.Single(h => h.Hit.Path == strongConceptual.Path).SemanticScore > 0
                && fused.All(h => !h.Hit.Title.StartsWith("tail_", StringComparison.Ordinal))
                && fused.All(h => h.Hit.Path != weakRank1.Path),
                "Calibrated semantic fusion lifts strong semantic hit (0.86) and prunes weak single-signal tail noise");

            var exactName = H("annual budget projection.docx", "");
            var phraseHit = H("q4_report.pdf", "exact annual budget projection summary", phrase: true);
            var distractor = H("overview.md", "annual");
            var tiered = HybridSearch.Fuse(
                "annual budget projection",
                [distractor, phraseHit],
                [exactName, distractor],
                [new(distractor, 0.96f), new(strongConceptual, 0.88f)]);

            Check(
                tiered[0].Hit.Path == exactName.Path && tiered[0].EvidenceTier == 3
                && tiered[1].Hit.Path == phraseHit.Path && tiered[1].EvidenceTier == 2,
                "Tier 3 exact filename and Tier 2 verified phrase retain strict precedence over 0.96 cosine distractors");
        }

        // 2. End-to-end SQLite IndexStore + SemanticStore + SearchCoordinator quality & latency check.
        var temp = Path.Combine(Path.GetTempPath(), "Scout.Quality.Checks-" + Guid.NewGuid().ToString("N"));
        var docsDir = Path.Combine(temp, "docs");
        Directory.CreateDirectory(docsDir);
        try
        {
            var indexPath = Path.Combine(temp, "index.sqlite");
            var semanticPath = Path.Combine(temp, "semantic.sqlite");
            var index = new IndexStore(indexPath);
            index.ConfigureAccess([docsDir]);

            var docs = new (string Name, string Body, float[] Vec)[]
            {
                ("roadmap_2027.md", "strategic product roadmap milestones and architecture", [0.95f, 0.31f, 0f, 0f]),
                ("notes_old.txt", "general meeting notes about roadmap", [0.22f, 0.97f, 0f, 0f]),
                ("noise_alpha.txt", "grocery list apples oranges", [0.18f, 0.1f, 0.97f, 0f]),
                ("noise_beta.txt", "weather report sunny weekend", [0.15f, 0.1f, 0f, 0.98f]),
                ("architecture_spec.md", "system architecture specification document", [0.85f, 0.52f, 0f, 0f]),
                ("unrelated_1.txt", "compiler optimization notes", [0.4f, 0.9f, 0f, 0f]),
                ("unrelated_2.txt", "database vacuum maintenance", [0.35f, 0.93f, 0f, 0f])
            };

            foreach (var (name, body, _) in docs)
            {
                File.WriteAllText(Path.Combine(docsDir, name), body);
            }
            await index.IndexMetadataAsync([docsDir], null, CancellationToken.None);
            while (await index.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256, CancellationToken.None) > 0) { }

            var indexedDocs = index.Documents().ToDictionary(d => d.Title, StringComparer.OrdinalIgnoreCase);
            var semantic = new SemanticStore(semanticPath);
            const string profile = "quality-v1";
            foreach (var (name, body, vec) in docs)
            {
                semantic.Put(indexedDocs[name], profile, [body], [vec], 4);
            }

            float[] queryVec = [1f, 0f, 0f, 0f];
            var eligibility = index.CreateSemanticEligibility(CancellationToken.None);
            var eligiblePaths = semantic.CurrentPaths(eligibility.Documents, profile);

            using var coordinator = new SearchCoordinator();
            using var session = coordinator.Begin();
            var sources = new SyntheticSources(index, semantic, profile, queryVec, eligiblePaths, eligibility.CanAdmit);

            // Lexical has 0 matches for conceptual query "long-term vision"; SemanticDelay (200ms) must NOT stall empty local results.
            var request = new SearchDocumentRequest("long-term vision", docsDir, SearchQuery.Parse("long-term vision"));
            var watch = Stopwatch.StartNew();
            var result = await coordinator.SearchDocumentsAsync(
                session,
                request,
                sources,
                new SearchDocumentOptions(SemanticEnabled: true, LauncherMatched: false, SemanticDelay: TimeSpan.FromMilliseconds(200)),
                _ => { });
            watch.Stop();

            Check(
                result.Semantic
                && result.Documents.Count >= 2
                && result.Documents[0].Title == "roadmap_2027.md"
                && result.Documents[1].Title == "architecture_spec.md"
                && watch.ElapsedMilliseconds < 180,
                $"SearchCoordinator skips SemanticDelay stall when local lexical/names are empty ({watch.ElapsedMilliseconds} ms)");
            session.Complete(SearchOutcome.Completed);

            // Verify MRR@1 == 1.0 across representative query intents.
            var intentQueries = new[]
            {
                (Query: "architecture_spec.md", Expected: "architecture_spec.md"),
                (Query: "strategic product roadmap", Expected: "roadmap_2027.md"),
                (Query: "database vacuum", Expected: "unrelated_2.txt")
            };
            double reciprocalRankSum = 0;
            foreach (var (q, expectedTitle) in intentQueries)
            {
                var names = index.SearchNames(q, docsDir);
                var lexical = index.SearchContent(q, docsDir);
                var semHits = semantic.Search(queryVec, profile, 4, docsDir, CancellationToken.None, eligiblePaths, 20, eligibility.CanAdmit);
                var fused = HybridSearch.Fuse(q, lexical, names, semHits);
                int rank = -1;
                for (int i = 0; i < fused.Count; i++)
                {
                    if (fused[i].Hit.Title == expectedTitle)
                    {
                        rank = i + 1;
                        break;
                    }
                }
                if (rank > 0) reciprocalRankSum += 1.0 / rank;
            }
            double mrr = reciprocalRankSum / intentQueries.Length;
            Check(Math.Abs(mrr - 1.0) < 1e-9, $"Synthetic multi-intent retrieval achieves MRR={mrr:F2}");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(temp, true);
        }

        // 3. Ranking precedence and fusion throughput sanity check.
        Check(
            Ranking.Score("Visual Studio Code", "vs code") < Ranking.Score("VS Code", "vs code")
            && Ranking.Score("MATLAB", "matlab") > Ranking.Score("MATLAB R2025b", "matlab")
            && Ranking.Score("MATLAB R2025b", "matlab") > Ranking.Score("Activate MATLAB R2025b", "matlab"),
            "Ranking preserves exact > prefix > auxiliary-penalized ordering");

        var perfHits = Enumerable.Range(0, 250).Select(i => H($"doc_{i % 25}_{i}.txt", $"content token_{i}")).ToArray();
        var perfSem = perfHits.Select((h, i) => new SemanticHit(h, Math.Max(0.1f, 0.95f - i * 0.003f))).ToArray();
        var fuseWatch = Stopwatch.StartNew();
        for (int r = 0; r < 50; r++)
        {
            var res = HybridSearch.Fuse("content token", perfHits, perfHits, perfSem, limit: 100);
            if (res.Count != 100) throw new Exception("Unexpected fusion count");
        }
        fuseWatch.Stop();
        Check(fuseWatch.ElapsedMilliseconds < 2000, $"HybridSearch.Fuse 50x250-candidate runs completed in {fuseWatch.ElapsedMilliseconds} ms");

        Console.WriteLine($"{checks}/{checks} quality self-checks passed");
    }

    sealed class SyntheticSources(
        IndexStore index,
        SemanticStore semantic,
        string profile,
        float[] queryVector,
        IReadOnlySet<string> eligiblePaths,
        Func<string, bool> canAdmit) : ISearchDocumentSources
    {
        public Task<IReadOnlyList<Hit>> NamesAsync(SearchDocumentRequest request, CancellationToken token)
            => Task.FromResult<IReadOnlyList<Hit>>(index.SearchNames(request.Query, request.Root, token, request.Filter, request.ResultLimit));

        public Task<IReadOnlyList<Hit>> LexicalAsync(SearchDocumentRequest request, Action<IReadOnlyList<Hit>> phraseReady, CancellationToken token)
            => Task.FromResult<IReadOnlyList<Hit>>(index.SearchContent(request.Query, request.Root, token, phraseReady, request.Filter, request.ResultLimit));

        public Task<IReadOnlyList<SemanticHit>> SemanticAsync(SearchDocumentRequest request, Action<IReadOnlyList<SemanticHit>> textReady, CancellationToken token)
        {
            var hits = semantic.Search(queryVector, profile, queryVector.Length, request.Root, token, eligiblePaths, request.ResultLimit, canAdmit);
            textReady(hits);
            return Task.FromResult<IReadOnlyList<SemanticHit>>(hits);
        }
    }
}
