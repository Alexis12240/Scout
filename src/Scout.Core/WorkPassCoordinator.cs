using System.Runtime.ExceptionServices;

namespace Scout.Core;

public enum WorkUnitState { Committed, Partial, Deferred, Changed, Failed, Replaced }
public sealed record WorkUnitOutcome(WorkUnitState State, string? Replacement = null, TimeSpan? RetryAfter = null);
public enum WorkPassStop { Drained, Blocked, UnitLimit, TimeLimit }
public sealed record WorkPassOptions(int MaxSelections, TimeSpan TimeLimit, DispatchLanePolicy LanePolicy = DispatchLanePolicy.BalancedFairness)
{
    public const int AutomaticMaxSelections = 512;
    public static readonly TimeSpan AutomaticTimeLimit = TimeSpan.FromMinutes(4);

    // Planning reuses the durable plan, so a pass no longer pays a full re-plan per
    // quantum; a longer bound keeps the model busy while each unit still yields to input.
    public static WorkPassOptions Automatic { get; } = new(AutomaticMaxSelections, AutomaticTimeLimit);
    public static WorkPassOptions Manual { get; } = new(int.MaxValue, Timeout.InfiniteTimeSpan);
}
public sealed record WorkPassProgress(int Selections, int Finished, int Deferred, int Failed, int TextContinuing);
public sealed record WorkPassResult(WorkPassStop Stop, int Selections, int Finished, int Deferred, int Failed, int Blocked);
public sealed class WorkPassHost
{
    public required Func<CancellationToken, Task> Wait { get; init; }
    public Func<bool> CanExecute { get; init; } = () => true;
    public required Func<WorkDispatch, bool, CancellationToken, Task<WorkUnitOutcome>> Execute { get; init; }
    public Action<WorkPassProgress>? Progress { get; init; }
    public EmbeddingCoalescer? Coalescer { get; init; }
}

/// <summary>Owns a pass over the durable dispatcher: selection, bounded quanta,
/// replacement, rotation, retry wakeups and the sole cross-domain ordering turn.
/// Domain executors still own physical admission, leases and materialization.
/// Host adapters must drain physical execution before returning an outcome.</summary>
public sealed class WorkPassCoordinator
{
    public const int MinTextWindowConcurrency = 4;
    public const int MaxTextWindowConcurrency = 8;
    const int MaxInFlightClaimRetries = 25;
    static readonly TimeSpan InFlightClaimRetryDelay = TimeSpan.FromMilliseconds(2);

    readonly DurableWorkGraph graph;
    readonly DurableWorkDispatcher dispatcher;
    readonly AutomaticWorkPolicy wakeups;
    readonly TimeProvider clock;
    readonly Func<WorkBudget> budget;
    readonly Func<ResourcePolicy> inferencePolicy;
    readonly Func<int>? textConcurrency;
    int running;

    public WorkPassCoordinator(
        DurableWorkGraph graph,
        DurableWorkDispatcher dispatcher,
        AutomaticWorkPolicy wakeups,
        TimeProvider? clock = null,
        Func<WorkBudget>? budget = null,
        Func<ResourcePolicy>? inferencePolicy = null,
        Func<int>? textConcurrency = null)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(wakeups);
        if (!string.Equals(graph.DatabasePath, dispatcher.DatabasePath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            throw new ArgumentException("El dispatcher pertenece a otro grafo.");
        }
        this.graph = graph;
        this.dispatcher = dispatcher;
        this.wakeups = wakeups;
        this.clock = clock ?? TimeProvider.System;
        this.budget = budget ?? (() => ResourceGovernor.Process.WorkBudget);
        this.inferencePolicy = inferencePolicy ?? (() => ResourceGovernor.Process.InferencePolicy);
        this.textConcurrency = textConcurrency;
    }

    int ResolveTextConcurrency(WorkPassHost host)
    {
        if (textConcurrency is not null)
        {
            return Math.Max(1, textConcurrency());
        }
        if (host.Coalescer is null)
        {
            return 1;
        }
        if (SemanticResourceBudget.TextBatchSize(inferencePolicy()) <= 1)
        {
            return 1;
        }
        return Math.Clamp(ResourceGovernor.IdleParallelism * 2, MinTextWindowConcurrency, MaxTextWindowConcurrency);
    }

    sealed record InFlightUnit(WorkDispatch Dispatch, Task<WorkUnitOutcome> Task, IDisposable? Producer, long MemoryBytes);

    public async Task<WorkPassResult> RunAsync(WorkPassOptions options, WorkPassHost host, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(host.Wait);
        ArgumentNullException.ThrowIfNull(host.Execute);
        ArgumentNullException.ThrowIfNull(host.CanExecute);
        if (options.MaxSelections < 1 || options.TimeLimit != Timeout.InfiniteTimeSpan && options.TimeLimit <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options));
        }
        token.ThrowIfCancellationRequested();
        if (Interlocked.CompareExchange(ref running, 1, 0) != 0)
        {
            throw new InvalidOperationException("Ya hay una pasada ejecutándose en este coordinador.");
        }
        var continued = new Dictionary<string, WorkDispatchRoute>(StringComparer.Ordinal);
        int selections = 0, finished = 0, deferred = 0, failed = 0;
        long started = clock.GetTimestamp();

        WorkPassStop? Limit() => selections >= options.MaxSelections ? WorkPassStop.UnitLimit :
            selections > 0 && options.TimeLimit != Timeout.InfiniteTimeSpan && clock.GetElapsedTime(started) >= options.TimeLimit ? WorkPassStop.TimeLimit : null;

        Task<WorkDispatch?> Next() => Task.Run(() => dispatcher.NextForDispatch(budget(), options.LanePolicy, token), token);

        async Task<WorkPassResult> Limited(WorkPassStop stop)
        {
            if (dispatcher.ActiveCount == 0)
            {
                return new(deferred + failed > 0 ? WorkPassStop.Blocked : WorkPassStop.Drained, selections, finished, deferred, failed, 0);
            }
            int blocked = 0;
            if (await Next().ConfigureAwait(false) is not null)
            {
                wakeups.Request();
            }
            else
            {
                blocked = dispatcher.ActiveCount;
                if (blocked > 0 || selections == 0)
                {
                    wakeups.Blocked();
                }
            }
            return new(stop, selections, finished, deferred, failed, blocked);
        }

        void Report() => host.Progress?.Invoke(new(selections, finished, deferred, failed, continued.Count(p => p.Value == WorkDispatchRoute.Text)));

        async Task ProcessOutcomeAsync(WorkDispatch item, WorkUnitOutcome outcome)
        {
            if (outcome is null || !Enum.IsDefined(outcome.State))
            {
                throw new InvalidDataException("Resultado de unidad inválido.");
            }
            if (outcome.RetryAfter is { } retry && retry < TimeSpan.Zero)
            {
                throw new InvalidDataException("Plazo de reintento inválido.");
            }
            string source = item.Work.Source;
            selections++;
            if (outcome.State == WorkUnitState.Replaced)
            {
                if (string.IsNullOrWhiteSpace(outcome.Replacement) || outcome.Replacement == source)
                {
                    throw new InvalidDataException("Replanificación sin una fuente nueva.");
                }
                await Task.Run(() => { dispatcher.Register(outcome.Replacement, item.Route); dispatcher.Defer(source); }, token).ConfigureAwait(false);
                continued.Remove(source);
            }
            else if (outcome.State == WorkUnitState.Partial)
            {
                continued[source] = item.Route;
                await Task.Run(() => dispatcher.Yield(source), token).ConfigureAwait(false);
            }
            else
            {
                await Task.Run(() => dispatcher.Defer(source), token).ConfigureAwait(false);
                continued.Remove(source);
                finished++;
                if (outcome.State is WorkUnitState.Deferred or WorkUnitState.Changed)
                {
                    deferred++;
                }
                if (outcome.State == WorkUnitState.Failed)
                {
                    failed++;
                    wakeups.Retry(outcome.RetryAfter ?? TimeSpan.FromMinutes(30));
                }
            }
            Report();
        }

        async Task<WorkUnitOutcome> ExecuteUnitAsync(WorkDispatch item, bool isContinuing)
            => await host.Execute(item, isContinuing, token).ConfigureAwait(false);

        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (Limit() is { } limit)
                {
                    return await Limited(limit).ConfigureAwait(false);
                }
                await host.Wait(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (Limit() is { } afterWait)
                {
                    return await Limited(afterWait).ConfigureAwait(false);
                }
                var selected = await Next().ConfigureAwait(false);
                if (selected is null)
                {
                    int blocked = dispatcher.ActiveCount;
                    if (blocked > 0 || (deferred > 0 && selections == 0))
                    {
                        wakeups.Blocked();
                    }
                    return new(blocked + deferred + failed > 0 ? WorkPassStop.Blocked : WorkPassStop.Drained, selections, finished, deferred, failed, blocked);
                }

                using (var turn = await CrossDomainDispatcher.ForGraph(graph).EnterAsync(selected, token).ConfigureAwait(false))
                {
                    token.ThrowIfCancellationRequested();
                    // Input/pause may have arrived while waiting for ordering. Release
                    // this turn before the next Wait; no lease has been claimed here.
                    if (!host.CanExecute())
                    {
                        continue;
                    }
                    if (Limit() is not null)
                    {
                        continue;
                    }

                    int windowLimit = ResolveTextConcurrency(host);
                    if (windowLimit <= 1 || selected.Route != WorkDispatchRoute.Text)
                    {
                        var outcome = await host.Execute(selected, continued.ContainsKey(selected.Work.Source), token).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        await ProcessOutcomeAsync(selected, outcome).ConfigureAwait(false);
                        continue;
                    }

                    await RunTextWindowAsync(
                        selected,
                        windowLimit,
                        host,
                        options,
                        () => selections,
                        Limit,
                        Next,
                        () => budget(),
                        item => ExecuteUnitAsync(item, continued.ContainsKey(item.Work.Source)),
                        ProcessOutcomeAsync,
                        token).ConfigureAwait(false);
                }
                token.ThrowIfCancellationRequested();
            }
        }
        finally
        {
            Volatile.Write(ref running, 0);
        }
    }

    async Task RunTextWindowAsync(
        WorkDispatch first,
        int initialWindowLimit,
        WorkPassHost host,
        WorkPassOptions options,
        Func<int> getSelections,
        Func<WorkPassStop?> limit,
        Func<Task<WorkDispatch?>> next,
        Func<WorkBudget> currentBudget,
        Func<WorkDispatch, Task<WorkUnitOutcome>> launchExecute,
        Func<WorkDispatch, WorkUnitOutcome, Task> processOutcome,
        CancellationToken token)
    {
        var coalescer = host.Coalescer;
        var inFlight = new List<InFlightUnit>(initialWindowLimit);
        var inFlightSources = new HashSet<string>(StringComparer.Ordinal);
        long reservedMemory = 0;
        bool stopFilling = false;

        void Launch(WorkDispatch item)
        {
            IDisposable? producer = coalescer?.EnterProducer();
            Task<WorkUnitOutcome> task;
            try
            {
                task = launchExecute(item);
            }
            catch
            {
                producer?.Dispose();
                throw;
            }
            inFlight.Add(new(item, task, producer, item.Work.Estimate.MemoryBytes));
            inFlightSources.Add(item.Work.Source);
            reservedMemory = checked(reservedMemory + item.Work.Estimate.MemoryBytes);
        }

        async Task FillWindowAsync()
        {
            int targetLimit = Math.Min(initialWindowLimit, ResolveTextConcurrency(host));
            int claimRetries = 0;
            while (!stopFilling
                && !token.IsCancellationRequested
                && inFlight.Count < targetLimit
                && getSelections() + inFlight.Count < options.MaxSelections
                && limit() is null
                && host.CanExecute())
            {
                var windowBudget = currentBudget();
                var candidate = await next().ConfigureAwait(false);
                if (candidate is null)
                {
                    stopFilling = true;
                    break;
                }
                if (candidate.Route != WorkDispatchRoute.Text)
                {
                    // Preserve cross-route fairness and Media rotation: drain this Text
                    // window and release the inference turn so Media runs next.
                    stopFilling = true;
                    break;
                }
                if (inFlightSources.Contains(candidate.Work.Source))
                {
                    if ((coalescer is not null && coalescer.WaitingProducers >= inFlight.Count) || claimRetries >= MaxInFlightClaimRetries)
                    {
                        break;
                    }
                    claimRetries++;
                    await Task.WhenAny(inFlight.Select(static u => (Task)u.Task).Append(Task.Delay(InFlightClaimRetryDelay, token))).ConfigureAwait(false);
                    if (inFlight.Any(static u => u.Task.IsCompleted))
                    {
                        break;
                    }
                    continue;
                }
                claimRetries = 0;
                if (inFlight.Count > 0 && reservedMemory + candidate.Work.Estimate.MemoryBytes > windowBudget.MemoryBytes)
                {
                    break;
                }
                Launch(candidate);
            }
        }

        ExceptionDispatchInfo? firstFailure = null;
        try
        {
            using (coalescer?.BeginFilling())
            {
                Launch(first);
                await FillWindowAsync().ConfigureAwait(false);
            }

            while (inFlight.Count > 0)
            {
                await Task.WhenAny(inFlight.Select(static u => (Task)u.Task)).ConfigureAwait(false);

                using (coalescer?.BeginFilling())
                {
                    for (int i = inFlight.Count - 1; i >= 0; i--)
                    {
                        var unit = inFlight[i];
                        if (!unit.Task.IsCompleted)
                        {
                            continue;
                        }
                        inFlight.RemoveAt(i);
                        inFlightSources.Remove(unit.Dispatch.Work.Source);
                        reservedMemory = Math.Max(0, reservedMemory - unit.MemoryBytes);
                        unit.Producer?.Dispose();

                        try
                        {
                            var outcome = await unit.Task.ConfigureAwait(false);
                            if (firstFailure is null && !token.IsCancellationRequested)
                            {
                                await processOutcome(unit.Dispatch, outcome).ConfigureAwait(false);
                            }
                        }
                        catch (Exception ex)
                        {
                            firstFailure ??= ExceptionDispatchInfo.Capture(ex);
                        }
                    }

                    if (firstFailure is null && !token.IsCancellationRequested && !stopFilling)
                    {
                        await FillWindowAsync().ConfigureAwait(false);
                    }
                }

                if (firstFailure is not null || token.IsCancellationRequested)
                {
                    break;
                }
            }
        }
        finally
        {
            if (inFlight.Count > 0)
            {
                foreach (var remaining in inFlight)
                {
                    try
                    {
                        await remaining.Task.ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        firstFailure ??= ExceptionDispatchInfo.Capture(ex);
                    }
                    finally
                    {
                        remaining.Producer?.Dispose();
                    }
                }
                inFlight.Clear();
            }
        }

        firstFailure?.Throw();
        token.ThrowIfCancellationRequested();
    }
}
