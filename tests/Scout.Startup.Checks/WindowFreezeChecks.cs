using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scout.Core;
using Scout.Glass;
using Drawing = System.Drawing;

// The window must keep answering when a semantic pass ends and when the graphics or the capture thread are late.
internal static partial class Program
{
    const int LateMs = 1500, AnswersMs = 400;

    sealed class QuickEngine : Scout.ISemanticEngineAdapter
    {
        public Action<string>? Progress { set { } }
        public string DeviceDescription => "controlled pass fixture; no model process";
        public Task<Scout.SemanticEngineInfo> Info(CancellationToken token) => Task.FromResult(new Scout.SemanticEngineInfo("window-freeze-fixture", 256));
        public Task<float[][]> Embed(string[] texts, string kind, CancellationToken token) =>
            Task.FromResult(texts.Select(_ => { var vector = new float[256]; vector[0] = 1; return vector; }).ToArray());
        public void Dispose() { }
    }

    static async Task RunWindowFreezeChecks(Scout.MainWindow window, IndexStore store)
    {
        await CheckPassEndsOnTheWindow(window, store);
        await CheckLateGraphics();
        await CheckLateCapture();
    }

    static async Task CheckPassEndsOnTheWindow(Scout.MainWindow window, IndexStore store)
    {
        var settings = (ScoutSettings)Get(window, "settings")!;
        bool enabled = settings.SemanticEnabled, media = settings.Media.NativeMultimodalEnabled;
        var options = new Scout.SemanticEngineOptions("LlamaCpp", "CPU", "CPU", "", "", SemanticModes.Balanced);
        settings.SemanticEnabled = true; settings.Media.NativeMultimodalEnabled = false; settings.SemanticScope = SemanticScopes.All;
        settings.SemanticBackend = options.Backend; settings.SemanticDevice = options.Device; settings.SemanticNativeDevice = options.NativeDevice;
        settings.SemanticNativeRuntimePath = ""; settings.SemanticNativeModelPath = ""; settings.SemanticMode = options.Mode;
        try
        {
            var session = new Scout.SemanticEngineSession(options, ScoutSettings.DataDirectory, new QuickEngine());
            await InstallSession(window, session);
            // The last documents of a pass wait in the committer: ending it always has something to write.
            await ((Task)Call(window, "IndexSemantic")!).WaitAsync(TimeSpan.FromSeconds(60));
            string status = (string)Get(window, "semanticStatus")!, error = (string)Get(window, "semanticError")!;
            Check((int)Get(window, "fragmentEncoded")! > 0, "the pass computed and saved something: " + status);
            Check(!(bool)Get(window, "semanticPassFailed")! && error.Length == 0, "a finished pass is not recorded as failed " + error);
            Check(((TextBlock)Get(window, "Toast")!).Text == status, "the window tells how the pass ended");
            Check(!Scout.FailureLog.Recent(200).Any(entry => entry.Origin is "semantic-pass" or "dispatcher"), "ending a pass leaves no failure in the log");
            Check(ReferenceEquals(Get(window, "semanticWorker"), session), "the model stays loaded after a good pass");
        }
        finally
        {
            Call(window, "ReleaseWorker"); await (Task)Get(window, "semanticRelease")!;
            settings.SemanticEnabled = enabled; settings.Media.NativeMultimodalEnabled = media;
        }
    }

    // The graphics thread of WPF is stopped for a moment, which is what the window sees when the card is busy.
    static async Task CheckLateGraphics()
    {
        var picture = new WriteableBitmap(256, 256, 96, 96, PixelFormats.Bgr32, null);
        var face = new System.Windows.Shapes.Rectangle { Width = 120, Height = 120, Fill = new ImageBrush(picture) };
        var glass = new System.Windows.Shapes.Rectangle { Width = 120, Height = 120 };
        var stage = new Window { Width = 320, Height = 200, ShowActivated = false, ShowInTaskbar = false, Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { face, glass } } };
        stage.Show();
        using var capture = new LiquidBackdropCapture(stage);
        try
        {
            var region = new Drawing.Rectangle(0, 0, 256, 256);
            var pixels = new int[256 * 256];
            var soft = new BackdropCopy();
            soft.Update(pixels, 256, 0, 0, 256, 256, 4);
            int shade = 0;
            bool Glass() { Array.Fill(pixels, 0x101010 * (++shade % 15)); return (bool)Call(capture, "WriteScene", pixels, region, soft, region)!; }
            void Plain() { Array.Fill(pixels, 0x101010 * (++shade % 15)); picture.WritePixels(new Int32Rect(0, 0, 256, 256), pixels, 1024, 0); }
            Check(Glass(), "the first frame of the glass is written");
            glass.Fill = new ImageBrush((ImageSource)Get(capture, "softScene")!);
            Plain();
            await Task.Delay(800);
            uint graphics = GraphicsThread();
            Check(graphics != 0, "the graphics thread of WPF is found");

            uint own = Scout.UiThreadSampler.CurrentOsThreadId();
            string where = "";
            double waited = await WhileGraphicsStop(graphics, async () =>
            {
                Plain(); await stage.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                var sampler = Task.Run(async () => { await Task.Delay(500); where = Scout.UiThreadSampler.TrySample(own, 500) is { } sample ? UiStallSampleFormatter.Format(own, [sample]) ?? "" : ""; });
                var watch = Stopwatch.StartNew(); Plain(); double took = watch.Elapsed.TotalMilliseconds;
                await sampler; return took;
            });
            Console.WriteLine($"INFO plain write waited {waited:F0} ms with late graphics; window thread at {where}");
            Check(waited > AnswersMs, "a plain write of WPF does freeze the window while graphics are late");

            await Task.Delay(500);
            bool written = true;
            waited = await WhileGraphicsStop(graphics, async () =>
            {
                Glass(); await stage.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                var watch = Stopwatch.StartNew(); written = Glass(); return watch.Elapsed.TotalMilliseconds;
            });
            Console.WriteLine($"INFO glass write took {waited:F0} ms with late graphics; written={written}");
            Check(!written && waited < AnswersMs, "the glass never waits for late graphics");
            await Task.Delay(500);
            Check(Glass(), "the glass takes the newest frame when graphics are back");
        }
        finally { stage.Close(); }
    }

    static async Task<double> WhileGraphicsStop(uint thread, Func<Task<double>> act)
    {
        IntPtr handle = OpenThread(0x0002, false, thread);
        Check(handle != IntPtr.Zero && SuspendThread(handle) != uint.MaxValue, "the graphics thread stops");
        // Another thread brings it back, or the freeze of the plain write would never end.
        var back = Task.Run(async () => { await Task.Delay(LateMs).ConfigureAwait(false); ResumeThread(handle); CloseHandle(handle); });
        try { return await act(); }
        finally { await back; }
    }

    // A stream is told to stop while its thread is still busy, and at once to start again.
    static async Task CheckLateCapture()
    {
        int frames = 0, slow = 1;
        using var busy = new ManualResetEventSlim();
        var region = new Drawing.Rectangle(0, 0, 128, 128);
        var stream = new DesktopFrameStream(() =>
        {
            Interlocked.Increment(ref frames);
            if (Interlocked.Exchange(ref slow, 0) == 1) { busy.Set(); Thread.Sleep(LateMs); }
        });
        try
        {
            stream.Request(region);
            Check(await Task.Run(() => busy.Wait(10000)), "the capture thread is busy with a frame");
            var watch = Stopwatch.StartNew();
            stream.Stop(); stream.Request(region);
            double took = watch.Elapsed.TotalMilliseconds;
            Console.WriteLine($"INFO restart of a busy capture took {took:F0} ms");
            Check(took < AnswersMs, "starting the capture again does not wait for the thread that is leaving");
            int before = Volatile.Read(ref frames);
            for (int i = 0; i < 80 && Volatile.Read(ref frames) == before; i++) await Task.Delay(100);
            Check(Volatile.Read(ref frames) > before, "the capture delivers again after the restart");
            Volatile.Write(ref slow, 1); busy.Reset();
            stream.Request(new Drawing.Rectangle(32, 32, 128, 128));
            Check(await Task.Run(() => busy.Wait(10000)), "the capture thread is busy again");
            watch.Restart(); stream.Dispose();
            Check(watch.Elapsed.TotalMilliseconds < AnswersMs, "closing the glass does not wait for its thread");
        }
        finally { stream.Dispose(); }
    }

    static uint GraphicsThread()
    {
        var module = Process.GetCurrentProcess().Modules.Cast<ProcessModule>().Single(m => m.ModuleName.StartsWith("wpfgfx", StringComparison.OrdinalIgnoreCase));
        long from = module.BaseAddress.ToInt64(), to = from + module.ModuleMemorySize;
        foreach (ProcessThread thread in Process.GetCurrentProcess().Threads)
        {
            IntPtr handle = OpenThread(0x0040, false, (uint)thread.Id);
            if (handle == IntPtr.Zero) continue;
            try
            {
                if (NtQueryInformationThread(handle, 9, out IntPtr start, IntPtr.Size, IntPtr.Zero) == 0 && start.ToInt64() >= from && start.ToInt64() < to)
                    return (uint)thread.Id;
            }
            finally { CloseHandle(handle); }
        }
        return 0;
    }

    [DllImport("ntdll.dll")] static extern int NtQueryInformationThread(IntPtr thread, int kind, out IntPtr value, int size, IntPtr written);
    [DllImport("kernel32.dll")] static extern IntPtr OpenThread(uint access, bool inherit, uint thread);
    [DllImport("kernel32.dll")] static extern uint SuspendThread(IntPtr thread);
    [DllImport("kernel32.dll")] static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
}
