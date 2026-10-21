# Batch/cache/checkpoint integration

Run `dotnet run --project tests/Scout.Batch.Checks -c Release` from the repository root. Creates an isolated SQLite fixture under `.evaluation/batch-checks-<guid>`; never opens Scout data or starts a model.

Uses the production batch encoder, exact cache, checkpoint pipeline and SemanticStore together. Checks reduced encoder calls for duplicate/missing inputs, original output order, persisted reuse, profile/title isolation, stale snapshot guard, cancellation/drain/restart, atomic completion after pending writes, invalid vectors and uncacheable split UTF16 surrogates. Encoder delegates are fixtures: these checks do not establish real model quality or an end-to-end speedup.
