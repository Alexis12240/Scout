using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scout.Core;

namespace Scout;

internal static class FileIcons
{
    static readonly AsyncIconCache<ImageSource> cache = new(512);
    static readonly SemaphoreSlim workers = new(4);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ShellInfo
    {
        public IntPtr Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string Type;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SHGetFileInfo(string path, uint attributes, out ShellInfo info, uint size, uint flags);

    [DllImport("shell32.dll", EntryPoint = "#727", PreserveSig = true)]
    static extern int SHGetImageList(int size, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IImageList images);

    [ComImport, Guid("46EB5926-582E-4017-9FDF-E8998DAA0950"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IImageList
    {
        [PreserveSig]
        int Add(IntPtr image, IntPtr mask, out int index);
        [PreserveSig]
        int ReplaceIcon(int index, IntPtr icon, out int result);
        [PreserveSig]
        int SetOverlayImage(int image, int overlay);
        [PreserveSig]
        int Replace(int index, IntPtr image, IntPtr mask);
        [PreserveSig]
        int AddMasked(IntPtr image, uint color, out int index);
        [PreserveSig]
        int Draw(IntPtr parameters);
        [PreserveSig]
        int Remove(int index);
        [PreserveSig]
        int GetIcon(int index, uint flags, out IntPtr icon);
    }

    internal static void Clear() => cache.Clear();

    static string Key(string path)
    {
        bool special = path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
            || Path.GetExtension(path).ToLowerInvariant() is ".lnk" or ".exe" or ".ico";
        return special ? path : Path.GetExtension(path);
    }

    internal static void Invalidate(string path) => cache.Invalidate(Key(path));

    internal static ImageSource? TryGetCached(string path) =>
        string.IsNullOrWhiteSpace(path) ? null : cache.TryGetCached(Key(path), out var cached) ? cached : null;

    internal static Task<ImageSource?> GetAsync(string path)
    {
        string key = Key(path);
        return cache.GetAsync(key, async () =>
        {
            await workers.WaitAsync().ConfigureAwait(false);
            try
            {
                return Read(path);
            }
            finally
            {
                workers.Release();
            }
        });
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern uint PrivateExtractIcons(string file, int index, int width, int height, IntPtr[] icons, uint[] ids, uint count, uint flags);

    internal static ImageSource? Custom(string path)
    {
        if (!TryGetExistingLocalFile(path, out string normalizedPath))
        {
            return null;
        }
        try
        {
            var decoder = BitmapDecoder.Create(new Uri(normalizedPath), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
            frame.Freeze();
            return frame;
        }
        catch
        {
            return null;
        }
    }

    static ImageSource? Read(string path)
    {
        IntPtr icon = IntPtr.Zero;
        IImageList? images = null;
        try
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }
            if (path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
            {
                return ShellIcon(path);
            }
            string extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension is ".lnk" or ".exe" or ".ico")
            {
                if (LauncherSelection.IsLocalPathBroken(path))
                {
                    return null;
                }
                var metadata = ShortcutMetadata.Read(path);
                if (TryExtractBitmap(metadata.Icon, metadata.Index, out var iconBitmap))
                {
                    return iconBitmap;
                }
                if (!string.Equals(metadata.Target, metadata.Icon, StringComparison.OrdinalIgnoreCase)
                    && TryExtractBitmap(metadata.Target, 0, out var targetBitmap))
                {
                    return targetBitmap;
                }
            }
            // Image list returns the base icon, without the .lnk shortcut badge.
            if (SHGetFileInfo(path, 0, out var info, (uint)Marshal.SizeOf<ShellInfo>(), 0x4000) == IntPtr.Zero)
            {
                return null;
            }
            var iid = typeof(IImageList).GUID;
            if (SHGetImageList(2, ref iid, out images) != 0 || images.GetIcon(info.Index, 1, out icon) != 0 || icon == IntPtr.Zero)
            {
                return null;
            }
            var bitmap = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (icon != IntPtr.Zero)
            {
                Native.DestroyIcon(icon);
            }
            if (images is not null)
            {
                Marshal.ReleaseComObject(images);
            }
        }
    }

    static bool TryExtractBitmap(string? sourcePath, int index, out ImageSource? bitmap)
    {
        bitmap = null;
        if (!TryGetExistingLocalFile(sourcePath, out string normalizedPath))
        {
            return false;
        }
        var handles = new IntPtr[1];
        var ids = new uint[1];
        PrivateExtractIcons(normalizedPath, index, 64, 64, handles, ids, 1, 0);
        IntPtr extracted = handles[0];
        if (extracted == IntPtr.Zero)
        {
            return false;
        }
        try
        {
            var direct = Imaging.CreateBitmapSourceFromHIcon(extracted, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            direct.Freeze();
            bitmap = direct;
            return true;
        }
        finally
        {
            Native.DestroyIcon(extracted);
        }
    }

    static bool TryGetExistingLocalFile(string? path, out string normalizedPath)
    {
        normalizedPath = "";
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }
        string? normalized = LauncherSelection.NormalizeExecutablePath(path);
        if (string.IsNullOrWhiteSpace(normalized) || normalized.StartsWith(@"\\", StringComparison.Ordinal) || !Path.IsPathFullyQualified(normalized))
        {
            return false;
        }
        if (!LauncherSelection.IsReadyFixedLocalDrive(normalized) || !File.Exists(normalized))
        {
            return false;
        }
        normalizedPath = normalized;
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct IconSize
    {
        public int Width;
        public int Height;
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(IconSize size, int flags, out IntPtr bitmap);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);

    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(IntPtr bitmap);

    static ImageSource? ShellIcon(string path)
    {
        IShellItemImageFactory? item = null;
        IntPtr bitmap = IntPtr.Zero;
        try
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out item) != 0 || item.GetImage(new IconSize { Width = 64, Height = 64 }, 4 | 0x100, out bitmap) != 0 || bitmap == IntPtr.Zero)
            {
                return null;
            }
            var image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        finally
        {
            if (bitmap != IntPtr.Zero)
            {
                DeleteObject(bitmap);
            }
            if (item is not null)
            {
                Marshal.ReleaseComObject(item);
            }
        }
    }
}
