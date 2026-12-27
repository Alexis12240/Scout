using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Scout;

/// <summary>Whether somebody is being read the screen aloud. Other programs also listen to the focus (remote desktops, window managers,
/// keyboards on the screen), so that alone does not tell it.</summary>
internal static class ScreenReader
{
    const uint GetScreenReader = 0x0046;

    internal static Func<bool>? OverrideForTests;

    internal static bool Running => OverrideForTests?.Invoke() ?? (Announced() || Narrator());

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SystemParametersInfo(uint action, uint size, [MarshalAs(UnmanagedType.Bool)] out bool value, uint flags);

    static bool Announced() => SystemParametersInfo(GetScreenReader, 0, out bool running, 0) && running;

    // The one of Windows does not announce itself.
    static bool Narrator()
    {
        var found = Process.GetProcessesByName("Narrator");
        foreach (var process in found) process.Dispose();
        return found.Length > 0;
    }
}
