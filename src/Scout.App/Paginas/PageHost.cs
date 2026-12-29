using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Scout;

/// <summary>The window that holds the browser of a page. It draws nothing of its own. One of WPF waits for everything Scout has
/// still to draw each time it is moved, and this one moves in every frame while the glass around it grows or shrinks.</summary>
sealed class PageHost : IDisposable
{
    const string ClassName = "Scout.PageHost";
    const int ActivateMessage = 0x6, ShowMessage = 0x18, PlaceMessage = 0x46, GoneMessage = 0x82;
    const uint ShowIt = 0x40;
    /// <summary>Where the flags are in what Windows says about a new place: after two handles and four numbers.</summary>
    static readonly int PlaceFlags = IntPtr.Size * 2 + sizeof(int) * 4;

    static readonly Dictionary<IntPtr, PageHost> all = [];
    // Windows keeps calling it: it cannot be collected.
    static readonly WindowProcedure procedure = Listen;
    static bool registered;

    internal IntPtr Handle { get; private set; }

    /// <summary>Only while this is so can anyone put it on screen.</summary>
    internal bool MayShow { get; set; }

    /// <summary>It becomes the active window.</summary>
    internal event Action? Activated;

    /// <param name="ground">Its colour until the browser draws, as Windows writes it: blue, green and red.</param>
    internal PageHost(string title, int style, int extended, IntPtr owner, uint ground)
    {
        var module = GetModuleHandle(null);
        if (!registered)
        {
            var kind = new WindowClass
            {
                Size = Marshal.SizeOf<WindowClass>(), Procedure = Marshal.GetFunctionPointerForDelegate(procedure),
                Module = module, Cursor = LoadCursor(IntPtr.Zero, new IntPtr(32512)), Ground = CreateSolidBrush(ground), Name = ClassName
            };
            if (RegisterClassEx(ref kind) == 0) throw new System.ComponentModel.Win32Exception();
            registered = true;
        }
        Handle = CreateWindowEx(extended, ClassName, title, style, -32000, -32000, 1, 1, owner, IntPtr.Zero, module, IntPtr.Zero);
        if (Handle == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        all[Handle] = this;
    }

    /// <summary>Only Scout puts it on screen: Windows also brings back the windows of another one, when it was minimized and is restored,
    /// and it would be there empty, over everything and taking the clicks.</summary>
    static IntPtr Listen(IntPtr window, int message, IntPtr how, IntPtr data)
    {
        if (all.TryGetValue(window, out var host))
        {
            if (message == GoneMessage) { all.Remove(window); host.Handle = IntPtr.Zero; }
            else if (message == ActivateMessage && (how.ToInt64() & 0xFFFF) != 0) host.Activated?.Invoke();
            else if (!host.MayShow && message == ShowMessage && how != IntPtr.Zero) return IntPtr.Zero;
            else if (!host.MayShow && message == PlaceMessage)
            {
                uint flags = (uint)Marshal.ReadInt32(data, PlaceFlags);
                if ((flags & ShowIt) != 0) Marshal.WriteInt32(data, PlaceFlags, (int)(flags & ~ShowIt));
            }
        }
        return DefWindowProc(window, message, how, data);
    }

    public void Dispose()
    {
        Activated = null;
        if (Handle != IntPtr.Zero) DestroyWindow(Handle);
    }

    delegate IntPtr WindowProcedure(IntPtr window, int message, IntPtr how, IntPtr data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WindowClass
    {
        public int Size; public uint Style; public IntPtr Procedure; public int ClassExtra, WindowExtra;
        public IntPtr Module, Icon, Cursor, Ground;
        public string? Menu; public string Name; public IntPtr SmallIcon;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll", EntryPoint = "RegisterClassExW", CharSet = CharSet.Unicode, SetLastError = true)] static extern ushort RegisterClassEx(ref WindowClass kind);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateWindowEx(int extended, string kind, string title, int style, int x, int y, int width, int height, IntPtr owner, IntPtr menu, IntPtr module, IntPtr data);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll", EntryPoint = "DefWindowProcW")] static extern IntPtr DefWindowProc(IntPtr window, int message, IntPtr how, IntPtr data);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr window);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll", EntryPoint = "LoadCursorW")] static extern IntPtr LoadCursor(IntPtr module, IntPtr cursor);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("gdi32.dll")] static extern IntPtr CreateSolidBrush(uint color);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
}
