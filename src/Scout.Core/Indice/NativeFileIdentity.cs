using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Scout.Core;

// Public diagnostics expose actual dispatch, without paths or document contents.
public static class FileIdentityBackend
{
    static readonly Lazy<bool> available = new(Detect);
    static long reads;
    public static string Name => available.Value ? "Rust Win32 identity ABI 1" : "Managed Win32 fallback";
    public static long RustReads => Interlocked.Read(ref reads);
    static bool Detect()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try { return AbiVersion() == 1; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { return false; }
    }
    internal static bool TryRead(SafeFileHandle handle, out FileIdentity? value)
    {
        value = null;
        if (!available.Value) return false;
        if (Read(handle, out var info, 48) != 0) return false;
        try
        {
            value = new(info.Volume.ToString("X16"), $"{info.Low:X16}{info.High:X16}", checked((long)info.Created),
                DateTime.FromFileTimeUtc(checked((long)info.Written)).Ticks, checked((long)info.Bytes));
        }
        catch(Exception error) when(error is OverflowException or ArgumentOutOfRangeException){return false;}
        Interlocked.Increment(ref reads);
        // Fallback reuses this same authorized handle; it never reopens a path.
        return true;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Identity { public ulong Volume, Low, High, Created, Written, Bytes; }
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    [DllImport("scout_identity.dll", EntryPoint = "scout_identity_abi_version", CallingConvention = CallingConvention.Cdecl)]
    static extern uint AbiVersion();
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    [DllImport("scout_identity.dll", EntryPoint = "scout_identity_read", CallingConvention = CallingConvention.Cdecl)]
    static extern int Read(SafeFileHandle handle, out Identity info, uint size);
}
