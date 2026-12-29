using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Scout;
using Scout.Core;

// Failure log and external launch point. Runs without a window or real profile.
internal static partial class Program
{
    const string SecretQuery = "consulta-secreta-scoutprobe";

    static int RunReliabilityChecks(string[] command)
    {
        var root = Path.Combine(Environment.CurrentDirectory, ".evaluation", "reliability-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            ScoutSettings.ConfigureDataDirectory(Path.Combine(root, "profile"));
            CheckFailureRecordContent(root);
            CheckFailureLogBounded(root);
            CheckFailureLogTolerant(root);
            CheckRecentFailures(root);
            CheckSuspendResume();
            CheckSpeechModelChoice(root);
            CheckObservedTask();
            CheckDispatcherPolicy();
            CheckHandlersAfterWorkers();
            CheckLaunchWorkingDirectory(root);
            CheckSingleLaunchPoint();
            Console.WriteLine($"{checks} checks passed; reliability fixture={root}");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    // Handled failures (a failed indexing pass, an engine verification) are recorded too,
    // and "Copiar diagnóstico" lists the latest ones: until now a stopped pass left no
    // trace of its cause anywhere.
    // Transcription uses the best installed speech model the hardware runs well and always
    // falls back to the model bundled with Scout.
    static void CheckSpeechModelChoice(string root)
    {
        var store = new Scout.Core.ModelStore(Path.Combine(root, "models-choice"));
        var bundled = new MediaOptions { WhisperModel = new() { Path = Path.Combine(root, "bundled-ggml-base.bin"), Sha256 = Scout.Core.ModelCatalog.Find("whisper-base")!.Sha256, License = "MIT", Build = "bundled" } };
        MediaOptions Copy() => System.Text.Json.JsonSerializer.Deserialize<MediaOptions>(System.Text.Json.JsonSerializer.Serialize(bundled))!;
        Check(Scout.SpeechTools.ApplyModel(Copy(), "auto", true, store).WhisperModel.Path == bundled.WhisperModel.Path, "with no downloaded model transcription keeps the bundled one");
        var turbo = Scout.Core.ModelCatalog.Find("whisper-large-v3-turbo-q5_0")!;
        Directory.CreateDirectory(store.Directory);
        using (var file = File.Create(store.PathOf(turbo))) file.SetLength(turbo.Bytes);
        var info = new FileInfo(store.PathOf(turbo));
        File.WriteAllText(store.PathOf(turbo) + ".sha256", turbo.Sha256 + " " + info.Length + " " + info.LastWriteTimeUtc.Ticks);
        var gpu = Scout.SpeechTools.ApplyModel(Copy(), "auto", true, store).WhisperModel;
        Check(gpu.Path == store.PathOf(turbo) && gpu.Sha256 == turbo.Sha256, "with a GPU and the turbo model downloaded, transcription uses it with its pinned hash");
        Check(Scout.SpeechTools.ApplyModel(Copy(), "auto", false, store).WhisperModel.Path == bundled.WhisperModel.Path, "without a GPU automatic choice does not pick the GPU-only model");
        Check(Scout.SpeechTools.ApplyModel(new MediaOptions(), "auto", true, store).WhisperModel.IsConfigured == false, "without a speech runtime no model is invented");
    }

    // Modern Standby freezes desktop processes without WM_POWERBROADCAST; only a
    // suspend-resume registration is told, so standby stops counting as unobserved.
    static void CheckSuspendResume()
    {
        Check(Scout.SuspendResumeNotification.Transition(4) == true && Scout.SuspendResumeNotification.Transition(7) == false
            && Scout.SuspendResumeNotification.Transition(18) == false && Scout.SuspendResumeNotification.Transition(10) is null,
            "suspend, attended and automatic resume map to the session's suspended state; other power events do not");
        var registration = Scout.SuspendResumeNotification.Register(_ => { });
        Check(registration is not null, "the process registers for suspend and resume, including Modern Standby");
        registration!.Dispose(); registration.Dispose(); // a second unregistration must not free twice
    }

    static void CheckRecentFailures(string root)
    {
        string directory = Path.Combine(root, "recent");
        Check(FailureLog.Recent(directory, 5).Count == 0, "no recorded failure reads as an empty list");
        var timeout = Capture(() => throw new TimeoutException(SecretQuery));
        var cancelled = Capture(() => throw new OperationCanceledException(SecretQuery));
        FailureLog.Append(directory, FailureLog.Describe(cancelled, "semantic-pass", fatal: false));
        File.Move(Path.Combine(directory, FailureLog.FileName), Path.Combine(directory, FailureLog.PreviousFileName));
        FailureLog.Append(directory, FailureLog.Describe(timeout, "engine-verification", fatal: false));
        File.AppendAllText(Path.Combine(directory, FailureLog.FileName), "{not json\n");
        var recent = FailureLog.Recent(directory, 5);
        Check(recent.Count == 2 && recent[0].Origin == "engine-verification" && recent[1].Origin == "semantic-pass",
            "recent failures read both log files, newest first, skipping a damaged line");
        Check(FailureLog.Recent(directory, 1).Single().Origin == "engine-verification", "recent failures honour their bound");
        string line = FailureLog.Summarize(recent[0]);
        Check(line.Contains("engine-verification") && line.Contains(typeof(TimeoutException).FullName!)
            && line.Contains(nameof(CheckRecentFailures)) && !line.Contains(SecretQuery),
            "a summarized failure names its origin, class and first frame, never its message");
    }

    static void CheckFailureRecordContent(string root)
    {
        string directory = Path.Combine(root, "content");
        string documentPath = Path.Combine(root, "Documentos privados", "nómina.pdf");
        var failure = Capture(() => throw new AggregateException(
            new InvalidOperationException(SecretQuery + " " + documentPath),
            new FileNotFoundException(SecretQuery, documentPath)));
        var entry = FailureLog.Describe(failure, "check-content", fatal: false);
        Check(FailureLog.Append(directory, entry), "failure record is appended to the profile directory");
        string text = File.ReadAllText(Path.Combine(directory, FailureLog.FileName));
        Check(!text.Contains(SecretQuery) && !text.Contains("nómina") && !text.Contains("Documentos privados"),
            "failure record omits exception messages, queries and document paths");
        using var json = JsonDocument.Parse(text.Trim());
        var record = json.RootElement;
        Check(record.GetProperty("Type").GetString() == typeof(AggregateException).FullName
            && record.GetProperty("InnerTypes").EnumerateArray().Select(e => e.GetString()).SequenceEqual(
                new[] { typeof(InvalidOperationException).FullName, typeof(FileNotFoundException).FullName }),
            "failure record keeps exception class and inner classes");
        Check(record.GetProperty("Stack").GetString()!.Contains(nameof(CheckFailureRecordContent))
            && record.GetProperty("Version").GetString()!.Length > 0
            && record.GetProperty("CapturedUtc").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddMinutes(-5),
            "failure record keeps stack, version and capture time");
    }

    static void CheckFailureLogBounded(string root)
    {
        string directory = Path.Combine(root, "bounded");
        var deep = DeepFailure(400);
        var deepEntry = FailureLog.Describe(deep, "check-deep", fatal: false);
        Check(deepEntry.Stack is { Length: > 0 } stack && stack.Length <= FailureLog.MaxStackCharacters,
            "deep stack is trimmed to its character budget");
        for (int i = 0; i < 400; i++)
        {
            FailureLog.Append(directory, deepEntry);
        }
        var current = new FileInfo(Path.Combine(directory, FailureLog.FileName));
        var previous = new FileInfo(Path.Combine(directory, FailureLog.PreviousFileName));
        Check(previous.Exists && current.Length <= FailureLog.MaxFileBytes && previous.Length <= FailureLog.MaxFileBytes,
            "failure log rotates into one previous file within its size budget");
        Check(Directory.GetFiles(directory).Length == 2, "rotation keeps exactly the current and previous files");
    }

    static void CheckFailureLogTolerant(string root)
    {
        string blocked = Path.Combine(root, "blocked");
        File.WriteAllText(blocked, "not a directory");
        var entry = FailureLog.Describe(new InvalidOperationException(SecretQuery), "check-tolerant", fatal: false);
        bool returned = FailureLog.Append(blocked, entry);
        Check(!returned, "append to an unusable directory reports failure without throwing");
        var queued = FailureLog.Record(new InvalidOperationException(SecretQuery), "check-tolerant", false, () => blocked);
        Check(queued.Wait(TimeSpan.FromSeconds(10)) && !queued.IsFaulted && !queued.Result,
            "queued record to an unusable directory completes without fault");
        var unresolved = FailureLog.Record(new InvalidOperationException(), "check-tolerant", false,
            () => throw new InvalidOperationException("profile unavailable"));
        Check(unresolved.Wait(TimeSpan.FromSeconds(10)) && !unresolved.IsFaulted && !unresolved.Result,
            "record survives an unavailable profile directory");
    }

    static void CheckObservedTask()
    {
        Task.FromException(new FormatException(SecretQuery)).Observe("check-observed");
        string path = Path.Combine(ScoutSettings.DataDirectory, FailureLog.FileName);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        string text = "";
        while (DateTime.UtcNow < deadline && !text.Contains("check-observed"))
        {
            Thread.Sleep(50);
            text = File.Exists(path) ? File.ReadAllText(path) : "";
        }
        Check(text.Contains("check-observed") && text.Contains(typeof(FormatException).FullName!) && !text.Contains(SecretQuery),
            "observed fire-and-forget fault reaches the profile failure log without its message");
        Task.CompletedTask.Observe("check-completed");
        Task.FromCanceled(new CancellationToken(true)).Observe("check-cancelled");
        Thread.Sleep(200);
        text = File.ReadAllText(path);
        Check(!text.Contains("check-completed") && !text.Contains("check-cancelled"),
            "successful and cancelled tasks are not recorded as failures");
    }

    static void CheckDispatcherPolicy()
    {
        Check(!DispatcherFailurePolicy.MustTerminate(new InvalidOperationException())
            && !DispatcherFailurePolicy.MustTerminate(new IOException())
            && !DispatcherFailurePolicy.MustTerminate(new NullReferenceException()),
            "ordinary handler and timer failures keep the launcher alive");
        Check(DispatcherFailurePolicy.MustTerminate(new OutOfMemoryException())
            && DispatcherFailurePolicy.MustTerminate(new TargetInvocationException(new AccessViolationException()))
            && DispatcherFailurePolicy.MustTerminate(new COMException("render", unchecked((int)0x88980406))),
            "corrupted-state and render-thread failures terminate the process");
        var gate = new DispatcherFailureGate();
        var start = DateTime.UtcNow;
        bool allowed = Enumerable.Range(0, DispatcherFailureGate.BurstLimit).All(_ => gate.Allow(start));
        Check(allowed && !gate.Allow(start), "a tight burst of dispatcher failures stops being absorbed");
        Check(gate.Allow(start + DispatcherFailureGate.BurstWindow + TimeSpan.FromSeconds(1)),
            "isolated failures after the burst window are absorbed again");
    }

    static void CheckHandlersAfterWorkers()
    {
        string source = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Scout.App", "App.xaml.cs"));
        string entry = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Scout.App", "Arranque", "EntryPoint.cs"));
        // Worker modes answer in the entry point, before the application object exists.
        Check(entry.Contains("RunWorker(args)??RunLauncher()", StringComparison.Ordinal) && !source.Contains(".TryRun(", StringComparison.Ordinal),
            "worker modes run before the application and nowhere else");
        int dataDirectory = source.IndexOf("ConfigureDataDirectory", StringComparison.Ordinal);
        int handlers = source.IndexOf("InstallFailureHandlers();", StringComparison.Ordinal);
        Check(dataDirectory > 0 && handlers > dataDirectory,
            "failure handlers install after profile selection");
    }

    static void CheckLaunchWorkingDirectory(string root)
    {
        string neutral = Launcher.NeutralWorkingDirectory();
        string install = AppContext.BaseDirectory;
        Check(!IsInside(neutral, install), "neutral working directory is outside the installation folder");
        Check(Launcher.ExternalWorkingDirectory(install) == neutral
            && Launcher.ExternalWorkingDirectory(Path.Combine(install, "runtimes")) == neutral
            && Launcher.ExternalWorkingDirectory(null) == neutral
            && Launcher.ExternalWorkingDirectory("relative") == neutral,
            "installation, nested, empty and relative directories are replaced");
        Check(Launcher.ExternalWorkingDirectory(root) == root, "an explicit directory outside the installation is kept");
        Check(Launcher.OpenInfo("ms-screenclip:").WorkingDirectory == neutral, "shell launch info starts outside the installation");

        // Physical check: a real child reports its own current directory.
        string output = Path.Combine(root, "child-cwd.txt");
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            Arguments = "/d /c cd > \"" + output + "\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = install,
        };
        using var child = Launcher.Start(info) ?? throw new InvalidOperationException("child did not start");
        Check(child.WaitForExit(15000) && child.ExitCode == 0, "launch point starts a real external child");
        string reported = File.ReadAllText(output).Trim();
        Check(string.Equals(Path.TrimEndingDirectorySeparator(reported), Path.TrimEndingDirectorySeparator(neutral), StringComparison.OrdinalIgnoreCase),
            "external child does not inherit the installation folder as its directory");
    }

    static void CheckSingleLaunchPoint()
    {
        var appSources = Directory.GetFiles(Path.Combine(RepositoryRoot(), "src", "Scout.App"), "*.cs", SearchOption.AllDirectories);
        var starts = new Regex(@"\bProcess\.Start\(");
        var offenders = appSources
            .Where(file => Path.GetFileName(file) != "Launcher.cs")
            .Where(file => starts.IsMatch(File.ReadAllText(file)))
            .Where(file => !File.ReadAllText(file).Contains("Owned Scout worker:"))
            .Select(Path.GetFileName)
            .ToArray();
        Check(offenders.Length == 0,
            "every app Process.Start outside Launcher is a documented owned worker" + (offenders.Length == 0 ? "" : ": " + string.Join(", ", offenders)));
        string[] external = ["Previews.cs", "Updates.cs", "StorageRecycle.cs", "SystemActions.cs", "PowerShellLauncher.cs"];
        Check(external.All(name => !starts.IsMatch(File.ReadAllText(appSources.Single(file => Path.GetFileName(file) == name)))),
            "preview, updates, recycle bin, system actions and PowerShell launch through Launcher");
    }

    static Exception Capture(Action action)
    {
        try
        {
            action();
        }
        catch (Exception error)
        {
            return error;
        }
        throw new InvalidOperationException("expected failure");
    }

    static Exception DeepFailure(int depth) => Capture(() => Recurse(depth));

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Recurse(int depth)
    {
        if (depth == 0)
        {
            throw new InvalidDataException(SecretQuery);
        }
        Recurse(depth - 1);
        GC.KeepAlive(depth);
    }

    static bool IsInside(string path, string folder)
    {
        string candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) + Path.DirectorySeparatorChar;
        string parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        return candidate.StartsWith(parent, StringComparison.OrdinalIgnoreCase);
    }

    static string RepositoryRoot()
    {
        for (var location = new DirectoryInfo(AppContext.BaseDirectory); location is not null; location = location.Parent)
        {
            if (File.Exists(Path.Combine(location.FullName, "src", "Scout.App", "Scout.App.csproj")))
            {
                return location.FullName;
            }
        }
        throw new DirectoryNotFoundException("repository root");
    }
}
