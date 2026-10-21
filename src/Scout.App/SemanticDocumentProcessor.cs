using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;

namespace Scout;

internal enum SemanticDocumentState { Deferred, Changed, Partial, Committed }
internal sealed record SemanticDocumentResult(SemanticDocumentState State, int Completed, int Total);
internal sealed record SemanticDocumentEncoding(SemanticBatchEncoding Batch, double LoadMs = 0, double EncodeMs = 0, int Microbatch = 0, bool Calibration = false);
internal sealed record SemanticDocumentOptions(bool Continuing = false, bool Automatic = false, bool Economic = false, int InitialBudget = 30);
internal sealed record SemanticDocumentProgress(string Phase, int Completed, int Total, int Advanced, int Reused, int Encoded, int CacheHits, int DuplicateHits,
    double LoadMs, double EncodeMs, double SaveMs, int Microbatch, double BatchSeconds, bool Calibration);

// No WPF dependency: the host supplies admission/power/resource policy and observes
// progress. The processor owns leases, exact-input resumption and publication.
internal sealed class SemanticDocumentHost
{
    internal required Func<CancellationToken, Action, Task> Wait { get; init; }
    internal required Func<CancellationToken, Task> CheckBudget { get; init; }
    internal required SemanticResourceBudget Budget { get; init; }
    internal required Action<string[]> ObserveBatch { get; init; }
    internal required Func<string[], CancellationToken, Task<SemanticDocumentEncoding>> Encode { get; init; }
    internal Action<SemanticDocumentProgress>? Progress { get; init; }
}

internal sealed class SemanticDocumentProcessor(IndexStore source, SemanticStore vectors, SemanticJobStore jobs, SemanticEmbeddingCache cache, string profile, int dimension)
{
    internal async Task<SemanticDocumentResult> ProcessAsync(IndexedDocument doc, string? body, SemanticDocumentOptions options, SemanticDocumentHost host, CancellationToken token)
    {
        var graph = new DurableWorkGraph(source.WorkGraphPath);
        string group = DurableWorkGraph.Source(doc, profile + "|" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(body ?? ""))));
        graph.Bind(group, doc, profile);
        string observed = graph.Enqueue(group, "observe");
        string verified = graph.Enqueue(group, "verify", observed);
        string extracted = graph.Enqueue(group, "extract", verified);
        string lexical = graph.Enqueue(group, "fts", extracted);
        string encoded = graph.Enqueue(group, "embedding", extracted);
        string published = graph.Enqueue(group, "publish", lexical, encoded);
        WorkLease? active = null;
        try
        {
            bool Current() => source.IsCurrent(doc);
            foreach (string stage in new[] { observed, verified, extracted, lexical })
            {
                if (graph.Completed(stage)) continue;
                var claim = graph.Claim(stage); if (claim is null) return new(SemanticDocumentState.Deferred, 0, 0);
                active = claim;
                if (stage == verified)
                {
                    var proof = await source.EnsureContentAsync(doc, "local-user", token);
                    if (proof.State == "revision_changed") throw new SemanticSourceChangedException("Fuente modificada.");
                    graph.Complete(claim, proof.ContentId ?? proof.State, Current);
                }
                else graph.Complete(claim, stage == extracted ? "persisted-body-snapshot" : "current-source", Current);
                active = null;
            }
            if (!graph.Completed(encoded))
            {
                active = graph.Claim(encoded); if (active is null) return new(SemanticDocumentState.Deferred, 0, 0);
            }
            var originalProgress = host.Progress;
            long renewed = Stopwatch.GetTimestamp();
            void Renew() { if (active is not null && Stopwatch.GetElapsedTime(renewed) > TimeSpan.FromSeconds(20)) { graph.Checkpoint(active, 0); renewed = Stopwatch.GetTimestamp(); } }
            var wrapped = new SemanticDocumentHost { Wait = async (ct, check) => { await host.Wait(ct, () => { check(); Renew(); }); Renew(); }, CheckBudget = host.CheckBudget, Budget = host.Budget, ObserveBatch = host.ObserveBatch, Encode = host.Encode, Progress = originalProgress };
            var result = await ProcessCoreAsync(doc, body, options, wrapped, token);
            if (result.State == SemanticDocumentState.Committed)
            {
                if (active is not null) { graph.Complete(active, "vectors-committed", Current); active = null; }
                if (!graph.Completed(published) && graph.Claim(published) is { } publication) graph.Complete(publication, "publication-reconciled", Current);
            }
            return result;
        }
        catch (SemanticSourceChangedException) { return new(SemanticDocumentState.Changed, 0, 0); }
        finally { if (active is not null) try { graph.Yield(active, "resume-at-checkpoint"); } catch (SemanticSourceChangedException) { } }
    }
    internal static void ReconcilePublished(IndexStore source, SemanticStore vectors, string profile, CancellationToken token)
    {
        var graph = new DurableWorkGraph(source.WorkGraphPath);
        foreach (var binding in graph.PendingBindings(profile))
        {
            token.ThrowIfCancellationRequested(); var doc = binding.Document;
            if (!source.IsCurrent(doc) || !vectors.CurrentPaths(new[] { doc }, profile).Contains(doc.Path)) continue;
            string? body = source.DocumentBodySnapshot(doc); if (body is null) continue;
            string expected = DurableWorkGraph.Source(doc, profile + "|" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(body))));
            if (expected != binding.Source) continue;
            if (graph.Claim(expected + "/embedding") is { } encoding) graph.Complete(encoding, "recovered-vector-publication", () => source.IsCurrent(doc));
            if (graph.Claim(expected + "/publish") is { } publication) graph.Complete(publication, "reconciled-vector-receipt", () => source.IsCurrent(doc));
        }
    }
    async Task<SemanticDocumentResult> ProcessCoreAsync(IndexedDocument doc, string? body, SemanticDocumentOptions options, SemanticDocumentHost host, CancellationToken token)
    {
        if (options.InitialBudget < 1) throw new ArgumentOutOfRangeException(nameof(options));
        token.ThrowIfCancellationRequested();
        var lease = await Task.Run(() => jobs.Claim(jobs.Enqueue(doc, profile, rebuildMissing: true)), token);
        if (lease is null) return new(SemanticDocumentState.Deferred, 0, 0);
        await using var job = new SemanticJobSession(jobs, lease);
        if (string.IsNullOrWhiteSpace(body)) { jobs.Retry(lease, "body-unavailable", TimeSpan.FromMinutes(1)); return new(SemanticDocumentState.Deferred, 0, 0); }
        SemanticResourceBudget.ValidateBody(body);
        string inputTitle = await Task.Run(() => vectors.InputTitle(doc, profile), token);
        var chunks = SearchQuery.IsCode(doc.Path) && profile.Contains("|ipc-b11671-v1", StringComparison.Ordinal) ? CodeEvidence.Chunks(body) : SemanticMath.Chunks(body);
        await Task.Run(() => jobs.BindInputPlan(lease, SemanticInputPlan.ForText(inputTitle, chunks), () => source.IsCurrent(doc)), token);
        var saved = await Task.Run(() => vectors.PendingVerified(doc, profile, dimension, chunks, inputTitle), token);
        var reusable = await Task.Run(() => vectors.Reusable(doc, profile, dimension), token);
        var output = new List<float[]>();
        int offset = 0, advanced = 0, reused = 0, encoded = 0, cacheHits = 0, duplicates = 0, microbatch = 0;
        double loadMs = 0, encodeMs = 0, saveMs = 0, batchSeconds = 0; bool calibration = false;
        int budget = options.Continuing ? int.MaxValue : options.Automatic ? Math.Max(options.InitialBudget, saved.Count + options.InitialBudget) : options.InitialBudget;
        // This signal crosses the single asynchronous checkpoint writer boundary.
        int invalid = 0; bool changed = false;
        void Notify(string phase) => host.Progress?.Invoke(new(phase, offset, chunks.Count, advanced, reused, encoded, cacheHits, duplicates, loadMs, encodeMs, Volatile.Read(ref saveMs), microbatch, batchSeconds, calibration));
        Notify("prepared");
        await SemanticBatchPipeline.RunAsync(async checkpoints =>
        {
            while (offset < chunks.Count && offset < budget)
            {
                await host.Wait(token, () => { checkpoints.ThrowIfFailed(); job.Check(); });
                token.ThrowIfCancellationRequested(); job.Check(); await host.CheckBudget(token);
                if (Volatile.Read(ref invalid) != 0 || !await Task.Run(() => source.IsCurrent(doc), token)) { changed = true; break; }
                if (saved.TryGetValue(offset, out var restored))
                {
                    output.Add(restored); if (!options.Continuing || offset >= options.InitialBudget) advanced++;
                    offset++; Notify("restored"); continue;
                }
                bool reuse = reusable.TryGetValue(chunks[offset], out var identical);
                int desired = options.Economic && !reuse ? 1 : ResourceGovernor.Process.Policy.BatchSize;
                int take = Math.Min(host.Budget.BatchCount(inputTitle, chunks, offset, desired), Math.Min(chunks.Count, budget) - offset);
                var batch = new List<float[]>();
                if (reuse)
                {
                    batch.Add(identical!);
                    for (int i = 1; i < take; i++) { if (saved.ContainsKey(offset + i) || !reusable.TryGetValue(chunks[offset + i], out var value)) break; batch.Add(value); }
                    take = batch.Count;
                }
                else for (int i = 1; i < take; i++) if (saved.ContainsKey(offset + i) || reusable.ContainsKey(chunks[offset + i])) { take = i; break; }
                var texts = chunks.Skip(offset).Take(take).Select(c => "title: " + inputTitle + " | text: " + c).ToArray(); host.ObserveBatch(texts);
                if (reuse) reused += take;
                else
                {
                    Notify("encoding"); var watch = Stopwatch.StartNew(); var result = await host.Encode(texts, token); watch.Stop();
                    batch = result.Batch.Vectors.ToList();
                    if (batch.Count != take) throw new InvalidOperationException("El lote no coincide con el plan de fragmentos.");
                    encoded += result.Batch.EncodedInputs; cacheHits += result.Batch.CacheHits; duplicates += result.Batch.DuplicateHits;
                    reused += result.Batch.CacheHits + result.Batch.DuplicateHits;
                    loadMs += result.LoadMs; encodeMs += result.EncodeMs; microbatch = result.Microbatch; batchSeconds = watch.Elapsed.TotalSeconds; calibration = result.Calibration;
                }
                token.ThrowIfCancellationRequested(); job.Check();
                if (!await Task.Run(() => source.IsCurrent(doc), token)) { changed = true; break; }
                int start = offset; var batchSnapshot = batch.ToArray(); var chunkSnapshot = chunks.Skip(start).Take(take).ToArray();
                await checkpoints.QueueSaveAsync(saveToken =>
                {
                    saveToken.ThrowIfCancellationRequested(); job.Check();
                    if (Volatile.Read(ref invalid) != 0 || !source.IsCurrent(doc)) { Volatile.Write(ref invalid, 1); return Task.CompletedTask; }
                    var watch = Stopwatch.StartNew(); cache.Put(profile, dimension, texts, batchSnapshot, saveToken);
                    saveToken.ThrowIfCancellationRequested();
                    if (!source.IsCurrent(doc)) { Volatile.Write(ref invalid, 1); return Task.CompletedTask; }
                    jobs.Checkpoint(lease, start + batchSnapshot.Length, () => source.IsCurrent(doc), () => vectors.SavePending(doc, profile, start, batchSnapshot, dimension, chunkSnapshot, inputTitle));
                    saveMs += watch.Elapsed.TotalMilliseconds; return Task.CompletedTask;
                }, token);
                for (int i = 0; i < take; i++) reusable.TryAdd(chunks[offset + i], batchSnapshot[i]);
                output.AddRange(batchSnapshot); offset += take; advanced += take; Notify(reuse ? "reused" : "encoded");
                if (options.Economic && !reuse) await Task.Delay(100, token);
            }
            await checkpoints.FlushAsync();
        });
        token.ThrowIfCancellationRequested(); job.Check();
        if (changed || Volatile.Read(ref invalid) != 0 || !await Task.Run(() => source.IsCurrent(doc), token)) { Notify("changed"); return new(SemanticDocumentState.Changed, offset, chunks.Count); }
        if (offset < chunks.Count) { Notify("partial"); return new(SemanticDocumentState.Partial, offset, chunks.Count); }
        Notify("publishing"); var commitWatch = Stopwatch.StartNew();
        await Task.Run(() => jobs.Checkpoint(lease, chunks.Count, () => source.IsCurrent(doc), () => vectors.Put(doc, profile, chunks, output, dimension, inputTitle), commit: true), token);
        saveMs += commitWatch.Elapsed.TotalMilliseconds; Notify("committed");
        return new(SemanticDocumentState.Committed, offset, chunks.Count);
    }
}
