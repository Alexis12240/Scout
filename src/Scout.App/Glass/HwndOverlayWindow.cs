using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Scout.Glass;

/// <summary>A window whose glass must not read the pages over it as part of the desktop.</summary>
internal interface IPageHolder
{
    /// <summary>One of its windows with a page has just been created.</summary>
    void FollowPages();
}

/// <summary>
/// Lightweight non-layered owned <see cref="Window"/> that hosts an <see cref="HwndHost"/> control
/// (such as <c>WebView2</c> or <c>ShellPreviewHost</c>) pixel-for-pixel over a target
/// <see cref="FrameworkElement"/> slot inside a layered (<c>AllowsTransparency="True"</c>)
/// <see cref="MainWindow"/> without breaking airspace or stealing keyboard focus.
/// </summary>
public sealed class HwndOverlayWindow : Window, IDisposable
{
    const int GwlExStyle = -20;
    const int WsExToolWindow = 0x00000080;

    const int DwmwaWindowCornerPreference = 33;
    const int DwmwaBorderColor = 34;
    const int DwmwcpDoNotRound = 1;
    const int DwmwcpRound = 2;
    const int DwmwaColorNone = unchecked((int)0xFFFFFFFE);

    const uint SwpNoZOrder = 0x0004;
    const uint SwpNoActivate = 0x0010;
    const uint SwpNoOwnerZOrder = 0x0200;

    static readonly Brush Empty = MakeEmpty();
    static SolidColorBrush MakeEmpty() { var brush = new SolidColorBrush(Color.FromRgb(32, 32, 34)); brush.Freeze(); return brush; }

    readonly Window owner;
    FrameworkElement? targetSlot;
    IntPtr hwnd;
    bool disposed;
    bool syncing;
    bool ownerAttached;
    bool hasLastBounds;
    int lastX;
    int lastY;
    int lastWidth;
    int lastHeight;

    public HwndOverlayWindow(Window owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        this.owner = owner;

        AllowsTransparency = false;
        WindowStyle = WindowStyle.None;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        // It cannot be seen through: without a colour of its own it is white until its content draws.
        Background = Empty;
        WindowStartupLocation = WindowStartupLocation.Manual;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        Left = -32000;
        Top = -32000;
        Width = 1;
        Height = 1;

        SourceInitialized += OnSourceInitialized;
        owner.LocationChanged += OnOwnerGeometryChanged;
        owner.SizeChanged += OnOwnerSizeChanged;
        owner.IsVisibleChanged += OnOwnerVisibilityChanged;
        owner.StateChanged += OnOwnerStateChanged;
        owner.Closed += OnOwnerClosed;

        TryAttachOwner();
    }

    /// <summary>True when a target slot is currently attached to this overlay.</summary>
    public bool IsAttached => targetSlot is not null && !disposed;

    /// <summary>The currently tracked target slot inside the owner window, if any.</summary>
    public FrameworkElement? TargetSlot => targetSlot;

    Int32Rect? screen;

    /// <summary>Takes the whole screen given, in its own pixels, or goes back over its slot with null.</summary>
    public void FillScreen(Int32Rect? whole)
    {
        if (disposed || screen.Equals(whole)) return;
        screen = whole;
        hasLastBounds = false;
        if (hwnd != IntPtr.Zero) RoundCorners(hwnd, whole is null);
        SyncBounds();
    }

    /// <summary>
    /// Attaches <paramref name="content"/> (e.g., <c>WebView2</c> or <c>ShellPreviewHost</c>) to this
    /// overlay window, shows it without stealing focus, applies DWM rounded corners, and pins it
    /// pixel-for-pixel to <paramref name="targetSlot"/>'s screen bounds.
    /// </summary>
    public void AttachTarget(FrameworkElement targetSlot, UIElement content)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(targetSlot);
        ArgumentNullException.ThrowIfNull(content);

        if (!ReferenceEquals(this.targetSlot, targetSlot))
        {
            UnsubscribeTargetSlot();
            this.targetSlot = targetSlot;
            targetSlot.LayoutUpdated += OnTargetLayoutUpdated;
            targetSlot.SizeChanged += OnTargetSizeChanged;
            targetSlot.IsVisibleChanged += OnTargetVisibilityChanged;
            targetSlot.Unloaded += OnTargetUnloaded;
            hasLastBounds = false;
        }

        if (!ReferenceEquals(Content, content))
        {
            Content = content;
        }

        TryAttachOwner();
        SyncBounds();
    }

    /// <summary>
    /// Synchronizes this overlay window's screen position and size atomically via Win32
    /// <c>SetWindowPos</c> (<c>SWP_NOACTIVATE | SWP_NOOWNERZORDER</c>) to match the attached
    /// target slot's DPI-scaled screen bounds.
    /// </summary>
    public void SyncBounds()
    {
        if (disposed || syncing)
            return;

        syncing = true;
        try
        {
            if (targetSlot is null
                || Content is null
                || !owner.IsVisible
                || owner.WindowState == WindowState.Minimized
                || !targetSlot.IsVisible)
            {
                HideWithoutDetaching();
                return;
            }

            if (!TryComputeScreenBounds(targetSlot, out int px, out int py, out int pw, out int ph, out Rect dipBounds))
            {
                HideWithoutDetaching();
                return;
            }

            if (screen is { } whole)
            {
                (px, py, pw, ph) = (whole.X, whole.Y, whole.Width, whole.Height);
            }

            TryAttachOwner();

            // Over the taskbar too while it fills the screen.
            bool above = owner.Topmost || screen is not null;
            if (Topmost != above)
            {
                Topmost = above;
            }

            if (!IsVisible)
            {
                // Seed DIP bounds before first Show() to prevent any visual flash at stale coordinates.
                Left = dipBounds.Left;
                Top = dipBounds.Top;
                Width = dipBounds.Width;
                Height = dipBounds.Height;
                Show();
                hasLastBounds = false;
                // While it was hidden it did not follow the glass.
                (owner as IPageHolder)?.FollowPages();
            }

            if (hwnd == IntPtr.Zero)
            {
                hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    ApplyNativeStyles(hwnd);
                }
            }

            if (hwnd != IntPtr.Zero
                && (!hasLastBounds || px != lastX || py != lastY || pw != lastWidth || ph != lastHeight))
            {
                SetWindowPos(
                    hwnd,
                    IntPtr.Zero,
                    px,
                    py,
                    pw,
                    ph,
                    SwpNoZOrder | SwpNoActivate | SwpNoOwnerZOrder);

                lastX = px;
                lastY = py;
                lastWidth = pw;
                lastHeight = ph;
                hasLastBounds = true;
            }
        }
        finally
        {
            syncing = false;
        }
    }

    /// <summary>
    /// Hides the overlay and detaches its hosted content cleanly without disposing reusable
    /// controls such as <c>WebView2</c>.
    /// </summary>
    public void DetachAndHide()
    {
        UnsubscribeTargetSlot();
        hasLastBounds = false;
        if (screen is not null)
        {
            screen = null;
            if (hwnd != IntPtr.Zero) RoundCorners(hwnd, true);
        }

        if (Content is not null)
        {
            Content = null;
        }

        if (IsVisible)
        {
            Hide();
        }
    }

    /// <summary>Unsubscribes all event handlers, detaches content, and closes the overlay window.</summary>
    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;

        DetachAndHide();

        SourceInitialized -= OnSourceInitialized;
        owner.LocationChanged -= OnOwnerGeometryChanged;
        owner.SizeChanged -= OnOwnerSizeChanged;
        owner.IsVisibleChanged -= OnOwnerVisibilityChanged;
        owner.StateChanged -= OnOwnerStateChanged;
        owner.Closed -= OnOwnerClosed;

        hwnd = IntPtr.Zero;

        try
        {
            if (!Dispatcher.HasShutdownStarted)
            {
                Close();
            }
        }
        catch (InvalidOperationException)
        {
            // Ignore if already closing or closed with the owner window.
        }
    }

    void OnSourceInitialized(object? sender, EventArgs e)
    {
        hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            ApplyNativeStyles(hwnd);
            (owner as IPageHolder)?.FollowPages();
        }
    }

    void OnOwnerGeometryChanged(object? sender, EventArgs e) => SyncBounds();

    void OnOwnerSizeChanged(object sender, SizeChangedEventArgs e) => SyncBounds();

    void OnOwnerVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => SyncBounds();

    void OnOwnerStateChanged(object? sender, EventArgs e) => SyncBounds();

    void OnOwnerClosed(object? sender, EventArgs e) => Dispose();

    void OnTargetLayoutUpdated(object? sender, EventArgs e) => SyncBounds();

    void OnTargetSizeChanged(object sender, SizeChangedEventArgs e) => SyncBounds();

    void OnTargetVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => SyncBounds();

    void OnTargetUnloaded(object sender, RoutedEventArgs e) => HideWithoutDetaching();

    void HideWithoutDetaching()
    {
        hasLastBounds = false;
        if (IsVisible)
        {
            Hide();
        }
    }

    void UnsubscribeTargetSlot()
    {
        if (targetSlot is null)
            return;

        targetSlot.LayoutUpdated -= OnTargetLayoutUpdated;
        targetSlot.SizeChanged -= OnTargetSizeChanged;
        targetSlot.IsVisibleChanged -= OnTargetVisibilityChanged;
        targetSlot.Unloaded -= OnTargetUnloaded;
        targetSlot = null;
    }

    void TryAttachOwner()
    {
        if (ownerAttached || disposed)
            return;

        IntPtr ownerHandle = new WindowInteropHelper(owner).Handle;
        if (ownerHandle == IntPtr.Zero)
            return;

        try
        {
            Owner = owner;
            ownerAttached = true;
        }
        catch (InvalidOperationException)
        {
            // Owner is not yet ready or is already closing.
        }
    }

    static bool TryComputeScreenBounds(
        FrameworkElement slot,
        out int px,
        out int py,
        out int pw,
        out int ph,
        out Rect dipBounds)
    {
        px = py = pw = ph = 0;
        dipBounds = Rect.Empty;

        double actualWidth = slot.ActualWidth;
        double actualHeight = slot.ActualHeight;
        if (actualWidth < 1.0 || actualHeight < 1.0 || double.IsNaN(actualWidth) || double.IsNaN(actualHeight))
            return false;

        var presentationSource = PresentationSource.FromVisual(slot);
        if (presentationSource?.CompositionTarget is null)
            return false;

        Matrix toDevice = presentationSource.CompositionTarget.TransformToDevice;
        Matrix fromDevice = presentationSource.CompositionTarget.TransformFromDevice;

        Point topLeftPx;
        Point bottomRightPx;
        try
        {
            topLeftPx = slot.PointToScreen(new Point(0, 0));
            bottomRightPx = slot.PointToScreen(new Point(actualWidth, actualHeight));
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        double rawWidthPx = bottomRightPx.X - topLeftPx.X;
        double rawHeightPx = bottomRightPx.Y - topLeftPx.Y;
        if (rawWidthPx < 1.0 || rawHeightPx < 1.0)
        {
            rawWidthPx = actualWidth * toDevice.M11;
            rawHeightPx = actualHeight * toDevice.M22;
        }

        px = (int)Math.Round(topLeftPx.X);
        py = (int)Math.Round(topLeftPx.Y);
        pw = Math.Max(1, (int)Math.Round(rawWidthPx));
        ph = Math.Max(1, (int)Math.Round(rawHeightPx));

        Point topLeftDip = fromDevice.Transform(new Point(px, py));
        double widthDip = Math.Max(1.0, pw * fromDevice.M11);
        double heightDip = Math.Max(1.0, ph * fromDevice.M22);
        dipBounds = new Rect(topLeftDip.X, topLeftDip.Y, widthDip, heightDip);
        return true;
    }

    static void ApplyNativeStyles(IntPtr handle)
    {
        nint exStyle = GetWindowLongPtrCompat(handle, GwlExStyle);
        nint desiredStyle = exStyle | WsExToolWindow;
        if (desiredStyle != exStyle)
        {
            SetWindowLongPtrCompat(handle, GwlExStyle, desiredStyle);
        }

        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            RoundCorners(handle, true);

            int borderColor = DwmwaColorNone;
            _ = DwmSetWindowAttribute(handle, DwmwaBorderColor, ref borderColor, sizeof(int));
        }
    }

    static void RoundCorners(IntPtr handle, bool round)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        int corners = round ? DwmwcpRound : DwmwcpDoNotRound;
        _ = DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref corners, sizeof(int));
    }

    static nint GetWindowLongPtrCompat(IntPtr hWnd, int nIndex) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : GetWindowLong32(hWnd, nIndex);

    static nint SetWindowLongPtrCompat(IntPtr hWnd, int nIndex, nint dwNewLong) =>
        IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, dwNewLong) : SetWindowLong32(hWnd, nIndex, (int)dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    static extern nint GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    static extern nint SetWindowLongPtr64(IntPtr hWnd, int nIndex, nint dwNewLong);

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);
}
