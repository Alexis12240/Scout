using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace Scout;

/// <summary>
/// Hosts a Windows Shell <c>IPreviewHandler</c> out-of-process (<c>CLSCTX_LOCAL_SERVER</c>)
/// inside a WPF <see cref="HwndHost"/> for Office documents, ensuring clean unloading and
/// COM/stream teardown on close or file switch.
/// </summary>
internal sealed class ShellPreviewHost : HwndHost
{
    internal static readonly Guid PreviewHandlerCategoryGuid = new("8895b1c6-b41f-4c1c-a562-0d564250836f");

    static readonly Guid IidPreviewHandler = new("8895b1c6-b41f-4c1c-a562-0d564250836f");
    static readonly TimeSpan DefaultActivationTimeout = TimeSpan.FromSeconds(6);

    const uint ClsctxLocalServer = 0x4;
    const uint CoinitMultithreaded = 0x0;
    const int RpcEChangedMode = unchecked((int)0x80010106);
    const uint StgmRead = 0x00000000;
    const int StgEAccessDenied = unchecked((int)0x80030005);
    const int StgEInvalidFunction = unchecked((int)0x80030001);

    const int WsChild = 0x40000000;
    const int WsVisible = 0x10000000;
    const int WsClipChildren = 0x02000000;
    const int WmKeyDown = 0x0100;
    const int VkEscape = 0x1B;

    static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".docx", ".doc", ".odt", ".xlsx", ".xls", ".pptx", ".ppt"
    };

    static readonly HashSet<string> LegacyBinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".doc", ".xls", ".ppt"
    };

    static readonly ConcurrentDictionary<string, Guid?> RegistryClsidCache = new(StringComparer.OrdinalIgnoreCase);

    internal event Action? EscapeRequested;

    readonly List<ReadOnlyFileIStream> openStreams = new();
    IntPtr hostHwnd;
    IPreviewHandler? activeHandler;
    bool previewStarted;
    bool disposed;

    internal IntPtr HostHandle => hostHwnd;

    internal static bool IsSupportedExtension(string? pathOrExtension)
    {
        string ext = NormalizeExtension(pathOrExtension);
        return ext.Length > 0 && SupportedExtensions.Contains(ext);
    }

    internal static bool IsLegacyBinaryOfficeExtension(string? pathOrExtension)
    {
        string ext = NormalizeExtension(pathOrExtension);
        return ext.Length > 0 && LegacyBinaryExtensions.Contains(ext);
    }

    internal static string NormalizeExtension(string? pathOrExtension)
    {
        if (string.IsNullOrWhiteSpace(pathOrExtension)) return "";
        string trimmed = pathOrExtension.Trim();
        if (trimmed.Contains('\\') || trimmed.Contains('/'))
            return Path.GetExtension(trimmed).ToLowerInvariant();
        int dot = trimmed.LastIndexOf('.');
        if (dot > 0)
            return trimmed[dot..].ToLowerInvariant();
        if (dot == 0)
            return trimmed.ToLowerInvariant();
        return "." + trimmed.ToLowerInvariant();
    }

    internal static bool HasRegisteredHandler(string? pathOrExtension, Func<string, string?>? readRegistryDefault = null) =>
        TryResolveHandlerClsid(pathOrExtension, out _, readRegistryDefault);

    internal static bool TryResolveHandlerClsid(
        string? pathOrExtension,
        out Guid clsid,
        Func<string, string?>? readRegistryDefault = null)
    {
        string ext = NormalizeExtension(pathOrExtension);
        if (ext.Length == 0 || !SupportedExtensions.Contains(ext))
        {
            clsid = Guid.Empty;
            return false;
        }

        if (readRegistryDefault is null)
        {
            if (RegistryClsidCache.TryGetValue(ext, out Guid? cached))
            {
                clsid = cached ?? Guid.Empty;
                return cached.HasValue;
            }
            Guid? resolved = ResolveHandlerClsidCore(ext, ReadHkcrDefaultValue);
            RegistryClsidCache.TryAdd(ext, resolved);
            clsid = resolved ?? Guid.Empty;
            return resolved.HasValue;
        }

        Guid? customResolved = ResolveHandlerClsidCore(ext, readRegistryDefault);
        clsid = customResolved ?? Guid.Empty;
        return customResolved.HasValue;
    }

    static Guid? ResolveHandlerClsidCore(string ext, Func<string, string?> readDefault)
    {
        string shellExSuffix = $@"\ShellEx\{PreviewHandlerCategoryGuid:B}";

        if (TryParseValidClsid(readDefault(ext + shellExSuffix), out Guid direct))
            return direct;

        string? progId = readDefault(ext);
        if (!string.IsNullOrWhiteSpace(progId))
        {
            string trimmedProgId = progId.Trim();
            if (TryParseValidClsid(readDefault(trimmedProgId + shellExSuffix), out Guid byProgId))
                return byProgId;
        }

        if (TryParseValidClsid(readDefault($@"SystemFileAssociations\{ext}{shellExSuffix}"), out Guid bySystemAssoc))
            return bySystemAssoc;

        return null;
    }

    static bool TryParseValidClsid(string? raw, out Guid clsid)
    {
        if (!string.IsNullOrWhiteSpace(raw) && Guid.TryParse(raw.Trim(), out Guid parsed) && parsed != Guid.Empty)
        {
            clsid = parsed;
            return true;
        }
        clsid = Guid.Empty;
        return false;
    }

    static string? ReadHkcrDefaultValue(string subKey)
    {
        try
        {
            using var key = Registry.ClassesRoot.OpenSubKey(subKey, writable: false);
            return key?.GetValue(null) as string;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    internal static Func<Guid, CancellationToken, TimeSpan?, Task<IntPtr>>? ActivationOverrideForTests;

    /// <summary>
    /// Activates the COM preview handler strictly out-of-process (<c>CLSCTX_LOCAL_SERVER</c>)
    /// off the UI thread with a bounded timeout, returning a marshaled stream pointer ready
    /// for <see cref="AttachAndPreview"/> on the UI STA thread.
    /// </summary>
    internal static async Task<IntPtr> TryActivateMarshaledAsync(
        Guid clsid,
        CancellationToken token,
        TimeSpan? timeout = null)
    {
        if (ActivationOverrideForTests is { } testOverride)
            return await testOverride(clsid, token, timeout).ConfigureAwait(false);

        if (clsid == Guid.Empty || token.IsCancellationRequested)
            return IntPtr.Zero;

        TimeSpan effectiveTimeout = timeout ?? DefaultActivationTimeout;
        using var timeoutCts = new CancellationTokenSource(effectiveTimeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(token, timeoutCts.Token);
        var linkedToken = linkedCts.Token;

        Task<IntPtr> activationTask = Task.Run(() =>
        {
            if (linkedToken.IsCancellationRequested) return IntPtr.Zero;
            int initHr = CoInitializeEx(IntPtr.Zero, CoinitMultithreaded);
            bool shouldUninit = initHr is 0 or 1;
            if (initHr < 0 && initHr != RpcEChangedMode)
                return IntPtr.Zero;

            IntPtr pUnk = IntPtr.Zero;
            IntPtr pStream = IntPtr.Zero;
            try
            {
                Guid targetClsid = clsid;
                Guid iid = IidPreviewHandler;
                int createHr = CoCreateInstance(ref targetClsid, IntPtr.Zero, ClsctxLocalServer, ref iid, out pUnk);
                if (createHr < 0 || pUnk == IntPtr.Zero)
                    return IntPtr.Zero;

                if (linkedToken.IsCancellationRequested)
                    return IntPtr.Zero;

                int marshalHr = CoMarshalInterThreadInterfaceInStream(ref iid, pUnk, out pStream);
                if (marshalHr < 0 || pStream == IntPtr.Zero)
                    return IntPtr.Zero;

                if (linkedToken.IsCancellationRequested)
                {
                    ReleaseMarshaledStreamCore(pStream);
                    pStream = IntPtr.Zero;
                    return IntPtr.Zero;
                }

                IntPtr result = pStream;
                pStream = IntPtr.Zero;
                return result;
            }
            catch
            {
                return IntPtr.Zero;
            }
            finally
            {
                if (pStream != IntPtr.Zero)
                    ReleaseMarshaledStreamCore(pStream);
                if (pUnk != IntPtr.Zero)
                    Marshal.Release(pUnk);
                if (shouldUninit)
                    CoUninitialize();
            }
        });

        try
        {
            return await activationTask.WaitAsync(linkedToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _ = activationTask.ContinueWith(static t =>
            {
                if (t.IsCompletedSuccessfully && t.Result != IntPtr.Zero)
                    ReleaseMarshaledStreamOnBackground(t.Result);
            }, TaskScheduler.Default);
            return IntPtr.Zero;
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    internal static void ReleaseMarshaledStreamOnBackground(IntPtr pStream)
    {
        if (pStream == IntPtr.Zero) return;
        _ = Task.Run(() =>
        {
            int initHr = CoInitializeEx(IntPtr.Zero, CoinitMultithreaded);
            bool shouldUninit = initHr is 0 or 1;
            try { ReleaseMarshaledStreamCore(pStream); }
            finally { if (shouldUninit) CoUninitialize(); }
        });
    }

    static void ReleaseMarshaledStreamCore(IntPtr pStream)
    {
        if (pStream == IntPtr.Zero) return;
        try { CoReleaseMarshalData(pStream); } catch { }
        try { Marshal.Release(pStream); } catch { }
    }

    /// <summary>
    /// Unmarshals the activated <c>IPreviewHandler</c> onto the WPF UI STA thread, initializes
    /// it via <c>IInitializeWithFile</c> (or read-only <c>IInitializeWithStream</c> fallback),
    /// and binds it to the child <c>HWND</c>.
    /// </summary>
    internal bool AttachAndPreview(IntPtr marshaledStream, string filePath)
    {
        if (marshaledStream == IntPtr.Zero) return false;
        if (disposed || hostHwnd == IntPtr.Zero || string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            ReleaseMarshaledStreamCore(marshaledStream);
            return false;
        }

        UnloadAndReleaseHandler();

        IPreviewHandler? handler = null;
        try
        {
            Guid iid = IidPreviewHandler;
            int hr = CoGetInterfaceAndReleaseStream(marshaledStream, ref iid, out IntPtr pPreview);
            marshaledStream = IntPtr.Zero;
            if (hr < 0 || pPreview == IntPtr.Zero)
                return false;

            try
            {
                handler = (IPreviewHandler)Marshal.GetTypedObjectForIUnknown(pPreview, typeof(IPreviewHandler));
            }
            finally
            {
                Marshal.Release(pPreview);
            }

            if (!TryInitializeHandler(handler, filePath))
            {
                ReleaseComHandler(handler);
                DisposeStreams();
                return false;
            }

            RECT rect = GetHostClientRect();
            if (handler.SetWindow(hostHwnd, ref rect) < 0)
            {
                ReleaseComHandler(handler);
                DisposeStreams();
                return false;
            }

            if (handler.DoPreview() < 0)
            {
                try { handler.Unload(); } catch { }
                ReleaseComHandler(handler);
                DisposeStreams();
                return false;
            }

            activeHandler = handler;
            previewStarted = true;
            handler = null;

            RECT currentRect = GetHostClientRect();
            if (currentRect.Right > currentRect.Left && currentRect.Bottom > currentRect.Top)
            {
                try { activeHandler.SetRect(ref currentRect); }
                catch (COMException) { }
                catch (InvalidComObjectException) { }
            }
            return true;
        }
        catch
        {
            if (marshaledStream != IntPtr.Zero)
                ReleaseMarshaledStreamCore(marshaledStream);
            if (handler is not null)
            {
                try { handler.Unload(); } catch { }
                ReleaseComHandler(handler);
            }
            DisposeStreams();
            return false;
        }
    }

    internal void RefreshBounds()
    {
        if (disposed || !previewStarted || activeHandler is null || hostHwnd == IntPtr.Zero)
            return;

        RECT rect = GetHostClientRect();
        if (rect.Right <= rect.Left || rect.Bottom <= rect.Top)
            return;

        try { activeHandler.SetRect(ref rect); }
        catch (COMException) { }
        catch (InvalidComObjectException) { }
    }

    bool TryInitializeHandler(IPreviewHandler handler, string filePath)
    {
        if (handler is IInitializeWithFile initFile)
        {
            try
            {
                if (initFile.Initialize(filePath, StgmRead) >= 0)
                    return true;
            }
            catch (COMException) { }
            catch (InvalidCastException) { }
        }

        if (handler is IInitializeWithStream initStream)
        {
            ReadOnlyFileIStream? stream = null;
            try
            {
                stream = ReadOnlyFileIStream.Open(filePath, openStreams);
                if (initStream.Initialize(stream, StgmRead) >= 0)
                    return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or InvalidCastException)
            {
                // Clean up stream on failure below.
            }
            DisposeStreams();
        }

        return false;
    }

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        var (w, h) = GetInitialPixelSize();
        hostHwnd = CreateWindowExW(
            0,
            "Static",
            "",
            WsChild | WsVisible | WsClipChildren,
            0,
            0,
            w,
            h,
            hwndParent.Handle,
            IntPtr.Zero,
            IntPtr.Zero,
            IntPtr.Zero);
        return new HandleRef(this, hostHwnd);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        UnloadAndReleaseHandler();
        if (hwnd.Handle != IntPtr.Zero)
            DestroyWindow(hwnd.Handle);
        hostHwnd = IntPtr.Zero;
    }

    protected override void OnWindowPositionChanged(Rect rcBoundingBox)
    {
        base.OnWindowPositionChanged(rcBoundingBox);
        RefreshBounds();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        RefreshBounds();
    }

    protected override bool TranslateAcceleratorCore(ref System.Windows.Interop.MSG msg, System.Windows.Input.ModifierKeys modifiers)
    {
        if (msg.message == WmKeyDown && (int)msg.wParam == VkEscape)
        {
            EscapeRequested?.Invoke();
            return true;
        }
        return base.TranslateAcceleratorCore(ref msg, modifiers);
    }

    protected override void Dispose(bool disposing)
    {
        if (!disposed)
        {
            disposed = true;
            UnloadAndReleaseHandler();
        }
        base.Dispose(disposing);
    }

    internal void UnloadAndReleaseHandler()
    {
        IPreviewHandler? handler = activeHandler;
        activeHandler = null;
        previewStarted = false;

        if (handler is not null)
        {
            try { handler.Unload(); }
            catch (COMException) { }
            catch (InvalidComObjectException) { }
            ReleaseComHandler(handler);
        }

        DisposeStreams();
    }

    static void ReleaseComHandler(object handler)
    {
        try
        {
            if (Marshal.IsComObject(handler))
                Marshal.FinalReleaseComObject(handler);
        }
        catch { }
    }

    void DisposeStreams()
    {
        if (openStreams.Count == 0) return;
        foreach (var s in openStreams)
        {
            try { s.Dispose(); } catch { }
        }
        openStreams.Clear();
    }

    (int Width, int Height) GetInitialPixelSize()
    {
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        int w = Math.Max(100, (int)Math.Ceiling(Math.Max(ActualWidth, RenderSize.Width) * dpi.DpiScaleX));
        int h = Math.Max(100, (int)Math.Ceiling(Math.Max(ActualHeight, RenderSize.Height) * dpi.DpiScaleY));
        return (w, h);
    }

    RECT GetHostClientRect()
    {
        if (hostHwnd != IntPtr.Zero && GetClientRect(hostHwnd, out RECT clientRect) && clientRect.Right > clientRect.Left && clientRect.Bottom > clientRect.Top)
            return clientRect;
        var (w, h) = GetInitialPixelSize();
        return new RECT { Left = 0, Top = 0, Right = w, Bottom = h };
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NativeMsg
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
    }

    [ComImport]
    [Guid("8895b1c6-b41f-4c1c-a562-0d564250836f")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPreviewHandler
    {
        [PreserveSig] int SetWindow(IntPtr hwnd, ref RECT prc);
        [PreserveSig] int SetRect(ref RECT prc);
        [PreserveSig] int DoPreview();
        [PreserveSig] int Unload();
        [PreserveSig] int SetFocus();
        [PreserveSig] int QueryFocus(out IntPtr phwnd);
        [PreserveSig] int TranslateAccelerator(ref NativeMsg pmsg);
    }

    [ComImport]
    [Guid("b7d14566-0509-4cce-a71f-0a554233bd9b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IInitializeWithFile
    {
        [PreserveSig] int Initialize([MarshalAs(UnmanagedType.LPWStr)] string pszFilePath, uint grfMode);
    }

    [ComImport]
    [Guid("b824b49d-22ac-4161-ac8a-9916e8fa3f7f")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IInitializeWithStream
    {
        [PreserveSig] int Initialize(IStream pstream, uint grfMode);
    }

    [DllImport("ole32.dll")]
    static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

    [DllImport("ole32.dll")]
    static extern void CoUninitialize();

    [DllImport("ole32.dll")]
    static extern int CoCreateInstance(
        ref Guid rclsid,
        IntPtr pUnkOuter,
        uint dwClsContext,
        ref Guid riid,
        out IntPtr ppv);

    [DllImport("ole32.dll")]
    static extern int CoMarshalInterThreadInterfaceInStream(
        ref Guid riid,
        IntPtr pUnk,
        out IntPtr ppStm);

    [DllImport("ole32.dll")]
    static extern int CoGetInterfaceAndReleaseStream(
        IntPtr pStm,
        ref Guid riid,
        out IntPtr ppv);

    [DllImport("ole32.dll")]
    static extern int CoReleaseMarshalData(IntPtr pStm);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateWindowExW(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        int dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    sealed class ReadOnlyFileIStream : IStream, IDisposable
    {
        readonly string filePath;
        readonly FileStream stream;
        readonly List<ReadOnlyFileIStream> ownerList;
        bool streamDisposed;

        ReadOnlyFileIStream(string path, FileStream fileStream, List<ReadOnlyFileIStream> owner)
        {
            filePath = path;
            stream = fileStream;
            ownerList = owner;
            ownerList.Add(this);
        }

        internal static ReadOnlyFileIStream Open(string path, List<ReadOnlyFileIStream> ownerList)
        {
            var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return new ReadOnlyFileIStream(path, fs, ownerList);
        }

        public void Read(byte[] pv, int cb, IntPtr pcbRead)
        {
            if (streamDisposed) throw new ObjectDisposedException(nameof(ReadOnlyFileIStream));
            int totalRead = 0;
            while (totalRead < cb)
            {
                int read = stream.Read(pv, totalRead, cb - totalRead);
                if (read == 0) break;
                totalRead += read;
            }
            if (pcbRead != IntPtr.Zero)
                Marshal.WriteInt32(pcbRead, totalRead);
        }

        public void Write(byte[] pv, int cb, IntPtr pcbWritten) =>
            throw new COMException("Stream is read-only.", StgEAccessDenied);

        public void Seek(long dlibMove, int dwOrigin, IntPtr plibNewPosition)
        {
            if (streamDisposed) throw new ObjectDisposedException(nameof(ReadOnlyFileIStream));
            long pos = stream.Seek(dlibMove, (SeekOrigin)dwOrigin);
            if (plibNewPosition != IntPtr.Zero)
                Marshal.WriteInt64(plibNewPosition, pos);
        }

        public void SetSize(long libNewSize) =>
            throw new COMException("Stream is read-only.", StgEAccessDenied);

        public void CopyTo(IStream pstm, long cb, IntPtr pcbRead, IntPtr pcbWritten)
        {
            if (streamDisposed) throw new ObjectDisposedException(nameof(ReadOnlyFileIStream));
            byte[] buffer = new byte[(int)Math.Min(cb, 65536)];
            long totalRead = 0;
            long totalWritten = 0;
            var writtenPtr = Marshal.AllocHGlobal(sizeof(int));
            try
            {
                while (totalRead < cb)
                {
                    int toRead = (int)Math.Min(buffer.Length, cb - totalRead);
                    int read = stream.Read(buffer, 0, toRead);
                    if (read == 0) break;
                    totalRead += read;
                    pstm.Write(buffer, read, writtenPtr);
                    totalWritten += Marshal.ReadInt32(writtenPtr);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(writtenPtr);
            }
            if (pcbRead != IntPtr.Zero) Marshal.WriteInt64(pcbRead, totalRead);
            if (pcbWritten != IntPtr.Zero) Marshal.WriteInt64(pcbWritten, totalWritten);
        }

        public void Commit(int grfCommitFlags) { }

        public void Revert() { }

        public void LockRegion(long libOffset, long cb, int dwLockType) =>
            throw new COMException("Locking is not supported.", StgEInvalidFunction);

        public void UnlockRegion(long libOffset, long cb, int dwLockType) =>
            throw new COMException("Locking is not supported.", StgEInvalidFunction);

        public void Stat(out System.Runtime.InteropServices.ComTypes.STATSTG pstatstg, int grfStatFlag)
        {
            if (streamDisposed) throw new ObjectDisposedException(nameof(ReadOnlyFileIStream));
            pstatstg = new System.Runtime.InteropServices.ComTypes.STATSTG
            {
                type = 2, // STGTY_STREAM
                cbSize = stream.Length,
                grfMode = (int)StgmRead,
                pwcsName = (grfStatFlag & 1) == 0 ? Path.GetFileName(filePath) : ""
            };
        }

        public void Clone(out IStream ppstm)
        {
            if (streamDisposed) throw new ObjectDisposedException(nameof(ReadOnlyFileIStream));
            var clone = Open(filePath, ownerList);
            clone.stream.Position = stream.Position;
            ppstm = clone;
        }

        public void Dispose()
        {
            if (streamDisposed) return;
            streamDisposed = true;
            stream.Dispose();
        }
    }
}
