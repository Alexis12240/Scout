using System.Diagnostics;
using System.Threading.Channels;

namespace Scout.Core;

public enum InferenceTextKind { Document, Query, Code, Similarity }
public enum InferenceMediaKind { Image, Audio }
public sealed record InferenceProfile(string Id, int Dimension, string? MediaProfileId = null);
public sealed record InferenceMetrics(TimeSpan Startup, TimeSpan Request, int Inputs, int NativeDimension, long? PromptTokens);
public sealed record InferenceMediaBatch(string ProfileId, float[][] Vectors, InferenceMetrics Metrics);

/// <summary>The coordinator owns this runtime. Each method runs under the process
/// inference admission; disposal occurs only after all admitted calls have drained.</summary>
public interface IInferenceRuntime : IAsyncDisposable
{
    Task<InferenceProfile> ProfileAsync(CancellationToken token);
    Task<float[][]> TextAsync(string[] texts, InferenceTextKind kind, CancellationToken token);
    Task<InferenceMediaBatch> MediaAsync(byte[] bytes, InferenceMediaKind kind, CancellationToken token);
}

public sealed record InferenceCoordinatorSnapshot(int Active, int Waiting, long Completed, long Cancelled,
    long Failed, long Rejected, bool Closing, string? LastFailureClass, double LastQueueMilliseconds,
    double LastRunMilliseconds, long BufferedBytes);

/// <summary>Typed, bounded owner of one model session. The ingress bound includes
/// requests waiting for the shared supervisor, so consuming the channel cannot hide
/// an unbounded second queue. All requests enter that supervisor exactly once:
/// interactive priority and global inference exclusivity remain authoritative.
/// Inputs are captured at admission; diagnostics retain no input or failure message.</summary>
public sealed class InferenceCoordinator : IDisposable, IAsyncDisposable
{
    public const int MaximumTextCharacters = 16000;
    public const int MaximumTextBatchSize = 64;
    public const int MaximumMediaBytes = 16 * 1024 * 1024;
    readonly object gate = new();
    readonly IInferenceRuntime runtime;
    readonly BackendOrchestrator supervisor;
    readonly int dimension, capacity;
    readonly long maximumBufferedBytes, interactiveBytes;
    readonly Channel<Command> requests;
    readonly CancellationTokenSource lifetime = new();
    readonly TaskCompletionSource drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource cancellationSent = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly Task completion;
    InferenceProfile? profile;
    int pending, active;
    long completed, cancelled, failed, rejected;
    long bufferedBytes;
    bool closing;
    string? failureClass;
    double queueMilliseconds, runMilliseconds;

    public InferenceCoordinator(IInferenceRuntime runtime, int dimension, BackendOrchestrator? supervisor = null, int capacity = 32,
        long maximumBufferedBytes = 64 * 1024 * 1024,CoordinatorHealthSupervisor? health=null)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        if (dimension < 1 || capacity < 1 || capacity == int.MaxValue) throw new ArgumentOutOfRangeException(nameof(capacity));
        long perTextBytes = 2L * MaximumTextCharacters + (long)dimension * sizeof(float);
        if (perTextBytes > long.MaxValue / MaximumTextBatchSize)
            throw new ArgumentOutOfRangeException(nameof(dimension));
        long interactiveBudget = (long)MaximumTextBatchSize * perTextBytes;
        if (maximumBufferedBytes < 1 || maximumBufferedBytes > long.MaxValue - interactiveBudget)
            throw new ArgumentOutOfRangeException(nameof(maximumBufferedBytes));
        Health=health??new();
        this.runtime = runtime; this.dimension = dimension; this.supervisor = supervisor ?? BackendOrchestrator.Process; this.capacity = capacity;
        this.maximumBufferedBytes = maximumBufferedBytes; interactiveBytes = interactiveBudget;
        requests = Channel.CreateBounded<Command>(new BoundedChannelOptions(capacity + 1)
        { SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait, AllowSynchronousContinuations = false });
        completion = PumpAsync();
    }

    public CoordinatorHealthSupervisor Health {get;}
    public InferenceProfile? Profile { get { lock (gate) return profile; } }
    public Task Completion => completion;
    public InferenceCoordinatorSnapshot Snapshot
    {
        get { lock (gate) return new(active, pending - active, completed, cancelled, failed, rejected,
            closing, failureClass, queueMilliseconds, runMilliseconds, bufferedBytes); }
    }

    public Task<InferenceProfile> ProfileAsync(CancellationToken token = default)
        => Post<InferenceProfile>(BackendWorkKind.Query, new(), () => new ProfileCommand(token), token);

    public Task<float[][]> TextAsync(string[] texts, InferenceTextKind kind, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(texts);
        if (!Enum.IsDefined(kind) || texts.Length is < 1 or > MaximumTextBatchSize)
            throw new ArgumentException("El lote de inferencia no cumple el contrato de entrada.");
        var captured = (string[])texts.Clone();
        if (captured.Any(text => text is null || text.Length > MaximumTextCharacters))
            throw new ArgumentException("El lote de inferencia no cumple el contrato de entrada.");
        var work = kind == InferenceTextKind.Document ? BackendWorkKind.Text : BackendWorkKind.Query;
        var cost = new WorkCostEstimate(MemoryBytes: checked(captured.Sum(text => 2L * text.Length) + captured.Length * (long)dimension * sizeof(float)));
        return Post<float[][]>(work, cost, () => new TextCommand(captured, kind, cost, token), token);
    }

    public Task<InferenceMediaBatch> MediaAsync(byte[] bytes, InferenceMediaKind kind, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (!Enum.IsDefined(kind) || bytes.Length is < 12 or > MaximumMediaBytes)
            throw new ArgumentException("El derivado multimedia no cumple el contrato de entrada.");
        // Account for the producer buffer and the immutable owned snapshot.
        var cost = new WorkCostEstimate(MemoryBytes: checked(2L * bytes.Length + (long)dimension * sizeof(float)));
        return Post<InferenceMediaBatch>(BackendWorkKind.Media, cost, () => new MediaCommand((byte[])bytes.Clone(), kind, cost, token), token);
    }

    Task<T> Post<T>(BackendWorkKind kind, WorkCostEstimate cost, Func<Command<T>> create, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closing, this);
            // Reserve one slot for an interactive request even if indexing fills its lane.
            if (pending >= capacity + (kind == BackendWorkKind.Query ? 1 : 0))
            { rejected++; throw new InvalidOperationException("La cola de inferencia está llena; el trabajo durable continúa pendiente."); }
            long limit = maximumBufferedBytes + (kind == BackendWorkKind.Query ? interactiveBytes : 0);
            if (cost.MemoryBytes > limit - bufferedBytes)
            { rejected++; throw new BackendResourceBudgetException(); }
            var command = create();
            if (!requests.Writer.TryWrite(command))
            { rejected++; throw new InvalidOperationException("La cola de inferencia no admite más trabajo."); }
            pending++;
            bufferedBytes += cost.MemoryBytes;
            return command.Result.Task;
        }
    }

    async Task PumpAsync()
    {
        await foreach (var command in requests.Reader.ReadAllAsync().ConfigureAwait(false))
            _ = ExecuteAsync(command);
        await drained.Task.ConfigureAwait(false);
        await cancellationSent.Task.ConfigureAwait(false);
        try { await runtime.DisposeAsync().ConfigureAwait(false); }
        catch (Exception error) { lock (gate) { failed++; failureClass = error.GetType().Name; } throw; }
        finally { lifetime.Dispose(); }
    }

    async Task ExecuteAsync(Command command)
    {
        bool entered = false;
        bool acquired = false;
        long started = 0;
        CoordinatorHealthSupervisor.Operation? health = null;
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(command.Token, lifetime.Token);
            using var admission = await supervisor.AcquireAsync(command.Kind, command.Cost, linked.Token).ConfigureAwait(false);
            acquired = true;
            health=Health.Begin(command switch{ProfileCommand=>ScoutComponent.InferenceProfile,TextCommand=>ScoutComponent.InferenceText,_=>ScoutComponent.InferenceMedia});
            started = Stopwatch.GetTimestamp();
            lock (gate) { active++; entered = true; queueMilliseconds = Stopwatch.GetElapsedTime(command.Queued).TotalMilliseconds; }
            try
            {
                linked.Token.ThrowIfCancellationRequested();
                await command.ExecuteAsync(this, linked.Token).ConfigureAwait(false);
                linked.Token.ThrowIfCancellationRequested();
            }
            catch (Exception error) { admission.Fail(error); throw; }
        }
        catch (OperationCanceledException error)
            when (command.Token.IsCancellationRequested || lifetime.IsCancellationRequested || (!acquired && supervisor.Snapshot.Closing))
        {
            command.Error = error;
            command.Cancelled = true;
        }
        catch (Exception error) { command.Error = error; }
        finally
        {
            lock (gate)
            {
                // Closing and result completion share this linearization point.
                // A backend that ignores cancellation cannot publish through a
                // retirement that won the lock after its last token check.
                if (command.Error is null && (closing || command.Token.IsCancellationRequested))
                { command.Error = new OperationCanceledException(); command.Cancelled = true; }
                if (entered) { active--; runMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds; }
                if (command.Cancelled) cancelled++;
                else if (command.Error is not null) { failed++; failureClass = command.Error.GetType().Name; }
                else completed++;
                pending--;
                bufferedBytes -= command.Cost.MemoryBytes;
                if (closing && pending == 0) drained.TrySetResult();
            }
            if(command.Cancelled)health?.Cancel();else if(command.Error is {} error)health?.Fail(error);else health?.Succeed();
            command.Finish();
        }
    }

    async Task<InferenceProfile> VerifyProfileAsync(CancellationToken token)
    {
        var candidate = await runtime.ProfileAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (candidate is null || string.IsNullOrWhiteSpace(candidate.Id) || candidate.Dimension != dimension)
            throw new InvalidDataException("Perfil o dimensión del motor inválidos.");
        lock (gate)
        {
            if (closing) throw new OperationCanceledException(token);
            if (profile is not null && profile != candidate)
                throw new InvalidDataException("El perfil del motor cambió durante la sesión; no se mezclarán vectores.");
            return profile ??= candidate;
        }
    }

    Task<InferenceProfile> EnsureProfileAsync(CancellationToken token)
        => Profile is { } current ? Task.FromResult(current) : VerifyProfileAsync(token);

    void ValidateVectors(float[][] vectors, int count)
    {
        if (vectors is null || vectors.Length != count || vectors.Any(vector => vector is null || vector.Length != dimension
            || vector.Any(value => !float.IsFinite(value)) || vector.All(value => value == 0)))
            throw new InvalidDataException("El motor devolvió vectores inválidos.");
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (closing) return;
            closing = true; requests.Writer.TryComplete();
            if (pending == 0) drained.TrySetResult();
        }
        // Callbacks may reenter the coordinator, so never cancel under its lock.
        try { lifetime.Cancel(); }
        catch (AggregateException error) { lock (gate) { failed++; failureClass = error.GetType().Name; } }
        finally { cancellationSent.TrySetResult(); }
    }

    public ValueTask DisposeAsync() { Dispose(); return new(completion); }

    abstract class Command(BackendWorkKind kind, WorkCostEstimate cost, CancellationToken token)
    {
        internal readonly BackendWorkKind Kind = kind;
        internal readonly WorkCostEstimate Cost = cost;
        internal readonly CancellationToken Token = token;
        internal readonly long Queued = Stopwatch.GetTimestamp();
        internal Exception? Error;
        internal bool Cancelled;
        internal abstract Task ExecuteAsync(InferenceCoordinator owner, CancellationToken token);
        internal abstract void Finish();
    }

    abstract class Command<T>(BackendWorkKind kind, WorkCostEstimate cost, CancellationToken token) : Command(kind, cost, token)
    {
        internal readonly TaskCompletionSource<T> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected T Value = default!;
        internal override void Finish()
        {
            if (Cancelled) Result.TrySetCanceled(Token.IsCancellationRequested ? Token : new CancellationToken(true));
            else if (Error is not null) Result.TrySetException(Error);
            else Result.TrySetResult(Value);
        }
    }

    sealed class ProfileCommand(CancellationToken token) : Command<InferenceProfile>(BackendWorkKind.Query, new(), token)
    {
        internal override async Task ExecuteAsync(InferenceCoordinator owner, CancellationToken token)
            => Value = await owner.VerifyProfileAsync(token).ConfigureAwait(false);
    }

    sealed class TextCommand(string[] texts, InferenceTextKind inputKind, WorkCostEstimate cost, CancellationToken token)
        : Command<float[][]>(inputKind == InferenceTextKind.Document ? BackendWorkKind.Text : BackendWorkKind.Query, cost, token)
    {
        internal override async Task ExecuteAsync(InferenceCoordinator owner, CancellationToken token)
        {
            await owner.EnsureProfileAsync(token).ConfigureAwait(false);
            var vectors = await owner.runtime.TextAsync(texts, inputKind, token).ConfigureAwait(false);
            owner.ValidateVectors(vectors, texts.Length); Value = vectors;
        }
    }

    sealed class MediaCommand(byte[] bytes, InferenceMediaKind inputKind, WorkCostEstimate cost, CancellationToken token)
        : Command<InferenceMediaBatch>(BackendWorkKind.Media, cost, token)
    {
        internal override async Task ExecuteAsync(InferenceCoordinator owner, CancellationToken token)
        {
            var profile = await owner.EnsureProfileAsync(token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(profile.MediaProfileId)) throw new NotSupportedException("La sesión no declara un perfil multimedia.");
            var batch = await owner.runtime.MediaAsync(bytes, inputKind, token).ConfigureAwait(false);
            if (batch is null || batch.ProfileId != profile.MediaProfileId || batch.Metrics is null || batch.Metrics.Inputs != 1
                || batch.Metrics.Request < TimeSpan.Zero || batch.Metrics.Startup < TimeSpan.Zero)
                throw new InvalidDataException("El motor devolvió un contrato multimedia incompatible.");
            owner.ValidateVectors(batch.Vectors, 1); Value = batch;
        }
    }
}
