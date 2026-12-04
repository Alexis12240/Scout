using Scout;
using Scout.Core;

internal static partial class Program
{
    static BackendOrchestrator InferenceSupervisor() => new(governor: new ResourceGovernor(
        () => new(2, 8, 1024 * 1024, 1024 * 1024, 0, "inference fixture"),
        () => new(2, 512L * 1024 * 1024, long.MaxValue, long.MaxValue, long.MaxValue)));
    static async Task Eventually(Func<bool> condition)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        while (!condition()) await Task.Delay(5, deadline.Token);
    }
    static async Task Fails<T>(Func<Task> operation, string label) where T : Exception
    {
        try { await operation().WaitAsync(TimeSpan.FromSeconds(4)); }
        catch (T) { Check(true, label); return; }
        throw new Exception(label);
    }

    static async Task RunInferenceCoordinationChecks(string directory)
    {
        using (var supervisor = InferenceSupervisor())
        {
            using var blocker = await supervisor.AcquireAsync(BackendWorkKind.Text);
            var adapter = new CoordinatedAdapter();
            await using var session = new SemanticEngineSession(Options("LlamaCpp"), directory, adapter, supervisor, capacity: 1);
            string[] input = ["captured document"];
            var document = session.Embed(input, "document", default); input[0] = "mutated later";
            var query = session.Embed(["interactive query"], "query", default);
            await Fails<InvalidOperationException>(() => session.Embed(["over capacity"], "query", default), "inference capacity includes waiting supervisor requests and one reserved query slot");
            await Eventually(() => supervisor.Snapshot.Waiting == 2);
            Check(session.Coordination is { Active: 0, Waiting: 2, Rejected: 1 } && session.RequestActive,
                "inference exposes queued ownership before the runtime starts");
            blocker.Dispose(); await Task.WhenAll(document, query).WaitAsync(TimeSpan.FromSeconds(4));
            Check(adapter.Inputs.SequenceEqual(new[] { "interactive query", "captured document" }),
                "interactive inference overtakes indexing through the single shared supervisor and snapshots producer input");
            Check(adapter.MaximumConcurrent == 1 && adapter.InfoCalls == 1 && session.Coordination is { Active: 0, Waiting: 0, Completed: 2, BufferedBytes: 0 },
                "one profile owner serializes the runtime without nested inference admission or leaked input reservations");
        }
        using (var supervisor = InferenceSupervisor())
        {
            using var blocker = await supervisor.AcquireAsync(BackendWorkKind.Text);
            var adapter = new CoordinatedAdapter();
            await using var session = new SemanticEngineSession(Options("LlamaCpp"), directory, adapter, supervisor);
            using var cancellation = new CancellationTokenSource();
            var abandoned = session.Embed(["obsolete"], "document", cancellation.Token);
            var valid = session.Embed(["still current"], "query", default);
            await Eventually(() => supervisor.Snapshot.Waiting == 2); cancellation.Cancel();
            await Fails<OperationCanceledException>(() => abandoned, "queued inference cancellation releases only the canceled request");
            Check(adapter.Inputs.Count == 0 && supervisor.Snapshot.Active == 1, "queued cancellation cannot release another owner's running supervisor reservation");
            blocker.Dispose(); await valid.WaitAsync(TimeSpan.FromSeconds(4));
            Check(adapter.Inputs.SequenceEqual(new[] { "still current" }) && session.Coordination is { Cancelled: 1, Failed: 0, Waiting: 0 },
                "obsolete queued input never reaches the model and its successor remains usable");
        }
        using (var supervisor = InferenceSupervisor())
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var adapter = new CoordinatedAdapter { Entered = entered, Release = release };
            var session = new SemanticEngineSession(Options("LlamaCpp"), directory, adapter, supervisor);
            var request = session.Embed(["noncooperative native boundary"], "query", default);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(4)); session.Dispose();
            var retirement = session.DisposeAsync().AsTask();
            Check(!retirement.IsCompleted && !adapter.Disposed && session.Coordination is { Active: 1, Closing: true },
                "retirement keeps the adapter and reservation alive until the physical request drains");
            await Fails<ObjectDisposedException>(() => session.Info(default), "a closing inference session rejects replacement work");
            release.SetResult();
            await Fails<OperationCanceledException>(() => request, "a result returned after retirement loses publication authority");
            await retirement.WaitAsync(TimeSpan.FromSeconds(4)); session.Dispose();
            Check(adapter.Disposals == 1 && !adapter.DisposedDuringRequest && session.Coordination is { Active: 0, Waiting: 0, Cancelled: 1 },
                "asynchronous retirement disposes the owned runtime exactly once after cancellation drains");
        }
        using (var supervisor = InferenceSupervisor())
        {
            var adapter = new CoordinatedAdapter { Error = new OperationCanceledException("private model deadline text") };
            await using var session = new SemanticEngineSession(Options("LlamaCpp"), directory, adapter, supervisor);
            await Fails<OperationCanceledException>(() => session.Embed(["private query text"], "query", default),
                "model-local cancellation propagates as failure while the caller token remains current");
            Check(session.Coordination is { Failed: 1, Cancelled: 0, LastFailureClass: "OperationCanceledException" }
                && !session.Coordination.ToString().Contains("private"), "inference health distinguishes model deadlines from user cancellation without retaining private messages");
            adapter.Error = null;
            await session.Embed(["retry within same verified profile"], "query", default);
            Check(adapter.InfoCalls == 1 && session.Coordination.Completed == 1, "a failed model request does not poison the verified session queue");
        }
        using (var supervisor = InferenceSupervisor())
        {
            using var blocker = await supervisor.AcquireAsync(BackendWorkKind.Text);
            var adapter = new CoordinatedAdapter();
            await using var session = new SemanticEngineSession(Options("LlamaCpp"), directory, adapter, supervisor);
            byte[] input = Enumerable.Repeat((byte)7, 12).ToArray();
            var media = session.EmbedMedia(input, NativeMediaKind.Image, default); input[0] = 99;
            blocker.Dispose(); var accepted = await media.WaitAsync(TimeSpan.FromSeconds(4));
            Check(adapter.MediaFirstByte == 7 && accepted.ProfileId == adapter.MediaProfile,
                "multimedia inference owns a copied payload and validates its separate declared profile");
            adapter.MediaOverride = "wrong-profile";
            await Fails<InvalidDataException>(() => session.EmbedMedia(input, NativeMediaKind.Audio, default), "a media result with another profile cannot reach publication");
            adapter.MediaOverride = null; adapter.BadVectors = true;
            await Fails<InvalidDataException>(() => session.EmbedMedia(input, NativeMediaKind.Image, default), "zero or nonfinite multimedia vectors are rejected before persistence");
            adapter.BadVectors = false; adapter.Profile = "changed-model";
            await Fails<InvalidDataException>(() => session.Info(default), "the coordinator rejects profile drift without replacing the original profile");
            Check(session.ActiveProfile == "coordinated-profile", "failed re-verification leaves the previous verified store identity intact");
        }
        using (var supervisor = InferenceSupervisor())
        {
            using var blocker = await supervisor.AcquireAsync(BackendWorkKind.Text);
            var runtime = new CoordinatedRuntime();
            await using var coordinator = new InferenceCoordinator(runtime, 256, supervisor, maximumBufferedBytes: 2100);
            var media = coordinator.MediaAsync(new byte[500], InferenceMediaKind.Image);
            await Fails<BackendResourceBudgetException>(() => coordinator.MediaAsync(new byte[500], InferenceMediaKind.Image),
                "the ingress byte limit rejects additional media before cloning even while supervisor admission waits");
            var query = coordinator.TextAsync(["q"], InferenceTextKind.Query);
            Check(coordinator.Snapshot.BufferedBytes == 3050, "the bounded interactive reserve remains available when media fills the background ingress budget");
            blocker.Dispose(); await Task.WhenAll(media, query).WaitAsync(TimeSpan.FromSeconds(4));
            Check(coordinator.Snapshot.BufferedBytes == 0, "all ingress byte reservations return after success");
        }
        using (var supervisor = InferenceSupervisor())
        {
            for (int i = 0; i < 100; i++)
            {
                var runtime = new CoordinatedRuntime();
                var coordinator = new InferenceCoordinator(runtime, 256, supervisor);
                await Task.WhenAll(Task.Run(coordinator.Dispose), Task.Run(coordinator.Dispose));
                await coordinator.DisposeAsync();
                if (runtime.Disposals != 1) throw new Exception("Duplicate runtime disposal");
            }
            Check(true, "concurrent idle closure cannot dispose its cancellation source before cancellation is sent");
        }
        using (var supervisor = InferenceSupervisor())
        {
            var runtime = new CoordinatedRuntime();
            await using var coordinator = new InferenceCoordinator(runtime, 256, supervisor);
            var batch64 = await coordinator.TextAsync(Enumerable.Range(0, 64).Select(i => $"chunk-{i}").ToArray(), InferenceTextKind.Document);
            Check(batch64.Length == 64 && InferenceCoordinator.MaximumTextBatchSize == 64,
                "InferenceCoordinator admits up to 64 coalesced texts cleanly for AIMD mega-batches");
            await Fails<ArgumentException>(() => coordinator.TextAsync(Enumerable.Repeat("x", 65).ToArray(), InferenceTextKind.Document),
                "InferenceCoordinator rejects text batches larger than 64");
        }
    }

    sealed class CoordinatedAdapter : ISemanticEngineAdapter
    {
        internal string Profile = "coordinated-profile";
        internal string? MediaOverride;
        internal Exception? Error;
        internal bool BadVectors, DisposedDuringRequest;
        internal int InfoCalls, Disposals, Active, MaximumConcurrent;
        internal byte MediaFirstByte;
        internal readonly List<string> Inputs = [];
        internal TaskCompletionSource? Entered, Release;
        internal bool Disposed => Disposals != 0;
        public string? MediaProfile => Profile + "|separate-media";
        public Action<string>? Progress { set { } }
        public string DeviceDescription => "fixture";
        public Task<SemanticEngineInfo> Info(CancellationToken token) { InfoCalls++; return Task.FromResult(new SemanticEngineInfo(Profile, 256)); }
        public async Task<float[][]> Embed(string[] texts, string kind, CancellationToken token)
        {
            Active++; MaximumConcurrent = Math.Max(MaximumConcurrent, Active);
            try
            {
                Inputs.AddRange(texts); Entered?.TrySetResult();
                if (Release is not null) await Release.Task;
                if (Error is not null) throw Error;
                return texts.Select(_ => Vector()).ToArray();
            }
            finally { Active--; }
        }
        public Task<EmbeddingBatch> EmbedMedia(byte[] bytes, NativeMediaKind kind, CancellationToken token)
        {
            MediaFirstByte = bytes[0];
            return Task.FromResult(new EmbeddingBatch(MediaOverride ?? MediaProfile!, [BadVectors ? new float[256] : Vector()],
                new(TimeSpan.Zero, TimeSpan.FromMilliseconds(1), 1, 768, null)));
        }
        public void Dispose() { DisposedDuringRequest |= Active > 0; Disposals++; }
    }

    sealed class CoordinatedRuntime : IInferenceRuntime
    {
        internal int Disposals;
        public Task<InferenceProfile> ProfileAsync(CancellationToken token) => Task.FromResult(new InferenceProfile("core", 256, "core-media"));
        public Task<float[][]> TextAsync(string[] texts, InferenceTextKind kind, CancellationToken token) => Task.FromResult(texts.Select(_ => Vector()).ToArray());
        public Task<InferenceMediaBatch> MediaAsync(byte[] bytes, InferenceMediaKind kind, CancellationToken token)
            => Task.FromResult(new InferenceMediaBatch("core-media", [Vector()], new(TimeSpan.Zero, TimeSpan.Zero, 1, 768, null)));
        public ValueTask DisposeAsync() { Disposals++; return ValueTask.CompletedTask; }
    }
}
