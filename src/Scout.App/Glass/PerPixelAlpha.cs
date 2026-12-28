using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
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

    static bool Gpu => (RenderCapability.Tier >> 16) >= 2 && RenderOptions.ProcessRenderMode != RenderMode.SoftwareOnly;

    /// <summary>Call before the window has a handle.</summary>
    internal static void Prepare(Window window)
    {
        bool gpu = Gpu;
        window.AllowsTransparency = !gpu;
        if (gpu)
            composed.AddOrUpdate(window, window);
    }

    /// <summary>The same for a popup; call once, before it opens. It makes a new window every time it does.</summary>
    internal static void Prepare(Popup popup, UIElement content)
    {
        popup.AllowsTransparency = !Gpu;
        if (popup.AllowsTransparency)
            return;
        // WPF paints it black until its content is in it, so this is the first moment that holds.
        PresentationSource.AddSourceChangedHandler(content, (_, e) =>
        {
            if (e.NewSource is not HwndSource source)
                return;
            Compose(source);
            Still(source);
        });
    }

    /// <summary>It is born and goes by itself: Windows adds no movement of its own.</summary>
    internal static void Still(HwndSource source)
    {
        int on = 1;
        DwmSetWindowAttribute(source.Handle, 3, ref on, sizeof(int));
    }

    /// <summary>Applies the composition once the handle exists.</summary>
    internal static void Attach(Window window, HwndSource source)
    {
        if (window.AllowsTransparency || !composed.TryGetValue(window, out _))
            return;
        Compose(source);
    }

    static void Compose(HwndSource source)
    {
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
