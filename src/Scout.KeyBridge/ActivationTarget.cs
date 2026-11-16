using System.Runtime.InteropServices;
namespace Scout.KeyBridge;
internal static class ActivationTarget
{
    [DllImport("user32.dll")]static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")]static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")]static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll")]static extern IntPtr GetAncestor(IntPtr window,uint flags);
    [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr window,out uint pid);
    [DllImport("user32.dll")]internal static extern IntPtr GetForegroundWindow();
    internal static bool Valid(IntPtr window,uint pid)
    {
        if(window==IntPtr.Zero||!IsWindow(window)||GetAncestor(window,1)!=GetDesktopWindow()||GetAncestor(window,2)!=window)return false;
        GetWindowThreadProcessId(window,out uint actual);return actual==pid;
    }
    internal static bool OwnsForeground(IntPtr window)=>IsWindowVisible(window)&&GetForegroundWindow()==window;
}
