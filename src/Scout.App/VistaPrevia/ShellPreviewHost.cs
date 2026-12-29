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
using System.Windows.Threading;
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

    const long NegativeClsidCacheTtlMs = 60_000;
    static readonly ConcurrentDictionary<string, (Guid? Clsid, long ExpiresAtTicks)> RegistryClsidCache = new(StringComparer.OrdinalIgnoreCase);

    internal event Action? EscapeRequested;

    IntPtr hostHwnd;
    PreviewComSession? activeSession;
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
            long now = Environment.TickCount64;
            if (RegistryClsidCache.TryGetValue(ext, out var cached) && now < cached.ExpiresAtTicks)
            {
                clsid = cached.Clsid ?? Guid.Empty;
                return cached.Clsid.HasValue;
            }
            Guid? resolved = ResolveHandlerClsidCore(ext, ReadHkcrDefaultValue);
            long expires = resolved.HasValue ? long.MaxValue : now + NegativeClsidCacheTtlMs;
            RegistryClsidCache[ext] = (resolved, expires);
            clsid = resolved ?? Guid.Empty;
            return resolved.HasValue;
        }

        Guid? customResolved = ResolveHandlerClsidCore(ext, readRegistryDefault);
        clsid = customResolved ?? Guid.Empty;
        return customResolved.HasValue;
    }

    internal static async Task<(bool Found, Guid Clsid)> TryResolveHandlerClsidAsync(
        string? pathOrExtension,
        CancellationToken token = default)
    {
        string ext = NormalizeExtension(pathOrExtension);
        if (ext.Length == 0 || !SupportedExtensions.Contains(ext))
        {
            return (false, Guid.Empty);
        }

        if (RegistryClsidCache.TryGetValue(ext, out var cached) && Environment.TickCount64 < cached.ExpiresAtTicks)
        {
            return (cached.Clsid.HasValue, cached.Clsid ?? Guid.Empty);
        }

        return await Task.Run(() =>
            TryResolveHandlerClsid(ext, out Guid resolved) ? (true, resolved) : (false, Guid.Empty), token);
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
        if (clsid == Guid.Empty || token.IsCancellationRequested)
            return IntPtr.Zero;

        TimeSpan effectiveTimeout = timeout ?? DefaultActivationTimeout;
        using var timeoutCts = new CancellationTokenSource(effectiveTimeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(token, timeoutCts.Token);
        var linkedToken = linkedCts.Token;

        if (ActivationOverrideForTests is { } testOverride)
        {
            try
            {
                return await testOverride(clsid, linkedToken, timeout).WaitAsync(linkedToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return IntPtr.Zero;
            }
        }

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
    /// Synchronous fast-fail shim kept for null/invalid-handle validation. Callers should
    /// use <see cref="ActivateAndPreviewAsync"/> or <see cref="AttachAndPreviewAsync"/> so
    /// out-of-process COM calls never block the WPF UI thread.
    /// </summary>
    internal bool AttachAndPreview(IntPtr marshaledStream, string filePath)
    {
        if (marshaledStream == IntPtr.Zero) return false;
        ReleaseMarshaledStreamOnBackground(marshaledStream);
        return false;
    }

    internal async Task<bool> ActivateAndPreviewAsync(
        Guid clsid,
        string filePath,
        CancellationToken token,
        TimeSpan? timeout = null)
    {
        if (disposed || hostHwnd == IntPtr.Zero || clsid == Guid.Empty || token.IsCancellationRequested
            || string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return false;
        }

        if (ActivationOverrideForTests is not null)
        {
            IntPtr marshaled = await TryActivateMarshaledAsync(clsid, token, timeout);
            if (marshaled == IntPtr.Zero || token.IsCancellationRequested || disposed)
            {
                if (marshaled != IntPtr.Zero)
                    ReleaseMarshaledStreamOnBackground(marshaled);
                return false;
            }
            return await AttachAndPreviewAsync(marshaled, filePath, token, timeout);
        }

        return await StartPreviewSessionAsync(clsid, IntPtr.Zero, filePath, token, timeout);
    }

    internal Task<bool> AttachAndPreviewAsync(
        IntPtr marshaledStream,
        string filePath,
        CancellationToken token,
        TimeSpan? timeout = null)
    {
        if (marshaledStream == IntPtr.Zero)
            return Task.FromResult(false);

        if (disposed || hostHwnd == IntPtr.Zero || token.IsCancellationRequested
            || string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            ReleaseMarshaledStreamOnBackground(marshaledStream);
            return Task.FromResult(false);
        }

        return StartPreviewSessionAsync(Guid.Empty, marshaledStream, filePath, token, timeout);
    }

    async Task<bool> StartPreviewSessionAsync(
        Guid clsid,
        IntPtr marshaledStream,
        string filePath,
        CancellationToken token,
        TimeSpan? timeout)
    {
        UnloadAndReleaseHandler();

        IntPtr targetHwnd = hostHwnd;
        RECT initialRect = GetHostClientRect();
        var session = new PreviewComSession(targetHwnd, initialRect, clsid, marshaledStream, filePath);
        activeSession = session;
        session.Start();

        TimeSpan effectiveTimeout = timeout ?? DefaultActivationTimeout;
        using var timeoutCts = new CancellationTokenSource(effectiveTimeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(token, timeoutCts.Token);

        try
        {
            bool ok = await session.ReadyTask.WaitAsync(linkedCts.Token);
            if (!ok || disposed || token.IsCancellationRequested || !ReferenceEquals(activeSession, session))
            {
                if (ReferenceEquals(activeSession, session))
                {
                    activeSession = null;
                    previewStarted = false;
                }
                session.RequestShutdown();
                return false;
            }

            previewStarted = true;
            RECT currentRect = GetHostClientRect();
            if (currentRect.Right > currentRect.Left && currentRect.Bottom > currentRect.Top)
                session.PostSetRect(currentRect);
            return true;
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(activeSession, session))
            {
                activeSession = null;
                previewStarted = false;
            }
            session.RequestShutdown();
            return false;
        }
        catch
        {
            if (ReferenceEquals(activeSession, session))
            {
                activeSession = null;
                previewStarted = false;
            }
            session.RequestShutdown();
            return false;
        }
    }

    internal void RefreshBounds()
    {
        if (disposed || !previewStarted || activeSession is null || hostHwnd == IntPtr.Zero)
            return;

        RECT rect = GetHostClientRect();
        if (rect.Right <= rect.Left || rect.Bottom <= rect.Top)
            return;

        activeSession.PostSetRect(rect);
    }

    static bool TryInitializeHandler(IPreviewHandler handler, string filePath, List<ReadOnlyFileIStream> openStreams)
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
            try
            {
                var stream = ReadOnlyFileIStream.Open(filePath, openStreams);
                if (initStream.Initialize(stream, StgmRead) >= 0)
                    return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or InvalidCastException)
            {
                // Clean up stream on failure below.
            }
            DisposeStreams(openStreams);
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
        var session = activeSession;
        activeSession = null;
        previewStarted = false;
        session?.RequestShutdown();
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

    static void DisposeStreams(List<ReadOnlyFileIStream> openStreams)
    {
        if (openStreams.Count == 0) return;
        foreach (var s in openStreams)
        {
            try { s.Dispose(); } catch { }
        }
        openStreams.Clear();
    }

    /// <summary>
    /// Owns the out-of-process COM <c>IPreviewHandler</c> and <c>IStream</c> on a dedicated
    /// background STA thread with a live Win32/Dispatcher message pump, keeping the WPF UI
    /// thread completely free from synchronous COM RPC stalls during load, resize, and unload.
    /// </summary>
    sealed class PreviewComSession
    {
        readonly IntPtr hostHwnd;
        readonly RECT initialRect;
        readonly Guid clsid;
        readonly string filePath;
        readonly List<ReadOnlyFileIStream> openStreams = new();
        readonly TaskCompletionSource<bool> readyTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly object gate = new();

        IntPtr pendingMarshaledStream;
        Dispatcher? staDispatcher;
        IPreviewHandler? handler;
        RECT pendingRect;
        bool hasPendingRect;
        bool rectUpdateQueued;
        bool shutdownRequested;
        bool cleanedUp;

        internal Task<bool> ReadyTask => readyTcs.Task;

        internal PreviewComSession(IntPtr hostHwnd, RECT initialRect, Guid clsid, IntPtr marshaledStream, string filePath)
        {
            this.hostHwnd = hostHwnd;
            this.initialRect = initialRect;
            this.clsid = clsid;
            pendingMarshaledStream = marshaledStream;
            this.filePath = filePath;
        }

        internal void Start()
        {
            var thread = new Thread(RunSta)
            {
                IsBackground = true,
                Name = "Scout.ShellPreviewCom"
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        internal void PostSetRect(RECT rect)
        {
            Dispatcher? dispatcher;
            lock (gate)
            {
                if (shutdownRequested || cleanedUp) return;
                pendingRect = rect;
                hasPendingRect = true;
                if (rectUpdateQueued) return;
                dispatcher = staDispatcher;
                if (dispatcher is null) return;
                rectUpdateQueued = true;
            }

            try
            {
                dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(ApplyPendingRect));
            }
            catch (InvalidOperationException)
            {
            }
        }

        internal void RequestShutdown()
        {
            Dispatcher? dispatcher;
            IntPtr unconsumedStream;
            lock (gate)
            {
                if (shutdownRequested) return;
                shutdownRequested = true;
                dispatcher = staDispatcher;
                unconsumedStream = pendingMarshaledStream;
                pendingMarshaledStream = IntPtr.Zero;
            }

            readyTcs.TrySetResult(false);
            if (unconsumedStream != IntPtr.Zero)
                ReleaseMarshaledStreamOnBackground(unconsumedStream);

            if (dispatcher is not null && !dispatcher.HasShutdownStarted)
            {
                try
                {
                    dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
                    {
                        CleanupOnSta();
                        dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                    }));
                }
                catch (InvalidOperationException)
                {
                }
            }
        }

        void RunSta()
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.KeepScoutOpen("shell-preview");
            lock (gate)
            {
                staDispatcher = dispatcher;
                if (shutdownRequested)
                {
                    CleanupOnSta();
                    return;
                }
            }

            dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => ActivateAndPreviewOnSta(dispatcher)));
            Dispatcher.Run();
            CleanupOnSta();
        }

        void ActivateAndPreviewOnSta(Dispatcher dispatcher)
        {
            IntPtr streamPtr;
            lock (gate)
            {
                if (shutdownRequested)
                {
                    readyTcs.TrySetResult(false);
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                    return;
                }
                streamPtr = pendingMarshaledStream;
                pendingMarshaledStream = IntPtr.Zero;
            }

            IPreviewHandler? created = null;
            try
            {
                Guid iid = IidPreviewHandler;
                IntPtr pPreview = IntPtr.Zero;
                if (streamPtr != IntPtr.Zero)
                {
                    int hr = CoGetInterfaceAndReleaseStream(streamPtr, ref iid, out pPreview);
                    streamPtr = IntPtr.Zero;
                    if (hr < 0 || pPreview == IntPtr.Zero)
                    {
                        FailAndShutdown(dispatcher);
                        return;
                    }
                }
                else
                {
                    Guid targetClsid = clsid;
                    int hr = CoCreateInstance(ref targetClsid, IntPtr.Zero, ClsctxLocalServer, ref iid, out pPreview);
                    if (hr < 0 || pPreview == IntPtr.Zero)
                    {
                        FailAndShutdown(dispatcher);
                        return;
                    }
                }

                try
                {
                    created = (IPreviewHandler)Marshal.GetTypedObjectForIUnknown(pPreview, typeof(IPreviewHandler));
                }
                finally
                {
                    Marshal.Release(pPreview);
                }

                if (IsShutdownRequested() || !TryInitializeHandler(created, filePath, openStreams))
                {
                    ReleaseComHandler(created);
                    DisposeStreams(openStreams);
                    FailAndShutdown(dispatcher);
                    return;
                }

                RECT rect = initialRect;
                if (IsShutdownRequested() || created.SetWindow(hostHwnd, ref rect) < 0)
                {
                    ReleaseComHandler(created);
                    DisposeStreams(openStreams);
                    FailAndShutdown(dispatcher);
                    return;
                }

                if (IsShutdownRequested() || created.DoPreview() < 0)
                {
                    try { created.Unload(); } catch { }
                    ReleaseComHandler(created);
                    DisposeStreams(openStreams);
                    FailAndShutdown(dispatcher);
                    return;
                }

                bool aborted;
                lock (gate)
                {
                    aborted = shutdownRequested;
                    if (!aborted)
                        handler = created;
                }

                if (aborted)
                {
                    try { created.Unload(); } catch { }
                    ReleaseComHandler(created);
                    DisposeStreams(openStreams);
                    FailAndShutdown(dispatcher);
                    return;
                }

                readyTcs.TrySetResult(true);
                ApplyPendingRect();
            }
            catch
            {
                if (streamPtr != IntPtr.Zero)
                    ReleaseMarshaledStreamCore(streamPtr);
                if (created is not null)
                {
                    try { created.Unload(); } catch { }
                    ReleaseComHandler(created);
                }
                DisposeStreams(openStreams);
                FailAndShutdown(dispatcher);
            }
        }

        bool IsShutdownRequested()
        {
            lock (gate) return shutdownRequested;
        }

        void FailAndShutdown(Dispatcher dispatcher)
        {
            readyTcs.TrySetResult(false);
            CleanupOnSta();
            if (!dispatcher.HasShutdownStarted)
                dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
        }

        void ApplyPendingRect()
        {
            RECT rect;
            IPreviewHandler? current;
            lock (gate)
            {
                rectUpdateQueued = false;
                if (shutdownRequested || !hasPendingRect || handler is null)
                    return;
                rect = pendingRect;
                hasPendingRect = false;
                current = handler;
            }

            try { current.SetRect(ref rect); }
            catch (COMException) { }
            catch (InvalidComObjectException) { }
        }

        void CleanupOnSta()
        {
            IPreviewHandler? current;
            IntPtr leftoverStream;
            lock (gate)
            {
                if (cleanedUp) return;
                cleanedUp = true;
                current = handler;
                handler = null;
                leftoverStream = pendingMarshaledStream;
                pendingMarshaledStream = IntPtr.Zero;
            }

            if (leftoverStream != IntPtr.Zero)
                ReleaseMarshaledStreamCore(leftoverStream);

            if (current is not null)
            {
                try { current.Unload(); }
                catch (COMException) { }
                catch (InvalidComObjectException) { }
                ReleaseComHandler(current);
            }
            DisposeStreams(openStreams);
        }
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
