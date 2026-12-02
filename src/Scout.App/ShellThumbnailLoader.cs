using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace Scout;

/// <summary>
/// Loads Windows Explorer visual thumbnails for Office files using
/// <c>IShellItemImageFactory</c> (<c>SIIGBF_BIGGERSIZEOK | SIIGBF_THUMBNAILONLY</c>),
/// returning a frozen <see cref="BitmapSource"/> with strict GDI <c>HBITMAP</c> cleanup.
/// </summary>
internal static class ShellThumbnailLoader
{
    internal const int DefaultThumbnailSize = 256;
    static readonly Guid IidShellItemImageFactory = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");

    internal static bool IsSupported(string? pathOrExtension) =>
        ShellPreviewHost.IsSupportedExtension(pathOrExtension);

    internal static Task<BitmapSource?> LoadAsync(
        string path,
        int pixelSize = DefaultThumbnailSize,
        CancellationToken token = default)
    {
        if (token.IsCancellationRequested)
            return Task.FromCanceled<BitmapSource?>(token);
        if (string.IsNullOrWhiteSpace(path)
            || !IsSupported(path)
            || !File.Exists(path))
        {
            return Task.FromResult<BitmapSource?>(null);
        }

        int boundedSize = Math.Clamp(pixelSize, 32, 512);
        var tcs = new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenRegistration cancelRegistration = default;
        if (token.CanBeCanceled)
        {
            cancelRegistration = token.Register(() => tcs.TrySetCanceled(token));
        }

        var worker = new Thread(() =>
        {
            try
            {
                if (token.IsCancellationRequested)
                {
                    tcs.TrySetCanceled(token);
                    return;
                }
                BitmapSource? bitmap = LoadOnStaThread(path, boundedSize, token);
                if (token.IsCancellationRequested)
                    tcs.TrySetCanceled(token);
                else
                    tcs.TrySetResult(bitmap);
            }
            catch (OperationCanceledException)
            {
                tcs.TrySetCanceled(token);
            }
            catch
            {
                tcs.TrySetResult(null);
            }
            finally
            {
                cancelRegistration.Dispose();
            }
        })
        {
            IsBackground = true,
            Name = "Scout.ShellThumbnail"
        };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();

        return tcs.Task;
    }

    internal static BitmapSource? LoadOnStaThread(string path, int boundedSize, CancellationToken token)
    {
        if (token.IsCancellationRequested) return null;

        IShellItemImageFactory? factory = null;
        IntPtr hBitmap = IntPtr.Zero;
        try
        {
            Guid iid = IidShellItemImageFactory;
            int hr = SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out factory);
            if (hr < 0 || factory is null || token.IsCancellationRequested)
                return null;

            hr = factory.GetImage(
                new SIZE { cx = boundedSize, cy = boundedSize },
                Siigbf.BiggerSizeOk | Siigbf.ThumbnailOnly,
                out hBitmap);
            if (hr < 0 || hBitmap == IntPtr.Zero || token.IsCancellationRequested)
                return null;

            BitmapSource source = Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap,
                IntPtr.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
        finally
        {
            if (hBitmap != IntPtr.Zero)
                DeleteObject(hBitmap);
            if (factory is not null && Marshal.IsComObject(factory))
            {
                try { Marshal.FinalReleaseComObject(factory); }
                catch { }
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SIZE
    {
        public int cx;
        public int cy;
    }

    [Flags]
    enum Siigbf : uint
    {
        ResizeToFit = 0x00,
        BiggerSizeOk = 0x01,
        MemoryOnly = 0x02,
        IconOnly = 0x04,
        ThumbnailOnly = 0x08,
        InCacheOnly = 0x10
    }

    [ComImport]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(SIZE size, Siigbf flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    static extern int SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
        IntPtr pbc,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? ppv);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool DeleteObject(IntPtr hObject);
}
