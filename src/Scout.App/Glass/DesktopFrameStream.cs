using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Drawing = System.Drawing;

namespace Scout.Glass;

/// <summary>
/// Event-driven live view of the desktop behind Scout, read on its own thread through DXGI Desktop Duplication.
/// Windows wakes it only when the desktop really changes, so a still desktop costs nothing and a moving one is
/// delivered at the monitor's own rate. Windows marked <c>WDA_EXCLUDEFROMCAPTURE</c> never appear in it.
/// The delivered region is larger than the glass, so a drag can slide the crop every frame without waiting for a read.
/// Falls back to GDI when the output cannot be duplicated (rotated, spanning monitors, access lost).
/// </summary>
public sealed unsafe class DesktopFrameStream : IDisposable
{
    const int DxgiErrorWaitTimeout = unchecked((int)0x887A0027);
    const int FormatB8G8R8A8 = 87;
    const int IdleWaitMs = 33;
    const int HotWaitMs = 3;
    const int RetryMs = 500;
    const int InsideMs = 100;

    /// <summary>With the desktop still for this long, what keeps waking this thread is Scout drawing itself.</summary>
    const int SettledMs = 120;

    /// <summary>The same while something moves behind, such as a film: its next frame is at least this far.</summary>
    const int BetweenMs = 8;

    /// <summary>Time between two looks at a still desktop while Scout draws.</summary>
    const int EchoMs = 33;

    /// <summary>How far under a page the glass around it still reaches, in DIPs: what the lens bends plus its blur.</summary>
    const double PageShore = 60.0;

    static readonly Guid IidFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    static readonly Guid IidOutput1 = new("00cddea8-939b-4b83-a340-a685226666cc");
    static readonly Guid IidTexture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    [StructLayout(LayoutKind.Sequential)]
    struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct OutputDesc
    {
        public fixed char DeviceName[32];
        public NativeRect Desktop;
        public int Attached;
        public int Rotation;
        public IntPtr Monitor;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FrameInfo
    {
        public long LastPresentTime;
        public long LastMouseUpdateTime;
        public uint AccumulatedFrames;
        public int RectsCoalesced;
        public int ProtectedContentMaskedOut;
        public int PointerX, PointerY, PointerVisible;
        public uint TotalMetadataBufferSize;
        public uint PointerShapeBufferSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MoveRect { public int SourceX, SourceY; public NativeRect Destination; }

    [StructLayout(LayoutKind.Sequential)]
    struct TextureDesc
    {
        public uint Width, Height, MipLevels, ArraySize;
        public int Format;
        public uint SampleCount, SampleQuality;
        public int Usage;
        public uint BindFlags, CpuAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Mapped { public IntPtr Data; public uint RowPitch, DepthPitch; }

    [StructLayout(LayoutKind.Sequential)]
    struct Box { public uint Left, Top, Front, Right, Bottom, Back; }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("dxgi.dll", ExactSpelling = true)]
    static extern int CreateDXGIFactory1(in Guid riid, out IntPtr factory);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("d3d11.dll", ExactSpelling = true)]
    static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr levels,
        uint levelCount, uint sdkVersion, out IntPtr device, out int level, out IntPtr context);

    /// <summary>One run of the capture thread. A stopped one never comes back to life; the next has its own.</summary>
    sealed class Turn { public volatile bool Running = true; }

    // The last thread told to stop, of any stream: Windows lets a process duplicate a screen once at a time.
    static Thread? leaving;

    readonly object gate = new();
    readonly AutoResetEvent wake = new(false);
    readonly Action frameReady;
    Thread? worker;
    Turn? turn;
    volatile bool hot;
    double blur = BackdropCopy.Blur;
    volatile bool disposed;
    Drawing.Rectangle requested;
    int[] front = [];
    int[] back = [];
    Drawing.Rectangle frontRegion;
    BackdropCopy frontSoft = new(), backSoft = new();
    Drawing.Rectangle softArea;
    long frontSequence;

    IntPtr[] pages = [];

    // Worker-thread state.
    Turn? serving;
    IntPtr device, context, duplication, desktopTexture, stagingTexture;
    Drawing.Rectangle outputBounds;
    int stagingWidth, stagingHeight;
    bool desktopValid;
    long retryAt;
    long insideAt;
    bool insideOwed;
    byte[] metadata = [];
    LiquidBackdropCapture.NativeDibBuffer? gdi;

    /// <param name="frameReady">Called on the capture thread after a new frame is available to <see cref="TryRead"/>.</param>
    public DesktopFrameStream(Action frameReady) => this.frameReady = frameReady ?? throw new ArgumentNullException(nameof(frameReady));

    /// <summary>True while frames come from the GPU duplication instead of the GDI fallback.</summary>
    public bool IsDuplicating { get; private set; }

    /// <summary>True after an unexpected error ended the stream; the owner must go back to polling.</summary>
    public bool Failed { get; private set; }

    /// <summary>Frames published since creation.</summary>
    public long Sequence => Volatile.Read(ref frontSequence);

    /// <summary>Shortens waits while the window is being dragged so region changes are served immediately.</summary>
    public bool Hot { get => hot; set => hot = value; }

    /// <summary>Starts delivering <paramref name="region"/> (physical screen pixels), or moves an already running stream.</summary>
    public void Request(Drawing.Rectangle region)
    {
        if (disposed || region.Width <= 0 || region.Height <= 0)
            return;
        lock (gate)
            requested = region;
        if (turn is { Running: true })
        {
            wake.Set();
            return;
        }
        // A worker that is still winding down must finish before a new one owns the GPU objects. The new worker waits
        // for it, never the caller: that is the window's thread, and a busy graphics driver would freeze it.
        Thread? before = worker, other = Volatile.Read(ref leaving);
        var mine = turn = new Turn();
        worker = new Thread(() =>
        {
            before?.Join();
            other?.Join();
            Run(mine);
        }) { IsBackground = true, Name = "scout-glass", Priority = ThreadPriority.AboveNormal };
        worker.Start();
    }

    /// <summary>Windows of Scout that hold a web page. They are opaque and out of the picture, but Windows reports their area
    /// as changed with every frame of the page.</summary>
    internal IntPtr[] Pages { get => Volatile.Read(ref pages); set => Volatile.Write(ref pages, value); }

    /// <summary>Stops delivering and releases the GPU duplication.</summary>
    public void Stop()
    {
        if (turn is not { } current)
            return;
        current.Running = false;
        Volatile.Write(ref leaving, worker);
        wake.Set();
    }

    /// <summary>Blur of the copy, in screen pixels. Applies from the next frame.</summary>
    public double Blur { get => Volatile.Read(ref blur); set => Volatile.Write(ref blur, value); }

    /// <summary>One frame: the desktop as it is and its blurred copy, each with the part of the screen it covers.</summary>
    /// <returns>False when it could not be taken yet; the frame stays unread.</returns>
    internal delegate bool FrameReader(int[] pixels, Drawing.Rectangle region, BackdropCopy soft, Drawing.Rectangle softArea);

    /// <summary>Hands the newest frame to <paramref name="consume"/> if it is newer than <paramref name="seen"/>.</summary>
    internal bool TryRead(ref long seen, FrameReader consume)
    {
        lock (gate)
        {
            if (frontSequence == seen || frontRegion.IsEmpty)
                return false;
            if (!consume(front, frontRegion, frontSoft, softArea))
                return false;
            seen = frontSequence;
            return true;
        }
    }

    /// <summary>When Windows put the newest frame on the screen, as a <see cref="Stopwatch"/> timestamp. Zero when it is not known.</summary>
    internal long PresentedAt
    {
        get
        {
            lock (gate)
                return frontPresentedAt;
        }
    }

    long presentedAt, frontPresentedAt;

    /// <summary>How light the newest frame is behind a rectangle of the screen. Null without a frame there.</summary>
    internal BackdropSample? Sample(Drawing.Rectangle screen)
    {
        lock (gate)
        {
            if (frontRegion.IsEmpty)
                return null;
            fixed (int* pixels = front)
                return BackdropSample.Read((IntPtr)pixels, frontRegion.Width * 4, frontRegion.Width, frontRegion.Height,
                    screen.Left - frontRegion.X, screen.Top - frontRegion.Y, screen.Right - frontRegion.X, screen.Bottom - frontRegion.Y);
        }
    }

    /// <summary>How long to leave the desktop alone after a look that found nothing new. Every frame that Scout draws counts as
    /// a change for Windows, which then composes the screen once more without Scout and copies it: at 144 Hz that takes from the
    /// graphics card the time that the frames of Scout need. A look that does find something new is
    /// followed by the next one at once.</summary>
    internal static int EchoWait(TimeSpan sinceChange, bool hot) => hot ? 0 : sinceChange.TotalMilliseconds < SettledMs ? BetweenMs : EchoMs;

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        // The worker releases what it owns when it ends.
        Stop();
    }

    void Run(Turn mine)
    {
        serving = mine;
        Drawing.Rectangle delivered = Drawing.Rectangle.Empty;
        long newAt = Stopwatch.GetTimestamp();
        try
        {
            while (mine.Running)
            {
                Drawing.Rectangle region;
                lock (gate)
                    region = requested;
                bool covered = duplication != IntPtr.Zero && outputBounds.IntersectsWith(region);
                if (!covered && Stopwatch.GetTimestamp() >= retryAt)
                {
                    ReleaseDuplication();
                    covered = TryDuplicate(region);
                    if (!covered)
                        retryAt = Stopwatch.GetTimestamp() + Stopwatch.Frequency * RetryMs / 1000;
                }
                // Another monitor also under the glass can only be read through GDI.
                IsDuplicating = covered && Contained(region);
                if (!IsDuplicating)
                {
                    if (ReadGdi(region, region != delivered))
                    {
                        delivered = region;
                        frameReady();
                    }
                    wake.WaitOne(hot ? 8 : 24);
                    continue;
                }

                bool changed = region != delivered || insideOwed && Stopwatch.GetTimestamp() >= insideAt;
                int wait = changed && desktopValid ? 0 : hot ? HotWaitMs : IdleWaitMs;
                if (!Acquire(wait, region, ref changed))
                {
                    ReleaseDuplication();
                    continue;
                }
                if (!changed || !desktopValid)
                    continue;
                if (ReadDuplicated(region, region != delivered))
                {
                    delivered = region;
                    newAt = Stopwatch.GetTimestamp();
                    frameReady();
                }
                // A new region wakes it at once.
                else if (EchoWait(Stopwatch.GetElapsedTime(newAt), hot) is > 0 and var pause)
                    wake.WaitOne(pause);
            }
        }
        catch (Exception ex)
        {
            FailureLog.RecordTolerated(ex, "glass-stream");
            mine.Running = false;
            Failed = true;
            frameReady();
        }
        finally
        {
            ReleaseDuplication();
            Release(ref context);
            Release(ref device);
            gdi?.Dispose();
            gdi = null;
            IsDuplicating = false;
        }
    }

    /// <summary>Only the part of the glass that is on some screen matters; past the desktop edge there is nothing to read.</summary>
    bool Contained(Drawing.Rectangle region)
    {
        var visible = Drawing.Rectangle.Intersect(region, System.Windows.Forms.SystemInformation.VirtualScreen);
        return outputBounds.Contains(visible);
    }

    static delegate* unmanaged[Stdcall]<IntPtr, void>* Table(IntPtr self) => *(delegate* unmanaged[Stdcall]<IntPtr, void>**)self;
    static void* Slot(IntPtr self, int index) => Table(self)[index];

    static void Release(ref IntPtr pointer)
    {
        if (pointer != IntPtr.Zero)
            Marshal.Release(pointer);
        pointer = IntPtr.Zero;
    }

    void ReleaseDuplication()
    {
        Release(ref stagingTexture);
        Release(ref desktopTexture);
        Release(ref duplication);
        desktopValid = false;
        stagingWidth = stagingHeight = 0;
    }

    bool TryDuplicate(Drawing.Rectangle region)
    {
        var center = new Drawing.Point(region.X + region.Width / 2, region.Y + region.Height / 2);
        if (CreateDXGIFactory1(IidFactory1, out IntPtr factory) < 0)
            return false;
        try
        {
            // The output must be duplicated by the adapter that drives it, which on hybrid laptops is not the fast one.
            for (uint a = 0; ; a++)
            {
                IntPtr adapter;
                if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Slot(factory, 12))(factory, a, &adapter) < 0)
                    return false;
                try
                {
                    for (uint o = 0; ; o++)
                    {
                        IntPtr output;
                        if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Slot(adapter, 7))(adapter, o, &output) < 0)
                            break;
                        try
                        {
                            OutputDesc desc;
                            ((delegate* unmanaged[Stdcall]<IntPtr, OutputDesc*, int>)Slot(output, 7))(output, &desc);
                            var bounds = Drawing.Rectangle.FromLTRB(desc.Desktop.Left, desc.Desktop.Top, desc.Desktop.Right, desc.Desktop.Bottom);
                            if (desc.Attached == 0 || !bounds.Contains(center))
                                continue;
                            return desc.Rotation <= 1 && Duplicate(adapter, output, bounds);
                        }
                        finally { Marshal.Release(output); }
                    }
                }
                finally { Marshal.Release(adapter); }
            }
        }
        finally { Marshal.Release(factory); }
    }

    /// <summary>Whole or nothing: what a half-made one had would be taken for a good one, with nowhere to copy the desktop to.</summary>
    bool Duplicate(IntPtr adapter, IntPtr output, Drawing.Rectangle bounds)
    {
        if (TryMake(adapter, output, bounds))
            return true;
        ReleaseDuplication();
        Release(ref context);
        Release(ref device);
        return false;
    }

    bool TryMake(IntPtr adapter, IntPtr output, Drawing.Rectangle bounds)
    {
        Release(ref context);
        Release(ref device);
        const uint bgraSupport = 0x20;
        if (D3D11CreateDevice(adapter, 0, IntPtr.Zero, bgraSupport, IntPtr.Zero, 0, 7, out device, out _, out context) < 0)
            return false;
        if (Marshal.QueryInterface(output, IidOutput1, out IntPtr output1) < 0)
            return false;
        try
        {
            IntPtr result;
            if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)Slot(output1, 22))(output1, device, &result) < 0)
                return false;
            duplication = result;
        }
        finally { Marshal.Release(output1); }
        desktopTexture = CreateTexture(bounds.Width, bounds.Height, staging: false);
        outputBounds = bounds;
        desktopValid = false;
        return desktopTexture != IntPtr.Zero;
    }

    IntPtr CreateTexture(int width, int height, bool staging)
    {
        var desc = new TextureDesc
        {
            Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1, Format = FormatB8G8R8A8,
            SampleCount = 1, Usage = staging ? 3 : 0, BindFlags = staging ? 0u : 8u, CpuAccessFlags = staging ? 0x20000u : 0u
        };
        IntPtr texture;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, TextureDesc*, IntPtr, IntPtr*, int>)Slot(device, 5))(device, &desc, IntPtr.Zero, &texture);
        return hr < 0 ? IntPtr.Zero : texture;
    }

    /// <returns>False when the duplication was lost and must be recreated.</returns>
    bool Acquire(int waitMs, Drawing.Rectangle region, ref bool changed)
    {
        FrameInfo info;
        IntPtr resource;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, FrameInfo*, IntPtr*, int>)Slot(duplication, 8))(duplication, (uint)waitMs, &info, &resource);
        if (hr == DxgiErrorWaitTimeout)
            return true;
        if (hr < 0)
            return false;
        try
        {
            if (desktopValid && info.LastPresentTime == 0)
                return true; // Only the pointer moved.
            if (Marshal.QueryInterface(resource, IidTexture2D, out IntPtr texture) < 0)
                return false;
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)Slot(context, 47))(context, desktopTexture, texture);
            Marshal.Release(texture);
            if (info.LastPresentTime != 0)
                presentedAt = info.LastPresentTime;
            changed |= !desktopValid || Touches(info, region);
            desktopValid = true;
            return true;
        }
        finally
        {
            Marshal.Release(resource);
            ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(duplication, 14))(duplication);
        }
    }

    bool Touches(in FrameInfo info, Drawing.Rectangle region)
    {
        if (info.TotalMetadataBufferSize == 0)
            return true;
        if (metadata.Length < info.TotalMetadataBufferSize)
            metadata = new byte[info.TotalMetadataBufferSize];
        region.Offset(-outputBounds.X, -outputBounds.Y);
        bool Hit(NativeRect r) => r.Left < region.Right && r.Right > region.Left && r.Top < region.Bottom && r.Bottom > region.Top;
        fixed (byte* buffer = metadata)
        {
            uint size;
            if (((delegate* unmanaged[Stdcall]<IntPtr, uint, void*, uint*, int>)Slot(duplication, 10))(duplication, (uint)metadata.Length, buffer, &size) < 0)
                return true;
            var moves = (MoveRect*)buffer;
            for (int i = 0; i < size / sizeof(MoveRect); i++)
                if (Hit(moves[i].Destination))
                    return true;
            if (((delegate* unmanaged[Stdcall]<IntPtr, uint, void*, uint*, int>)Slot(duplication, 9))(duplication, (uint)metadata.Length, buffer, &size) < 0)
                return true;
            var dirty = (NativeRect*)buffer;
            for (int i = 0; i < size / sizeof(NativeRect); i++)
                if (Hit(dirty[i]))
                    return true;
        }
        return false;
    }

    /// <summary>The part of a page so far from its edge that no glass shows what is behind it.</summary>
    internal static Drawing.Rectangle Inside(Drawing.Rectangle page, double scale)
    {
        int shore = (int)Math.Ceiling(PageShore * scale);
        return page.Width <= 2 * shore || page.Height <= 2 * shore ? Drawing.Rectangle.Empty : Drawing.Rectangle.Inflate(page, -shore, -shore);
    }

    Drawing.Rectangle Hidden(Drawing.Rectangle visible)
    {
        var largest = Drawing.Rectangle.Empty;
        foreach (IntPtr page in Pages)
        {
            if (!IsWindowVisible(page) || !GetWindowRect(page, out var rect))
                continue;
            var inside = Drawing.Rectangle.Intersect(visible,
                Inside(Drawing.Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom), GetDpiForWindow(page) / 96.0));
            if ((long)inside.Width * inside.Height > (long)largest.Width * largest.Height)
                largest = inside;
        }
        return largest;
    }

    /// <summary>Whether two pictures of the same size match, without looking inside <paramref name="skip"/>.</summary>
    internal static bool Same(ReadOnlySpan<int> one, int oneStride, ReadOnlySpan<int> other, int otherStride, int width, int height, Drawing.Rectangle skip)
    {
        for (int row = 0; row < height; row++)
        {
            var a = one.Slice(row * oneStride, width);
            var b = other.Slice(row * otherStride, width);
            bool same = row >= skip.Top && row < skip.Bottom
                ? a[..skip.Left].SequenceEqual(b[..skip.Left]) && a[skip.Right..].SequenceEqual(b[skip.Right..])
                : a.SequenceEqual(b);
            if (!same)
                return false;
        }
        return true;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool IsWindowVisible(IntPtr window);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")]
    static extern uint GetDpiForWindow(IntPtr window);

    int[] BackBuffer(Drawing.Rectangle region)
    {
        int length = region.Width * region.Height;
        if (back.Length != length)
            back = new int[length];
        return back;
    }

    void Publish(Drawing.Rectangle region)
    {
        // Past the edge of the desktop there is only black, which must not blur into the glass.
        var visible = Drawing.Rectangle.Intersect(region, System.Windows.Forms.SystemInformation.VirtualScreen);
        backSoft.Update(back, region.Width, visible.X - region.X, visible.Y - region.Y, visible.Width, visible.Height, Blur);
        lock (gate)
        {
            // Stopped while reading: this frame is of another moment.
            if (serving is { Running: false })
                return;
            (front, back) = (back, front);
            (frontSoft, backSoft) = (backSoft, frontSoft);
            softArea = visible;
            frontRegion = region;
            frontPresentedAt = IsDuplicating ? presentedAt : 0;
            frontSequence++;
        }
    }

    bool ReadDuplicated(Drawing.Rectangle region, bool moved)
    {
        var visible = Drawing.Rectangle.Intersect(region, outputBounds);
        if (visible.IsEmpty)
            return false;
        if (stagingWidth < visible.Width || stagingHeight < visible.Height)
        {
            Release(ref stagingTexture);
            stagingWidth = Math.Max(stagingWidth, visible.Width);
            stagingHeight = Math.Max(stagingHeight, visible.Height);
            stagingTexture = CreateTexture(stagingWidth, stagingHeight, staging: true);
            if (stagingTexture == IntPtr.Zero)
            {
                stagingWidth = stagingHeight = 0;
                return false;
            }
        }
        var box = new Box
        {
            Left = (uint)(visible.X - outputBounds.X), Top = (uint)(visible.Y - outputBounds.Y),
            Right = (uint)(visible.Right - outputBounds.X), Bottom = (uint)(visible.Bottom - outputBounds.Y), Back = 1
        };
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, Box*, void>)Slot(context, 46))
            (context, stagingTexture, 0, 0, 0, 0, desktopTexture, 0, &box);
        Mapped mapped;
        if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, uint, Mapped*, int>)Slot(context, 14))(context, stagingTexture, 0, 1, 0, &mapped) < 0)
            return false;
        int x = visible.X - region.X, y = visible.Y - region.Y;
        long now = Stopwatch.GetTimestamp();
        // Windows reports the area of an excluded window as changed whenever that window redraws. Without this check
        // every frame Scout draws would bring another identical one and it would never come to rest. It is compared where
        // it is, before copying anything: a page with a video asks for it on every one of its frames.
        if (!moved && front.Length == region.Width * region.Height)
        {
            var skip = now < insideAt ? Hidden(visible) : Drawing.Rectangle.Empty;
            if (!skip.IsEmpty)
                skip.Offset(-visible.X, -visible.Y);
            int pitch = (int)(mapped.RowPitch / sizeof(int));
            if (Same(new ReadOnlySpan<int>((void*)mapped.Data, pitch * (visible.Height - 1) + visible.Width), pitch,
                front.AsSpan(y * region.Width + x), region.Width, visible.Width, visible.Height, skip))
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Slot(context, 15))(context, stagingTexture, 0);
                insideOwed = !skip.IsEmpty;
                if (skip.IsEmpty)
                    insideAt = now + Stopwatch.Frequency * InsideMs / 1000;
                return false;
            }
        }
        insideOwed = false;
        insideAt = now + Stopwatch.Frequency * InsideMs / 1000;
        int[] target = BackBuffer(region);
        if (visible != region)
            Array.Clear(target);
        for (int row = 0; row < visible.Height; row++)
            new ReadOnlySpan<int>((byte*)mapped.Data + row * mapped.RowPitch, visible.Width).CopyTo(target.AsSpan((y + row) * region.Width + x));
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Slot(context, 15))(context, stagingTexture, 0);
        Publish(region);
        return true;
    }

    bool ReadGdi(Drawing.Rectangle region, bool moved)
    {
        if (gdi is null || gdi.Width != region.Width || gdi.Height != region.Height)
        {
            gdi?.Dispose();
            gdi = new LiquidBackdropCapture.NativeDibBuffer(region.Width, region.Height);
        }
        if (!LiquidBackdropCapture.CopyScreenScaled(gdi, region))
            return false;
        int[] target = BackBuffer(region);
        gdi.CopyTo(target);
        // The front buffer is only replaced by this thread, so comparing without the lock is safe.
        if (!moved && target.Length == front.Length && target.AsSpan().SequenceEqual(front))
            return false;
        Publish(region);
        return true;
    }
}
