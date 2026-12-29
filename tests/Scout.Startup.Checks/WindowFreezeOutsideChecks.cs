using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using Scout.Core;

// The window must also keep answering when what is late is outside Scout: another program, a network folder, the sound of Windows.
internal static partial class Program
{
    static async Task RunOutsideFreezeChecks(Scout.MainWindow window, IndexStore store)
    {
        await CheckSlowOpening(window);
        await CheckBusyClipboard(window);
        await CheckClipboardOfAHungProgram(window);
        await CheckLostNetworkFolder(store);
        await CheckVolumeCallback();
        await CheckMicrophoneThreads();
        await CheckSlowMicrophone();
        await CheckSettingsWithSlowWindows(window);
        await CheckOtherThreadsKeepScoutOpen();
    }

    /// <summary>The longest time the window goes without answering while something happens.</summary>
    static async Task<double> LongestSilence(Func<Task> act)
    {
        double longest = 0;
        var since = Stopwatch.StartNew();
        var beat = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(10) };
        void Heard() { longest = Math.Max(longest, since.Elapsed.TotalMilliseconds); since.Restart(); }
        beat.Tick += (_, _) => Heard();
        beat.Start();
        try { await act(); Heard(); }
        finally { beat.Stop(); }
        return longest;
    }

    static async Task CheckSlowOpening(Scout.MainWindow window)
    {
        int opened = 0, left = 0;
        Task<bool> Open(string path) => (Task<bool>)Call(window, "OpenAndLeave", path,
            (Func<bool>)(() => { Thread.Sleep(LateMs); Interlocked.Increment(ref opened); return true; }), null, (Action)(() => left++))!;
        double silence = await LongestSilence(async () =>
        {
            var first = Open("lento");
            Check(!await Open("LENTO"), "pressing again does not open it twice");
            Check(await first, "what is slow to open does open");
        });
        Console.WriteLine($"INFO longest silence while opening something slow {silence:F0} ms");
        Check(opened == 1 && left == 1 && silence < AnswersMs, "the window answers while something slow opens, and Scout leaves when it has opened");

        var query = (System.Windows.Controls.TextBox)Get(window, "QueryBox")!;
        string typed = query.Text;
        try
        {
            var late = Open("lento");
            query.Text = "otra cosa";
            Check(await late && left == 1, "Scout stays when the user is already looking for something else");
        }
        finally { query.Text = typed; }
        bool failed = false;
        try { await (Task<bool>)Call(window, "OpenAndLeave", "roto", (Func<bool>)(() => throw new IOException("x")), null, (Action)(() => left++))!; }
        catch (IOException) { failed = true; }
        Check(failed && left == 1, "a failure while opening reaches who asked, and Scout stays");
    }

    static async Task CheckBusyClipboard(Scout.MainWindow window)
    {
        await Scout.SharedClipboard.SetText("antes");
        using (var other = new OtherProgram())
        {
            other.HoldClipboard(LateMs * 2);
            var watch = Stopwatch.StartNew();
            try { Clipboard.SetText("directo"); } catch (ExternalException) { }
            double waited = watch.Elapsed.TotalMilliseconds;
            Console.WriteLine($"INFO copying on the window waited {waited:F0} ms for a busy clipboard");
            Check(waited > AnswersMs, "copying on the window thread does freeze it while another program has the clipboard");
            await other.Idle();

            other.HoldClipboard(LateMs * 3);
            double silence = await LongestSilence(() => (Task)Call(window, "CopyWithUndo", "ocupado", UiStrings.ClipboardPathCopied)!);
            Console.WriteLine($"INFO longest silence with a busy clipboard {silence:F0} ms");
            Check(silence < AnswersMs, "the window answers while another program has the clipboard");
            Check(ToastText(window) == Scout.UiText.Get(UiStrings.ClipboardBusyTryAgain), "it says that the clipboard is busy");
            await other.Idle();
            await Task.Delay(500);
            Check(await Scout.SharedClipboard.OnlyText() == "antes", "nothing is copied late, after saying that it was busy");
        }
        await (Task)Call(window, "CopyWithUndo", "despues", UiStrings.ClipboardPathCopied)!;
        Check(await Scout.SharedClipboard.OnlyText() == "despues", "it copies again when the clipboard is free");
    }

    // A program that promised a text and hangs before handing it over.
    static async Task CheckClipboardOfAHungProgram(Scout.MainWindow window)
    {
        using var other = new OtherProgram();
        await other.PromiseText();
        other.Hang(LateMs * 2);
        double silence = await LongestSilence(() => (Task)Call(window, "CopyWithUndo", "colgado", UiStrings.ClipboardPathCopied)!);
        Console.WriteLine($"INFO longest silence with a hung program behind the clipboard {silence:F0} ms");
        Check(silence < AnswersMs, "the window answers when the program that copied is hung");
        await other.Idle();
        await (Task)Call(window, "CopyWithUndo", "otra vez", UiStrings.ClipboardPathCopied)!;
        Check(await Scout.SharedClipboard.OnlyText() == "otra vez", "it copies again when that program is back");
    }

    static string ToastText(Scout.MainWindow window) => ((System.Windows.Controls.TextBlock)Get(window, "Toast")!).Text;

    // Addresses reserved for documentation: nobody answers there. Windows remembers that one is lost, so each step asks for its own.
    static async Task CheckLostNetworkFolder(IndexStore store)
    {
        const string lost = @"\\192.0.2.1\carpeta\informe.txt";
        var watch = Stopwatch.StartNew();
        bool there = await Task.Run(() => File.Exists(lost));
        Console.WriteLine($"INFO asking for a file of a lost network folder took {watch.Elapsed.TotalMilliseconds:F0} ms");
        Check(!there, "the network folder does not exist");
        using var view = new Scout.PreviewView();
        watch.Restart();
        double silence = await LongestSilence(() => (Task)Call(view, "Load", new Hit("informe", @"\\192.0.2.2\carpeta\informe.txt", "", "", HitKinds.File), store, "")!);
        Console.WriteLine($"INFO longest silence while previewing another {silence:F0} ms, of {watch.Elapsed.TotalMilliseconds:F0} ms");
        Check(silence < AnswersMs, "the window answers while a lost network folder is previewed");
        bool failed = false;
        silence = await LongestSilence(async () =>
        {
            var ended = new TaskCompletionSource();
            Scout.OffWindow.OpenAside(() => Scout.Launcher.Reveal(@"\\192.0.2.3\carpeta\informe.txt"), "window-freeze", () => { failed = true; ended.SetResult(); });
            await ended.Task.WaitAsync(TimeSpan.FromSeconds(120));
        });
        Check(failed && silence < AnswersMs, "the window answers while its location is asked for, and it says that it is gone");
    }

    // Windows calls while Scout holds its lock to stop listening, and Windows waits for that call to end.
    static async Task CheckVolumeCallback()
    {
        using var service = new Scout.HardwareSliderService();
        var data = new AudioVolumeNotificationData(Guid.Empty, true, .4f, [.4f], Guid.Empty);
        object gate = Get(service, "_gate")!;
        bool answered = await WhileHeld(gate, () => service.OnAudioVolumeNotification(data));
        Check(answered, "the volume callback never waits for the lock of who is unregistering it");
        for (int i = 0; i < 50 && !service.CurrentLevels.VolumeAvailable; i++) await Task.Delay(50);
        Check(service.CurrentLevels is { VolumePercent: 40, IsMuted: true }, "and the new volume still arrives");
        Check(await WhileHeld(gate, () => { _ = service.RefreshAsync(); service.Dispose(); }), "asking for the volume and closing it do not wait for the sound of Windows");
    }

    static async Task CheckMicrophoneThreads()
    {
        using var listener = new Scout.WakeWordListenerService(new SilentEngine(), () => false, useHardwareCapture: false);
        object gate = Get(listener, "sync")!;
        var client = (NAudio.CoreAudioApi.Interfaces.IMMNotificationClient)Activator.CreateInstance(typeof(Scout.WakeWordListenerService).GetNestedType("DeviceNotificationClient", BindingFlags.NonPublic)!,
            BindingFlags.Instance | BindingFlags.NonPublic, null, [listener], null)!;
        Check(await WhileHeld(gate, () => client.OnDeviceRemoved("microfono")), "a microphone that is unplugged does not block Windows");
        // Stopping holds the lock and waits for the thread of the capture, which has a last frame to deliver.
        Set(listener, "captureLeaving", true);
        Check(await WhileHeld(gate, () => Call(listener, "OnDataAvailable", listener, new NAudio.Wave.WaveInEventArgs(new byte[640], 640))),
            "the thread of the microphone ends while who stops it waits for it");
        Set(listener, "captureLeaving", false);
        listener.Enable(new WakeWordOptions(Enabled: true, PauseOnBatterySaver: false));
        listener.ProcessPcm16kFrame(new float[320]);
        Check(listener.PreRollBufferedSamples == 320, "and it still listens afterwards");
    }

    /// <summary>A microphone that Windows takes its time to open and to close, as a wireless one does.</summary>
    static async Task CheckSlowMicrophone()
    {
        var microphone = new SlowMicrophone();
        using var never = new ManualResetEventSlim();
        var errors = new List<string?>();
        var assets = new DictationWorkerInit("", "", "", "", null, null, [], false, 0, 1, 60);
        using var dictation = new Scout.DictationController(_ => microphone, _ => { Thread.Sleep(LateMs / 2); return assets; }, "x", _ => { never.Wait(TimeSpan.FromSeconds(60)); return null; });
        dictation.EventRaised += e => { if (e.ErrorCode is not null) lock (errors) errors.Add(e.ErrorCode); };
        async Task Until(Func<bool> ready, string what) { for (var end = DateTime.UtcNow.AddSeconds(20); !ready(); await Task.Delay(20)) if (DateTime.UtcNow > end) throw new TimeoutException(what); }
        try
        {
            double silence = await LongestSilence(async () =>
            {
                var start = dictation.StartListeningAsync(new DictationOptions());
                Check(dictation.State == DictationState.Starting, "it is known at once that the dictation has begun");
                await start;
            });
            Check(dictation.State == DictationState.Listening && microphone.Open && silence < AnswersMs, $"the window answers while the microphone opens ({silence:F0} ms)");
            silence = await LongestSilence(async () => { dictation.Cancel(); Check(dictation.State == DictationState.Cancelled, "a dictation is cancelled at once"); await Until(() => !microphone.Open, "the microphone closed"); });
            Check(silence < AnswersMs, $"and while it closes ({silence:F0} ms)");
            silence = await LongestSilence(async () =>
            {
                var left = dictation.StartListeningAsync(new DictationOptions());
                await Until(() => microphone.Opening, "the microphone opening");
                dictation.Cancel();
                await left;
                await Until(() => !microphone.Busy, "the microphone at rest");
            });
            Check(!microphone.Open && dictation.State == DictationState.Cancelled && silence < AnswersMs, $"cancelled while it opens, the window answers and the microphone ends closed ({silence:F0} ms)");
            var first = dictation.StartListeningAsync(new DictationOptions());
            await Until(() => microphone.Opening, "the microphone opening again");
            var second = dictation.StartListeningAsync(new DictationOptions());
            await Task.WhenAll(first, second);
            await Until(() => !microphone.Busy, "the microphone at rest again");
            Check(microphone.Open && dictation.State == DictationState.Listening, "beginning again before it had opened leaves it listening");
            Check(await dictation.StopAndFinalizeAsync() is not null && !microphone.Open, "and stopping closes it");
            var stopped = dictation.StartListeningAsync(new DictationOptions());
            await dictation.StopAndFinalizeAsync();
            await stopped;
            await Until(() => !microphone.Busy, "the microphone at rest at the end");
            Check(!microphone.Open && !errors.Contains("mic_start_failed"), "stopping before it opens leaves it closed");
        }
        finally { never.Set(); }
    }

    /// <summary>Settings asks Windows for microphones, languages and services: it opens with the last answer.</summary>
    static async Task CheckSettingsWithSlowWindows(Scout.MainWindow window)
    {
        // Settings opens inside the window: until it has come out once, there is nowhere to open.
        if (!window.IsVisible) Call(window, "ShowScout");
        await Scout.WindowsFacts.Read();
        var ask = Scout.WindowsFacts.Ask;
        try
        {
            const string added = "microfono-nuevo";
            Scout.WindowsFacts.Ask = () => { Thread.Sleep(LateMs); var now = ask(); return now with { Microphones = [.. now.Microphones, new Scout.CaptureDeviceInfo(added, "Micrófono nuevo", false)] }; };
            var watch = Stopwatch.StartNew();
            Call(window, "Preferences");
            double opened = watch.Elapsed.TotalMilliseconds;
            Console.WriteLine($"INFO settings opened in {opened:F0} ms with Windows late");
            Check((bool)Get(window, "internalPageOpen")! && opened < LateMs, "settings open without waiting for Windows");
            var page = Get(window, "activePreferences")!;
            bool Has() => ((System.Collections.IEnumerable)Get(page, "choices")!).Cast<System.Windows.Controls.ComboBox>().Any(choice => choice.Items.Contains(added));
            Check(!Has(), "and with what was known");
            for (int i = 0; i < 100 && !Has(); i++) await Task.Delay(50);
            Check(Has(), "a microphone that has just been plugged in appears when Windows answers");
        }
        finally { Scout.WindowsFacts.Ask = ask; Call(window, "CloseInternalPage", true); await Scout.WindowsFacts.Read(); }
    }

    sealed class SlowMicrophone : Scout.IMicrophoneCapture
    {
        readonly object sync = new();
        int asked;
        public bool Open { get; private set; }
        public volatile bool Opening;
        public bool Busy => Volatile.Read(ref asked) != 0;
        public event Action<string>? DeviceInterrupted { add { } remove { } }
        public event Action<float>? AudioLevelChanged { add { } remove { } }
        public string? DeviceName => null;
        public bool Untreated { get; set; }
        void Take(bool open)
        {
            Interlocked.Increment(ref asked);
            // The real one also holds a lock while Windows opens it.
            lock (sync) { if (open) Opening = true; if (open || Open) Thread.Sleep(LateMs / 2); Open = open; Opening = false; }
            Interlocked.Decrement(ref asked);
        }
        public void Start(string? deviceId, int maxUtteranceSeconds) => Take(true);
        public float[] StopAndDrain() { Take(false); return []; }
        public void Cancel() => Take(false);
        public void Dispose() => Take(false);
    }

    sealed class SilentEngine : IWakeWordEngine
    {
        public string EngineId => "silent";
        public float EvaluateFrame(ReadOnlySpan<float> pcm16kMono) => 0;
        public void Reset() { }
        public void Dispose() { }
    }

    /// <summary>Whether something ends in another thread while this one holds a lock.</summary>
    static Task<bool> WhileHeld(object gate, Action act) => Task.Run(() =>
    {
        lock (gate)
        {
            var thread = new Thread(() => act()) { IsBackground = true };
            thread.Start();
            return thread.Join(TimeSpan.FromSeconds(3));
        }
    });

    static async Task CheckOtherThreadsKeepScoutOpen()
    {
        // The real one: what hears the copies fails once.
        int heard = 0;
        using (new Scout.ClipboardWatch((_, _) => { if (Interlocked.Increment(ref heard) == 1) throw new InvalidOperationException("x"); }))
        {
            await Task.Delay(500);
            for (int i = 1; i <= 2; i++)
            {
                await Scout.SharedClipboard.SetText("copia " + i);
                for (int n = 0; n < 60 && Volatile.Read(ref heard) < i; n++) await Task.Delay(50);
                Check(Volatile.Read(ref heard) == i, i == 1 ? "the thread that hears the copies fails" : "and it hears the next one, with Scout open");
            }
        }
        for (int i = 0; i < 40 && !Scout.FailureLog.Recent(200).Any(entry => entry.Origin == "clipboard-watch"); i++) await Task.Delay(50);
        Check(Scout.FailureLog.Recent(200).Any(entry => entry.Origin == "clipboard-watch"), "the failure is written down");

        Dispatcher? other = null;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() => { other = Dispatcher.CurrentDispatcher; Scout.SecondaryDispatcher.KeepScoutOpen(other, "window-freeze"); ready.Set(); Dispatcher.Run(); }) { IsBackground = true };
        thread.Start(); ready.Wait();
        for (int i = 0; i <= Scout.DispatcherFailureGate.BurstLimit; i++) _ = other!.BeginInvoke(() => throw new InvalidOperationException("x"));
        Check(await Task.Run(() => thread.Join(TimeSpan.FromSeconds(10))), "a thread that only fails ends alone, without closing Scout");
    }

    /// <summary>Stands for another program: a window of its own, in its own thread, that can keep the clipboard or hang.</summary>
    sealed class OtherProgram : IDisposable
    {
        readonly Dispatcher dispatcher;
        readonly HwndSource window;

        internal OtherProgram()
        {
            using var ready = new ManualResetEventSlim();
            Dispatcher? own = null; HwndSource? source = null;
            var thread = new Thread(() =>
            {
                own = Dispatcher.CurrentDispatcher;
                source = new(new HwndSourceParameters("Otro programa") { WindowStyle = 0, Width = 0, Height = 0 });
                source.AddHook(Hook); ready.Set(); Dispatcher.Run();
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA); thread.Start(); ready.Wait();
            dispatcher = own!; window = source!;
        }

        internal void HoldClipboard(int milliseconds)
        {
            using var held = new ManualResetEventSlim();
            bool opened = false;
            dispatcher.BeginInvoke(() =>
            {
                for (int i = 0; i < 100 && !(opened = OpenClipboard(window.Handle)); i++) Thread.Sleep(20);
                held.Set(); Thread.Sleep(milliseconds);
                if (opened) CloseClipboard();
            });
            held.Wait();
            Check(opened, "another program opens the clipboard");
        }

        internal async Task PromiseText()
        {
            bool promised = await dispatcher.InvokeAsync(() =>
            {
                for (int i = 0; i < 100; i++) { if (OpenClipboard(window.Handle)) { EmptyClipboard(); SetClipboardData(13, IntPtr.Zero); CloseClipboard(); return true; } Thread.Sleep(20); }
                return false;
            });
            Check(promised, "another program promises a text");
        }

        internal void Hang(int milliseconds) => dispatcher.BeginInvoke(() => Thread.Sleep(milliseconds));
        internal Task Idle() => dispatcher.InvokeAsync(() => { }).Task;

        static IntPtr Hook(IntPtr handle, int message, IntPtr format, IntPtr data, ref bool handled)
        {
            if (message == 0x0305) { SetClipboardData(13, Marshal.StringToHGlobalUni("prometido")); handled = true; }
            return IntPtr.Zero;
        }

        public void Dispose() => dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);

        [DllImport("user32.dll")] static extern bool OpenClipboard(IntPtr owner);
        [DllImport("user32.dll")] static extern bool CloseClipboard();
        [DllImport("user32.dll")] static extern bool EmptyClipboard();
        [DllImport("user32.dll")] static extern IntPtr SetClipboardData(uint format, IntPtr data);
    }
}
