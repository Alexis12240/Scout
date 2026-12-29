using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Scout.Core;

namespace Scout;

internal static class RunningApps
{
    const uint ProcessQueryLimitedInformation = 0x1000;

    [DllImport("user32.dll")]
    static extern bool ShowWindowAsync(IntPtr window, int command);

    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, char[] exeName, ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CloseHandle(IntPtr handle);

    internal static string? TryReadExecutablePath(uint processId)
    {
        if (processId == 0)
        {
            return null;
        }
        IntPtr handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (handle == IntPtr.Zero)
        {
            return null;
        }
        try
        {
            var buffer = System.Buffers.ArrayPool<char>.Shared.Rent(1024);
            try
            {
                uint size = (uint)buffer.Length;
                if (!QueryFullProcessImageNameW(handle, 0, buffer, ref size) || size == 0)
                {
                    return null;
                }
                return new string(buffer, 0, (int)size);
            }
            finally
            {
                System.Buffers.ArrayPool<char>.Shared.Return(buffer);
            }
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>Captures a normalized executable-to-window map for active top-level applications.</summary>
    internal static Dictionary<string, WindowTarget> Snapshot()
    {
        var result = new Dictionary<string, WindowTarget>(StringComparer.OrdinalIgnoreCase);
        foreach (var window in Native.AppWindows())
        {
            string? rawPath = TryReadExecutablePath(window.ProcessId);
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                continue;
            }
            string? path = LauncherSelection.NormalizeExecutablePath(rawPath);
            if (!string.IsNullOrWhiteSpace(path))
            {
                result.TryAdd(path, window);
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

    internal static bool FocusMedia(NowPlayingSnapshot track)
    {
        string id=track.SourceAppId.ToLowerInvariant();
        // The browser inside another application: the windows of Edge have nothing to do with it.
        if(id.Contains("webview"))return false;
        string exe=id switch {
            var x when x.Contains("spotify")=>"spotify",
            var x when x.Contains("msedge")||x.Contains("microsoftedge")=>"msedge",
            var x when x.Contains("chrome")=>"chrome",
            var x when x.Contains("firefox")=>"firefox",
            var x when x.Contains("applemusic")=>"applemusic",
            var x when x.Contains("brave")=>"brave",
            var x when x.Contains("vlc")=>"vlc",
            _=>System.IO.Path.GetFileNameWithoutExtension(id)
        };
        if(string.IsNullOrWhiteSpace(exe))return false;
        WindowTarget? first=null;
        foreach(var window in Native.AppWindows())
        {
            string? path=TryReadExecutablePath(window.ProcessId);
            if(!string.Equals(System.IO.Path.GetFileNameWithoutExtension(path),exe,StringComparison.OrdinalIgnoreCase))continue;
            if(!string.IsNullOrWhiteSpace(track.Title)&&window.Title.Contains(track.Title,StringComparison.OrdinalIgnoreCase))return Activate(window);
            first??=window;
        }
        return first is {} match&&Activate(match);
    }

    /// <summary>Asks Windows for the application itself: one with no window, or hidden in the tray, shows up again.</summary>
    internal static bool ShowMediaApp(NowPlayingSnapshot track)
    {
        string? address=MediaAppAddress(track.SourceAppId);
        if(address is null)return false;
        try{Launcher.Open(address);return true;}
        catch(Exception error) when(error is System.ComponentModel.Win32Exception or System.IO.IOException or InvalidOperationException){FailureLog.RecordTolerated(error,"now-playing-open");return false;}
    }

    /// <summary>Only a packaged application, by its identity, or Spotify, by its own scheme.</summary>
    internal static string? MediaAppAddress(string id)
        =>System.Text.RegularExpressions.Regex.IsMatch(id,@"^[A-Za-z0-9.\-]+_[a-z0-9]{13}![A-Za-z0-9._\-]+$")?"shell:AppsFolder\\"+id
        :id.Equals("Spotify.exe",StringComparison.OrdinalIgnoreCase)?"spotify:":null;

    internal static bool Activate(WindowTarget window)
    {
        if (!Native.ValidExternal(window))
        {
            return false;
        }
        // Restored without being minimized, a maximized window would get small.
        if (Native.Minimized(window.Handle)) ShowWindowAsync(window.Handle, 9);
        SetForegroundWindow(window.Handle);
        return true;
    }
}
