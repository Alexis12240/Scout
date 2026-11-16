using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
namespace Scout;
internal static class RunningApps
{
    [DllImport("user32.dll")]static extern bool ShowWindowAsync(IntPtr window,int command);
    [DllImport("user32.dll")]static extern bool SetForegroundWindow(IntPtr window);
    internal static Dictionary<string,WindowTarget> Snapshot()
    {
        var result=new Dictionary<string,WindowTarget>(StringComparer.OrdinalIgnoreCase);
        foreach(var window in Native.AppWindows())try
        {using var process=Process.GetProcessById((int)window.ProcessId);var path=process.MainModule?.FileName;if(path is not null)result.TryAdd(path,window);}
        catch{ /* Elevated, protected or already exited processes cannot be inspected; skip that window. */ }
        return result;
    }
    internal static bool Activate(WindowTarget window)
    {if(!Native.ValidExternal(window))return false;ShowWindowAsync(window.Handle,9);SetForegroundWindow(window.Handle);return true;}
}
