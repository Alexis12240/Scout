using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Scout.Core;

/// <summary>
/// Whether the caller may read a file's data (or list a directory), decided by Windows'
/// own AccessCheck on the object's security descriptor, the same evaluation CreateFile
/// performs, without opening the data stream. The decision covers owner, group, DACL and
/// the mandatory integrity label. Any failure is a denial: a descriptor that cannot be
/// read must never be evaluated as an empty one, which Windows treats as allow-all.
/// The token is the calling thread's impersonation token when there is one, else the
/// process's. It does not see share-mode locks or EFS keys; those still fail at the read.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal static class ReadPermission
{
    const uint OwnerGroupDaclLabel = 0x1 | 0x2 | 0x4 | 0x10;
    const uint ReadData = 0x0001; // FILE_READ_DATA, which is FILE_LIST_DIRECTORY on a directory
    const uint TokenQuery = 0x0008, TokenDuplicate = 0x0002;
    const int SecurityIdentification = 1, ErrorNoToken = 1008, ErrorInsufficientBuffer = 122;

    static readonly Lazy<SafeAccessTokenHandle?> processToken = new(OpenProcessIdentification);

    internal static bool Granted(SafeFileHandle handle)
    {
        if (!OperatingSystem.IsWindows() || handle.IsInvalid || handle.IsClosed)
            return false;
        byte[]? descriptor = Descriptor(handle);
        if (descriptor is null)
            return false;
        SafeAccessTokenHandle? threadToken = OpenThreadIdentification(out bool impersonating);
        try
        {
            if (impersonating && threadToken is null)
                return false;
            var token = impersonating ? threadToken! : processToken.Value;
            if (token is null || token.IsInvalid)
                return false;
            var mapping = new GenericMapping { Read = 0x00120089, Write = 0x00120116, Execute = 0x001200A0, All = 0x001F01FF };
            uint desired = ReadData;
            MapGenericMask(ref desired, ref mapping);
            var privileges = new byte[256];
            uint privilegesLength = (uint)privileges.Length;
            return AccessCheck(descriptor, token, desired, ref mapping, privileges, ref privilegesLength, out _, out bool allowed) && allowed;
        }
        finally
        {
            threadToken?.Dispose();
        }
    }

    static byte[]? Descriptor(SafeFileHandle handle)
    {
        var buffer = new byte[1024];
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (GetKernelObjectSecurity(handle, OwnerGroupDaclLabel, buffer, (uint)buffer.Length, out uint needed))
                return IsValidSecurityDescriptor(buffer) ? buffer : null;
            if (Marshal.GetLastWin32Error() != ErrorInsufficientBuffer || needed <= buffer.Length || needed > 1024 * 1024)
                return null;
            buffer = new byte[needed];
        }
        return null;
    }

    static SafeAccessTokenHandle? OpenThreadIdentification(out bool impersonating)
    {
        impersonating = false;
        if (OpenThreadToken(GetCurrentThread(), TokenQuery, true, out var token))
        {
            impersonating = true;
            return token;
        }
        int error = Marshal.GetLastWin32Error();
        token.Dispose();
        // Any failure other than "no impersonation" while impersonating is a denial.
        impersonating = error != ErrorNoToken;
        return null;
    }

    static SafeAccessTokenHandle? OpenProcessIdentification()
    {
        if (!OpenProcessToken(GetCurrentProcess(), TokenQuery | TokenDuplicate, out var primary))
            return null;
        using (primary)
        {
            return DuplicateToken(primary, SecurityIdentification, out var identification) ? identification : null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct GenericMapping { public uint Read, Write, Execute, All; }

    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
    [DllImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool OpenProcessToken(IntPtr process, uint access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool OpenThreadToken(IntPtr thread, uint access, [MarshalAs(UnmanagedType.Bool)] bool openAsSelf, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool DuplicateToken(SafeAccessTokenHandle existing, int level, out SafeAccessTokenHandle duplicate);
    [DllImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetKernelObjectSecurity(SafeFileHandle handle, uint information, byte[] descriptor, uint length, out uint needed);
    [DllImport("advapi32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool IsValidSecurityDescriptor(byte[] descriptor);
    [DllImport("advapi32.dll")] static extern void MapGenericMask(ref uint mask, ref GenericMapping mapping);
    [DllImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool AccessCheck(byte[] descriptor, SafeAccessTokenHandle token, uint desired, ref GenericMapping mapping,
        byte[] privileges, ref uint privilegesLength, out uint granted, [MarshalAs(UnmanagedType.Bool)] out bool status);
}
