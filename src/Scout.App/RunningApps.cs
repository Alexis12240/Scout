using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Scout.Core;

namespace Scout;

internal static class RunningApps
{
    [DllImport("user32.dll")]
    static extern bool ShowWindowAsync(IntPtr window, int command);

    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr window);

    /// <summary>Captures a normalized executable-to-window map for active top-level applications.</summary>
    internal static Dictionary<string, WindowTarget> Snapshot()
    {
        var result = new Dictionary<string, WindowTarget>(StringComparer.OrdinalIgnoreCase);
        foreach (var window in Native.AppWindows())
        {
            try
            {
                using var process = Process.GetProcessById((int)window.ProcessId);
                string? path = LauncherSelection.NormalizeExecutablePath(process.MainModule?.FileName);
                if (!string.IsNullOrWhiteSpace(path))
                {
                    result.TryAdd(path, window);
                }
            }
            catch
            {
                // Elevated, protected or already exited processes cannot be inspected; skip that window.
            }
        }
        return result;
    }

    /// <summary>Safely resolves a running window for a target path, ignoring empty, special, or missing targets.</summary>
    internal static bool TryMatch(IReadOnlyDictionary<string, WindowTarget> running, string? targetPath, out WindowTarget window)
    {
        window = default;
        string? normalized = LauncherSelection.NormalizeExecutablePath(targetPath);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return false;
        }
        return running.TryGetValue(normalized, out window) && Native.ValidExternal(window);
    }

    internal static bool Activate(WindowTarget window)
    {
        if (!Native.ValidExternal(window))
        {
            return false;
        }
        ShowWindowAsync(window.Handle, 9);
        SetForegroundWindow(window.Handle);
        return true;
    }
}
