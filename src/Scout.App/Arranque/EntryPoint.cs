using System;
using System.Runtime.CompilerServices;
namespace Scout;

/// <summary>Scout.exe starts here. A helper process (dictation, meaning search, images, OCR,
/// PDF text) answers and leaves before WPF, the theme and the window code are loaded, so it
/// only costs what its own work needs. Anything else opens the launcher.</summary>
internal static class EntryPoint
{
    [STAThread]
    static int Main(string[] args)=>RunWorker(args)??RunLauncher();

    internal static int? RunWorker(string[] args)=>
        SettingsFocusWorker.TryRun(args)??NtfsSetup.TryRun(args)??NativeWorkerProtocol.TryRun(args)??Scout.Core.PdfPageTextWorker.TryRun(args)
        ??MediaVisualWorker.TryRun(args)??MediaOcrWorker.TryRun(args)??DictationWorker.TryRun(args);

    // Kept apart so that a helper never resolves App nor the WPF assemblies behind it.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int RunLauncher()
    {
        var app=new App();
        app.InitializeComponent();
        return app.Run();
    }
}
