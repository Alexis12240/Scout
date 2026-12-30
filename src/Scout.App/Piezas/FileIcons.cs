using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32.SafeHandles;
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

    /// <summary>Files of one type share their icon. A folder has its own: Downloads does not look like the rest, and a folder is
    /// not a file without extension.</summary>
    static string Key(string path, bool folder = false)
    {
        if (folder) return "folder:" + path;
        bool special = path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
            || Path.GetExtension(path).ToLowerInvariant() is ".lnk" or ".exe" or ".ico";
        return special ? path : Path.GetExtension(path);
    }

    internal static void Invalidate(string path) => cache.Invalidate(Key(path));

    internal static ImageSource? TryGetCached(string path, bool folder = false) =>
        string.IsNullOrWhiteSpace(path) ? null : cache.TryGetCached(Key(path, folder), out var cached) ? cached : null;

    internal static Task<ImageSource?> GetAsync(string path, bool folder = false)
    {
        string key = Key(path, folder);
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
                if ((!string.Equals(metadata.Target, metadata.Icon, StringComparison.OrdinalIgnoreCase) || metadata.Index != 0)
                    && TryExtractBitmap(metadata.Target, 0, out var targetBitmap))
                {
                    return targetBitmap;
                }
            }
            // Image list returns the base icon, without the .lnk shortcut badge.
            if (SHGetFileInfo(path, 0, out var info, (uint)Marshal.SizeOf<ShellInfo>(), 0x4000) == IntPtr.Zero)
            {
                return ShellIcon(path);
            }
            var iid = typeof(IImageList).GUID;
            if (SHGetImageList(2, ref iid, out images) != 0 || images.GetIcon(info.Index, 1, out icon) != 0 || icon == IntPtr.Zero)
            {
                return ShellIcon(path);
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
        if (TryExtractBitmapDirect(normalizedPath, index, out bitmap))
        {
            return true;
        }
        return TryExtractAppExecutionAliasBitmap(normalizedPath, index, out bitmap);
    }

    static bool TryExtractBitmapDirect(string normalizedPath, int index, out ImageSource? bitmap)
    {
        bitmap = null;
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

    const uint FileShareAll = 0x00000001 | 0x00000002 | 0x00000004;
    const uint OpenExisting = 3;
    const uint FileFlagOpenReparsePoint = 0x00200000;
    const uint FileFlagBackupSemantics = 0x02000000;
    const uint FsctlGetReparsePoint = 0x000900A8;
    const uint IoReparseTagAppExecLink = 0x8000001B;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        IntPtr lpInBuffer,
        uint nInBufferSize,
        byte[] lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    /// <summary>
    /// Resolves MSIX App Execution Alias reparse points (such as %LOCALAPPDATA%\Microsoft\WindowsApps\pwsh.exe)
    /// to their real package executable or AppsFolder AUMID so they do not fall back to the generic .exe icon.
    /// </summary>
    static bool TryExtractAppExecutionAliasBitmap(string normalizedPath, int index, out ImageSource? bitmap)
    {
        bitmap = null;
        if (!TryResolveAppExecutionAlias(normalizedPath, out string targetPath, out string appUserModelId))
        {
            return false;
        }
        if (TryGetExistingLocalFile(targetPath, out string resolvedTarget))
        {
            if (TryExtractBitmapDirect(resolvedTarget, index, out bitmap))
            {
                return true;
            }
            if (index != 0 && TryExtractBitmapDirect(resolvedTarget, 0, out bitmap))
            {
                return true;
            }
        }
        if (!string.IsNullOrWhiteSpace(appUserModelId)
            && ShellIcon("shell:AppsFolder\\" + appUserModelId) is { } shellBitmap)
        {
            bitmap = shellBitmap;
            return true;
        }
        return false;
    }

    static bool TryResolveAppExecutionAlias(string normalizedPath, out string targetPath, out string appUserModelId)
    {
        targetPath = "";
        appUserModelId = "";
        try
        {
            if ((File.GetAttributes(normalizedPath) & FileAttributes.ReparsePoint) == 0)
            {
                return false;
            }
            using SafeFileHandle handle = CreateFile(
                normalizedPath,
                0,
                FileShareAll,
                IntPtr.Zero,
                OpenExisting,
                FileFlagOpenReparsePoint | FileFlagBackupSemantics,
                IntPtr.Zero);
            if (handle.IsInvalid)
            {
                return false;
            }
            var buffer = new byte[16384];
            if (!DeviceIoControl(handle, FsctlGetReparsePoint, IntPtr.Zero, 0, buffer, (uint)buffer.Length, out uint bytesReturned, IntPtr.Zero)
                || bytesReturned < 12)
            {
                return false;
            }
            return TryParseAppExecLinkReparseData(buffer.AsSpan(0, (int)bytesReturned), out targetPath, out appUserModelId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    internal static bool TryParseAppExecLinkReparseData(ReadOnlySpan<byte> buffer, out string targetPath, out string appUserModelId)
    {
        targetPath = "";
        appUserModelId = "";
        if (buffer.Length < 12 || BinaryPrimitives.ReadUInt32LittleEndian(buffer) != IoReparseTagAppExecLink)
        {
            return false;
        }
        ushort dataLength = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(4, 2));
        int end = Math.Min(buffer.Length, 8 + dataLength);
        int pos = 12; // 4-byte tag + 2-byte length + 2-byte reserved + 4-byte version
        string? packageId = ReadNullTerminatedUtf16(buffer, ref pos, end);
        string? aumid = ReadNullTerminatedUtf16(buffer, ref pos, end);
        string? target = ReadNullTerminatedUtf16(buffer, ref pos, end);
        _ = packageId;
        appUserModelId = aumid ?? "";
        targetPath = target ?? "";
        return !string.IsNullOrWhiteSpace(targetPath) || !string.IsNullOrWhiteSpace(appUserModelId);
    }

    static string? ReadNullTerminatedUtf16(ReadOnlySpan<byte> buffer, ref int pos, int end)
    {
        if (pos + 2 > end)
        {
            return null;
        }
        int start = pos;
        while (pos + 2 <= end && (buffer[pos] != 0 || buffer[pos + 1] != 0))
        {
            pos += 2;
        }
        string value = Encoding.Unicode.GetString(buffer.Slice(start, pos - start));
        if (pos + 2 <= end)
        {
            pos += 2;
        }
        return value;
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
