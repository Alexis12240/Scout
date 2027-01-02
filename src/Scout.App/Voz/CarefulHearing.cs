using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;

namespace Scout;

/// <summary>Hears a finished phrase again with a larger engine, in a llama.cpp server of its own that only this computer and
/// only Scout can reach. The sound stays in memory. Without its model, or if it is late or fails, dictation goes on as before.</summary>
internal sealed class CarefulHearing(Func<ModelStore> models, string? device = null) : IAsyncDisposable
{
    /// <summary>After the person has stopped speaking, how much longer the order may take because of it.</summary>
    internal TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(2.5);
    const long MemoryLimitBytes = 6L * 1024 * 1024 * 1024;
    // It works for a second or two and somebody is waiting: the threads limit it, not a cap that would stop it halfway.
    const int Threads = 4, CpuPercent = 100, MostSeconds = 30, SampleRate = PcmAudioResampler.TargetSampleRate;
    /// <summary>Half a second of silence before the phrase: with a low voice in a room with noise it mistakes fewer words.</summary>
    internal const int LeadIn = SampleRate / 2;
    /// <summary>Late or not, it is left to finish up to here: how long it really takes goes in the report.</summary>
    static readonly TimeSpan Given = TimeSpan.FromSeconds(12);
    /// <summary>After being late this many times in a row, only what is already there is used, until it is on time again.</summary>
    const int LateToHurry = 2;
    static readonly TimeSpan Hurried = TimeSpan.FromMilliseconds(400);
    /// <summary>Plugged in and on the graphics card it waits longer for the next dictation: loading it again took 19 s on a computer.</summary>
    static readonly TimeSpan UnusedPluggedIn = TimeSpan.FromMinutes(20);
    static readonly TimeSpan Unused = TimeSpan.FromMinutes(5), StartLimit = TimeSpan.FromSeconds(90), RestAfterFailure = TimeSpan.FromMinutes(2), RestWhenSlow = TimeSpan.FromHours(6);
    static readonly HttpClient Client = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = Timeout.InfiniteTimeSpan };

    const string TooSlow = "careful_too_slow";
    readonly SemaphoreSlim gate = new(1, 1);
    readonly CancellationTokenSource lifetime = new();
    OwnedLlamaProcess? server;
    Timer? idle;
    string address = "", key = "";
    volatile bool ready;
    /// <summary>Loaded only because Scout came out, and nobody spoke: it is almost 3 GB, for a dictation that did not come.</summary>
    internal TimeSpan UnusedAhead { get; init; } = TimeSpan.FromMinutes(1);
    long restUntil;
    int late;
    Hearing? current;
    string? fastest; // What it runs on, once found: asking takes about as long as loading.

    /// <summary>What it runs on: "none" is the processor.</summary>
    internal string? Device { get; private set; }
    internal bool Ready => ready && server is { HasExited: false };
    /// <summary>For the report: why a phrase was not heard again. When it is ready, it was late or the phrase too long.</summary>
    internal string State => Ready ? "late-" + (Device == "none" ? "processor" : Device) : state;
    volatile string state = "not-loaded";
    internal int? ProcessId => server?.Id;

    /// <summary>Loads it while the person speaks. It takes seconds, so it is not waited for.</summary>
    internal void Prepare() => _ = Task.Run(() => PrepareAsync(lifetime.Token));

    /// <summary>In case the person is going to speak. It moves more than 2 GB to the graphics card, which stops the glass of the
    /// bar that has just come out: it waits until nobody touches anything, and if Scout leaves before, it is not loaded.</summary>
    internal void PrepareAtRest() => _ = Task.Run(async () =>
    {
        try
        {
            if (Ready || await ForegroundUse.RestAsync(lifetime.Token).ConfigureAwait(false))
            {
                await PrepareAsync(lifetime.Token, ahead: true).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException)
        {
            // Scout is closing.
        }
    });

    /// <param name="ahead">In case somebody speaks: it neither stays as long nor lengthens what was left.</param>
    internal async Task<bool> PrepareAsync(CancellationToken token, bool ahead = false)
    {
        try
        {
            await gate.WaitAsync(token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException)
        {
            return false;
        }

        try
        {
            if (Ready)
            {
                if (!ahead)
                {
                    KeepLoaded(Unused);
                }

                return true;
            }

            if (Environment.TickCount64 < restUntil)
            {
                return false;
            }

            var store = models();
            if (!store.Installed(ModelCatalog.CarefulHearing))
            {
                state = "not-downloaded";
                return false;
            }

            await StopAsync().ConfigureAwait(false);
            state = "loading";
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
            limit.CancelAfter(StartLimit);
            await StartAsync(store, limit.Token).ConfigureAwait(false);
            KeepLoaded(ahead ? UnusedAhead : Unused);
            return true;
        }
        catch (Exception error)
        {
            await StopAsync().ConfigureAwait(false);
            state = error.Message == TooSlow ? "too-slow" : "failed";
            if (!lifetime.IsCancellationRequested)
            {
                restUntil = Environment.TickCount64 + (long)(error.Message == TooSlow ? RestWhenSlow : RestAfterFailure).TotalMilliseconds;
                _ = FailureLog.Record(error, "dictation", component: "dictation", stateTransition: "careful-start");
            }

            return false;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Waits while it is loading. False when it is not, or it takes longer.</summary>
    internal async Task<bool> LoadedAsync(TimeSpan limit, CancellationToken token)
    {
        server?.Attend(); // Somebody waits for it.
        for (var clock = Stopwatch.StartNew(); !Ready && state == "loading" && clock.Elapsed < limit;)
        {
            await Task.Delay(50, token).ConfigureAwait(false);
        }

        return Ready;
    }

    /// <summary>A phrase that is being heard again.</summary>
    internal sealed class Hearing(CancellationTokenSource stop)
    {
        internal Task<string?> Text { get; set; } = Task.FromResult<string?>(null);
        internal void Stop()
        {
            try { stop.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }

    /// <summary>Begins to hear a phrase, and leaves the one before. Null when it is not loaded or the phrase is too long.
    /// The samples are copied before it returns.</summary>
    internal Hearing? Begin(float[] samples)
    {
        if (!Ready || samples.Length is 0 or > MostSeconds * SampleRate)
        {
            return null;
        }

        var stop = new CancellationTokenSource();
        var next = new Hearing(stop);
        Interlocked.Exchange(ref current, next)?.Stop();
        next.Text = RunAsync();
        return next;

        async Task<string?> RunAsync()
        {
            var clock = Stopwatch.StartNew();
            var running = server;
            running?.Attend();
            try
            {
                string? text = await AskAsync(samples, Given, stop.Token).ConfigureAwait(false);
                if (!stop.IsCancellationRequested)
                {
                    Record("careful-took", clock.ElapsedMilliseconds, FormattableString.Invariant($"{Device}-{samples.Length / (double)SampleRate:0.0}s"));
                }

                return text;
            }
            finally
            {
                // The next phrase may already be waiting.
                if (ReferenceEquals(Volatile.Read(ref current), next))
                {
                    running?.Yield();
                }

                stop.Dispose();
            }
        }
    }

    /// <summary>What it heard, or null when it is not there in time.</summary>
    internal async Task<string?> AnswerAsync(Hearing? hearing, CancellationToken token)
    {
        if (hearing is null)
        {
            return null;
        }

        try
        {
            string? text = await hearing.Text.WaitAsync(Volatile.Read(ref late) >= LateToHurry ? Hurried : Patience, token).ConfigureAwait(false);
            Volatile.Write(ref late, 0);
            return text;
        }
        catch (TimeoutException)
        {
            Interlocked.Increment(ref late);
            return null;
        }
        catch (OperationCanceledException)
        {
            hearing.Stop();
            return null;
        }
    }

    internal Task<string?> HearAsync(float[] samples, CancellationToken token) => AnswerAsync(Begin(samples), token);

    static void Record(string moment, long milliseconds, string? detail) =>
        _ = DiagnosticEventLog.Record(DiagnosticEventLog.Create("dictation", "dictation", moment, detail, elapsedMs: milliseconds), static () => ScoutSettings.DataDirectory);

    async Task<string?> AskAsync(float[] samples, TimeSpan patience, CancellationToken token)
    {
        byte[] sound = Wave(samples); // Before anything is waited for: whoever asked clears theirs.
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
            limit.CancelAfter(patience);
            using var form = new MultipartFormDataContent
            {
                { new StringContent("es"), "language" },
                { new StringContent("0"), "temperature" },
            };
            var file = new ByteArrayContent(sound);
            file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
            form.Add(file, "file", "phrase.wav");
            using var request = new HttpRequestMessage(HttpMethod.Post, address + "/v1/audio/transcriptions") { Content = form };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var response = await Client.SendAsync(request, limit.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var body = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            using var answer = await JsonDocument.ParseAsync(body, default, limit.Token).ConfigureAwait(false);
            KeepLoaded(Unused);
            return answer.RootElement.GetProperty("text").GetString()?.ReplaceLineEndings(" ").Trim();
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException)
        {
            return null;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or InvalidOperationException or System.Collections.Generic.KeyNotFoundException)
        {
            _ = FailureLog.Record(error, "dictation", component: "dictation", stateTransition: "careful-hear");
            return null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sound);
        }
    }

    async Task StartAsync(ModelStore store, CancellationToken token)
    {
        var loading = Stopwatch.StartNew();
        // For the report, by when each thing was done: unpacked, card chosen, begun, its text part (t), read, listening (h) and first answer; and when it was all read ahead from the disk (d).
        var stages = new StringBuilder();
        void Stage(string name) { lock (stages) stages.Append(name).Append(loading.ElapsedMilliseconds).Append('-'); }
        using var failed = CancellationTokenSource.CreateLinkedTokenSource(token);
        var reading = Task.Run(() => { ReadAhead(store.PathOf(ModelCatalog.CarefulHearing), failed.Token); Stage("d"); }, CancellationToken.None);
        try
        {
            await StartAsync(store, loading, stages, Stage, token).ConfigureAwait(false);
        }
        finally
        {
            failed.Cancel();
            await reading.ConfigureAwait(false);
        }
    }

    /// <summary>llama.cpp reads the large file 4 KB at a time, and with the file out of memory that takes ten times what the disk needs.
    /// This reads it before, in large pieces that nobody keeps: Windows has it at hand for a while, in memory that it gives
    /// to whoever asks for it.</summary>
    internal static void ReadAhead(string path, CancellationToken token)
    {
        try
        {
            using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            long length = RandomAccess.GetLength(file), next = 0;
            void Read()
            {
                byte[] piece = GC.AllocateUninitializedArray<byte>(4 << 20);
                for (long at; !token.IsCancellationRequested && (at = Interlocked.Add(ref next, piece.Length) - piece.Length) < length;)
                {
                    RandomAccess.Read(file, piece, at);
                }
            }

            Parallel.Invoke(Read, Read);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or AggregateException)
        {
            // The engine reads it by itself, and says what is wrong if it cannot.
        }
    }

    async Task StartAsync(ModelStore store, Stopwatch loading, StringBuilder stages, Action<string> Stage, CancellationToken token)
    {
        string folder = Unpack(store, token);
        Stage("u");
        string chosen = Device = device ?? (fastest ??= await FastestDeviceAsync(folder, token).ConfigureAwait(false));
        Stage("c");
        int port;
        using (var free = new TcpListener(System.Net.IPAddress.Loopback, 0))
        {
            free.Start();
            port = ((System.Net.IPEndPoint)free.LocalEndpoint).Port;
        }

        key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        address = "http://127.0.0.1:" + port;
        var start = Command(folder);
        start.Environment["LLAMA_API_KEY"] = key; // Not in the arguments, which any program can read.
        foreach (string argument in new[]
        {
            "--model", store.PathOf(ModelCatalog.CarefulHearing.Parts[0]), "--mmproj", store.PathOf(ModelCatalog.CarefulHearing),
            "--host", "127.0.0.1", "--port", port.ToString(), "--device", chosen, "--threads", Math.Min(Threads, Environment.ProcessorCount).ToString(),
            "--ctx-size", "4096", "--parallel", "1", "--offline", "--no-ui"
        })
        {
            start.ArgumentList.Add(argument);
        }

        if (chosen == "none")
        {
            start.ArgumentList.Add("--no-mmproj-offload");
        }
        else
        {
            // The graphics card has its own copy: Windows would keep the file in this process too, almost 2 GB, as long as it lives.
            start.ArgumentList.Add("--load-mode");
            start.ArgumentList.Add("none");
        }

        server = new OwnedLlamaProcess(start, line =>
        {
            if (line.Contains("loading model", StringComparison.Ordinal)) Stage("b");
            else if (line.Contains("threadpool init", StringComparison.Ordinal)) Stage("t");
            else if (line.Contains("loaded multimodal", StringComparison.Ordinal)) Stage("r");
        }, MemoryLimitBytes, CpuPercent);
        server.Yield();
        while (true)
        {
            if (server.HasExited)
            {
                throw new InvalidOperationException("careful_exited");
            }

            try
            {
                using var health = await Client.GetAsync(address + "/health", token).ConfigureAwait(false);
                if (health.IsSuccessStatusCode)
                {
                    break;
                }
            }
            catch (HttpRequestException)
            {
                // Not listening yet.
            }

            await Task.Delay(100, token).ConfigureAwait(false);
        }

        Stage("h");
        // The graphics card prepares its programs on the first use: now, and not with the first phrase.
        await AskAsync(new float[SampleRate], StartLimit, token).ConfigureAwait(false);
        Stage("f");
        // A computer that cannot answer in time would make every order wait for nothing: there, it is not used.
        var clock = Stopwatch.StartNew();
        await AskAsync(new float[3 * SampleRate], StartLimit, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        Record("careful-loaded", loading.ElapsedMilliseconds, FormattableString.Invariant($"{chosen}-3s-in-{clock.ElapsedMilliseconds}ms"));
        lock (stages)
        {
            Record("careful-stages", loading.ElapsedMilliseconds, stages.ToString().TrimEnd('-'));
        }

        if (clock.Elapsed > Patience)
        {
            throw new TimeoutException(TooSlow);
        }

        ready = true;
    }

    /// <summary>The graphics card with its own memory, or the processor.</summary>
    static async Task<string> FastestDeviceAsync(string folder, CancellationToken token)
    {
        var start = Command(folder);
        start.ArgumentList.Add("--list-devices");
        var lines = new StringBuilder();
        await using var probe = new OwnedLlamaProcess(start, line => { lock (lines) if (lines.Length < 65536) lines.AppendLine(line); }, MemoryLimitBytes, CpuPercent);
        await probe.WaitForExitAsync(token).ConfigureAwait(false);
        lock (lines)
        {
            return LlamaPinnedRuntime.SelectNvidiaDevice(LlamaPinnedRuntime.ParseDevices(lines.ToString()), false)?.Id ?? "none";
        }
    }

    static ProcessStartInfo Command(string folder)
    {
        var start = new ProcessStartInfo(Path.Combine(folder, "llama-server.exe"))
        {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string name in start.Environment.Keys.Where(name => name.StartsWith("LLAMA_", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            start.Environment.Remove(name);
        }

        return start;
    }

    static string FolderOf(ModelStore store) => Path.Combine(store.Directory, ModelCatalog.CarefulHearing.Parts[1].Id);

    /// <summary>The programs as they come in the verified download: what is missing or was changed is written again, and any
    /// other library in the folder is removed, because they would load it.</summary>
    static string Unpack(ModelStore store, CancellationToken token)
    {
        string folder = Directory.CreateDirectory(FolderOf(store)).FullName, zip = store.PathOf(ModelCatalog.CarefulHearing.Parts[1]);
        using var held = new FileStream(zip, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!Convert.ToHexString(SHA256.HashData(held)).Equals(ModelCatalog.CarefulHearing.Parts[1].Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("careful_runtime_changed");
        }

        held.Position = 0;
        using var archive = new ZipArchive(held, ZipArchiveMode.Read);
        var wanted = archive.Entries.Where(entry => entry.Name.Length > 0 && entry.Name == entry.FullName
            && (entry.Name == "llama-server.exe" || entry.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))).ToArray();
        foreach (string file in Directory.EnumerateFiles(folder).Where(file => !wanted.Any(entry => entry.Name.Equals(Path.GetFileName(file), StringComparison.OrdinalIgnoreCase))).ToArray())
        {
            File.Delete(file);
        }

        foreach (var entry in wanted)
        {
            token.ThrowIfCancellationRequested();
            string path = Path.Combine(folder, entry.Name);
            using var content = entry.Open();
            byte[] good = SHA256.HashData(content);
            if (File.Exists(path))
            {
                using var present = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (SHA256.HashData(present).AsSpan().SequenceEqual(good))
                {
                    continue;
                }
            }

            entry.ExtractToFile(path, overwrite: true);
        }

        return folder;
    }

    /// <summary>16-bit sound. A quiet voice is raised first, or it would lose detail.</summary>
    internal static byte[] Wave(ReadOnlySpan<float> samples)
    {
        float loudest = 0;
        foreach (float sample in samples)
        {
            loudest = Math.Max(loudest, Math.Abs(sample));
        }

        float gain = loudest is > 0 and < .5f ? Math.Min(20f, .5f / loudest) : 1f;
        byte[] wave = new byte[44 + (LeadIn + samples.Length) * 2];
        Span<byte> head = wave;
        "RIFF"u8.CopyTo(head);
        BinaryPrimitives.WriteInt32LittleEndian(head[4..], wave.Length - 8);
        "WAVEfmt "u8.CopyTo(head[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(head[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(head[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(head[22..], 1);
        BinaryPrimitives.WriteInt32LittleEndian(head[24..], SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(head[28..], SampleRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(head[32..], 2);
        BinaryPrimitives.WriteInt16LittleEndian(head[34..], 16);
        "data"u8.CopyTo(head[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(head[40..], (LeadIn + samples.Length) * 2);
        for (int i = 0; i < samples.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(head[(44 + (LeadIn + i) * 2)..], (short)(Math.Clamp(samples[i] * gain, -1f, 1f) * short.MaxValue));
        }

        return wave;
    }

    /// <summary>It takes memory of the graphics card: after a while without orders it is given back.</summary>
    void KeepLoaded(TimeSpan unused)
    {
        long since = Environment.TickCount64;
        Timer? next = null;
        next = new Timer(_ =>
        {
            // Looked at every minute: unplugged meanwhile, or with a game that needs the graphics card, it goes.
            if (unused >= Unused && Device != "none" && SemanticPower.OnBattery() == false && !GpuContention.Process.Stressed
                && Environment.TickCount64 - since < UnusedPluggedIn.TotalMilliseconds)
            {
                try { next!.Change(TimeSpan.FromMinutes(1), Timeout.InfiniteTimeSpan); }
                catch (ObjectDisposedException) { } // Another dictation counts from now.
                return;
            }

            _ = ReleaseAsync();
        }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        Interlocked.Exchange(ref idle, next)?.Dispose();
        try { next.Change(unused, Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { } // The same.
    }

    /// <summary>Unloads it; the next dictation loads it again.</summary>
    internal async Task ReleaseAsync()
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopAsync().ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Unloads it and removes what was unpacked, before its files are removed.</summary>
    internal async Task RemoveProgramsAsync()
    {
        await ReleaseAsync().ConfigureAwait(false);
        string folder = FolderOf(models());
        for (int attempt = 0; Directory.Exists(folder); attempt++)
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception error) when (attempt < 20 && (error is IOException or UnauthorizedAccessException))
            {
                // Windows lets go of the libraries of a program a moment after it has ended.
                await Task.Delay(250).ConfigureAwait(false);
            }
        }
    }

    async Task StopAsync()
    {
        ready = false;
        state = "not-loaded";
        Interlocked.Exchange(ref idle, null)?.Dispose();
        if (Interlocked.Exchange(ref server, null) is { } running)
        {
            try
            {
                await running.DisposeAsync().ConfigureAwait(false);
            }
            catch (TimeoutException error)
            {
                FailureLog.RecordTolerated(error, "careful-stop");
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await lifetime.CancelAsync().ConfigureAwait(false);
        await ReleaseAsync().ConfigureAwait(false);
    }
}
