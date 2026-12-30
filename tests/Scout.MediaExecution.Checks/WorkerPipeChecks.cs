using System.Diagnostics;
using System.Reflection;
using System.Text;
using Scout;

static class WorkerPipeChecks
{
    public static int? TryRunSyntheticServer(string[] args)
    {
        if (args.Length == 0 || args[0] != "--synthetic-media-worker")
        {
            return null;
        }

        return Task.Run(RunServerAsync).GetAwaiter().GetResult();
    }

    static async Task<int> RunServerAsync()
    {
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        while (true)
        {
            byte[]? frame = await MediaWorkerFraming.ReadFrameAsync(input, MediaWorkerFraming.MaxRequestBytes, CancellationToken.None);
            if (frame is null)
            {
                return 0;
            }

            string command = Encoding.UTF8.GetString(frame);
            byte[] reply;
            if (command.StartsWith("echo:", StringComparison.Ordinal))
            {
                string payload = $"pid={Environment.ProcessId}:{command[5..]}";
                reply = MediaWorkerFraming.EncodeReplyEnvelope(0, Encoding.UTF8.GetBytes(payload), "PNG"u8.ToArray());
            }
            else if (command == "crash-access-violation")
            {
                Environment.Exit(unchecked((int)0xC0000005));
                return 1;
            }
            else if (command.StartsWith("crash-once:", StringComparison.Ordinal))
            {
                string marker = command["crash-once:".Length..];
                if (!File.Exists(marker))
                {
                    File.WriteAllText(marker, Environment.ProcessId.ToString());
                    Environment.Exit(42);
                }

                reply = MediaWorkerFraming.EncodeReplyEnvelope(0, Encoding.UTF8.GetBytes($"recovered={Environment.ProcessId}"));
            }
            else if (command.StartsWith("hang:", StringComparison.Ordinal))
            {
                string rest = command["hang:".Length..];
                int sep = rest.IndexOf(':');
                int delayMs = int.Parse(rest[..sep]);
                string pidFile = rest[(sep + 1)..];
                string tempPidFile = pidFile + ".tmp";
                File.WriteAllText(tempPidFile, Environment.ProcessId.ToString());
                File.Move(tempPidFile, pidFile, overwrite: true);
                await Task.Delay(delayMs);
                reply = MediaWorkerFraming.EncodeReplyEnvelope(0, "late"u8.ToArray());
            }
            else if (command == "error-status")
            {
                reply = MediaWorkerFraming.EncodeErrorEnvelope(3, "synthetic-decode-error");
            }
            else
            {
                reply = MediaWorkerFraming.EncodeErrorEnvelope(4, "unknown-command");
            }

            await MediaWorkerFraming.WriteFrameAsync(output, reply, MediaWorkerFraming.MaxResponseBytes, CancellationToken.None);
        }
    }

    static PersistentMediaWorkerClient CreateSyntheticClient(string root, TimeSpan timeout, TimeSpan? idleTimeout = null, TimeSpan? crashCooldown = null)
    {
        string processPath = Environment.ProcessPath ?? throw new InvalidOperationException("ProcessPath missing");
        string[] args = Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? ["exec", Assembly.GetEntryAssembly()!.Location, "--synthetic-media-worker"]
            : ["--synthetic-media-worker"];
        return new PersistentMediaWorkerClient(
            processPath,
            args,
            root,
            512L * 1024 * 1024,
            50,
            timeout,
            idleTimeout,
            crashCooldown);
    }

    static async Task<bool> WaitForProcessExitAsync(int pid, int maxWaitMs = 5000)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.ElapsedMilliseconds < maxWaitMs)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                if (p.HasExited)
                {
                    return true;
                }
            }
            catch (ArgumentException)
            {
                return true;
            }

            await Task.Delay(25);
        }

        return false;
    }

    static async Task WaitForFileAsync(string path, int maxWaitMs = 5000)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.ElapsedMilliseconds < maxWaitMs)
        {
            if (File.Exists(path) && new FileInfo(path).Length > 0)
            {
                return;
            }

            await Task.Delay(20);
        }

        throw new TimeoutException("Synthetic worker did not signal start: " + path);
    }

    public static async Task Run(string root, Action<bool, string> check)
    {
        string pipeRoot = Path.Combine(root, "worker-pipes");
        Directory.CreateDirectory(pipeRoot);

        // 1. Framing roundtrip and boundary guards.
        {
            byte[] encoded = MediaWorkerFraming.EncodeReplyEnvelope(0, "hello"u8, [1, 2, 3, 4]);
            var decoded = MediaWorkerFraming.DecodeReplyEnvelope(encoded);
            check(decoded.Status == 0 && Encoding.UTF8.GetString(decoded.Primary) == "hello" && decoded.Secondary.SequenceEqual(new byte[] { 1, 2, 3, 4 }),
                "worker framing envelope roundtrips primary and binary payload");

            using var stream = new MemoryStream();
            await MediaWorkerFraming.WriteFrameAsync(stream, "abc"u8.ToArray(), 1024, CancellationToken.None);
            stream.Position = 0;
            byte[]? read = await MediaWorkerFraming.ReadFrameAsync(stream, 1024, CancellationToken.None);
            byte[]? eof = await MediaWorkerFraming.ReadFrameAsync(stream, 1024, CancellationToken.None);
            check(read is not null && Encoding.UTF8.GetString(read) == "abc" && eof is null,
                "worker framing reads bounded payload and returns null on clean EOF");

            using var badHeader = new MemoryStream([0xFF, 0xFF, 0xFF, 0x7F]);
            bool rejectedOversized = false;
            try { await MediaWorkerFraming.ReadFrameAsync(badHeader, 1024, CancellationToken.None); }
            catch (InvalidDataException) { rejectedOversized = true; }
            check(rejectedOversized, "worker framing rejects oversized length header");
        }

        // 2. Persistent session reuse + non-fatal error status preservation + physical drain on dispose.
        int firstPid;
        await using (var client = CreateSyntheticClient(pipeRoot, TimeSpan.FromSeconds(10)))
        {
            var r1 = MediaWorkerFraming.DecodeReplyEnvelope(await client.RequestAsync("echo:page1"u8.ToArray(), CancellationToken.None));
            var r2 = MediaWorkerFraming.DecodeReplyEnvelope(await client.RequestAsync("echo:page2"u8.ToArray(), CancellationToken.None));
            var err = MediaWorkerFraming.DecodeReplyEnvelope(await client.RequestAsync("error-status"u8.ToArray(), CancellationToken.None));
            var r3 = MediaWorkerFraming.DecodeReplyEnvelope(await client.RequestAsync("echo:page3"u8.ToArray(), CancellationToken.None));

            string s1 = Encoding.UTF8.GetString(r1.Primary);
            string s2 = Encoding.UTF8.GetString(r2.Primary);
            string s3 = Encoding.UTF8.GetString(r3.Primary);
            firstPid = client.ProcessId!.Value;
            check(s1.StartsWith($"pid={firstPid}:page1", StringComparison.Ordinal)
                && s2.StartsWith($"pid={firstPid}:page2", StringComparison.Ordinal)
                && s3.StartsWith($"pid={firstPid}:page3", StringComparison.Ordinal)
                && client.SpawnCount == 1
                && client.RespawnCount == 0
                && err.Status == 3
                && Encoding.UTF8.GetString(err.Primary) == "synthetic-decode-error",
                "persistent worker reuses single child PID across requests and survives per-request error statuses");
        }
        check(await WaitForProcessExitAsync(firstPid), "disposing persistent worker physically drains and exits child process");

        // 3. Crash recovery: respawn once on unexpected child exit.
        await using (var client = CreateSyntheticClient(pipeRoot, TimeSpan.FromSeconds(10)))
        {
            string marker = Path.Combine(pipeRoot, "crash-marker.txt");
            var reply = MediaWorkerFraming.DecodeReplyEnvelope(
                await client.RequestAsync(Encoding.UTF8.GetBytes("crash-once:" + marker), CancellationToken.None));
            string text = Encoding.UTF8.GetString(reply.Primary);
            int crashedPid = int.Parse(File.ReadAllText(marker));
            check(reply.Status == 0
                && text == $"recovered={client.ProcessId}"
                && client.ProcessId != crashedPid
                && client.SpawnCount == 2
                && client.RespawnCount == 1,
                "persistent worker respawns once and succeeds after an unexpected worker crash");
        }

        // 4. Timeout recovery: kills hung child and spawns fresh worker on next request.
        // The time covers starting the process too: in 350 ms a busy machine could kill it before it wrote its pid.
        await using (var client = CreateSyntheticClient(pipeRoot, TimeSpan.FromSeconds(3)))
        {
            string pidFile = Path.Combine(pipeRoot, "hang-timeout.pid");
            bool timedOut = false;
            try
            {
                await client.RequestAsync(Encoding.UTF8.GetBytes("hang:30000:" + pidFile), CancellationToken.None);
            }
            catch (TimeoutException)
            {
                timedOut = true;
            }

            int hungPid = int.Parse(File.ReadAllText(pidFile));
            bool hungExited = await WaitForProcessExitAsync(hungPid);
            var next = MediaWorkerFraming.DecodeReplyEnvelope(
                await client.RequestAsync("echo:after-timeout"u8.ToArray(), CancellationToken.None));
            check(timedOut && hungExited && !client.IsRunning == false && Encoding.UTF8.GetString(next.Primary).Contains(":after-timeout", StringComparison.Ordinal),
                "timeout kills hung persistent worker and recovers with a fresh child on next request");
        }

        // 5. Caller cancellation drains active hung worker before returning.
        await using (var client = CreateSyntheticClient(pipeRoot, TimeSpan.FromSeconds(15)))
        {
            string pidFile = Path.Combine(pipeRoot, "hang-cancel.pid");
            using var cts = new CancellationTokenSource();
            var task = client.RequestAsync(Encoding.UTF8.GetBytes("hang:30000:" + pidFile), cts.Token);
            await WaitForFileAsync(pidFile);
            int cancelledPid = int.Parse(File.ReadAllText(pidFile));
            cts.Cancel();

            bool cancelled = false;
            try { await task; }
            catch (OperationCanceledException) { cancelled = true; }

            bool exited = await WaitForProcessExitAsync(cancelledPid);
            var afterCancel = MediaWorkerFraming.DecodeReplyEnvelope(
                await client.RequestAsync("echo:after-cancel"u8.ToArray(), CancellationToken.None));
            check(cancelled && exited && Encoding.UTF8.GetString(afterCancel.Primary).Contains(":after-cancel", StringComparison.Ordinal),
                "cancellation drains hung persistent worker physically and allows clean subsequent reuse");
        }

        // 6. Idle timeout retirement + explicit DrainAsync.
        await using (var client = CreateSyntheticClient(pipeRoot, TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(150)))
        {
            await client.RequestAsync("echo:before-idle"u8.ToArray(), CancellationToken.None);
            int idlePid = client.ProcessId!.Value;
            await Task.Delay(500);
            bool retired = await WaitForProcessExitAsync(idlePid) && !client.IsRunning;

            await client.RequestAsync("echo:after-idle"u8.ToArray(), CancellationToken.None);
            int secondPid = client.ProcessId!.Value;
            await client.DrainAsync();
            bool drained = await WaitForProcessExitAsync(secondPid) && !client.IsRunning;
            check(retired && secondPid != idlePid && drained,
                "idle timeout and explicit DrainAsync retire persistent workers cleanly");
        }

        // 7. Native crash recovery (0xC0000005): no tight double-retry, clean cooldown, immediate service recovery.
        await using (var client = CreateSyntheticClient(pipeRoot, TimeSpan.FromSeconds(10), crashCooldown: TimeSpan.FromMilliseconds(250)))
        {
            bool singleCrashFailed = false;
            try
            {
                await client.RequestAsync("crash-access-violation"u8.ToArray(), CancellationToken.None);
            }
            catch (IOException)
            {
                singleCrashFailed = true;
            }
            // Native fatal exit (0xC0000005) must not double-retry the exact same poison request.
            bool noDoubleRetryOnFatalCrash = singleCrashFailed && client.SpawnCount == 1 && client.RespawnCount == 0 && client.ConsecutiveCrashFailures == 1 && !client.CrashCooldownActive;

            var healthyNext = MediaWorkerFraming.DecodeReplyEnvelope(
                await client.RequestAsync("echo:after-single-native-crash"u8.ToArray(), CancellationToken.None));
            bool recoveredForNextInput = Encoding.UTF8.GetString(healthyNext.Primary).Contains(":after-single-native-crash", StringComparison.Ordinal)
                && client.ConsecutiveCrashFailures == 0;

            // Two consecutive crashes trip bounded cooldown so subsequent calls don't spin respawning workers.
            for (int c = 0; c < 2; c++)
            {
                try { await client.RequestAsync("crash-access-violation"u8.ToArray(), CancellationToken.None); }
                catch (IOException) { }
            }
            int spawnsAtCooldown = client.SpawnCount;
            bool cooldownActive = client.CrashCooldownActive;
            bool blockedDuringCooldown = false;
            try
            {
                await client.RequestAsync("echo:during-cooldown"u8.ToArray(), CancellationToken.None);
            }
            catch (IOException)
            {
                blockedDuringCooldown = true;
            }
            bool noSpawnDuringCooldown = blockedDuringCooldown && client.SpawnCount == spawnsAtCooldown;

            await Task.Delay(320);
            var afterCooldown = MediaWorkerFraming.DecodeReplyEnvelope(
                await client.RequestAsync("echo:after-cooldown"u8.ToArray(), CancellationToken.None));
            check(noDoubleRetryOnFatalCrash
                && recoveredForNextInput
                && cooldownActive
                && noSpawnDuringCooldown
                && !client.CrashCooldownActive
                && Encoding.UTF8.GetString(afterCooldown.Primary).Contains(":after-cooldown", StringComparison.Ordinal),
                "native worker crash releases request without double-retry, enforces bounded cooldown on repeat crashes, and recovers cleanly");
        }
    }
}
