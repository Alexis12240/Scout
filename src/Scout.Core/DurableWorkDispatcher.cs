namespace Scout.Core;

public enum WorkDispatchRoute { Text = 0, Media = 1, Extraction = 2, Catalog = 3, Maintenance = 4, Metadata = 5 }
public enum DispatchLanePolicy { BalancedFairness = 0, TextFirst = 1 }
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
    int activeTextCount;
    int activeOtherCount;
    // JSON arrays of the registered, non-deferred sources; built lazily only when SQLite queries actually run.
    string? availableJson;
    string? availableTextJson;
    string? availableOtherJson;
    Dictionary<WorkDispatchRoute, string>? availableExcludingRouteJson;
    string AvailableJson() => availableJson ??= activeTextCount + activeOtherCount == 0 ? "[]" : System.Text.Json.JsonSerializer.Serialize(routes.Keys.Where(source => !deferred.Contains(source)).ToArray());
    string AvailableTextJson() => availableTextJson ??= activeTextCount == 0 ? "[]" : System.Text.Json.JsonSerializer.Serialize(routes.Where(kv => kv.Value == WorkDispatchRoute.Text && !deferred.Contains(kv.Key)).Select(kv => kv.Key).ToArray());
    string AvailableOtherJson() => availableOtherJson ??= activeOtherCount == 0 ? "[]" : System.Text.Json.JsonSerializer.Serialize(routes.Where(kv => kv.Value != WorkDispatchRoute.Text && !deferred.Contains(kv.Key)).Select(kv => kv.Key).ToArray());
    string AvailableExcludingRouteJson(WorkDispatchRoute excluded)
    {
        availableExcludingRouteJson ??= new();
        if (!availableExcludingRouteJson.TryGetValue(excluded, out var json))
        {
            json = System.Text.Json.JsonSerializer.Serialize(routes.Where(kv => kv.Value != excluded && !deferred.Contains(kv.Key)).Select(kv => kv.Key).ToArray());
            availableExcludingRouteJson[excluded] = json;
        }
        return json;
    }
    void InvalidateAvailableJson()
    {
        availableJson = null;
        availableTextJson = null;
        availableOtherJson = null;
        availableExcludingRouteJson = null;
    }

    // Ordered candidate window. Ordering every ready stage of the pass costs a full scan
    // and sort (300-430 ms over 45,000 stages); consecutive units are served from one
    // ordered read instead. Candidates are grouped by (route, priority); each group holds
    // a prefix of that group's durable order (or all of it, "exhausted"), so a group head
    // and every "first with priority >= p" lane question are answered exactly in memory.
    // Graph writes are followed through the graph change log and re-read per source by key;
    // time alone (retry deadlines, expiring leases, aging buckets) rebuilds the window
    // no later than one aging bucket after it was read.
    const int WindowGroupCapacity = 512;
    const int MaxSourceRefreshes = 1024;
    sealed class WindowGroup { public readonly List<WindowCandidate> Items = new(); public bool Exhausted = true; }
    sealed class DispatchWindow
    {
        public readonly Dictionary<(WorkDispatchRoute Route, int Priority), WindowGroup> Groups = new();
        public readonly List<WorkBudget> NoAffordableOtherBudgets = new();
        public long Version, BuiltAt, WakeAt;
        public WindowGroup Group(WorkDispatchRoute route, int priority)
        {
            if (!Groups.TryGetValue((route, priority), out var group)) Groups[(route, priority)] = group = new();
            return group;
        }
        public bool IsOtherUnaffordable(WorkBudget budget)
        {
            foreach (var known in NoAffordableOtherBudgets)
            {
                if (budget.MaxConcurrent <= known.MaxConcurrent
                    && budget.MemoryBytes <= known.MemoryBytes
                    && budget.VramBytes <= known.VramBytes
                    && budget.ReadBytes <= known.ReadBytes
                    && budget.WriteBytes <= known.WriteBytes
                    && budget.EstimatedMilliseconds <= known.EstimatedMilliseconds)
                    return true;
            }
            return false;
        }
        public void RecordOtherUnaffordable(WorkBudget budget)
        {
            if (IsOtherUnaffordable(budget)) return;
            for (int i = NoAffordableOtherBudgets.Count - 1; i >= 0; i--)
            {
                var old = NoAffordableOtherBudgets[i];
                if (old.MaxConcurrent <= budget.MaxConcurrent
                    && old.MemoryBytes <= budget.MemoryBytes
                    && old.VramBytes <= budget.VramBytes
                    && old.ReadBytes <= budget.ReadBytes
                    && old.WriteBytes <= budget.WriteBytes
                    && old.EstimatedMilliseconds <= budget.EstimatedMilliseconds)
                    NoAffordableOtherBudgets.RemoveAt(i);
            }
            if (NoAffordableOtherBudgets.Count >= 16) NoAffordableOtherBudgets.RemoveAt(0);
            NoAffordableOtherBudgets.Add(budget);
        }
    }
    DispatchWindow? window;
    /// <summary>Full ordered reads of the window (diagnostics and checks).</summary>
    internal long WindowBuilds { get; private set; }

    public DurableWorkDispatcher(DurableWorkGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        this.graph = graph;
    }

    public string DatabasePath=>graph.DatabasePath;
    public int RegisteredCount { get { lock (gate) return routes.Count; } }

    /// <summary>Registered sources not finished or deferred by this pass. A positive
    /// count with no selectable work means blocked/pending, never an accepted result.</summary>
    public int ActiveCount { get { lock (gate) return activeTextCount + activeOtherCount; } }

    public void Register(string source, WorkDispatchRoute route)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        if (!Enum.IsDefined(route)) throw new ArgumentOutOfRangeException(nameof(route));
        lock (gate)
        {
            if (routes.TryGetValue(source, out var previous))
            {
                if (previous != route)
                    throw new InvalidOperationException("Una fuente durable no puede pertenecer a dos rutas de ejecución.");
            }
            else
            {
                window = null;
                routes[source] = route;
                if (!deferred.Contains(source))
                {
                    if (route == WorkDispatchRoute.Text) activeTextCount++; else activeOtherCount++;
                }
            }
            InvalidateAvailableJson();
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
            bool addedNew = false;
            foreach(string source in captured)
            {
                if(!routes.ContainsKey(source))
                {
                    addedNew = true;
                    routes[source] = route;
                    if(!deferred.Contains(source))
                    {
                        if(route == WorkDispatchRoute.Text) activeTextCount++; else activeOtherCount++;
                    }
                }
            }
            if(addedNew)window=null;
            InvalidateAvailableJson();
        }
        // A pass registers after planning: refresh statistics so selection seeks its sources.
        if(captured.Length>0)graph.RefreshPlannerStatistics();
    }

    /// <summary>Advisory selection. Concurrent dispatchers may observe the same unit;
    /// only the subsequent fenced claim grants permission to execute it.</summary>
    public WorkDispatch? Next(WorkBudget budget, CancellationToken token = default)=>NextCore(budget,token,false,DispatchLanePolicy.BalancedFairness);
    public WorkDispatch? NextForDispatch(WorkBudget budget,CancellationToken token=default)=>NextCore(budget,token,true,DispatchLanePolicy.BalancedFairness);
    public WorkDispatch? NextForDispatch(WorkBudget budget,DispatchLanePolicy lanePolicy,CancellationToken token=default)=>NextCore(budget,token,true,lanePolicy);
    WorkDispatch? NextCore(WorkBudget budget,CancellationToken token,bool ordering,DispatchLanePolicy lanePolicy)
    {
        lock (gate)
        {
            if (activeTextCount + activeOtherCount == 0) return null;
            if (!ordering) return Exact(budget, token, false, AvailableJson(), lanePolicy);
            DurableWorkGraph.Validate(budget);
            token.ThrowIfCancellationRequested();
            var current = CurrentWindow(token);
            long now = graph.NowMilliseconds;
            if (lanePolicy == DispatchLanePolicy.TextFirst)
            {
                if (!TryBest(current, key => key.Route == WorkDispatchRoute.Text, budget, now, out var textWork))
                {
                    textWork = activeTextCount == 0 ? null : ExactFirst(budget, token, ordering: true, AvailableTextJson());
                }
                bool hasActiveOther = activeOtherCount > 0;
                if (textWork is not null)
                {
                    // Tier-0 recent media (< 24h) or strictly higher priority preempts bulk text;
                    // otherwise drain the text lane first without stalling every 2 docs on PDF/OCR.
                    if (hasActiveOther)
                    {
                        if (!TryBest(current, key => key.Route != WorkDispatchRoute.Text, budget, now, out var otherWork))
                        {
                            if (current.IsOtherUnaffordable(budget))
                            {
                                otherWork = null;
                            }
                            else
                            {
                                otherWork = ExactFirst(budget, token, ordering: true, AvailableOtherJson());
                                if (otherWork is null) current.RecordOtherUnaffordable(budget);
                            }
                        }
                        if (otherWork is not null && (otherWork.Priority > textWork.Priority || IsRecentTier0(otherWork, now)))
                            return new(otherWork, routes[otherWork.Source]);
                    }
                    return new(textWork, routes[textWork.Source]);
                }
                if (!hasActiveOther) return null;
                if (!TryBest(current, key => key.Route != WorkDispatchRoute.Text, budget, now, out var fallbackOther))
                {
                    if (current.IsOtherUnaffordable(budget)) return null;
                    fallbackOther = ExactFirst(budget, token, ordering: true, AvailableOtherJson());
                    if (fallbackOther is null) current.RecordOtherUnaffordable(budget);
                }
                return fallbackOther is null ? null : new(fallbackOther, routes[fallbackOther.Source]);
            }
            if (!TryBest(current, _ => true, budget, now, out var work)) return Exact(budget, token, true, AvailableJson(), lanePolicy);
            if (work is not null && graph.InferenceLane() is { Burst: >= 2 } lane && routes[work.Source] == lane.Route)
            {
                // Same rule as the exact path: see Exact.
                int priority = work.Priority;
                if (!TryBest(current, key => key.Route != lane.Route && key.Priority >= priority, budget, now, out var alternative))
                {
                    string altJson = AvailableExcludingRouteJson(lane.Route);
                    alternative = altJson == "[]" ? null : ExactFirst(budget, token, ordering: true, altJson, priority);
                }
                work = alternative ?? work;
            }
            return work is null ? null : new(work, routes[work.Source]);
        }
    }

    static bool IsRecentTier0(ScheduledWork work, long nowUnixMilliseconds)
    {
        if (work.Binding?.Document is not { Stamp: > 0 } doc) return false;
        long utcNowTicks = DateTimeOffset.FromUnixTimeMilliseconds(nowUnixMilliseconds).UtcTicks;
        return utcNowTicks - doc.Stamp <= TimeSpan.TicksPerDay && doc.Stamp <= utcNowTicks + TimeSpan.TicksPerHour;
    }

    bool AvailableSource(string source, bool hasBinding) => hasBinding && routes.ContainsKey(source) && !deferred.Contains(source);

    ScheduledWork? ExactFirst(WorkBudget budget, CancellationToken token, bool ordering, string sourcesJson, int? minPriority = null)
    {
        if (sourcesJson == "[]") return null;
        return ordering
            ? graph.DispatchCandidates(budget, null, null, 1, token, sourcesJson, requireBinding: true, minPriority: minPriority, sqlLimit: 1).FirstOrDefault()
            : graph.ReadyWork(budget, null, null, 1, token, sourcesJson, requireBinding: true, minPriority: minPriority, sqlLimit: 1).FirstOrDefault();
    }

    /// <summary>One ordered query per selection, without the window. Used for the
    /// non-ordering snapshot and when the window cannot answer exactly (all of a
    /// group's cached units exceed the current budget).</summary>
    WorkDispatch? Exact(WorkBudget budget, CancellationToken token, bool ordering, string available, DispatchLanePolicy lanePolicy)
    {
        if (lanePolicy == DispatchLanePolicy.TextFirst)
        {
            var textWork = ExactFirst(budget, token, ordering, AvailableTextJson());
            if (textWork is not null)
            {
                var otherWork = ExactFirst(budget, token, ordering, AvailableOtherJson());
                if (otherWork is not null && (otherWork.Priority > textWork.Priority || IsRecentTier0(otherWork, graph.NowMilliseconds)))
                    return new(otherWork, routes[otherWork.Source]);
                return new(textWork, routes[textWork.Source]);
            }
            var fallbackOther = ExactFirst(budget, token, ordering, AvailableOtherJson());
            return fallbackOther is null ? null : new(fallbackOther, routes[fallbackOther.Source]);
        }
        var work = ExactFirst(budget, token, ordering, available);
        if (lanePolicy == DispatchLanePolicy.BalancedFairness && work is not null && graph.InferenceLane() is { Burst: >= 2 } lane && routes[work.Source] == lane.Route)
        {
            // At most two attempted units from one route when another route has
            // work of at least the same explicit priority. This deliberately
            // bounds cross-route aging preference; aging still orders each lane.
            // A lower-priority or unaffordable alternative never displaces it.
            int priority = work.Priority;
            string altJson = AvailableExcludingRouteJson(lane.Route);
            work = ExactFirst(budget, token, ordering, altJson, priority) ?? work;
        }
        return work is null ? null : new(work, routes[work.Source]);
    }

    /// <summary>The first affordable unit, in durable order, among the groups accepted by
    /// <paramref name="accept"/>. False when a group's cached prefix cannot prove it.</summary>
    static bool TryBest(DispatchWindow current, Func<(WorkDispatchRoute Route, int Priority), bool> accept, WorkBudget budget, long now, out ScheduledWork? best)
    {
        WindowCandidate? found = null;
        foreach (var (key, group) in current.Groups)
        {
            if (!accept(key)) continue;
            WindowCandidate? head = null;
            foreach (var candidate in group.Items)
                if (DurableWorkGraph.FitsAlone(budget, candidate.Work.Estimate)
                    && (head is null || DurableWorkGraph.CompareDispatchOrder(candidate, head, now) < 0))
                    head = candidate;
            if (head is null)
            {
                if (group.Exhausted) continue;
                best = null;
                return false;
            }
            if (found is null || DurableWorkGraph.CompareDispatchOrder(head, found, now) < 0) found = head;
        }
        best = found?.Work;
        return true;
    }

    DispatchWindow CurrentWindow(CancellationToken token)
    {
        long now = graph.NowMilliseconds;
        if (window is { } current && now >= current.BuiltAt && now < current.WakeAt)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            if (graph.Changes.TryChangesSince(current.Version, keys, out long version))
            {
                var sources = ChangedSources(keys);
                if (sources.Count <= MaxSourceRefreshes)
                {
                    foreach (string source in sources) RefreshSource(current, source, token);
                    current.Version = version;
                    if (!current.Groups.Values.Any(group => group.Items.Count == 0 && !group.Exhausted)) return current;
                }
            }
        }
        return window = Build(token);
    }

    DispatchWindow Build(CancellationToken token)
    {
        long version = graph.Changes.Version, now = graph.NowMilliseconds;
        var built = new DispatchWindow { Version = version, BuiltAt = now };
        var counts = new Dictionary<(WorkDispatchRoute, int), int>();
        var (rows, wake) = graph.DispatchWindow(AvailableJson(), (source, priority, hasBinding) =>
        {
            if (!AvailableSource(source, hasBinding)) return false;
            var key = (routes[source], priority);
            int count = counts.GetValueOrDefault(key) + 1;
            counts[key] = count;
            if (count <= WindowGroupCapacity) return true;
            built.Group(key.Item1, priority).Exhausted = false;
            return false;
        }, token);
        foreach (var row in rows) built.Group(routes[row.Work.Source], row.Work.Priority).Items.Add(row);
        // If every (route, priority) group fit in memory (Exhausted == true), aging cannot introduce
        // hidden tail items from SQLite; only retry/lease expiry or overflow groups force a rebuild.
        bool hasOverflowGroup = built.Groups.Values.Any(g => !g.Exhausted);
        long maxAgeWake = hasOverflowGroup ? now + DurableWorkGraph.DispatchWindowMilliseconds : long.MaxValue;
        built.WakeAt = wake is { } at && at < maxAgeWake ? at : maxAgeWake;
        WindowBuilds++;
        return built;
    }

    /// <summary>Re-read one source by key after a write touched it. A row joins a group
    /// that holds only a prefix when it ranks before that prefix's last unit; otherwise it
    /// lies beyond the prefix and the next rebuild reads it in order.</summary>
    void RefreshSource(DispatchWindow current, string source, CancellationToken token)
    {
        foreach (var group in current.Groups.Values) group.Items.RemoveAll(candidate => candidate.Work.Source == source);
        if (!routes.TryGetValue(source, out var route) || deferred.Contains(source)) return;
        if (route != WorkDispatchRoute.Text) current.NoAffordableOtherBudgets.Clear();
        var (rows, wake) = graph.SourceWindow(source, (_, _, hasBinding) => hasBinding, token);
        if (wake is { } at && at < current.WakeAt) current.WakeAt = at;
        long now = graph.NowMilliseconds;
        foreach (var row in rows)
        {
            var group = current.Group(route, row.Work.Priority);
            if (group.Exhausted) { group.Items.Add(row); continue; }
            WindowCandidate? tail = null;
            foreach (var candidate in group.Items)
                if (tail is null || DurableWorkGraph.CompareDispatchOrder(candidate, tail, now) > 0) tail = candidate;
            if (tail is not null && DurableWorkGraph.CompareDispatchOrder(row, tail, now) < 0) group.Items.Add(row);
        }
    }

    /// <summary>Registered sources named by change keys: a source, or a node id
    /// "source/stage" (a source may itself contain '/').</summary>
    HashSet<string> ChangedSources(IEnumerable<string> keys)
    {
        var sources = new HashSet<string>(StringComparer.Ordinal);
        foreach (string key in keys)
        {
            if (routes.ContainsKey(key)) { sources.Add(key); continue; }
            for (int slash = key.IndexOf('/'); slash > 0; slash = key.IndexOf('/', slash + 1))
                if (routes.ContainsKey(key[..slash])) sources.Add(key[..slash]);
        }
        return sources;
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
                if (route == WorkDispatchRoute.Text) activeTextCount--; else activeOtherCount--;
                InvalidateAvailableJson();
                if (window is not null)
                {
                    foreach (var group in window.Groups.Values) group.Items.RemoveAll(candidate => candidate.Work.Source == source);
                    if (route != WorkDispatchRoute.Text) window.NoAffordableOtherBudgets.Clear();
                }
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
