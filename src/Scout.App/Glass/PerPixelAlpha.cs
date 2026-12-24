using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Scout.Glass;

/// <summary>
/// Gives a window its own transparency without <c>AllowsTransparency</c>. A layered WPF window is read back from the GPU
/// and handed to Windows on every frame, which halves the frame rate as soon as it grows; here the compositor reads the
/// alpha of the window's own surface. Without a GPU, WPF cannot present alpha this way and the window stays layered.
/// </summary>
internal static class PerPixelAlpha
{
    static readonly ConditionalWeakTable<Window, object> composed = new();

    [StructLayout(LayoutKind.Sequential)]
    struct BlurBehind { public uint Flags; public int Enable; public IntPtr Region; public int TransitionOnMaximized; }

    [DllImport("dwmapi.dll")] static extern int DwmEnableBlurBehindWindow(IntPtr window, ref BlurBehind blur);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr handle);

    /// <summary>True when the window paints its own alpha, layered or composed. Such a window has no system material.</summary>
    internal static bool Owns(Window window) => window.AllowsTransparency || composed.TryGetValue(window, out _);

    /// <summary>Call before the window has a handle.</summary>
    internal static void Prepare(Window window)
    {
        bool gpu = (RenderCapability.Tier >> 16) >= 2 && RenderOptions.ProcessRenderMode != RenderMode.SoftwareOnly;
        window.AllowsTransparency = !gpu;
        if (gpu)
            composed.AddOrUpdate(window, window);
    }

    /// <summary>Applies the composition once the handle exists.</summary>
    internal static void Attach(Window window, HwndSource source)
    {
        if (window.AllowsTransparency || !composed.TryGetValue(window, out _))
            return;
        source.CompositionTarget!.BackgroundColor = Colors.Transparent;
        void Set(int attribute, int value) => DwmSetWindowAttribute(source.Handle, attribute, ref value, sizeof(int));
        Set(2, 1);   // no non-client rendering: no system frame or shadow around the islands
        Set(33, 1);  // square corners: the islands round themselves
        Set(34, -2); // no border
        Set(38, 1);  // no system backdrop
        // An empty blur region keeps the alpha channel and blurs nothing.
        IntPtr region = CreateRectRgn(0, 0, -1, -1);
        var blur = new BlurBehind { Flags = 3, Enable = 1, Region = region };
        DwmEnableBlurBehindWindow(source.Handle, ref blur);
        DeleteObject(region);
    }
}
