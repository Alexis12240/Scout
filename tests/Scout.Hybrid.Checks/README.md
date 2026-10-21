# Scout.Hybrid.Checks

```powershell
dotnet run --project tests/Scout.Hybrid.Checks -c Release
```

Focused deterministic document-fusion checks; no model/GPU/user index. The content-query fixture creates and removes its own temporary SQLite database.

API in `Scout.Core.HybridSearch`:

- `Fuse(query, lexical, names, semantic?, limit=100, naturalLanguage=null)` returns typed source ranks and both excerpts. Semantic input is `IReadOnlyList<SemanticHit>`; its raw scores are deliberately ignored.
- `Merge(query, names, lexical, semantic, limit=100)` returns plain `List<Hit>`; semantic input is `IReadOnlyList<Hit>`.
- `ShouldUseSemantic(query)` is a conservative inference gate; caller still owns launcher intent, cancellation, profile and document eligibility.

RRF uses one-based unique-document ranks and constant 60. Each source contributes at most once per case-insensitive path. Name-list weight is 0.5 for questions or phrases of at least two tokens, otherwise 1.0; content and semantic lists have weight 1.0. Short exact filename intent may precede fused ranking; applications and commands are not inputs. A 0.98 library multiplier only moderates near-equivalent evidence and does not remove library matches. Input lists must be ranked and filtered before fusion; the helper cannot restore candidates removed upstream.

The displayed excerpt prefers a nonempty lexical match; typed results also retain the semantic excerpt and rank. Score is the adjusted RRF score, not BM25 or cosine. Limit zero returns no results; limits above 100 are capped. Output ties sort deterministically by path. These rules are implementation heuristics, not measured relevance improvements.

Tests cover dedup/votes, incompatible score independence, phrase versus path evidence, exact filename intent, retained excerpts, library moderation, limits and inference gate. The SQL fixture verifies `un error` matches body `error`, filename tokens remain literal, and a SQL-looking string cannot alter the database.
