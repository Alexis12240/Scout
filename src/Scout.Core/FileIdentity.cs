using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Scout.Core;

// Metadata only: FILE_READ_ATTRIBUTES never opens the data stream or requests hydration.
internal sealed record FileIdentity(string Volume, string NativeId, long Created, long Stamp, long Bytes)
{
    public static FileIdentity? Read(string path)
    {
        if (!OperatingSystem.IsWindows()) return null;
        using var handle = CreateFileW(path, 0x80, 7, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
        return Read(handle);
    }
    public static FileIdentity? Read(SafeFileHandle handle)
    {
        if (!OperatingSystem.IsWindows() || handle.IsInvalid || handle.IsClosed) return null;
        if (FileIdentityBackend.TryRead(handle, out var native)) return native;
        return ReadManaged(handle);
    }
    internal static FileIdentity? ReadManaged(SafeFileHandle handle)
    {
        if (!OperatingSystem.IsWindows() || handle.IsInvalid || handle.IsClosed) return null;
        if (!GetFileInformationByHandleEx(handle, 18, out var identity, 24)
            || !GetFileInformationByHandle(handle, out var info)) return null;
        try { return new(identity.Volume.ToString("X16"), $"{identity.Low:X16}{identity.High:X16}",
            ((long)info.CreatedHigh << 32) | info.CreatedLow,
            DateTime.FromFileTimeUtc(((long)info.WriteHigh << 32) | info.WriteLow).Ticks,
            ((long)info.SizeHigh << 32) | info.SizeLow); }
        catch(ArgumentOutOfRangeException){return null;}
    }

    [StructLayout(LayoutKind.Sequential)] struct IdInfo { public ulong Volume, Low, High; }
    [StructLayout(LayoutKind.Sequential)] struct HandleInfo
    {
        public uint Attributes, CreatedLow, CreatedHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out IdInfo info, uint size);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle, out HandleInfo info);
}
