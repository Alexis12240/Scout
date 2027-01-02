using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Scout.Core;
using Drawing = System.Drawing;

namespace Scout.Glass;

/// <summary>Active rendering backend for <see cref="LiquidBackdropCapture"/>.</summary>
public enum LiquidGlassBackend
{
    Disabled,
    Suspended,
    GpuShader,
    RustNative,
    ManagedFallback
}

/// <summary>
/// Liquid glass backdrop capture manager for WPF windows.
/// Defaults to live <c>WDA_EXCLUDEFROMCAPTURE</c> refraction so moving videos and windows behind Scout
/// refract in real time. <see cref="CapturePreShowSnapshot"/> pre-populates the very first frame before
/// <c>Show()</c> for zero blank flash, and <see cref="ToggleSnipping"/> (F8) temporarily switches to
/// <c>WDA_NONE</c> for 30 seconds so Snipping Tool / OBS / Teams can capture Scout.
/// Renders through a 3-tier pipeline: <see cref="LiquidGlassEffect"/> GPU PS 3.0 -> Rust <c>scout_lens_*</c>
/// -> pure C# fallback. Automatically suspends on High Contrast, Battery Saver, RDP sessions, hidden/minimized windows, or errors.
/// </summary>
public sealed class LiquidBackdropCapture : IDisposable
{
    const uint WdaNone = 0x00000000;
    const uint WdaExcludeFromCapture = 0x00000011;
    const uint MonitorDefaultToNearest = 0x00000002;
    const int SmRemoteSession = 0x1000;
    const int SmXVirtualScreen = 76;
    const int SmYVirtualScreen = 77;
    const int SmCxVirtualScreen = 78;
    const int SmCyVirtualScreen = 79;
    const int MinGpuShaderPower = 15;
    const int MaxSurfacePixels = 16_777_216;
    const int MaxMonitorPixels = 33_554_432;
    const int HalftoneStretchMode = 4;
    const uint SrcCopyRop = 0x00CC0020;
    const uint CaptureBltRop = 0x40000000;
    const uint SrcCopyCaptureBltRop = SrcCopyRop | CaptureBltRop;
    const uint BlacknessRop = 0x00000042;
    const uint DibRgbColors = 0;
    const uint BiRgb = 0;

    /// <summary>
    /// Default capture affinity policy: <see langword="true"/> (<c>WDA_EXCLUDEFROMCAPTURE</c>, real-time live refraction)
    /// so moving videos and windows behind Scout refract live. <see cref="ToggleSnipping"/> (F8) temporarily switches to
    /// <c>WDA_NONE</c> for 30s when capturing Scout with Snipping Tool, OBS, or Teams.
    /// </summary>
    public const bool DefaultUseExcludeFromCapture = true;

    readonly Window window;
    readonly List<Surface> surfaces = [];
    readonly Stopwatch clock = Stopwatch.StartNew();

    PixelShader? sharedShader;
    bool shaderProbed;
    bool isEnabled;
    bool isSuspended;
    bool affinityApplied;
    /// <summary>Hidden before it could be put back in pictures; done once it is shown.</summary>
    bool affinityStale;
    bool useExcludeFromCapture = DefaultUseExcludeFromCapture;
    bool hasPreShowSnapshot;
    bool isRenderingHooked;
    bool isDragging;
    bool dragSessionActive;
    bool dragPositionDirty;
    double dragPendingLeft = double.NaN;
    double dragPendingTop = double.NaN;
    bool disposed;
    int epoch;
    int power = 72;
    bool prism = true;
    double dispersion = LiquidGlassEffect.DefaultDispersion;
    string? suspendReason;
    string? lastError;
    DragMonitorSnapshot? dragSnapshot;
    bool fetchingDragMonitor;
    Drawing.Rectangle fetchingDragBounds;
    int dragGeneration;

    // Live scene: one blurred copy of the desktop, shared by every lens and by the island fusion. The desktop as it is stays
    // in the stream, which measures how light it is: writing it here too took window time with every frame.
    const int SceneMargin = 128;
    const int DragSceneMargin = 320;
    const int SceneMinMargin = 48;
    DesktopFrameStream? stream;
    WriteableBitmap? softScene;
    Drawing.Rectangle sceneRegion;
    Drawing.Rectangle requestedRegion;
    long sceneSeen;
    int scenePending;
    bool sceneBusy;
    DispatcherTimer? sceneRetry;
    bool streaming;

    // Reusable single-StretchBlt unified capture state (active when 2+ islands are visible).
    readonly WaitCallback unifiedWorkCallback;
    readonly Action unifiedCompleteAction;
    UnifiedBatchItem[] stagingBatch = new UnifiedBatchItem[4];
    UnifiedBatchItem[] unifiedBatch = new UnifiedBatchItem[4];
    int unifiedBatchCount;
    Drawing.Rectangle unifiedUnionRect;
    int unifiedUnionSw;
    int unifiedUnionSh;
    int unifiedToken;
    Exception? unifiedError;
    int unifiedBusy;
    int unifiedReleasePending;
    int[]? unifiedSrc;
    NativeDibBuffer? unifiedDib;
    int unifiedBufW;
    int unifiedBufH;

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr hwnd);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);

    [StructLayout(LayoutKind.Sequential)]
    struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MonitorInfo
    {
        public int cbSize;
        public NativeRect rcMonitor;
        public NativeRect rcWork;
        public uint dwFlags;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")]
    static extern int GetSystemMetrics(int nIndex);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")]
    static extern IntPtr GetDC(IntPtr hWnd);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")]
    static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("gdi32.dll")]
    static extern int SetStretchBltMode(IntPtr hdc, int mode);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SetBrushOrgEx(IntPtr hdc, int x, int y, IntPtr lppt);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("gdi32.dll", SetLastError = true)]
    static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool DeleteDC(IntPtr hdc);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("gdi32.dll", SetLastError = true)]
    static extern IntPtr CreateDIBSection(
        IntPtr hdc,
        ref BitmapInfo pbmi,
        uint usage,
        out IntPtr ppvBits,
        IntPtr hSection,
        uint offset);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("gdi32.dll", SetLastError = true)]
    static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool DeleteObject(IntPtr ho);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool BitBlt(
        IntPtr hdcDest,
        int xDest,
        int yDest,
        int wDest,
        int hDest,
        IntPtr hdcSrc,
        int xSrc,
        int ySrc,
        uint rop);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool PatBlt(
        IntPtr hdc,
        int x,
        int y,
        int w,
        int h,
        uint rop);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GdiFlush();

    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfoHeader
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfo
    {
        public BitmapInfoHeader bmiHeader;
        public uint bmiColors;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool StretchBlt(
        IntPtr hdcDest,
        int xDest,
        int yDest,
        int wDest,
        int hDest,
        IntPtr hdcSrc,
        int xSrc,
        int ySrc,
        int wSrc,
        int hSrc,
        uint rop);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    [StructLayout(LayoutKind.Sequential)]
    struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag; // 1 = Battery Saver ON
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    public LiquidBackdropCapture(Window window)
    {
        this.window = window ?? throw new ArgumentNullException(nameof(window));
        unifiedWorkCallback = RunUnifiedCaptureWork;
        unifiedCompleteAction = CompleteUnifiedCapture;
        captureTimer = new DispatcherTimer(DispatcherPriority.Background, window.Dispatcher);
        captureTimer.Tick += PollBackdrop;
        window.LocationChanged += OnMoved;
        window.IsVisibleChanged += OnWindowVisibilityChanged;
        window.StateChanged += OnWindowStateChanged;
        window.Closed += OnWindowClosed;
        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
    }

    /// <summary>Raised when enabled/suspended state or active backend tier changes.</summary>
    public event EventHandler? StateChanged;

    /// <summary>Raised when a window drag session starts (<see langword="true"/>) or ends (<see langword="false"/>).</summary>
    public event Action<bool>? DragStateChanged;

    /// <summary>Raised after the lenses were given a newer desktop frame or a new crop.</summary>
    public event Action? SceneChanged;

    /// <summary>What lies behind one lens, a few times per second while the live scene is on.</summary>
    public event Action<Border, BackdropSample>? BackdropSampled;

    /// <summary>True while the lenses are fed by the live desktop stream rather than by polled GDI captures.</summary>
    public bool IsStreaming => streaming;

    public bool IsEnabled => isEnabled;
    public bool IsSuspended => isSuspended;

    /// <summary>The desktop behind Scout cannot be read now, for a reason that does not depend on the window.</summary>
    internal bool CannotRead => isSuspended && suspendReason is "rdp" or "battery-saver" or "error";
    public bool HasPreShowSnapshot => hasPreShowSnapshot;
    public string? SuspendReason => suspendReason;
    public string? LastError => lastError;

    /// <summary>
    /// When <see langword="true"/> (default), enables live <c>WDA_EXCLUDEFROMCAPTURE</c> desktop polling
    /// for real-time refraction behind Scout. When <see langword="false"/>, stays in <c>WDA_NONE</c>
    /// Pre-Show Snapshot mode (compatible with screenshots and screen sharing).
    /// </summary>
    public bool UseExcludeFromCapture
    {
        get => useExcludeFromCapture;
        set
        {
            if (disposed || useExcludeFromCapture == value)
            {
                return;
            }
            useExcludeFromCapture = value;
            if (isEnabled)
            {
                EvaluateEnvironmentAndApply();
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
            else if (!value)
            {
                ClearDisplayAffinity();
            }
        }
    }

    /// <summary>Switches between Pre-Show Snapshot mode (<see langword="false"/>) and opt-in live polling (<see langword="true"/>).</summary>
    public void SetLiveCaptureMode(bool enabled) => UseExcludeFromCapture = enabled;

    public int Power
    {
        get => power;
        set
        {
            int clamped = Math.Clamp(value, 0, 100);
            if (power == clamped)
            {
                return;
            }
            power = clamped;
            RestyleSurfaces();
        }
    }

    public bool Prism
    {
        get => prism;
        set
        {
            if (prism == value)
            {
                return;
            }
            prism = value;
            RestyleSurfaces();
        }
    }

    public double Dispersion
    {
        get => dispersion;
        set
        {
            double clamped = Math.Clamp(value, 0.0, 1.0);
            if (Math.Abs(dispersion - clamped) < 1e-4)
            {
                return;
            }
            dispersion = clamped;
            RestyleSurfaces();
        }
    }

    /// <summary>Blur of lists and the player, in DIPs: enough for the text behind to stop competing with theirs.</summary>
    public const double PanelBlur = 4.0;

    /// <summary>The lens as the settings ask for it.</summary>
    public GlassOptics Optics => new(power * 0.01, prism ? dispersion : 0.0);

    public LiquidGlassBackend ActiveBackend
    {
        get
        {
            if (!isEnabled)
            {
                return LiquidGlassBackend.Disabled;
            }
            if (isSuspended)
            {
                return LiquidGlassBackend.Suspended;
            }
            if (sharedShader is not null && power >= MinGpuShaderPower)
            {
                return LiquidGlassBackend.GpuShader;
            }
            return NativeIdentity.IsLensAvailable
                ? LiquidGlassBackend.RustNative
                : LiquidGlassBackend.ManagedFallback;
        }
    }

    /// <summary>A second window beside the launcher whose glass reads the same scene, or zero.</summary>
    internal IntPtr Companion { get; set; }

    /// <summary>Gives a small window of the launcher the same visibility as the launcher itself: out of the picture its own
    /// glass bends, or in sight while the user takes a screenshot (F8).</summary>
    /// <remarks>Not a hidden one: Windows paints it again on changing this, empty and over everything. It follows once it is shown.</remarks>
    internal void Follow(IntPtr small)
    {
        if (IsWindowVisible(small))
        {
            SetWindowDisplayAffinity(small, affinityApplied ? WdaExcludeFromCapture : WdaNone);
        }
    }

    IntPtr[] pages = [];

    /// <summary>Windows that follow this one and hold a web page, see <see cref="DesktopFrameStream.Pages"/>.</summary>
    internal void CoverWith(IntPtr[] windows)
    {
        pages = windows;
        if (stream is not null)
        {
            stream.Pages = windows;
        }
    }

    /// <summary>Registers a lens that nothing else is known about: it only bends, and its tint and edge go over it.</summary>
    public void AttachSurface(Border target) => AttachSurface(new GlassLayers(target));

    /// <summary>Registers an island to receive the desktop behind it.</summary>
    public void AttachSurface(GlassLayers layers, bool isPrimary = false)
    {
        var target = layers.Lens;
        if (disposed)
        {
            return;
        }
        for (int i = 0; i < surfaces.Count; i++)
        {
            if (ReferenceEquals(surfaces[i].Lens, target))
            {
                return;
            }
        }
        var surface = new Surface(this, layers, isPrimary);
        surfaces.Add(surface);
        if (isEnabled && !isSuspended)
        {
            surface.StyleLens();
        }
    }

    /// <summary>Unregisters and disposes a previously attached <see cref="Border"/> lens surface.</summary>
    public void DetachSurface(Border target)
    {
        for (int i = surfaces.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(surfaces[i].Lens, target))
            {
                surfaces[i].Dispose();
                surfaces.RemoveAt(i);
            }
        }
    }

    /// <summary>Enables or disables opt-in liquid refraction capture.</summary>
    public void SetEnabled(bool enabled)
    {
        if (disposed || isEnabled == enabled)
        {
            return;
        }
        isEnabled = enabled;
        lastError = null;
        if (!enabled)
        {
            DeactivateCapture(null);
        }
        else
        {
            EvaluateEnvironmentAndApply();
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Re-evaluates High Contrast, Battery Saver, RDP, and window visibility state.</summary>
    public void RefreshEnvironmentState()
    {
        if (disposed || !isEnabled)
        {
            return;
        }
        EvaluateEnvironmentAndApply();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Captures a clean desktop snapshot behind each attached surface using <c>WDA_NONE</c>
    /// (ideally right before <see cref="Window.Show"/> while Scout is still hidden, or on drag-end / explicit refresh).
    /// Feeds the GPU <see cref="LiquidGlassEffect"/> without hiding Scout from Snipping Tool / OBS / Teams.
    /// </summary>
    public void CapturePreShowSnapshot()
    {
        if (disposed || !isEnabled)
        {
            return;
        }
        if (CheckSystemSuspended(out string? reason))
        {
            DeactivateCapture(reason);
            StateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (!shaderProbed)
        {
            shaderProbed = true;
            sharedShader = LiquidGlassEffect.TryGetSharedShader(out _);
        }

        bool temporarilyExcluded = false;
        IntPtr hwnd = IntPtr.Zero;
        try
        {
            // When the window is already visible in WDA_NONE mode (e.g. EndDrag or explicit refresh),
            // exclude only for the synchronous CopyFromScreen call and immediately restore WDA_NONE.
            if (window.IsVisible && !affinityApplied)
            {
                hwnd = GetWindowHandle();
                if (hwnd != IntPtr.Zero && SetWindowDisplayAffinity(hwnd, WdaExcludeFromCapture))
                {
                    temporarilyExcluded = true;
                }
            }

            bool capturedAny = false;
            for (int i = 0; i < surfaces.Count; i++)
            {
                if (surfaces[i].CaptureSnapshotSync())
                {
                    capturedAny = true;
                }
            }

            if (capturedAny)
            {
                hasPreShowSnapshot = true;
                if (!window.IsVisible)
                {
                    // Keep the snapshot ready for the first frame of Show().
                    isSuspended = false;
                    suspendReason = null;
                }
            }
        }
        catch (Exception ex)
        {
            SuspendOnError(ex.Message);
        }
        finally
        {
            if (temporarilyExcluded && hwnd != IntPtr.Zero)
            {
                SetWindowDisplayAffinity(hwnd, WdaNone);
            }
        }
    }

    /// <summary>
    /// Immediately dispatches a high-priority asynchronous backdrop capture on the ThreadPool
    /// without blocking the UI thread, then resumes live polling. Used on window show and drag end
    /// in live <c>WDA_EXCLUDEFROMCAPTURE</c> mode so the first refracted frame lands in ~8–16 ms.
    /// </summary>
    public void RequestImmediateCapture()
    {
        if (disposed || !isEnabled || isSuspended || isDragging || !useExcludeFromCapture)
        {
            return;
        }
        for (int i = 0; i < surfaces.Count; i++)
        {
            surfaces[i].ResetThrottle();
        }
        Tick();
        WakeCapture();
    }

    bool ShadesGlass => sharedShader is not null && power >= MinGpuShaderPower;

    bool IsGpuDirect => power == 0 || ShadesGlass;

    /// <summary>Pre-captures the current monitor asynchronously on the ThreadPool ahead of a window drag.</summary>
    public void PrimeDragTiles()
    {
        if (streaming || disposed || !isEnabled || isSuspended || isDragging || !useExcludeFromCapture || !affinityApplied)
        {
            return;
        }
        if (!TryGetCurrentMonitorBounds(out var bounds))
        {
            return;
        }
        if (dragSnapshot is not null
            && dragSnapshot.Bounds == bounds
            && (clock.Elapsed.TotalSeconds - dragSnapshot.CapturedSeconds) < 0.35
            && (IsGpuDirect || dragSnapshot.FallbackPixels is not null))
        {
            return;
        }
        CaptureMonitorAsync(bounds, primeOnly: true);
    }

    /// <summary>
    /// Enters zero-stall full-monitor GPU drag mode: captures the current monitor ONCE
    /// (or reuses a fresh primed snapshot) and updates lens UV/crop offsets purely on GPU
    /// during <see cref="UpdateDragPosition"/>.
    /// </summary>
    public void BeginDrag()
    {
        if (disposed)
        {
            return;
        }
        if (!dragSessionActive)
        {
            dragSessionActive = true;
            DragStateChanged?.Invoke(true);
        }
        if (!isEnabled || isSuspended)
        {
            return;
        }
        isDragging = true;
        dragPositionDirty = false;
        dragPendingLeft = window.Left;
        dragPendingTop = window.Top;
        if (!useExcludeFromCapture || !affinityApplied)
        {
            return;
        }

        if (streaming)
        {
            // The live stream keeps running: the glass goes on showing what is really behind it while it moves.
            dragSceneFilled = false;
            stream!.Hot = true;
            RequestScene();
            return;
        }

        captureTimer.Stop();
        if (TryGetCurrentMonitorBounds(out var bounds))
        {
            bool canReuse = dragSnapshot is not null
                && dragSnapshot.Bounds == bounds
                && (clock.Elapsed.TotalSeconds - dragSnapshot.CapturedSeconds) < 0.50
                && (IsGpuDirect || dragSnapshot.FallbackPixels is not null);
            if (!canReuse)
            {
                dragGeneration++;
                fetchingDragMonitor = false;
                try
                {
                    dragSnapshot = CaptureMonitorSync(bounds, needFallbackPixels: !IsGpuDirect);
                }
                catch (Exception ex)
                {
                    SuspendOnError(ex.Message);
                    return;
                }
            }
            if (dragSnapshot is not null)
            {
                for (int i = 0; i < surfaces.Count; i++)
                {
                    surfaces[i].BindDragSnapshot(dragSnapshot);
                }
            }
        }

        HookRendering();
        ApplyDragCropNow();
    }

    /// <summary>
    /// Coalesces high-polling-rate <c>LocationChanged</c> notifications by recording the latest
    /// window position dirty flag; <see cref="ImageBrush.Viewbox"/> updates are applied strictly
    /// once per VSync frame inside <see cref="CompositionTarget.Rendering"/>.
    /// </summary>
    public void UpdateDragPosition()
    {
        if (disposed || !isEnabled || isSuspended || !isDragging || !useExcludeFromCapture)
        {
            return;
        }
        double left = window.Left;
        double top = window.Top;
        if (!dragPositionDirty || left != dragPendingLeft || top != dragPendingTop)
        {
            dragPendingLeft = left;
            dragPendingTop = top;
            dragPositionDirty = true;
        }
    }

    void ApplyDragCropNow()
    {
        if (disposed || !isEnabled || isSuspended || !isDragging || !useExcludeFromCapture)
        {
            return;
        }
        if (TryGetCurrentMonitorBounds(out var currentMonitor)
            && (dragSnapshot is null || dragSnapshot.Bounds != currentMonitor))
        {
            CaptureMonitorAsync(currentMonitor, primeOnly: false);
        }
        var snapshot = dragSnapshot;
        if (snapshot is null)
        {
            return;
        }
        for (int i = 0; i < surfaces.Count; i++)
        {
            surfaces[i].UpdateDragCrop(snapshot);
        }
    }

    /// <summary>Exits drag mode, releases the full-monitor drag snapshot, and resumes live polling cleanly.</summary>
    public void EndDrag()
    {
        bool wasSessionActive = dragSessionActive;
        dragSessionActive = false;
        dragPositionDirty = false;
        dragPendingLeft = double.NaN;
        dragPendingTop = double.NaN;
        if (!isDragging)
        {
            ClearDragSnapshot();
            if (wasSessionActive)
            {
                DragStateChanged?.Invoke(false);
            }
            return;
        }
        isDragging = false;
        if (stream is not null)
        {
            stream.Hot = false;
        }
        if (streaming)
        {
            DragStateChanged?.Invoke(false);
            RequestScene();
            UpdateCrops();
            return;
        }
        UnhookRendering();
        ClearDragSnapshot();
        for (int i = 0; i < surfaces.Count; i++)
        {
            surfaces[i].EndDrag();
        }
        if (wasSessionActive)
        {
            DragStateChanged?.Invoke(false);
        }
        if (useExcludeFromCapture)
        {
            RequestImmediateCapture();
        }
        else if (isEnabled && !isSuspended)
        {
            CapturePreShowSnapshot();
        }
    }

    /// <summary>Triggers a single capture/render step across all attached surfaces.</summary>
    public void Tick()
    {
        if (streaming || disposed || !isEnabled || isSuspended || isDragging)
        {
            return;
        }
        if (CheckEnvironmentSuspended(out string? reason))
        {
            DeactivateCapture(reason);
            StateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (surfaces.Count >= 2 && TryTickUnified())
        {
            return;
        }
        for (int i = 0; i < surfaces.Count; i++)
        {
            surfaces[i].Draw();
        }
    }

    bool TryTickUnified()
    {
        if (Volatile.Read(ref unifiedBusy) != 0)
        {
            return false;
        }

        int surfaceCount = surfaces.Count;
        if (stagingBatch.Length < surfaceCount)
        {
            stagingBatch = new UnifiedBatchItem[surfaceCount];
        }

        double now = clock.Elapsed.TotalSeconds;
        int eligibleCount = 0;
        for (int i = 0; i < surfaceCount; i++)
        {
            if (surfaces[i].TryPrepareCapture(now, out var prepared))
            {
                stagingBatch[eligibleCount++] = new UnifiedBatchItem(surfaces[i], prepared);
            }
        }

        if (eligibleCount == 0)
        {
            return true;
        }
        if (eligibleCount == 1)
        {
            stagingBatch[0].Surface.DrawPrepared(now, in stagingBatch[0].Prepared);
            return true;
        }

        var firstRect = stagingBatch[0].Prepared.CaptureRect;
        int unionLeft = firstRect.Left;
        int unionTop = firstRect.Top;
        int unionRight = firstRect.Right;
        int unionBottom = firstRect.Bottom;
        for (int i = 1; i < eligibleCount; i++)
        {
            var r = stagingBatch[i].Prepared.CaptureRect;
            if (r.Left < unionLeft) unionLeft = r.Left;
            if (r.Top < unionTop) unionTop = r.Top;
            if (r.Right > unionRight) unionRight = r.Right;
            if (r.Bottom > unionBottom) unionBottom = r.Bottom;
        }

        int unionW = unionRight - unionLeft;
        int unionH = unionBottom - unionTop;
        if (unionW <= 0 || unionH <= 0 || (long)unionW * unionH > MaxMonitorPixels)
        {
            for (int i = 0; i < eligibleCount; i++)
            {
                stagingBatch[i].Surface.DrawPrepared(now, in stagingBatch[i].Prepared);
            }
            return true;
        }

        if (Interlocked.CompareExchange(ref unifiedBusy, 1, 0) != 0)
        {
            return false;
        }

        if (unifiedBatch.Length < eligibleCount)
        {
            unifiedBatch = new UnifiedBatchItem[eligibleCount];
        }

        int acquiredCount = 0;
        for (int i = 0; i < eligibleCount; i++)
        {
            var surface = stagingBatch[i].Surface;
            if (!surface.TryAcquireBusy())
            {
                continue;
            }
            surface.CommitPrepared(now, in stagingBatch[i].Prepared);
            unifiedBatch[acquiredCount++] = stagingBatch[i];
        }

        if (acquiredCount < 2)
        {
            if (acquiredCount == 1)
            {
                unifiedBatch[0].Surface.ReleaseBusy();
                Volatile.Write(ref unifiedBusy, 0);
                unifiedBatch[0].Surface.DrawPrepared(now, in unifiedBatch[0].Prepared);
                return true;
            }
            Volatile.Write(ref unifiedBusy, 0);
            return true;
        }

        unifiedBatchCount = acquiredCount;
        unifiedUnionRect = new Drawing.Rectangle(unionLeft, unionTop, unionW, unionH);
        unifiedUnionSw = ScaleDimension(unionW);
        unifiedUnionSh = ScaleDimension(unionH);
        unifiedToken = epoch;
        unifiedError = null;
        if (!ThreadPool.QueueUserWorkItem(unifiedWorkCallback))
        {
            for (int i = 0; i < acquiredCount; i++)
            {
                unifiedBatch[i].Surface.ReleaseBusy();
            }
            Volatile.Write(ref unifiedBusy, 0);
            return false;
        }
        return true;
    }

    void EnsureUnifiedBuffer(int sw, int sh)
    {
        if (unifiedDib is not null && unifiedBufW == sw && unifiedBufH == sh && unifiedSrc is not null)
        {
            return;
        }
        ClearUnifiedBuffers();
        int len = sw * sh;
        unifiedSrc = new int[len];
        unifiedDib = new NativeDibBuffer(sw, sh);
        unifiedBufW = sw;
        unifiedBufH = sh;
    }

    void ClearUnifiedBuffers()
    {
        Volatile.Write(ref unifiedReleasePending, 0);
        unifiedDib?.Dispose();
        unifiedDib = null;
        unifiedSrc = null;
        unifiedBufW = 0;
        unifiedBufH = 0;
    }

    void RunUnifiedCaptureWork(object? _)
    {
        bool anyChanged = false;
        bool anyReleasePending = false;
        Exception? error = null;
        int count = unifiedBatchCount;
        try
        {
            EnsureUnifiedBuffer(unifiedUnionSw, unifiedUnionSh);
            if (CopyScreenScaled(unifiedDib!, unifiedUnionRect))
            {
                unifiedDib!.CopyTo(unifiedSrc!);

                double sx = (double)unifiedUnionSw / unifiedUnionRect.Width;
                double sy = (double)unifiedUnionSh / unifiedUnionRect.Height;
                for (int i = 0; i < count; i++)
                {
                    ref var item = ref unifiedBatch[i];
                    var r = item.Prepared.CaptureRect;
                    int sw = item.Prepared.Sw;
                    int sh = item.Prepared.Sh;
                    int cropX = Math.Clamp((int)Math.Round((r.X - unifiedUnionRect.X) * sx), 0, Math.Max(0, unifiedUnionSw - sw));
                    int cropY = Math.Clamp((int)Math.Round((r.Y - unifiedUnionRect.Y) * sy), 0, Math.Max(0, unifiedUnionSh - sh));
                    int copyW = Math.Min(sw, unifiedUnionSw - cropX);
                    int copyH = Math.Min(sh, unifiedUnionSh - cropY);
                    bool changed = item.Surface.ConsumeUnifiedSlice(
                        unifiedSrc!,
                        unifiedUnionSw,
                        cropX,
                        cropY,
                        copyW,
                        copyH,
                        sw,
                        sh,
                        item.Prepared.Spread,
                        item.Prepared.Level);
                    item.Changed = changed;
                    if (changed)
                    {
                        anyChanged = true;
                    }
                    if (item.Surface.IsReleasePending)
                    {
                        anyReleasePending = true;
                    }
                }
            }
            else
            {
                for (int i = 0; i < count; i++)
                {
                    unifiedBatch[i].Changed = false;
                    if (unifiedBatch[i].Surface.IsReleasePending)
                    {
                        anyReleasePending = true;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            error = ex;
        }

        unifiedError = error;

        if (error is null
            && !anyChanged
            && !anyReleasePending
            && Volatile.Read(ref unifiedReleasePending) == 0)
        {
            for (int i = 0; i < count; i++)
            {
                unifiedBatch[i].Surface.ReleaseBusy();
            }
            Volatile.Write(ref unifiedBusy, 0);
            return;
        }

        if (window.Dispatcher.HasShutdownStarted)
        {
            for (int i = 0; i < count; i++)
            {
                unifiedBatch[i].Surface.ReleaseBusy();
            }
            Volatile.Write(ref unifiedBusy, 0);
            return;
        }

        window.Dispatcher.BeginInvoke(DispatcherPriority.Render, unifiedCompleteAction);
    }

    void CompleteUnifiedCapture()
    {
        int count = unifiedBatchCount;
        int token = unifiedToken;
        Exception? error = unifiedError;
        unifiedError = null;

        bool validBase = !disposed && error is null && token == epoch && isEnabled && !isSuspended && !isDragging && !streaming;
        try
        {
            for (int i = 0; i < count; i++)
            {
                ref var item = ref unifiedBatch[i];
                item.Surface.CompleteFromUnified(
                    validBase,
                    item.Changed,
                    item.Prepared.Sw,
                    item.Prepared.Sh,
                    item.Prepared.Level,
                    item.Prepared.GpuDirect);
            }
        }
        finally
        {
            for (int i = 0; i < count; i++)
            {
                unifiedBatch[i].Surface.ReleaseBusy();
            }
            if (Volatile.Read(ref unifiedReleasePending) != 0)
            {
                ClearUnifiedBuffers();
            }
            Volatile.Write(ref unifiedBusy, 0);
        }

        if (error is not null && !disposed)
        {
            SuspendOnError(error.Message);
        }
    }

    readonly struct PreparedCapture
    {
        public readonly int W;
        public readonly int H;
        public readonly int Sw;
        public readonly int Sh;
        public readonly Point TopLeft;
        public readonly Point BottomRight;
        public readonly Drawing.Rectangle CaptureRect;
        public readonly int Level;
        public readonly double ActiveDispersion;
        public readonly double CornerRadiusDevicePixels;
        public readonly int Spread;
        public readonly bool GpuDirect;

        public PreparedCapture(
            int w,
            int h,
            int sw,
            int sh,
            Point topLeft,
            Point bottomRight,
            Drawing.Rectangle captureRect,
            int level,
            double activeDispersion,
            double cornerRadiusDevicePixels,
            int spread,
            bool gpuDirect)
        {
            W = w;
            H = h;
            Sw = sw;
            Sh = sh;
            TopLeft = topLeft;
            BottomRight = bottomRight;
            CaptureRect = captureRect;
            Level = level;
            ActiveDispersion = activeDispersion;
            CornerRadiusDevicePixels = cornerRadiusDevicePixels;
            Spread = spread;
            GpuDirect = gpuDirect;
        }
    }

    struct UnifiedBatchItem
    {
        public Surface Surface;
        public PreparedCapture Prepared;
        public bool Changed;

        public UnifiedBatchItem(Surface surface, PreparedCapture prepared)
        {
            Surface = surface;
            Prepared = prepared;
            Changed = false;
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        isEnabled = false;
        captureTimer.Stop();
        captureTimer.Tick -= PollBackdrop;
        window.LocationChanged -= OnMoved;
        window.IsVisibleChanged -= OnWindowVisibilityChanged;
        window.StateChanged -= OnWindowStateChanged;
        window.Closed -= OnWindowClosed;
        SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;

        DeactivateCapture(null);
        stream?.Dispose();
        stream = null;
        softScene = null;
        for (int i = 0; i < surfaces.Count; i++)
        {
            surfaces[i].Dispose();
        }
        surfaces.Clear();
    }

    readonly System.Windows.Threading.DispatcherTimer snipTimer = new() { Interval = TimeSpan.FromSeconds(30) };

    public void ToggleSnipping()
    {
        if (disposed || !isEnabled) return;
        if (!useExcludeFromCapture)
        {
            // Already WDA_NONE in Pre-Show Snapshot mode; Scout is visible to Snipping Tool / OBS / Teams.
            ClearDisplayAffinity();
            return;
        }
        if (snipTimer.IsEnabled) { ResumeGlass(null, EventArgs.Empty); return; }
        if (isSuspended || !affinityApplied || !SetWindowDisplayAffinity(GetWindowHandle(), WdaNone)) return;
        affinityApplied = false;
        StopStream();
        epoch++;
        UnhookRendering();
        isSuspended = true;
        suspendReason = "snipping";
        snipTimer.Tick += ResumeGlass;
        snipTimer.Start();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    void StopSnipping()
    {
        snipTimer.Stop();
        snipTimer.Tick -= ResumeGlass;
    }

    void ResumeGlass(object? sender, EventArgs args)
    {
        StopSnipping();
        RefreshEnvironmentState();
    }

    void EvaluateEnvironmentAndApply()
    {
        if (CheckEnvironmentSuspended(out string? reason))
        {
            DeactivateCapture(reason);
            return;
        }

        IntPtr hwnd = GetWindowHandle();
        if (snipTimer.IsEnabled) return;
        if (hwnd == IntPtr.Zero)
        {
            DeactivateCapture("no-hwnd");
            return;
        }

        if (useExcludeFromCapture)
        {
            if (!affinityApplied)
            {
                if (!SetWindowDisplayAffinity(hwnd, WdaExcludeFromCapture))
                {
                    int err = Marshal.GetLastWin32Error();
                    SuspendOnError($"SetWindowDisplayAffinity failed (Win32 {err}).");
                    return;
                }
                affinityApplied = true;
                affinityStale = false;
            }
        }
        else
        {
            ClearDisplayAffinity();
            captureTimer.Stop();
            UnhookRendering();
        }

        if (!shaderProbed)
        {
            shaderProbed = true;
            sharedShader = LiquidGlassEffect.TryGetSharedShader(out _);
        }

        isSuspended = false;
        suspendReason = null;
        epoch++;
        RestyleSurfaces();
        if (useExcludeFromCapture)
        {
            RequestImmediateCapture();
        }
        else if (!hasPreShowSnapshot)
        {
            CapturePreShowSnapshot();
        }
    }

    void DeactivateCapture(string? reason)
    {
        StopSnipping();
        StopStream();
        if (!string.Equals(reason, "window-hidden", StringComparison.Ordinal))
        {
            softScene = null;
        }
        epoch++;
        bool wasSessionActive = dragSessionActive;
        dragSessionActive = false;
        dragPositionDirty = false;
        dragPendingLeft = double.NaN;
        dragPendingTop = double.NaN;
        isDragging = false;
        hasPreShowSnapshot = false;
        ClearDragSnapshot();
        isSuspended = isEnabled && reason is not null;
        suspendReason = reason;
        UnhookRendering();
        if (!string.Equals(reason, "window-hidden", StringComparison.Ordinal))
        {
            if (Volatile.Read(ref unifiedBusy) != 0)
            {
                Volatile.Write(ref unifiedReleasePending, 1);
                if (Volatile.Read(ref unifiedBusy) == 0)
                {
                    ClearUnifiedBuffers();
                }
            }
            else
            {
                ClearUnifiedBuffers();
            }
        }
        for (int i = 0; i < surfaces.Count; i++)
        {
            surfaces[i].SuspendSurface(reason);
        }
        ClearDisplayAffinity();
        if (wasSessionActive)
        {
            DragStateChanged?.Invoke(false);
        }
    }

    void SuspendOnError(string message)
    {
        lastError = message;
        DeactivateCapture("error");
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    void ClearDisplayAffinity()
    {
        if (!affinityApplied && !affinityStale)
        {
            return;
        }
        affinityApplied = false;
        IntPtr hwnd = GetWindowHandle();
        // Hidden it is in no picture either way, and changing it would paint it again.
        affinityStale = hwnd != IntPtr.Zero && !IsWindowVisible(hwnd);
        if (hwnd != IntPtr.Zero && !affinityStale)
        {
            SetWindowDisplayAffinity(hwnd, WdaNone);
        }
    }

    IntPtr GetWindowHandle()
    {
        try
        {
            return new WindowInteropHelper(window).Handle;
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    // Only dragging needs a composition callback. The desktop can change even
    // when Scout is stationary, so retain an adaptive poll for live tiles.
    readonly DispatcherTimer captureTimer;
    void OnMoved(object? sender, EventArgs e)
    {
        if (isDragging)
        {
            if (streaming)
            {
                RequestScene();
                UpdateCrops();
            }
            else if (dragPositionDirty)
            {
                dragPositionDirty = false;
                ApplyDragCropNow();
            }
            return;
        }
        WakeCapture();
    }

    void WakeCapture()
    {
        if (disposed || !isEnabled || isSuspended || isDragging || !useExcludeFromCapture)
        {
            return;
        }
        if (WantsStream)
        {
            RequestScene();
            if (streaming)
            {
                UpdateCrops();
                return;
            }
        }
        captureTimer.Interval = TimeSpan.FromMilliseconds(16);
        captureTimer.Start();
    }

    bool WantsStream => !disposed && isEnabled && !isSuspended && useExcludeFromCapture && affinityApplied && IsGpuDirect
        && stream?.Failed != true;

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    /// <summary>Keeps the streamed region around the window. It is wider than the window so moving it only slides
    /// the crop; a new region is asked for before the margin runs out.</summary>
    void RequestScene()
    {
        IntPtr hwnd = GetWindowHandle();
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var rect))
        {
            return;
        }
        var bounds = Drawing.Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
        if (Companion != IntPtr.Zero && GetWindowRect(Companion, out var beside))
        {
            bounds = Drawing.Rectangle.Union(bounds, Drawing.Rectangle.FromLTRB(beside.Left, beside.Top, beside.Right, beside.Bottom));
        }
        if (bounds.Width < 32 || bounds.Height < 32 || (long)bounds.Width * bounds.Height > MaxSurfacePixels)
        {
            return;
        }
        var needed = Drawing.Rectangle.Inflate(bounds, SceneMinMargin, SceneMinMargin);
        // A drag starts by reading the whole monitor once: however fast the window is thrown, what it uncovers before the
        // next read is already in the scene.
        if (isDragging && !dragSceneFilled)
        {
            requestedRegion = AlignToCopy(Drawing.Rectangle.Union(System.Windows.Forms.Screen.FromRectangle(bounds).Bounds, bounds));
            stream ??= new DesktopFrameStream(OnStreamFrame) { Pages = pages };
            stream.Blur = SoftBlur;
            stream.Hot = true;
            stream.Request(requestedRegion);
            return;
        }
        int margin = isDragging ? DragSceneMargin : SceneMargin;
        var wanted = AlignToCopy(Drawing.Rectangle.Inflate(bounds, margin, margin));
        if (requestedRegion.Size == wanted.Size && requestedRegion.Contains(needed) && stream is not null)
        {
            return;
        }
        requestedRegion = wanted;
        stream ??= new DesktopFrameStream(OnStreamFrame) { Pages = pages };
        stream.Blur = SoftBlur;
        stream.Hot = isDragging;
        stream.Request(wanted);
    }

    // Capture thread: at most one pending UI update, which always takes the newest frame.
    void OnStreamFrame()
    {
        if (Interlocked.Exchange(ref scenePending, 1) != 0 || window.Dispatcher.HasShutdownStarted)
        {
            return;
        }
        window.Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(TakeSceneFrame));
    }

    void TakeSceneFrame()
    {
        Volatile.Write(ref scenePending, 0);
        if (stream is null)
        {
            return;
        }
        if (stream.Failed)
        {
            StopStream();
            WakeCapture();
            return;
        }
        sceneBusy = false;
        if (!WantsStream || !stream.TryRead(ref sceneSeen, WriteScene))
        {
            if (sceneBusy)
            {
                RetryScene();
            }
            return;
        }
        if (!streaming)
        {
            streaming = true;
            captureTimer.Stop();
        }
        UpdateCrops();
        if (stream.PresentedAt is > 0 and var at)
            SceneShown?.Invoke(System.Diagnostics.Stopwatch.GetElapsedTime(at));
    }

    /// <summary>The glass took a new picture of the desktop, this long after it was on the screen.</summary>
    internal event Action<TimeSpan>? SceneShown;

    // A still desktop sends no more frames, so the one that could not be written has to be asked for again.
    void RetryScene()
    {
        if (sceneRetry is null)
        {
            sceneRetry = new DispatcherTimer(DispatcherPriority.Render, window.Dispatcher) { Interval = TimeSpan.FromMilliseconds(8) };
            sceneRetry.Tick += (_, _) =>
            {
                sceneRetry.Stop();
                TakeSceneFrame();
            };
        }
        sceneRetry.Start();
    }

    /// <summary>Writes a frame into the scene. A bitmap cannot be written while the graphics thread still copies its previous
    /// content; WPF waits there without limit, and with a busy graphics card the whole window froze. False instead: the
    /// glass keeps the frame it has and takes the newest one as soon as the bitmap is free.</summary>
    bool WriteScene(int[] pixels, Drawing.Rectangle region, BackdropCopy soft, Drawing.Rectangle softArea)
    {
        // The scene is the whole desktop and each read refreshes one part of it, so a crop never falls outside.
        var desktop = System.Windows.Forms.SystemInformation.VirtualScreen;
        if (softScene is null || sceneRegion != desktop)
        {
            softScene = CreateSoftBitmap((desktop.Width + 1) / BackdropCopy.Factor, (desktop.Height + 1) / BackdropCopy.Factor);
            sceneRegion = desktop;
        }
        if (!region.IntersectsWith(desktop))
        {
            return true;
        }
        if (!softScene.TryLock(new Duration(TimeSpan.Zero)))
        {
            sceneBusy = true;
            return false;
        }
        try
        {
            // Requested regions start on a whole pixel of the copy, see AlignToCopy.
            int softX = (softArea.X - desktop.X) / BackdropCopy.Factor, softY = (softArea.Y - desktop.Y) / BackdropCopy.Factor;
            if (softX >= 0 && softY >= 0 && softX + soft.Width <= softScene.PixelWidth && softY + soft.Height <= softScene.PixelHeight)
            {
                softScene.WritePixels(new Int32Rect(0, 0, soft.Width, soft.Height), soft.Pixels, soft.Width * 4, softX, softY);
            }
        }
        finally { softScene.Unlock(); }
        if (isDragging && region == requestedRegion)
        {
            dragSceneFilled = true;
        }
        return true;
    }

    // At this resolution a pixel of the copy measures the same as the desktop pixels it stands for, so every crop is
    // still written in desktop pixels.
    static WriteableBitmap CreateSoftBitmap(int width, int height)
        => new(width, height, 96.0 / BackdropCopy.Factor, 96.0 / BackdropCopy.Factor, PixelFormats.Bgr32, null);

    static Drawing.Rectangle AlignToCopy(Drawing.Rectangle region)
    {
        var desktop = System.Windows.Forms.SystemInformation.VirtualScreen;
        static int Down(int value) => (int)Math.Floor(value / (double)BackdropCopy.Factor) * BackdropCopy.Factor;
        return Drawing.Rectangle.FromLTRB(
            desktop.X + Down(region.Left - desktop.X), desktop.Y + Down(region.Top - desktop.Y),
            desktop.X - Down(desktop.X - region.Right), desktop.Y - Down(desktop.Y - region.Bottom));
    }

    double SoftBlur => BackdropCopy.Blur * VisualTreeHelper.GetDpi(window).DpiScaleX;

    int aheadX, aheadY;
    bool dragSceneFilled;

    // The scene in the coordinates of the frame being drawn, see DrawAhead.
    Drawing.Rectangle ShownRegion => new(sceneRegion.X - aheadX, sceneRegion.Y - aheadY, sceneRegion.Width, sceneRegion.Height);

    /// <summary>Draws the glass for a window that is about to move by this many pixels. What WPF draws now is presented
    /// one frame later, while a window move shows at once; a drag draws first and moves afterwards so both coincide.</summary>
    internal void DrawAhead(int x, int y)
    {
        aheadX = x;
        aheadY = y;
        UpdateCrops();
    }

    /// <summary>Points every lens at the piece of desktop that is exactly behind it.</summary>
    public void UpdateCrops()
    {
        if (!streaming || softScene is null)
        {
            return;
        }
        for (int i = 0; i < surfaces.Count; i++)
        {
            surfaces[i].ShowScene(softScene, ShownRegion);
        }
        SceneChanged?.Invoke();
    }

    /// <summary>Light of the soft desktop behind <paramref name="target"/>, one value per column from left to right.
    /// It captures nothing: it reads the copy that the glass already shows. False when there is no live scene.</summary>
    internal bool TryReadLight(FrameworkElement target, Span<double> light)
    {
        if (!streaming || softScene is null || PresentationSource.FromVisual(target) is null)
        {
            return false;
        }
        Point from = target.PointToScreen(new Point()), to = target.PointToScreen(new Point(target.ActualWidth, target.ActualHeight));
        var shown = ShownRegion;
        return TintedLight.Read(softScene.BackBuffer, softScene.BackBufferStride, softScene.PixelWidth, softScene.PixelHeight,
            (int)(from.X - shown.X) / BackdropCopy.Factor, (int)(from.Y - shown.Y) / BackdropCopy.Factor,
            (int)(to.X - shown.X) / BackdropCopy.Factor, (int)(to.Y - shown.Y) / BackdropCopy.Factor, light);
    }

    /// <summary>Points <paramref name="brush"/> at the desktop behind <paramref name="target"/>, limited to the
    /// <paramref name="local"/> rectangle. False when there is no live scene.</summary>
    public bool TryCropScene(FrameworkElement target, ImageBrush brush, Rect local)
    {
        if (!streaming || softScene is null || PresentationSource.FromVisual(target) is null)
        {
            return false;
        }
        CropScene(brush, softScene, ShownRegion, target.PointToScreen(local.TopLeft), target.PointToScreen(local.BottomRight));
        return true;
    }

    static void CropScene(ImageBrush brush, WriteableBitmap scene, Drawing.Rectangle region, Point topLeft, Point bottomRight)
    {
        if (!ReferenceEquals(brush.ImageSource, scene))
        {
            brush.ImageSource = scene;
        }
        var crop = new Rect(new Point(topLeft.X - region.X, topLeft.Y - region.Y), new Point(bottomRight.X - region.X, bottomRight.Y - region.Y));
        if (brush.Viewbox != crop)
        {
            brush.Viewbox = crop;
        }
    }

    internal static ImageBrush CreateSceneBrush()
    {
        var brush = new ImageBrush { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute };
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.Linear);
        return brush;
    }

    void StopStream()
    {
        streaming = false;
        requestedRegion = Drawing.Rectangle.Empty;
        sceneRetry?.Stop();
        // Frames read before the stop may still show the desktop of another moment; never present them later.
        sceneSeen = stream?.Sequence ?? 0;
        stream?.Stop();
    }

    void PollBackdrop(object? sender, EventArgs e)
    {
        if (streaming)
        {
            captureTimer.Stop();
            return;
        }
        bool moving = window is MainWindow { IslandsInMotion: true };
        bool needsInitialBrush = false;
        bool quiet = true;
        for (int i = 0; i < surfaces.Count; i++)
        {
            var s = surfaces[i];
            if (!s.Lens.IsVisible)
            {
                continue;
            }
            if (s.Lens.Background is not ImageBrush)
            {
                needsInitialBrush = true;
            }
            if (!s.Stable)
            {
                quiet = false;
            }
        }
        if (!moving || needsInitialBrush)
        {
            Tick();
        }
        captureTimer.Interval = TimeSpan.FromMilliseconds(moving ? 24 : quiet ? 66 : 16);
    }

    void HookRendering()
    {
        captureTimer.Stop();
        if (isRenderingHooked)
        {
            return;
        }
        CompositionTarget.Rendering += OnCompositionRendering;
        isRenderingHooked = true;
    }

    void UnhookRendering()
    {
        captureTimer.Stop();
        if (!isRenderingHooked)
        {
            return;
        }
        CompositionTarget.Rendering -= OnCompositionRendering;
        isRenderingHooked = false;
    }

    TimeSpan lastFrame = TimeSpan.MinValue;
    void OnCompositionRendering(object? sender, EventArgs e)
    {
        if (e is RenderingEventArgs frame)
        {
            if (lastFrame == frame.RenderingTime) return;
            lastFrame = frame.RenderingTime;
        }
        if (isDragging)
        {
            if (dragPositionDirty)
            {
                dragPositionDirty = false;
                ApplyDragCropNow();
            }
            return;
        }
        if (window is MainWindow { IslandsInMotion: true })
        {
            bool allHaveBrush = true;
            for (int i = 0; i < surfaces.Count; i++)
            {
                var s = surfaces[i];
                if (s.Lens.IsVisible && s.Lens.Background is not ImageBrush)
                {
                    allHaveBrush = false;
                    break;
                }
            }
            if (allHaveBrush)
            {
                return;
            }
        }
        Tick();
    }

    void ClearDragSnapshot()
    {
        dragGeneration++;
        dragSnapshot = null;
        fetchingDragMonitor = false;
    }

    bool TryGetCurrentMonitorBounds(out Drawing.Rectangle bounds)
    {
        IntPtr hwnd = GetWindowHandle();
        if (hwnd != IntPtr.Zero)
        {
            IntPtr hMonitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
            if (hMonitor != IntPtr.Zero)
            {
                var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
                if (GetMonitorInfo(hMonitor, ref info))
                {
                    int w = info.rcMonitor.Right - info.rcMonitor.Left;
                    int h = info.rcMonitor.Bottom - info.rcMonitor.Top;
                    if (w > 0 && h > 0 && (long)w * h <= MaxMonitorPixels)
                    {
                        bounds = new Drawing.Rectangle(info.rcMonitor.Left, info.rcMonitor.Top, w, h);
                        return true;
                    }
                }
            }
        }
        var fallback = System.Windows.Forms.Screen.PrimaryScreen?.Bounds
            ?? System.Windows.Forms.SystemInformation.VirtualScreen;
        if (fallback.Width > 0 && fallback.Height > 0 && (long)fallback.Width * fallback.Height <= MaxMonitorPixels)
        {
            bounds = fallback;
            return true;
        }
        bounds = Drawing.Rectangle.Empty;
        return false;
    }

    /// <summary>Capture resolution for a device-pixel dimension. Always 1:1: near-clear glass makes any
    /// downsampling visible as pixelation, and an unscaled BitBlt avoids the HALFTONE StretchBlt cost.</summary>
    static int ScaleDimension(int pixels) => Math.Max(2, pixels);

    DragMonitorSnapshot? CaptureMonitorSync(Drawing.Rectangle bounds, bool needFallbackPixels)
    {
        int w = bounds.Width;
        int h = bounds.Height;
        if (w <= 0 || h <= 0 || (long)w * h > MaxMonitorPixels)
        {
            return null;
        }

        int sw = ScaleDimension(w);
        int sh = ScaleDimension(h);

        if (ShadesGlass)
        {
            var pixels = new int[sw * sh];
            CaptureRegionScaledIntoBuffer(bounds, sw, sh, pixels);
            return new DragMonitorSnapshot(bounds, sw, sh, SoftImage(pixels, sw, sh, SoftBlur), null, clock.Elapsed.TotalSeconds);
        }
        if (!needFallbackPixels)
        {
            using var dib = new NativeDibBuffer(sw, sh);
            CopyScreenScaled(dib, bounds);
            var wb = new WriteableBitmap(sw, sh, 96, 96, PixelFormats.Bgr32, null);
            wb.WritePixels(new Int32Rect(0, 0, sw, sh), dib.Bits, dib.ByteLength, dib.Stride);
            return new DragMonitorSnapshot(bounds, sw, sh, wb, null, clock.Elapsed.TotalSeconds);
        }

        int[] data = new int[sw * sh];
        CaptureRegionScaledIntoBuffer(bounds, sw, sh, data);
        var frozen = BitmapSource.Create(sw, sh, 96, 96, PixelFormats.Bgr32, null, data, sw * 4);
        frozen.Freeze();
        return new DragMonitorSnapshot(bounds, sw, sh, frozen, data, clock.Elapsed.TotalSeconds);
    }

    static BitmapSource SoftImage(int[] pixels, int width, int height, double blur)
    {
        var copy = new BackdropCopy();
        copy.Update(pixels, width, 0, 0, width, height, blur);
        var image = BitmapSource.Create(copy.Width, copy.Height, 96, 96, PixelFormats.Bgr32, null, copy.Pixels, copy.Width * 4);
        image.Freeze();
        return image;
    }

    void CaptureMonitorAsync(Drawing.Rectangle bounds, bool primeOnly)
    {
        if (fetchingDragMonitor && fetchingDragBounds == bounds)
        {
            return;
        }
        int w = bounds.Width;
        int h = bounds.Height;
        if (w <= 0 || h <= 0 || (long)w * h > MaxMonitorPixels)
        {
            return;
        }

        int sw = ScaleDimension(w);
        int sh = ScaleDimension(h);
        int gen = dragGeneration;
        bool needFallback = !IsGpuDirect, shaded = ShadesGlass;
        double blur = SoftBlur;
        fetchingDragMonitor = true;
        fetchingDragBounds = bounds;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            DragMonitorSnapshot? snapshot = null;
            Exception? failure = null;
            try
            {
                int[] data = new int[sw * sh];
                CaptureRegionScaledIntoBuffer(bounds, sw, sh, data);
                var frozen = shaded ? SoftImage(data, sw, sh, blur) : BitmapSource.Create(sw, sh, 96, 96, PixelFormats.Bgr32, null, data, sw * 4);
                frozen.Freeze();
                snapshot = new DragMonitorSnapshot(bounds, sw, sh, frozen, needFallback ? data : null, clock.Elapsed.TotalSeconds);
            }
            catch (Exception ex)
            {
                failure = ex;
            }

            if (window.Dispatcher.HasShutdownStarted)
            {
                return;
            }

            window.Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
            {
                fetchingDragMonitor = false;
                if (disposed || gen != dragGeneration || !isEnabled || isSuspended)
                {
                    return;
                }
                if (failure is not null)
                {
                    SuspendOnError(failure.Message);
                    return;
                }
                if (snapshot is null || (!isDragging && !primeOnly))
                {
                    return;
                }
                dragSnapshot = snapshot;
                if (isDragging)
                {
                    for (int i = 0; i < surfaces.Count; i++)
                    {
                        surfaces[i].BindDragSnapshot(snapshot);
                    }
                    dragPositionDirty = false;
                    ApplyDragCropNow();
                }
            }));
        });
    }

    static void CaptureRegionScaledIntoBuffer(Drawing.Rectangle bounds, int dstWidth, int dstHeight, int[] data)
    {
        using var dib = new NativeDibBuffer(dstWidth, dstHeight);
        CopyScreenScaled(dib, bounds);
        dib.CopyTo(data);
    }

    static Drawing.Rectangle GetVirtualScreenBounds()
    {
        int x = GetSystemMetrics(SmXVirtualScreen);
        int y = GetSystemMetrics(SmYVirtualScreen);
        int w = GetSystemMetrics(SmCxVirtualScreen);
        int h = GetSystemMetrics(SmCyVirtualScreen);
        if (w > 0 && h > 0)
        {
            return new Drawing.Rectangle(x, y, w, h);
        }
        return System.Windows.Forms.SystemInformation.VirtualScreen;
    }

    internal static bool CopyScreenScaled(NativeDibBuffer target, Drawing.Rectangle bounds)
    {
        if (target.Hdc == IntPtr.Zero || target.Bits == IntPtr.Zero || target.Width <= 0 || target.Height <= 0)
        {
            return false;
        }

        var area = Drawing.Rectangle.Intersect(GetVirtualScreenBounds(), bounds);
        if (area.Width != bounds.Width || area.Height != bounds.Height)
        {
            PatBlt(target.Hdc, 0, 0, target.Width, target.Height, BlacknessRop);
        }
        if (area.Width <= 0 || area.Height <= 0)
        {
            return false;
        }

        int dstX = 0;
        int dstY = 0;
        int dstW = target.Width;
        int dstH = target.Height;
        if (area != bounds)
        {
            double sx = (double)target.Width / bounds.Width;
            double sy = (double)target.Height / bounds.Height;
            dstX = Math.Clamp((int)Math.Round((area.X - bounds.X) * sx), 0, Math.Max(0, target.Width - 1));
            dstY = Math.Clamp((int)Math.Round((area.Y - bounds.Y) * sy), 0, Math.Max(0, target.Height - 1));
            dstW = Math.Clamp((int)Math.Round(area.Width * sx), 1, target.Width - dstX);
            dstH = Math.Clamp((int)Math.Round(area.Height * sy), 1, target.Height - dstY);
        }

        IntPtr hdcSrc = GetDC(IntPtr.Zero);
        if (hdcSrc == IntPtr.Zero)
        {
            return false;
        }
        try
        {
            bool ok;
            if (dstW == area.Width && dstH == area.Height)
            {
                ok = BitBlt(target.Hdc, dstX, dstY, dstW, dstH, hdcSrc, area.X, area.Y, SrcCopyCaptureBltRop);
            }
            else
            {
                SetStretchBltMode(target.Hdc, HalftoneStretchMode);
                SetBrushOrgEx(target.Hdc, 0, 0, IntPtr.Zero);
                ok = StretchBlt(
                    target.Hdc,
                    dstX,
                    dstY,
                    dstW,
                    dstH,
                    hdcSrc,
                    area.X,
                    area.Y,
                    area.Width,
                    area.Height,
                    SrcCopyCaptureBltRop);
            }
            if (ok)
            {
                GdiFlush();
            }
            return ok;
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, hdcSrc);
        }
    }

    /// <summary>
    /// Regression self-test helper: captures a 64x64 patch of the desktop at native resolution using
    /// <see cref="NativeDibBuffer"/> + <c>BitBlt(..., SRCCOPY | CAPTUREBLT)</c> and reports non-zero RGB pixels.
    /// </summary>
    internal static bool SelfTestNativeCapture(out int nonZeroPixels)
    {
        nonZeroPixels = 0;
        var virtualScreen = GetVirtualScreenBounds();
        if (virtualScreen.Width <= 0 || virtualScreen.Height <= 0)
        {
            return false;
        }

        int patchW = Math.Min(64, Math.Max(2, virtualScreen.Width));
        int patchH = Math.Min(64, Math.Max(2, virtualScreen.Height));
        int x = virtualScreen.X + Math.Max(0, (virtualScreen.Width - patchW) / 2);
        int y = virtualScreen.Y + Math.Max(0, (virtualScreen.Height - patchH) / 2);
        var bounds = new Drawing.Rectangle(x, y, patchW, patchH);
        int sw = ScaleDimension(patchW);
        int sh = ScaleDimension(patchH);

        using var dib = new NativeDibBuffer(sw, sh);
        if (dib.Bits == IntPtr.Zero || dib.Hdc == IntPtr.Zero)
        {
            return false;
        }
        if (!CopyScreenScaled(dib, bounds))
        {
            return false;
        }

        int[] pixels = new int[sw * sh];
        dib.CopyTo(pixels);
        int count = 0;
        for (int i = 0; i < pixels.Length; i++)
        {
            if ((pixels[i] & 0x00FFFFFF) != 0)
            {
                count++;
            }
        }
        nonZeroPixels = count;
        return true;
    }

    /// <summary>
    /// Native Win32 top-down 32bpp DIB section backed by a compatible memory DC for deterministic
    /// <c>StretchBlt</c>/<c>BitBlt</c> capture without GDI+ <c>Graphics.GetHdc()</c> scan0 flush hazards.
    /// </summary>
    internal sealed class NativeDibBuffer : IDisposable
    {
        IntPtr hdc;
        IntPtr hBitmap;
        IntPtr oldBitmap;
        IntPtr bits;
        bool disposed;

        public int Width { get; }
        public int Height { get; }
        public int Stride => Width * 4;
        public int ByteLength => Width * Height * 4;
        public IntPtr Hdc => hdc;
        public IntPtr Bits => bits;

        public NativeDibBuffer(int width, int height)
        {
            if (width <= 0 || height <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(width), "DIB dimensions must be positive.");
            }
            Width = width;
            Height = height;

            IntPtr screenDc = GetDC(IntPtr.Zero);
            try
            {
                hdc = CreateCompatibleDC(screenDc);
                if (hdc == IntPtr.Zero)
                {
                    throw new InvalidOperationException($"CreateCompatibleDC failed (Win32 {Marshal.GetLastWin32Error()}).");
                }

                var info = new BitmapInfo
                {
                    bmiHeader = new BitmapInfoHeader
                    {
                        biSize = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                        biWidth = width,
                        biHeight = -height, // top-down DIB
                        biPlanes = 1,
                        biBitCount = 32,
                        biCompression = BiRgb
                    }
                };

                hBitmap = CreateDIBSection(hdc, ref info, DibRgbColors, out bits, IntPtr.Zero, 0);
                if (hBitmap == IntPtr.Zero || bits == IntPtr.Zero)
                {
                    int err = Marshal.GetLastWin32Error();
                    Dispose();
                    throw new InvalidOperationException($"CreateDIBSection({width}x{height}) failed (Win32 {err}).");
                }

                oldBitmap = SelectObject(hdc, hBitmap);
                if (oldBitmap == IntPtr.Zero)
                {
                    int err = Marshal.GetLastWin32Error();
                    Dispose();
                    throw new InvalidOperationException($"SelectObject failed (Win32 {err}).");
                }
            }
            finally
            {
                if (screenDc != IntPtr.Zero)
                {
                    ReleaseDC(IntPtr.Zero, screenDc);
                }
            }
        }

        public void CopyTo(int[] destination)
        {
            if (disposed || bits == IntPtr.Zero)
            {
                return;
            }
            int count = Math.Min(destination.Length, Width * Height);
            Marshal.Copy(bits, destination, 0, count);
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
            if (hdc != IntPtr.Zero)
            {
                if (oldBitmap != IntPtr.Zero)
                {
                    SelectObject(hdc, oldBitmap);
                    oldBitmap = IntPtr.Zero;
                }
                if (hBitmap != IntPtr.Zero)
                {
                    DeleteObject(hBitmap);
                    hBitmap = IntPtr.Zero;
                }
                DeleteDC(hdc);
                hdc = IntPtr.Zero;
            }
            else if (hBitmap != IntPtr.Zero)
            {
                DeleteObject(hBitmap);
                hBitmap = IntPtr.Zero;
            }
            bits = IntPtr.Zero;
            GC.SuppressFinalize(this);
        }

        ~NativeDibBuffer()
        {
            Dispose();
        }
    }

    sealed class DragMonitorSnapshot
    {
        public readonly Drawing.Rectangle Bounds;
        public readonly int ScaledWidth;
        public readonly int ScaledHeight;
        public readonly BitmapSource Source;
        public readonly int[]? FallbackPixels;
        public readonly double CapturedSeconds;

        public DragMonitorSnapshot(
            Drawing.Rectangle bounds,
            int scaledWidth,
            int scaledHeight,
            BitmapSource source,
            int[]? fallbackPixels,
            double capturedSeconds)
        {
            Bounds = bounds;
            ScaledWidth = scaledWidth;
            ScaledHeight = scaledHeight;
            Source = source;
            FallbackPixels = fallbackPixels;
            CapturedSeconds = capturedSeconds;
        }
    }

    void RestyleSurfaces()
    {
        if (!isEnabled || isSuspended)
        {
            return;
        }
        for (int i = 0; i < surfaces.Count; i++)
        {
            surfaces[i].StyleLens();
        }
        UpdateCrops();
    }

    bool CheckSystemSuspended(out string? reason)
    {
        if (SystemParameters.HighContrast)
        {
            reason = "high-contrast";
            return true;
        }
        if (GetSystemMetrics(SmRemoteSession) != 0)
        {
            reason = "rdp";
            return true;
        }
        if (GetSystemPowerStatus(out var powerStatus) && powerStatus.SystemStatusFlag != 0)
        {
            reason = "battery-saver";
            return true;
        }
        reason = null;
        return false;
    }

    bool CheckEnvironmentSuspended(out string? reason)
    {
        if (CheckSystemSuspended(out reason))
        {
            return true;
        }
        if (!window.IsVisible || window.WindowState == WindowState.Minimized)
        {
            reason = "window-hidden";
            return true;
        }
        reason = null;
        return false;
    }

    void OnWindowVisibilityChanged(object? sender, DependencyPropertyChangedEventArgs e)
    {
        RefreshEnvironmentState();
    }

    void OnWindowStateChanged(object? sender, EventArgs e)
    {
        RefreshEnvironmentState();
    }

    void OnWindowClosed(object? sender, EventArgs e)
    {
        Dispose();
    }

    void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        DispatchRefresh();
    }

    void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        DispatchRefresh();
    }

    void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        DispatchRefresh();
    }

    int refreshQueued;
    void DispatchRefresh()
    {
        if (disposed || !isEnabled || window.Dispatcher.HasShutdownStarted)
        {
            return;
        }
        if(Interlocked.Exchange(ref refreshQueued,1)!=0)return;
        window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(()=>
        {
            Interlocked.Exchange(ref refreshQueued,0);
            if(disposed||!isEnabled)return;
            if(!isSuspended&&!CheckEnvironmentSuspended(out _))return;
            RefreshEnvironmentState();
        }));
    }

    /// <summary>Pure C# fallback matching <c>scout_lens_warp14</c>.</summary>
    internal static void WarpManaged(int[] destination, int width, int height, double gain)
    {
        double r = Math.Min(0.39 * height, 0.056 * width);
        double clampedGain = Math.Clamp(gain, 0.0, 1.0);
        int maxI = (width - 1) * 16;
        int maxJ = (height - 1) * 16;

        for (int y = 0; y < height; y++)
        {
            double v = Math.Max(0.0, r - Math.Min(y, height - 1 - y));
            int dirY = y < height / 2 ? 1 : -1;
            int rowBase = y * width;

            for (int x = 0; x < width; x++)
            {
                double u = Math.Max(0.0, r - Math.Min(x, width - 1 - x));
                double t = r > 0.0 ? Math.Min(1.0, Math.Sqrt(u * u + v * v) / r) : 0.0;
                double k = 1.17 * clampedGain * t * (1.65 - 0.65 * t);
                int i = Math.Clamp(x * 16 + (x < width / 2 ? 1 : -1) * (int)(16.0 * u * k + 0.5), 0, maxI);
                int j = Math.Clamp(y * 16 + dirY * (int)(16.0 * v * k + 0.5), 0, maxJ);
                destination[rowBase + x] = unchecked((((j / 16) * width + i / 16) << 8) | ((j % 16) << 4) | (i % 16));
            }
        }
    }

    /// <summary>Pure C# fallback matching <c>scout_lens_render6</c> / <c>scout_lens_steady7</c>.</summary>
    internal static void FilterManaged(int[] src, int[] dst, int[] map, int w, int h, int blend, int spread)
    {
        int len = w * h;
        int clampedBlend = Math.Clamp(blend, 0, 16);
        int maxFx = (w - 1) * 16;
        int maxFy = (h - 1) * 16;

        for (int n = 0; n < len; n++)
        {
            int m = map[n];
            int i = (int)((uint)m >> 8);
            if ((uint)i >= (uint)len)
            {
                dst[n] = ApplyHighlightTint(src[n]);
                continue;
            }
            int c = src[i];
            if (clampedBlend > 0 && i != n)
            {
                int x = n % w;
                int y = n / w;
                int fx = Math.Clamp(x * 16 + ((i % w - x) * 16 + (m & 15)) * (16 - clampedBlend) / 16, 0, maxFx);
                int fy = Math.Clamp(y * 16 + ((i / w - y) * 16 + ((m >> 4) & 15)) * (16 - clampedBlend) / 16, 0, maxFy);
                i = (fy / 16) * w + (fx / 16);
                m = ((fy % 16) << 4) | (fx % 16);
                c = src[i];
            }
            if ((m & 255) != 0 && i + w + 1 < len && (i % w) < w - 1)
            {
                int f = m & 15;
                c = Mix(Mix(c, src[i + 1], f), Mix(src[i + w], src[i + w + 1], f), (m >> 4) & 15);
            }
            if (spread > 0 && i != n)
            {
                int ox = Math.Clamp((i % w - n % w) / 6, -spread, spread);
                int oy = Math.Clamp((i / w - n / w) / 6, -spread, spread);
                int off = oy * w + ox;
                int absOx = Math.Abs(ox);
                int absOff = Math.Abs(off);
                if (off != 0 && (i % w) >= absOx && (i % w) + absOx < w && i >= absOff && i + absOff < len)
                {
                    int rgb = (src[i + off] & 0x00ff0000) | (c & 0x0000ff00) | (src[i - off] & 255);
                    c = Mix(c, rgb, 4);
                }
            }
            dst[n] = ApplyHighlightTint(c);
        }
    }

    static int Mix(int a, int b, int t)
    {
        unchecked
        {
            int rb = ((a & 0x00ff00ff) * (16 - t) + (b & 0x00ff00ff) * t) >> 4;
            int green = ((a & 0x0000ff00) * (16 - t) + (b & 0x0000ff00) * t) >> 4;
            return (rb & 0x00ff00ff) | (green & 0x0000ff00);
        }
    }

    static int ApplyHighlightTint(int c)
    {
        int l = ((c >> 16) & 255) + 2 * ((c >> 8) & 255) + (c & 255);
        return l > 560 ? Mix(c, 0, (l - 560) / 80) : c;
    }

    sealed class Surface : IDisposable
    {
        readonly LiquidBackdropCapture owner;
        public readonly Border Lens;
        readonly bool isPrimary;
        readonly GlassLayers layers;
        readonly UIElement? room;

        NativeDibBuffer? dib;
        WriteableBitmap? pixels;
        ImageBrush? liveBrush;
        ImageBrush? dragBrush;
        LiquidGlassEffect? glassEffect;
        ImageBrush? sceneBrush;
        BackdropCopy? softCopy;

        int[]? src;
        int[]? dst;
        int[]? map;
        int[]? offsets;
        int[]? previousPixels;

        int mappedPower = -1;
        int cachedSpread = -1;
        int previousSpread = -1;
        volatile int stableFrames;
        public bool Stable => stableFrames >= 6 && Lens.Background is ImageBrush;
        bool cacheValid;
        int busy;
        int releasePending;
        double previousDrawSeconds;

        double lastDragX = double.NaN;
        double lastDragY = double.NaN;
        double lastDragW = double.NaN;
        double lastDragH = double.NaN;
        BitmapSource? lastDragSource;

        (IslandGlass Island, GlassOptics Optics, double PixelsPerDip, Size? Host)? shown;

        public Surface(LiquidBackdropCapture owner, GlassLayers layers, bool isPrimary)
        {
            this.owner = owner;
            this.layers = layers;
            Lens = layers.Lens;
            RenderOptions.SetBitmapScalingMode(Lens, BitmapScalingMode.Linear);
            Lens.IsVisibleChanged += VisibilityChanged;
            Lens.SizeChanged += SizeChanged;
            this.isPrimary = isPrimary;
            layers.Changed += Redraw;
            layers.Watch(true);
            // WPF bends the whole lens again in each frame where anything over it moves, a list that scrolls or the cursor of the text,
            // although the desktop behind has not changed. Kept in its own room, already bent and point for point, it is only drawn
            // again when it does change.
            room = VisualTreeHelper.GetParent(Lens) as UIElement;
            if (room is not null)
                room.CacheMode = new BitmapCache();
        }

        void ShareLayers() => layers.LetShaderPaint(Lens.Background is not null && glassEffect is not null
            && ReferenceEquals(Lens.Effect, glassEffect) && shown is not null);

        void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (Lens.IsVisible)
            {
                if (!owner.isDragging && Lens.Background is not ImageBrush)
                {
                    owner.RequestImmediateCapture();
                }
                else
                {
                    owner.WakeCapture();
                }
            }
        }

        void SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (Lens.IsVisible)
            {
                // The piece of desktop behind it is another one, and it is about to be drawn.
                if (layers.Piece is not null && owner.streaming && owner.softScene is { } scene)
                {
                    ShowScene(scene, owner.ShownRegion);
                }
                owner.WakeCapture();
            }
        }

        public void ResetThrottle()
        {
            previousDrawSeconds = 0;
            cacheValid = false;
            stableFrames = 0;
        }

        public void StyleLens()
        {
            double f = owner.power / 100.0;
            if (owner.sharedShader is not null && owner.power >= MinGpuShaderPower)
            {
                glassEffect ??= new LiquidGlassEffect(owner.sharedShader);
                if (!ReferenceEquals(Lens.Effect, glassEffect))
                {
                    Lens.Effect = glassEffect;
                }
            }
            else
            {
                double baseBlur = isPrimary ? 0.45 : 1.75;
                Lens.Effect = new BlurEffect
                {
                    Radius = baseBlur + 15.0 * Math.Pow(1.0 - f, 4.0),
                    RenderingBias = RenderingBias.Performance
                };
            }
            previousDrawSeconds = 0;
            ShareLayers();
        }

        /// <summary>Shows the live desktop behind this lens, 1:1 with the screen.</summary>
        public void ShowScene(WriteableBitmap soft, Drawing.Rectangle region)
        {
            if (!Lens.IsVisible || Lens.ActualWidth < 32 || Lens.ActualHeight < 16
                || PresentationSource.FromVisual(Lens)?.CompositionTarget is not { } target)
            {
                return;
            }
            sceneBrush ??= CreateSceneBrush();
            Point topLeft = Lens.PointToScreen(new Point());
            Point bottomRight = Lens.PointToScreen(new Point(Lens.ActualWidth, Lens.ActualHeight));
            CropScene(sceneBrush, soft, region, topLeft, bottomRight);
            SampleBackdrop(topLeft, layers.Piece is { } piece ? Lens.PointToScreen(new Point(piece.Width, piece.Height)) : bottomRight);
            var dpi = target.TransformToDevice;
            ConfigureShaderIfChanged(
                (int)Math.Round(Lens.ActualWidth * dpi.M11),
                (int)Math.Round(Lens.ActualHeight * dpi.M22),
                owner.power,
                owner.prism ? owner.dispersion : 0.0,
                Lens.CornerRadius.TopLeft * dpi.M11);
            if (!ReferenceEquals(Lens.Background, sceneBrush))
            {
                Lens.Background = sceneBrush;
                liveBrush = null;
                pixels = null;
                if (Volatile.Read(ref busy) == 0)
                {
                    ResetBuffers();
                }
            }
            ShareLayers();
        }

        const long SampleIntervalMs = 48;
        long lastSampleTick;

        // The frame is already in memory: a sparse read costs microseconds and never waits for the graphics card.
        void SampleBackdrop(Point topLeft, Point bottomRight)
        {
            long now = Environment.TickCount64;
            if (owner.BackdropSampled is not { } sampled)
            {
                return;
            }
            if (now - lastSampleTick < SampleIntervalMs)
            {
                SampleLater();
                return;
            }
            sampleLater?.Stop();
            lastSampleTick = now;
            if (owner.stream?.Sample(Drawing.Rectangle.FromLTRB((int)topLeft.X + owner.aheadX, (int)topLeft.Y + owner.aheadY,
                (int)bottomRight.X + owner.aheadX, (int)bottomRight.Y + owner.aheadY)) is { } sample)
            {
                sampled(Lens, sample);
            }
        }

        // The last frame of a change can come too soon after the previous look, and a desktop that stays still sends no other: the
        // tint would stay as the picture before asked for, too light or too dark for what is behind.
        DispatcherTimer? sampleLater;
        void SampleLater()
        {
            if (sampleLater is null)
            {
                sampleLater = new DispatcherTimer(DispatcherPriority.Render, Lens.Dispatcher) { Interval = TimeSpan.FromMilliseconds(SampleIntervalMs) };
                sampleLater.Tick += (_, _) =>
                {
                    sampleLater.Stop();
                    if (owner.streaming && owner.softScene is { } scene)
                        ShowScene(scene, owner.ShownRegion);
                };
            }
            if (!sampleLater.IsEnabled)
                sampleLater.Start();
        }

        public void SuspendSurface(string? reason = null)
        {
            sampleLater?.Stop();
            if (sceneBrush is not null)
            {
                sceneBrush.ImageSource = null;
            }
            ResetDragState();
            dragBrush = null;
            Lens.Effect = null;
            Lens.Background = null;
            ShareLayers();
            if (string.Equals(reason, "window-hidden", StringComparison.Ordinal))
            {
                cacheValid = false;
                stableFrames = 0;
                return;
            }
            liveBrush = null;
            if (Volatile.Read(ref busy) != 0)
            {
                Volatile.Write(ref releasePending, 1);
                if (Volatile.Read(ref busy) == 0)
                {
                    ClearBuffers();
                }
                return;
            }
            ClearBuffers();
        }

        public void BindDragSnapshot(DragMonitorSnapshot snapshot)
        {
            if (!Lens.IsVisible)
            {
                return;
            }
            ResetDragState();
            if (!owner.IsGpuDirect)
            {
                return;
            }
            if (dragBrush is null)
            {
                dragBrush = new ImageBrush(snapshot.Source)
                {
                    Stretch = Stretch.Fill,
                    ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
                    AlignmentX = AlignmentX.Left,
                    AlignmentY = AlignmentY.Top
                };
                RenderOptions.SetBitmapScalingMode(dragBrush, BitmapScalingMode.Linear);
            }
            else if (!ReferenceEquals(dragBrush.ImageSource, snapshot.Source))
            {
                dragBrush.ImageSource = snapshot.Source;
            }
            if (owner.sharedShader is not null && owner.power >= MinGpuShaderPower)
            {
                glassEffect ??= new LiquidGlassEffect(owner.sharedShader);
                if (!ReferenceEquals(Lens.Effect, glassEffect))
                {
                    Lens.Effect = glassEffect;
                }
            }
            if (!ReferenceEquals(Lens.Background, dragBrush))
            {
                Lens.Background = dragBrush;
            }
            ShareLayers();
        }

        public void UpdateDragCrop(DragMonitorSnapshot snapshot)
        {
            if (!Lens.IsVisible)
            {
                return;
            }
            var source = PresentationSource.FromVisual(Lens);
            if (source?.CompositionTarget is null)
            {
                return;
            }

            var topLeft = Lens.PointToScreen(new Point());
            var bottomRight = Lens.PointToScreen(new Point(Lens.ActualWidth, Lens.ActualHeight));
            double w = bottomRight.X - topLeft.X;
            double h = bottomRight.Y - topLeft.Y;
            if (w < 64 || h < 32 || w > 5000 || h > 4000)
            {
                return;
            }

            if (ReferenceEquals(lastDragSource, snapshot.Source)
                && Math.Abs(topLeft.X - lastDragX) < 0.25
                && Math.Abs(topLeft.Y - lastDragY) < 0.25
                && Math.Abs(w - lastDragW) < 0.25
                && Math.Abs(h - lastDragH) < 0.25)
            {
                return;
            }

            lastDragX = topLeft.X;
            lastDragY = topLeft.Y;
            lastDragW = w;
            lastDragH = h;
            lastDragSource = snapshot.Source;

            var dpi = source.CompositionTarget.TransformToDevice;
            int iw = (int)Math.Round(w);
            int ih = (int)Math.Round(h);
            int level = owner.power;
            double activeDispersion = owner.prism ? owner.dispersion : 0.0;
            ConfigureShaderIfChanged(iw, ih, level, activeDispersion, Lens.CornerRadius.TopLeft * dpi.M11);

            if (owner.IsGpuDirect)
            {
                if (dragBrush is null || !ReferenceEquals(dragBrush.ImageSource, snapshot.Source) || !ReferenceEquals(Lens.Background, dragBrush))
                {
                    BindDragSnapshot(snapshot);
                    lastDragX = topLeft.X;
                    lastDragY = topLeft.Y;
                    lastDragW = w;
                    lastDragH = h;
                    lastDragSource = snapshot.Source;
                }
                double monW = snapshot.Bounds.Width;
                double monH = snapshot.Bounds.Height;
                double uw = Math.Clamp(w / monW, 1.0 / monW, 1.0);
                double vh = Math.Clamp(h / monH, 1.0 / monH, 1.0);
                double u = Math.Clamp((topLeft.X - snapshot.Bounds.X) / monW, 0.0, Math.Max(0.0, 1.0 - uw));
                double v = Math.Clamp((topLeft.Y - snapshot.Bounds.Y) / monH, 0.0, Math.Max(0.0, 1.0 - vh));
                dragBrush!.Viewbox = new Rect(u, v, uw, vh);
                return;
            }

            // CPU/Rust fallback path (when GPU PS 3.0 shader is unavailable): crop from cached monitor pixels with zero GDI calls.
            var fallback = snapshot.FallbackPixels;
            int scaledW = ScaleDimension(iw);
            int scaledH = ScaleDimension(ih);
            if (fallback is null || scaledW < 2 || scaledH < 2 || (long)scaledW * scaledH >= MaxSurfacePixels)
            {
                return;
            }
            int monScaledW = snapshot.ScaledWidth;
            int monScaledH = snapshot.ScaledHeight;
            double scaleX = (double)monScaledW / snapshot.Bounds.Width;
            double scaleY = (double)monScaledH / snapshot.Bounds.Height;
            int cropX = Math.Clamp((int)Math.Round((topLeft.X - snapshot.Bounds.X) * scaleX), 0, Math.Max(0, monScaledW - scaledW));
            int cropY = Math.Clamp((int)Math.Round((topLeft.Y - snapshot.Bounds.Y) * scaleY), 0, Math.Max(0, monScaledH - scaledH));
            int copyW = Math.Min(scaledW, monScaledW - cropX);
            int copyH = Math.Min(scaledH, monScaledH - cropY);
            if (copyW <= 0 || copyH <= 0)
            {
                return;
            }
            EnsureCpuFallbackBuffers(scaledW, scaledH, level);
            if (src is null || dst is null || map is null)
            {
                return;
            }
            for (int row = 0; row < copyH; row++)
            {
                Array.Copy(fallback, (cropY + row) * monScaledW + cropX, src, row * scaledW, copyW);
            }
            int spread = activeDispersion > 0.01 && level > 0
                ? Math.Min(2, (int)Math.Round(3.3 * dpi.M11 * (level / 100.0) * activeDispersion))
                : 0;
            FilterSteady(scaledW, scaledH, 0, spread);
            Present(scaledW, scaledH, dst);
        }

        public void EndDrag()
        {
            ResetDragState();
            // Keep the current dragBrush on Lens.Background until the first live Present()
            // replaces it with liveBrush so exiting drag has zero blank flash.
            cacheValid = false;
            stableFrames = 0;
            previousDrawSeconds = 0;
        }

        void ResetDragState()
        {
            lastDragX = double.NaN;
            lastDragY = double.NaN;
            lastDragW = double.NaN;
            lastDragH = double.NaN;
            lastDragSource = null;
        }

        void ConfigureShaderIfChanged(
            int w,
            int h,
            int level,
            double activeDispersion,
            double cornerRadiusDevicePixels)
        {
            if (glassEffect is null || level < MinGpuShaderPower)
            {
                return;
            }
            double pixelsPerDip = VisualTreeHelper.GetDpi(Lens).DpiScaleX;
            var whole = new Size(w / pixelsPerDip, h / pixelsPerDip);
            Show(new(IslandPose.Rest(new Rect(layers.Piece ?? whole), cornerRadiusDevicePixels / pixelsPerDip), layers.Material), new(level * 0.01, activeDispersion), pixelsPerDip,
                layers.Piece is null ? null : whole);
        }

        void Show(IslandGlass island, GlassOptics optics, double pixelsPerDip, Size? host)
        {
            if (shown == (island, optics, pixelsPerDip, host))
            {
                return;
            }
            shown = (island, optics, pixelsPerDip, host);
            glassEffect!.Show(island, optics, pixelsPerDip, host);
        }

        // The material changed, or the glass did inside its lens.
        void Redraw()
        {
            if (shown is { } last && glassEffect is not null)
            {
                var pose = layers.Piece is { } piece ? IslandPose.Rest(new Rect(piece), Lens.CornerRadius.TopLeft) : last.Island.Pose;
                Show(new(pose, layers.Material), last.Optics, last.PixelsPerDip, last.Host);
            }
        }

        /// <summary>
        /// Synchronously captures a desktop backdrop snapshot for this surface (works while hidden before Show()
        /// or while visible with temporary exclusion) and presents it directly to the GPU shader without
        /// redundant <c>src -> dst</c> copies.
        /// </summary>
        public bool CaptureSnapshotSync()
        {
            if (Volatile.Read(ref busy) != 0 || Lens.Visibility != Visibility.Visible)
            {
                return false;
            }

            Point topLeft;
            Point bottomRight;
            int w;
            int h;
            double dpiX;

            var source = PresentationSource.FromVisual(Lens);
            if (source?.CompositionTarget is not null && Lens.ActualWidth >= 64 && Lens.ActualHeight >= 32)
            {
                var dpi = source.CompositionTarget.TransformToDevice;
                dpiX = dpi.M11;
                topLeft = Lens.PointToScreen(new Point());
                bottomRight = Lens.PointToScreen(new Point(Lens.ActualWidth, Lens.ActualHeight));
                w = (int)Math.Round(Lens.ActualWidth * dpi.M11);
                h = (int)Math.Round(Lens.ActualHeight * dpi.M22);
            }
            else
            {
                // Window not yet shown: derive screen rect from window bounds and DPI.
                var dpiScale = VisualTreeHelper.GetDpi(owner.window);
                dpiX = dpiScale.DpiScaleX;
                double winW = owner.window.ActualWidth > 0 ? owner.window.ActualWidth : owner.window.Width;
                double winH = owner.window.ActualHeight > 0 ? owner.window.ActualHeight : owner.window.Height;
                double surfW = Lens.ActualWidth > 0 ? Lens.ActualWidth : (Lens.Width > 0 ? Lens.Width : winW);
                double surfH = Lens.ActualHeight > 0 ? Lens.ActualHeight : (Lens.Height > 0 ? Lens.Height : winH);
                if (double.IsNaN(surfW) || double.IsNaN(surfH) || double.IsNaN(owner.window.Left) || double.IsNaN(owner.window.Top))
                {
                    return false;
                }
                double ox = 0;
                double oy = 0;
                if (Lens.IsDescendantOf(owner.window))
                {
                    var offset = Lens.TransformToAncestor(owner.window).Transform(new Point());
                    ox = offset.X;
                    oy = offset.Y;
                }
                topLeft = new Point((owner.window.Left + ox) * dpiScale.DpiScaleX, (owner.window.Top + oy) * dpiScale.DpiScaleY);
                w = (int)Math.Round(surfW * dpiScale.DpiScaleX);
                h = (int)Math.Round(surfH * dpiScale.DpiScaleY);
                bottomRight = new Point(topLeft.X + w, topLeft.Y + h);
            }

            if (w < 64 || h < 32 || w > 5000 || h > 4000 || (long)w * h >= MaxSurfacePixels)
            {
                return false;
            }

            StyleLens();

            int level = owner.power;
            double activeDispersion = owner.prism ? owner.dispersion : 0.0;
            ConfigureShaderIfChanged(w, h, level, activeDispersion, Lens.CornerRadius.TopLeft * dpiX);

            int spread = activeDispersion > 0.01 && level > 0
                ? Math.Min(2, (int)Math.Round(3.3 * dpiX * (level / 100.0) * activeDispersion))
                : 0;

            cacheValid = false;
            int sw = ScaleDimension(w);
            int sh = ScaleDimension(h);
            bool gpuDirect = level == 0 || (owner.sharedShader is not null && level >= MinGpuShaderPower);
            if (RenderSteady(w, h, sw, sh, topLeft, bottomRight, 0, spread, level))
            {
                Present(sw, sh, gpuDirect ? src : dst);
                return true;
            }
            return false;
        }

        public bool IsReleasePending => Volatile.Read(ref releasePending) != 0;

        public bool TryAcquireBusy() => Interlocked.CompareExchange(ref busy, 1, 0) == 0;

        public void ReleaseBusy() => Volatile.Write(ref busy, 0);

        public bool TryPrepareCapture(double now, out PreparedCapture prepared)
        {
            prepared = default;
            if (owner.isDragging)
            {
                return false;
            }
            if (Volatile.Read(ref busy) != 0 || !Lens.IsVisible)
            {
                return false;
            }
            // During a reveal the visual transforms, but its final desktop rectangle
            // does not. Reuse the last texture until it settles instead of sampling
            // a moving, scaled rectangle and publishing it with the next frame.
            if (Lens.Background is ImageBrush && owner.window is MainWindow { IslandsInMotion: true })
            {
                return false;
            }
            double interval = isPrimary ? 0.014 : 0.020;
            if (stableFrames > 8)
            {
                interval = isPrimary ? 0.032 : 0.048;
            }
            if (now - previousDrawSeconds < interval)
            {
                return false;
            }

            var source = PresentationSource.FromVisual(Lens);
            if (source?.CompositionTarget is null)
            {
                return false;
            }
            var topLeft = Lens.PointToScreen(new Point());
            var bottomRight = Lens.PointToScreen(new Point(Lens.ActualWidth, Lens.ActualHeight));
            var dpi = source.CompositionTarget.TransformToDevice;
            int w = (int)Math.Round(Lens.ActualWidth * dpi.M11);
            int h = (int)Math.Round(Lens.ActualHeight * dpi.M22);
            if (w < 64 || h < 32 || w > 5000 || h > 4000 || (long)w * h >= MaxSurfacePixels)
            {
                return false;
            }

            double cx = topLeft.X + (bottomRight.X - topLeft.X - w) * 0.5;
            double cy = topLeft.Y + (bottomRight.Y - topLeft.Y - h) * 0.5;
            var captureRect = new Drawing.Rectangle((int)Math.Round(cx), (int)Math.Round(cy), w, h);

            int level = owner.power;
            double activeDispersion = owner.prism ? owner.dispersion : 0.0;
            int spread = activeDispersion > 0.01 && level > 0
                ? Math.Min(2, (int)Math.Round(3.3 * dpi.M11 * (level / 100.0) * activeDispersion))
                : 0;
            int sw = ScaleDimension(w);
            int sh = ScaleDimension(h);
            bool gpuDirect = level == 0 || (owner.sharedShader is not null && level >= MinGpuShaderPower);

            prepared = new PreparedCapture(
                w,
                h,
                sw,
                sh,
                topLeft,
                bottomRight,
                captureRect,
                level,
                activeDispersion,
                Lens.CornerRadius.TopLeft * dpi.M11,
                spread,
                gpuDirect);
            return true;
        }

        public void CommitPrepared(double now, in PreparedCapture prepared)
        {
            previousDrawSeconds = now;
            ConfigureShaderIfChanged(
                prepared.W,
                prepared.H,
                prepared.Level,
                prepared.ActiveDispersion,
                prepared.CornerRadiusDevicePixels);
        }

        public void Draw()
        {
            double now = owner.clock.Elapsed.TotalSeconds;
            if (!TryPrepareCapture(now, out var prepared))
            {
                return;
            }
            DrawPrepared(now, in prepared);
        }

        public void DrawPrepared(double now, in PreparedCapture prepared)
        {
            if (Interlocked.CompareExchange(ref busy, 1, 0) != 0)
            {
                return;
            }

            try
            {
                CommitPrepared(now, in prepared);
            }
            catch
            {
                Volatile.Write(ref busy, 0);
                throw;
            }

            int token = owner.epoch;
            int w = prepared.W;
            int h = prepared.H;
            int sw = prepared.Sw;
            int sh = prepared.Sh;
            Point topLeft = prepared.TopLeft;
            Point bottomRight = prepared.BottomRight;
            int spread = prepared.Spread;
            int level = prepared.Level;
            bool gpuDirect = prepared.GpuDirect;
            if (!ThreadPool.QueueUserWorkItem(_ =>
            {
                Exception? error = null;
                bool changed = false;
                try
                {
                    changed = RenderSteady(w, h, sw, sh, topLeft, bottomRight, 0, spread, level);
                }
                catch (Exception ex)
                {
                    error = ex;
                }

                // When static pixels did not change and no release/error is pending,
                // clear busy off the UI thread so stationary idle polling wakes the
                // Dispatcher zero times.
                if (error is null && !changed && Volatile.Read(ref releasePending) == 0)
                {
                    Volatile.Write(ref busy, 0);
                    return;
                }

                if (owner.window.Dispatcher.HasShutdownStarted)
                {
                    Volatile.Write(ref busy, 0);
                    return;
                }

                owner.window.Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
                {
                    Volatile.Write(ref busy, 0);
                    if (Volatile.Read(ref releasePending) != 0)
                    {
                        ClearBuffers();
                        return;
                    }
                    if (error is not null)
                    {
                        owner.SuspendOnError(error.Message);
                        return;
                    }
                    if (token != owner.epoch
                        || !owner.isEnabled
                        || owner.isSuspended
                        || !Lens.IsVisible
                        || (owner.sharedShader is not null && (level >= MinGpuShaderPower) != (owner.power >= MinGpuShaderPower)))
                    {
                        cacheValid = false;
                        return;
                    }
                    if (owner.isDragging || owner.streaming)
                    {
                        cacheValid = false;
                        return;
                    }
                    if (changed)
                    {
                        Present(sw, sh, gpuDirect ? src : dst);
                    }
                }));
            }))
            {
                Volatile.Write(ref busy, 0);
            }
        }

        public bool ConsumeUnifiedSlice(
            int[] unifiedPixels,
            int unifiedStride,
            int cropX,
            int cropY,
            int copyW,
            int copyH,
            int sw,
            int sh,
            int spread,
            int level)
        {
            bool needsCpuFilter = level > 0 && (owner.sharedShader is null || level < MinGpuShaderPower);
            int len = sw * sh;
            if (src is null || src.Length != len)
            {
                ResetBuffers();
                src = new int[len];
            }

            if (needsCpuFilter)
            {
                if (dst is null || dst.Length != len)
                {
                    dst = new int[len];
                }
                if (map is null || map.Length != len)
                {
                    map = new int[len];
                    mappedPower = -1;
                }
                if (NativeIdentity.IsLensAvailable && (offsets is null || offsets.Length != len))
                {
                    offsets = new int[len];
                    cachedSpread = -1;
                }
            }

            if (level != mappedPower)
            {
                if (needsCpuFilter && map is not null)
                {
                    if (!NativeIdentity.TryLensWarp14(src, map, sw, sh, level * 0.01))
                    {
                        WarpManaged(map, sw, sh, level * 0.01);
                    }
                    cachedSpread = -1;
                }
                cacheValid = false;
                mappedPower = level;
            }

            for (int row = 0; row < copyH; row++)
            {
                Array.Copy(unifiedPixels, (cropY + row) * unifiedStride + cropX, src, row * sw, copyW);
            }

            if (previousPixels is null || previousPixels.Length != src.Length)
            {
                previousPixels = new int[src.Length];
            }
            if (cacheValid && previousSpread == spread && src.AsSpan().SequenceEqual(previousPixels))
            {
                stableFrames = Math.Min(30, stableFrames + 1);
                return false;
            }
            Array.Copy(src, previousPixels, src.Length);
            previousSpread = spread;
            cacheValid = true;
            stableFrames = 0;

            if (needsCpuFilter)
            {
                FilterSteady(sw, sh, 0, spread);
            }
            return true;
        }

        public void CompleteFromUnified(bool validBase, bool changed, int sw, int sh, int level, bool gpuDirect)
        {
            Volatile.Write(ref busy, 0);
            if (Volatile.Read(ref releasePending) != 0)
            {
                ClearBuffers();
                return;
            }
            if (!validBase
                || !Lens.IsVisible
                || (owner.sharedShader is not null && (level >= MinGpuShaderPower) != (owner.power >= MinGpuShaderPower)))
            {
                cacheValid = false;
                return;
            }
            if (changed)
            {
                Present(sw, sh, gpuDirect ? src : dst);
            }
        }

        void EnsureCpuFallbackBuffers(int w, int h, int level)
        {
            int len = w * h;
            if (src is null || src.Length != len)
            {
                ResetBuffers();
                src = new int[len];
            }
            if (dst is null || dst.Length != len)
            {
                dst = new int[len];
            }
            if (map is null || map.Length != len)
            {
                map = new int[len];
                mappedPower = -1;
            }
            if (NativeIdentity.IsLensAvailable && (offsets is null || offsets.Length != len))
            {
                offsets = new int[len];
                cachedSpread = -1;
            }
            if (level != mappedPower && level > 0)
            {
                if (!NativeIdentity.TryLensWarp14(src, map, w, h, level * 0.01))
                {
                    WarpManaged(map, w, h, level * 0.01);
                }
                cachedSpread = -1;
                mappedPower = level;
            }
        }

        bool RenderSteady(int w, int h, int sw, int sh, Point topLeft, Point bottomRight, int blend, int spread, int level)
        {
            bool needsCpuFilter = level > 0 && (owner.sharedShader is null || level < MinGpuShaderPower);
            if (dib is null || dib.Width != sw || dib.Height != sh || src is null || src.Length != sw * sh)
            {
                ResetBuffers();
                int len = sw * sh;
                src = new int[len];
                dib = new NativeDibBuffer(sw, sh);
            }

            if (needsCpuFilter)
            {
                int len = sw * sh;
                if (dst is null || dst.Length != len)
                {
                    dst = new int[len];
                }
                if (map is null || map.Length != len)
                {
                    map = new int[len];
                    mappedPower = -1;
                }
                if (NativeIdentity.IsLensAvailable && (offsets is null || offsets.Length != len))
                {
                    offsets = new int[len];
                    cachedSpread = -1;
                }
            }

            if (level != mappedPower)
            {
                if (needsCpuFilter && map is not null)
                {
                    if (!NativeIdentity.TryLensWarp14(src, map, sw, sh, level * 0.01))
                    {
                        WarpManaged(map, sw, sh, level * 0.01);
                    }
                    cachedSpread = -1;
                }
                cacheValid = false;
                mappedPower = level;
            }

            topLeft.X += (bottomRight.X - topLeft.X - w) * 0.5;
            topLeft.Y += (bottomRight.Y - topLeft.Y - h) * 0.5;
            var captureRect = new Drawing.Rectangle((int)Math.Round(topLeft.X), (int)Math.Round(topLeft.Y), w, h);
            if (!CopyScreenScaled(dib, captureRect))
            {
                return false;
            }
            dib.CopyTo(src);

            if (blend == 0)
            {
                if (previousPixels is null || previousPixels.Length != src.Length)
                {
                    previousPixels = new int[src.Length];
                }
                if (cacheValid && previousSpread == spread && src.AsSpan().SequenceEqual(previousPixels))
                {
                    stableFrames = Math.Min(30, stableFrames + 1);
                    return false;
                }
                Array.Copy(src, previousPixels, src.Length);
                previousSpread = spread;
                cacheValid = true;
            }
            else
            {
                cacheValid = false;
            }

            stableFrames = 0;
            // In GPU shader (or passthrough power==0) mode, Present reads directly from src,
            // eliminating the redundant full-frame src -> dst copy.
            if (needsCpuFilter)
            {
                FilterSteady(sw, sh, blend, spread);
            }
            return true;
        }

        void FilterSteady(int w, int h, int blend, int spread)
        {
            if (src is null || dst is null || map is null)
            {
                return;
            }
            if (NativeIdentity.IsLensAvailable)
            {
                if (blend == 0)
                {
                    offsets ??= new int[w * h];
                    if (spread > 0 && cachedSpread != spread)
                    {
                        NativeIdentity.TryLensOffsets7(map, offsets, w, h, spread);
                        cachedSpread = spread;
                    }
                    if (NativeIdentity.TryLensSteady7(src, dst, map, offsets, w, h, spread))
                    {
                        return;
                    }
                }
                else if (NativeIdentity.TryLensRender6(src, dst, map, w, h, blend, spread))
                {
                    return;
                }
            }
            FilterManaged(src, dst, map, w, h, blend, spread);
        }

        void Present(int w, int h, int[]? sourceBuffer = null)
        {
            int[]? buffer = sourceBuffer ?? dst;
            if (buffer is null)
            {
                return;
            }
            // The shader expects the desktop already blurred; the filter of the processor does its own blur.
            if (owner.ShadesGlass && ReferenceEquals(buffer, src))
            {
                softCopy ??= new BackdropCopy();
                softCopy.Update(buffer, w, 0, 0, w, h, owner.SoftBlur);
                (w, h, buffer) = (softCopy.Width, softCopy.Height, softCopy.Pixels);
            }
            if (pixels is null || pixels.PixelWidth != w || pixels.PixelHeight != h || liveBrush is null)
            {
                pixels = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgr32, null);
                liveBrush = new ImageBrush(pixels)
                {
                    Stretch = Stretch.Fill
                };
                RenderOptions.SetBitmapScalingMode(liveBrush, BitmapScalingMode.Linear);
            }
            if (!ReferenceEquals(Lens.Background, liveBrush))
            {
                Lens.Background = liveBrush;
                // Release dragBrush image reference once the live frame is active.
                if (dragBrush is not null)
                {
                    dragBrush.ImageSource = null;
                }
            }
            ShareLayers();
            pixels.WritePixels(new Int32Rect(0, 0, w, h), buffer, w * 4, 0);
        }

        void ClearBuffers()
        {
            Volatile.Write(ref releasePending, 0);
            pixels = null;
            liveBrush = null;
            if (dragBrush is not null)
            {
                dragBrush.ImageSource = null;
            }
            ResetBuffers();
        }

        void ResetBuffers()
        {
            mappedPower = -1;
            previousPixels = null;
            cacheValid = false;
            stableFrames = 0;
            dib?.Dispose();
            dib = null;
            src = null;
            dst = null;
            map = null;
            offsets = null;
            cachedSpread = -1;
        }

        public void Dispose()
        {
            Lens.IsVisibleChanged -= VisibilityChanged;
            Lens.SizeChanged -= SizeChanged;
            layers.Changed -= Redraw;
            layers.Watch(false);
            if (room is not null)
                room.CacheMode = null;
            SuspendSurface("dispose");
        }
    }
}
