# Local quality evaluation

Run explicitly from `Scout-dev` with a complete offline backup and a **new** output directory:

```powershell
dotnet run --project tests/Scout.Quality.Checks -c Release --no-restore -- --evaluate C:/Work/active/Scout/backups/2026-10-18_113536 C:/Work/active/Scout/Scout-dev/.evaluation/quality-local17-host
```

This is an opt-in local evaluation, not an ordinary fixture test. It opens the lexical and native Q8 stores directly from a verified backup in read-only mode, without creating duplicate personal indices. It verifies the backup manifest and hashes again at the end. It requires host process visibility to check that Scout and llama-server are stopped; execute outside a process-isolated sandbox. It preserves the backup roots, exclusions, semantic scope, native device preference and model profile. Runtime/model artifacts remain pinned and are verified by the existing application adapter.

Exactly two queries are encoded: `un error` and `contraseña de ignis`. Each runs once with query inference and once using its cached vector. No document is encoded, no index is rebuilt and no retrieval weights are tuned. The second query's first pass benefits from an already loaded model; the report does not call it a second cold model measurement. A resident semantic snapshot is reused only if the application's cache budget permits it.

The runner uses application source retrieval, fusion and current document/access filters. Timings include eligibility separately from vector retrieval and competitive access checks. They exclude the UI debounce, semantic delay, rendering, opening a PDF and user interaction. Two samples do not establish percentiles or broad benchmark quality. `completed` indicates the protocol finished, never that relevance passed.

The JSON contains counts, timings and source/fused ranks for only the two PDFs previously identified by the user. Null rank means absent from the bounded returned list, not absent from the corpus. The historical local-17-host run used `Unidad1` in the PDS filename; a subsequent catalog check verified that the actual filename contains `Unidad 1`. That historical run does not measure the PDS document's rank; the current source uses the corrected literal. The report contains no snippets, arbitrary result titles, document paths, passwords or credential values. No relevance labels are invented for the credential query. Only reports are created in `.evaluation`; personal database data stays in the backup.
