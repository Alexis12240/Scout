# Engine session and index isolation

Run `dotnet run --project tests/Scout.Engine.Checks -c Release`.

The suite links the real facade, native adapter, pinned-runtime inventory/parser and legacy worker code, using injected backend and process-enumeration fakes. It never executes the worker, llama.cpp or a model. Its dummy server file is synthetic text and is never executed. SQLite fixtures are created under a unique temporary directory.

Coverage includes unchanged FP32 database location, native database selection only after verified profile metadata, the full profile hash in the separate native filename, checkpoint reuse after native restart/device change, isolation after a changed profile, query/document dispatch, no repeated info RPC per batch, invalid vectors/profiles, cancellation of an owned session, cached inventory, AC/battery transitions, GPU initialization/inference failure and CPU retry of the identical batch. Invalid input, profile/token errors and cancellation must propagate without GPU invalidation or CPU fallback.

These are isolation and orchestration tests. They establish no model-quality equivalence, real GPU support, or performance claim.

## Explicit real corpus mode

`dotnet run --project tests/Scout.Engine.Checks -c Release -- --real-corpus <corpusAbs> <outputDirectoryAbs> <nativeDevice> <runtimeAbs> <modelAbs>`

This opt-in mode performs actual native inference, so run it only after other GPU work has stopped. It uses the corpus schema produced by `tools/sample_semantic_corpus.py`; the default test command continues to use fakes only. Output must be a new/empty directory under the Scout workspace, outside live Scout data, without junction redirection. Runtime and model paths are explicit absolute paths; no bin-directory discovery is needed.

The runner checks prepared-input hashes, chooses 8–12 real sampled fragments (first three opaque IDs, then six if necessary, then first corpus items), and uses fixture-local document ordinals and opaque paths. These partial fixture documents do not represent complete production files. It runs the application facade, checkpoints and commits to its profile-hashed native database, performs an unlabeled Spanish query sanity check, reopens the store and a new native session, and verifies identical profile/path plus worker cleanup. The JSON report contains counts, hashes, opaque IDs, timings and technical state; no corpus titles, snippets, texts or vectors are included. There are no human relevance labels or quality claims.
