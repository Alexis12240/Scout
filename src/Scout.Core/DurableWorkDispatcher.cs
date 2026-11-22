namespace Scout.Core;

public enum WorkDispatchRoute { Text = 0, Media = 1, Extraction = 2, Catalog = 3, Maintenance = 4, Metadata = 5 }
public sealed record WorkDispatch(ScheduledWork Work, WorkDispatchRoute Route);

/// <summary>
/// Selects the next supported source from the durable graph across text and media.
/// Registration expresses the currently available profile/configuration, never order.
/// The routed coordinator must claim its stages transactionally before doing work;
/// selecting here creates no second lease or reservation. This avoids deadlocking
/// a one-slot budget and preserves the processors' fenced commit boundaries.
/// </summary>
public sealed class DurableWorkDispatcher
{
    readonly DurableWorkGraph graph;
    readonly object gate = new();
    readonly Dictionary<string, WorkDispatchRoute> routes = new(StringComparer.Ordinal);
    readonly HashSet<string> deferred = new(StringComparer.Ordinal);
    // JSON array of the registered, non-deferred sources; rebuilt only when either changes.
    string? availableJson;
    string AvailableJson() => availableJson ??= System.Text.Json.JsonSerializer.Serialize(routes.Keys.Where(source => !deferred.Contains(source)).ToArray());

    public DurableWorkDispatcher(DurableWorkGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        this.graph = graph;
    }

    public string DatabasePath=>graph.DatabasePath;
    public int RegisteredCount { get { lock (gate) return routes.Count; } }

    /// <summary>Registered sources not finished or deferred by this pass. A positive
    /// count with no selectable work means blocked/pending, never an accepted result.</summary>
    public int ActiveCount { get { lock (gate) return routes.Keys.Count(source => !deferred.Contains(source)); } }

    public void Register(string source, WorkDispatchRoute route)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        if (!Enum.IsDefined(route)) throw new ArgumentOutOfRangeException(nameof(route));
        lock (gate)
        {
            if (routes.TryGetValue(source, out var previous) && previous != route)
                throw new InvalidOperationException("Una fuente durable no puede pertenecer a dos rutas de ejecución.");
            routes[source] = route;
            availableJson = null;
        }
    }

    /// <summary>Validate the entire prepared domain before enabling any route.
    /// Graph plans/checkpoints may already exist; a failed preparation is replayable
    /// but must not expose partially configured handlers to this dispatcher.</summary>
    public void RegisterBatch(IReadOnlyList<string> sources,WorkDispatchRoute route,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(sources);if(!Enum.IsDefined(route))throw new ArgumentOutOfRangeException(nameof(route));
        token.ThrowIfCancellationRequested();var captured=sources.ToArray();
        lock(gate)
        {
            foreach(string source in captured)
            {
                token.ThrowIfCancellationRequested();ArgumentException.ThrowIfNullOrWhiteSpace(source);
                if(routes.TryGetValue(source,out var old)&&old!=route)throw new InvalidOperationException("Una fuente durable no puede pertenecer a dos rutas de ejecución.");
            }
            token.ThrowIfCancellationRequested();
            foreach(string source in captured)routes[source]=route;
            availableJson=null;
        }
        // A pass registers after planning: refresh statistics so selection seeks its sources.
        if(captured.Length>0)graph.RefreshPlannerStatistics();
    }

    /// <summary>Advisory selection. Concurrent dispatchers may observe the same unit;
    /// only the subsequent fenced claim grants permission to execute it.</summary>
    public WorkDispatch? Next(WorkBudget budget, CancellationToken token = default)=>NextCore(budget,token,false);
    public WorkDispatch? NextForDispatch(WorkBudget budget,CancellationToken token=default)=>NextCore(budget,token,true);
    WorkDispatch? NextCore(WorkBudget budget,CancellationToken token,bool ordering)
    {
        lock (gate)
        {
            bool AvailableSource(string source, bool hasBinding) => hasBinding
                && routes.ContainsKey(source) && !deferred.Contains(source);
            string available = AvailableJson();
            if (available == "[]") return null;
            IReadOnlyList<ScheduledWork> Read(Func<string, int, bool, bool> prefilter) => ordering
                ? graph.DispatchCandidates(budget, prefilter, null, 1, token, available)
                : graph.ReadyWork(budget, prefilter, null, 1, token, available);
            var work = Read((source, _, hasBinding) => AvailableSource(source, hasBinding)).FirstOrDefault();
            if (work is not null && graph.InferenceLane() is { Burst: >= 2 } lane && routes[work.Source] == lane.Route)
            {
                // At most two attempted units from one route when another route has
                // work of at least the same explicit priority. This deliberately
                // bounds cross-route aging preference; aging still orders each lane.
                // A lower-priority or unaffordable alternative never displaces it.
                int priority = work.Priority;
                work = Read((source, candidatePriority, hasBinding) => AvailableSource(source, hasBinding)
                    && routes[source] != lane.Route && candidatePriority >= priority).FirstOrDefault() ?? work;
            }
            return work is null ? null : new(work, routes[work.Source]);
        }
    }

    /// <summary>Skip a finished/unavailable/failed source for this pass. Rotate any
    /// unfinished units durably so repeated passes cannot spend their entire attempt
    /// allowance on the same deferred sources. Retry deadlines and progress survive.</summary>
    public void Defer(string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        lock (gate)
        {
            if (routes.TryGetValue(source, out var route) && deferred.Add(source))
            {
                availableJson = null;
                graph.RequeueSource(source);
                graph.RecordDispatchRoute(route);
            }
        }
    }

    /// <summary>Call after a bounded partial unit releases all its stage claims.
    /// Rotates unfinished work persistently, including across dispatcher recreation.</summary>
    public void Yield(string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        lock (gate)
        {
            if (!routes.TryGetValue(source, out var route)) throw new ArgumentException("Fuente no registrada.", nameof(source));
            if (!deferred.Contains(source) && graph.RequeueSource(source)) graph.RecordDispatchRoute(route);
        }
    }
}
