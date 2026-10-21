namespace Scout.Core;

/// <summary>Owns durable admission for a media document. Page/time checkpoints stay
/// in their native store; a receipt follows their idempotent publication.</summary>
public sealed class DerivedWorkSession : IAsyncDisposable
{
    readonly DurableWorkGraph graph;
    readonly Func<bool> current;
    readonly string publication;
    WorkLease? active;
    long renewed = System.Diagnostics.Stopwatch.GetTimestamp();
    DerivedWorkSession(DurableWorkGraph graph, Func<bool> current, string publication, WorkLease active)
    { this.graph = graph; this.current = current; this.publication = publication; this.active = active; }
    public static async Task<DerivedWorkSession?> BeginAsync(IndexStore source, IndexedDocument document, string profile, CancellationToken token)
    {
        var graph = new DurableWorkGraph(source.WorkGraphPath); string group = DurableWorkGraph.Source(document, profile);
        string observed = graph.Enqueue(group, "observe"), verified = graph.Enqueue(group, "verify", observed), derived = graph.Enqueue(group, "media", verified), publication = graph.Enqueue(group, "publish", derived);
        bool Current() => source.IsMediaCurrent(document);
        foreach (string stage in new[] { observed, verified })
        {
            if (graph.Completed(stage)) continue;
            var claim = graph.Claim(stage); if (claim is null) return null;
            try
            {
                if (stage == verified)
                {
                    var proof = await source.EnsureContentAsync(document, "local-user", token).ConfigureAwait(false);
                    graph.Complete(claim, proof.ContentId ?? proof.State, Current);
                }
                else graph.Complete(claim, "metadata-current", Current);
            }
            catch { try { graph.Yield(claim, "source-verification-interrupted"); } catch (SemanticSourceChangedException) { } throw; }
        }
        // Caller has established that the sidecar is missing/outdated. A receipt
        // cannot substitute for materialized output after external data loss.
        graph.InvalidateMaterialization(derived);
        var lease = graph.Claim(derived); return lease is null ? null : new(graph, Current, publication, lease);
    }
    public void Checkpoint()
    {
        if (active is not null && System.Diagnostics.Stopwatch.GetElapsedTime(renewed) > TimeSpan.FromSeconds(20))
        { graph.Checkpoint(active, 0); renewed = System.Diagnostics.Stopwatch.GetTimestamp(); }
    }
    public void Complete()
    {
        if (active is null) return; graph.Complete(active, "media-sidecar-committed", current); active = null;
        if (graph.Claim(publication) is { } lease) graph.Complete(lease, "media-publication-reconciled", current);
    }
    public static void ReconcilePublished(IndexStore source, IndexedDocument document, string profile)
    {
        var graph = new DurableWorkGraph(source.WorkGraphPath); string group = DurableWorkGraph.Source(document, profile);
        if (!graph.Completed(group + "/verify")) return;
        bool Current() => source.IsMediaCurrent(document);
        if (graph.Claim(group + "/media") is { } media) graph.Complete(media, "recovered-media-sidecar", Current);
        if (graph.Claim(group + "/publish") is { } publication) graph.Complete(publication, "recovered-media-publication", Current);
    }
    public ValueTask DisposeAsync()
    {
        if (active is not null) { try { graph.Yield(active, "resume-page-or-time-checkpoint"); } catch (SemanticSourceChangedException) { } active = null; }
        return ValueTask.CompletedTask;
    }
}
