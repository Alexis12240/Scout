using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Scout.Core;

namespace Scout;

internal enum UpdateStep { Offered, Downloading, Verifying, Ready, Failed }

/// <summary>One offered version and what has been done with it. It belongs to Scout and not to the updater window, so closing
/// the window does not stop the download. It starts when the user asks for it and never installs on its own.</summary>
internal sealed class UpdateDownload
{
    // The remaining time is an average of the last stretch, and only once there is something to measure.
    static readonly TimeSpan MeasureAfter = TimeSpan.FromSeconds(3), MeasureOver = TimeSpan.FromSeconds(20);
    // A cut connection can leave the read waiting forever. The download reports every megabyte.
    static readonly TimeSpan Stalled = TimeSpan.FromSeconds(90);

    readonly ScoutUpdateSource source;
    readonly Queue<(TimeSpan At, long Done)> samples = new();
    readonly Stopwatch clock = new();
    readonly DispatcherTimer watch = new() { Interval = TimeSpan.FromSeconds(5) };
    CancellationTokenSource? cancellation;
    string? work;
    TimeSpan lastReport;
    bool stalled, retired;
    ScoutPreparedUpdate? prepared;

    internal UpdateDownload(ScoutUpdateRelease release, ScoutUpdateSource source)
    {
        Release = release;
        this.source = source;
        watch.Tick += (_, _) =>
        {
            if (Step != UpdateStep.Downloading || clock.Elapsed - lastReport < Stalled) return;
            stalled = true;
            cancellation?.Cancel();
        };
    }

    internal ScoutUpdateRelease Release { get; }
    internal UpdateStep Step { get; private set; } = UpdateStep.Offered;
    internal long Done { get; private set; }
    internal long Total => Release.ArchiveBytes;
    /// <summary>Share of the download, from 0 to 1.</summary>
    internal double Share => Total > 0 ? Math.Clamp((double)Done / Total, 0, 1) : 0;
    /// <summary>Null while there is not enough to measure.</summary>
    internal TimeSpan? Remaining { get; private set; }
    /// <summary>What went wrong, in one sentence.</summary>
    internal UiString? Problem { get; private set; }
    /// <summary>The user asked to install it when Scout closes.</summary>
    internal bool InstallOnExit { get; set; }

    internal event Action? Changed;

    internal async Task StartAsync()
    {
        if (retired || Step is not (UpdateStep.Offered or UpdateStep.Failed)) return;
        if (!NetworkInterface.GetIsNetworkAvailable()) { Fail(UiStrings.UpdaterNoConnection); return; }
        // A second try goes on from what the first one left.
        string folder = work ??= Path.Combine(Path.GetTempPath(), "Scout-Update-" + Guid.NewGuid().ToString("N"));
        using var stop = cancellation = new CancellationTokenSource();
        samples.Clear();
        Done = Kept(folder); Remaining = null; Problem = null; stalled = false; lastReport = TimeSpan.Zero;
        clock.Restart(); watch.Start();
        Go(UpdateStep.Downloading);
        UiString? problem = null;
        try
        {
            using var downloader = new ScoutUpdateDownloader(source);
            prepared = await downloader.PrepareAsync(Release, folder, new Progress<ScoutUpdateProgress>(Report), stop.Token);
        }
        catch (OperationCanceledException) when (!stalled) { }
        catch (Exception error)
        {
            problem = Explain(error, stalled);
            FailureLog.RecordTolerated(error, "updates-download");
        }
        finally { cancellation = null; watch.Stop(); }
        if (retired) { Discard(folder); return; }
        if (prepared is not null) { Go(UpdateStep.Ready); return; }
        Done = Kept(folder);
        if (Done == 0) { Discard(folder); work = null; }
        Fail(problem ?? UiStrings.UpdaterFailedDetail);
    }

    /// <summary>What a cut download left on the disk for the next try.</summary>
    static long Kept(string folder)
    {
        var part = new FileInfo(Path.Combine(folder, ScoutUpdateDownloader.PartialName));
        return part.Exists ? part.Length : 0;
    }

    /// <summary>Opens the installer of the downloaded version, which waits for Scout to close and checks every file again.</summary>
    internal void Launch(bool reopen)
    {
        if (prepared is not { } update) throw new InvalidOperationException("There is no downloaded update.");
        var start = new ProcessStartInfo(update.SetupExecutable) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(update.SetupExecutable)! };
        foreach (string value in new[] { "--payload", update.PayloadDirectory, "--update" }) start.ArgumentList.Add(value);
        if (!reopen) start.ArgumentList.Add("--stay-closed");
        // Owned Scout worker: the verified Scout installer of this update, run from its
        // own folder by design; not a user program, so it bypasses Launcher.
        using (Process.Start(start)) { }
        retired = true;
    }

    /// <summary>Scout is closing. Installs if the user asked for it; otherwise nothing is left behind.</summary>
    internal void Close()
    {
        if (retired) return;
        if (InstallOnExit && Step == UpdateStep.Ready)
        {
            try { Launch(reopen: false); return; }
            catch (Exception error) { FailureLog.RecordTolerated(error, "updates-exit"); }
        }
        retired = true;
        watch.Stop();
        if (cancellation is { } running) running.Cancel();
        else if (work is { } folder) Discard(folder);
    }

    void Report(ScoutUpdateProgress progress)
    {
        // The last reports can arrive after the end.
        if (retired || Step is not (UpdateStep.Downloading or UpdateStep.Verifying)) return;
        if (progress.Stage == ScoutUpdateStage.Verifying) { if (Step != UpdateStep.Verifying) Go(UpdateStep.Verifying); return; }
        if (progress.Stage != ScoutUpdateStage.Downloading || Step != UpdateStep.Downloading) return;
        Done = progress.Done;
        lastReport = clock.Elapsed;
        samples.Enqueue((lastReport, Done));
        while (samples.Count > 2 && lastReport - samples.Peek().At > MeasureOver) samples.Dequeue();
        var (since, from) = samples.Peek();
        double seconds = (lastReport - since).TotalSeconds;
        if (lastReport >= MeasureAfter && seconds > 0 && Done > from)
            Remaining = TimeSpan.FromSeconds(Math.Min((Total - Done) * seconds / (Done - from), TimeSpan.FromDays(1).TotalSeconds));
        Changed?.Invoke();
    }

    void Fail(UiString problem) { Problem = problem; Go(UpdateStep.Failed); }
    void Go(UpdateStep step) { Step = step; Changed?.Invoke(); }

    internal static UiString Explain(Exception error, bool stalled) => error switch
    {
        _ when stalled => UiStrings.UpdaterNoConnection,
        HttpRequestException { StatusCode: null } or HttpIOException => UiStrings.UpdaterNoConnection,
        InvalidDataException => UiStrings.UpdaterBadPackage,
        // ERROR_HANDLE_DISK_FULL and ERROR_DISK_FULL.
        IOException { HResult: unchecked((int)0x80070027) or unchecked((int)0x80070070) } => UiStrings.UpdaterNoSpace,
        IOException { InnerException: System.Net.Sockets.SocketException } => UiStrings.UpdaterNoConnection,
        _ => UiStrings.UpdaterFailedDetail
    };

    static void Discard(string folder) => Task.Run(() =>
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    });
}
