using System.Threading.Tasks;
using System.Windows.Interop;
using Scout.Core;
namespace Scout;

/// <summary>Start at sign-in without a frame on screen. "--background" used to
/// Show() the window and hide it again in Loaded, which painted a visible flash
/// at sign-in. The window handle is all the hidden launcher needs (hotkeys, tray,
/// keyboard hooks, the activation event): create it, initialize the backend once,
/// defer heavy maintenance for the startup grace window, and let the first real
/// ShowScout() run Loaded for the visual tree.</summary>
public partial class MainWindow
{
    readonly BackgroundBootGracePolicy backgroundBootGrace=new();
    bool initializationStarted,startedHidden;
    void ArmBackgroundBootGrace()=>backgroundBootGrace.Arm();
    void CancelBackgroundBootGrace()=>backgroundBootGrace.Cancel();
    Task StartInitializationOnce()
    {
        if(initializationStarted)return Task.CompletedTask;
        initializationStarted=true;
        return InitializeAfterFirstFrame();
    }
    internal Task StartHidden()
    {
        // SourceInitialized registers hotkeys and the window hook on this handle.
        new WindowInteropHelper(this).EnsureHandle();
        // Saved bounds apply now, while hidden. Loaded runs only after the first
        // ShowScout() has already moved the window to the preferred monitor, so
        // restoring there would send it back to the saved one.
        startedHidden=true;ArmBackgroundBootGrace();RestoreWindow();
        ModeChoice.SelectedIndex=0;UpdateRoots();
        return ManualInitialization?Task.CompletedTask:StartInitializationOnce();
    }
}
