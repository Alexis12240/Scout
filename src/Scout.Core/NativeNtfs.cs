using System.Buffers;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Scout.Core;

public sealed record NtfsJournalState(ulong Id,long First,long Next,long Lowest);
public sealed record NtfsRecord(ulong File,ulong Parent,long Usn,uint Reason,FileAttributes Attributes,string Name);
/// <summary>A page of journal records. <paramref name="Held"/> (protocol 2) is the USN of the
/// earliest out-of-scope deletion or rename the broker could not place yet, carried from
/// this or an earlier page of the same session; <paramref name="HeldCount"/> counts them.
/// No name or file ID of such a record leaves the broker.</summary>
public sealed record NtfsPage(ulong Next,IReadOnlyList<NtfsRecord> Records,bool End=false,bool Reconcile=false,long? Held=null,int HeldCount=0);

/// <summary>Read-only Rust NTFS transport. Never creates a journal or requests elevation.</summary>
public interface INtfsChangeSource : IDisposable
{
    string Key {get;}
    NtfsJournalState Query();
    NtfsPage Read(long start,ulong journal);
    string? Resolve(ulong id);
    /// <summary>Every hard-link name of a file when it has more than one; empty for a
    /// single-name file. Resolve returns only one name, which may lie outside the roots
    /// while another link of the same file lies inside.</summary>
    IReadOnlyList<string> Links(ulong id)=>[];
    /// <summary>True when the file exists but the current identity cannot open it (access
    /// denied), as opposed to a file that no longer exists. Used impersonating the caller.</summary>
    bool Inaccessible(ulong id)=>false;
    NtfsPage Enumerate(ulong start,long high)=>throw new NotSupportedException();
}
public sealed class NtfsVolume : INtfsChangeSource
{
    static readonly object authorizedGate=new();
    static readonly Dictionary<string,SafeFileHandle> authorized=new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Session-only read handle received from the authorized broker. No credentials persist.</summary>
    public static void Authorize(string root,SafeFileHandle volume)
    {
        string drive=Path.GetPathRoot(Path.GetFullPath(root))!;
        lock(authorizedGate){if(authorized.Remove(drive,out var old))old.Dispose();authorized[drive]=volume;}
    }
    public IntPtr DuplicateTo(IntPtr process)
    {
        if(!DuplicateRemote(GetCurrentProcess(),handle,process,out var duplicate,0,false,2))throw new Win32Exception(Marshal.GetLastWin32Error());
        return duplicate;
    }
    readonly SafeFileHandle handle;
    public string Key {get;}
    NtfsVolume(SafeFileHandle handle,string key){this.handle=handle;Key=key;}
    public static NtfsVolume? TryOpen(string root,out string reason)
    {
        reason="Win32 fallback";
        if(!OperatingSystem.IsWindows())return null;
        try
        {
            var drive=Path.GetPathRoot(Path.GetFullPath(root))!;
            if(drive.Length!=3||drive[1]!=':'||!new DriveInfo(drive).DriveFormat.Equals("NTFS",StringComparison.OrdinalIgnoreCase)){reason="non-NTFS/remote";return null;}
            var key=new StringBuilder(128);
            if(!GetVolumeNameForVolumeMountPointW(drive,key,key.Capacity)){reason="volume-unavailable";return null;}
            SafeFileHandle? opened = null;
            lock (authorizedGate)
            {
                if (authorized.TryGetValue(drive, out var cached))
                {
                    if (!DuplicateHandle(GetCurrentProcess(), cached, GetCurrentProcess(), out opened, 0, false, 2))
                    {
                        opened.Dispose();
                        opened = null;
                        authorized.Remove(drive);
                        cached.Dispose();
                    }
                }
            }
            opened ??= CreateFileW(key.ToString().TrimEnd('\\'), 0x80000000, 7, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if(opened.IsInvalid){reason="volume-access-"+Marshal.GetLastWin32Error();opened.Dispose();return null;}
            var volume=new NtfsVolume(opened,key.ToString());
            try{volume.Query();reason="Rust NTFS";return volume;}catch{volume.Dispose();throw;}
        }
        catch(Exception error) when(error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or IOException or UnauthorizedAccessException or Win32Exception)
        {reason=error is Win32Exception win?"ntfs-error-"+win.NativeErrorCode:"native-unavailable";return null;}
    }
    public NtfsJournalState Query()
    {
        Check(QueryNative(handle,out var value,56));
        if(value.First<0||value.Next<value.First||value.Lowest<0)throw new InvalidDataException("Invalid NTFS journal boundaries.");
        return new(value.Id,value.First,value.Next,value.Lowest);
    }
    public NtfsPage Read(long start,ulong journal)=>Page(false,unchecked((ulong)start),journal,0);
    public NtfsPage Enumerate(ulong start,long high)=>Page(true,start,0,high);
    NtfsPage Page(bool enumerate, ulong start, ulong journal, long high)
    {
        const int PageBufferSize = 64 * 1024;
        byte[] bytes = ArrayPool<byte>.Shared.Rent(PageBufferSize);
        try
        {
            uint error = enumerate
                ? EnumNative(handle, start, high, bytes, PageBufferSize, out uint count)
                : ReadNative(handle, unchecked((long)start), journal, bytes, PageBufferSize, out count);
            if (enumerate && error == 38)
            {
                return new(start, [], true); // ERROR_HANDLE_EOF
            }
            Check(error);
            if (count < 8 || count > PageBufferSize)
            {
                throw new InvalidDataException("Invalid NTFS page length.");
            }
            return DecodePage(bytes.AsSpan(0, (int)count));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes);
        }
    }

    // Public for reproducible ABI fixtures; the native decoder validates all offsets.
    public static NtfsPage DecodePage(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return DecodePage(bytes.AsSpan());
    }

    internal static NtfsPage DecodePage(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 8 || bytes.Length > 1024 * 1024)
        {
            throw new InvalidDataException("Invalid NTFS page.");
        }
        var records = new List<NtfsRecord>();
        int offset = 8;
        while (offset < bytes.Length)
        {
            Check(RecordNative(in MemoryMarshal.GetReference(bytes[offset..]), (uint)(bytes.Length - offset), out var value, 48));
            var name = Encoding.Unicode.GetString(bytes.Slice(checked(offset + (int)value.NameOffset), checked((int)value.NameBytes)));
            if (name == ".." || name.IndexOfAny(['\0', '\\', '/']) >= 0)
            {
                throw new InvalidDataException("Invalid NTFS filename.");
            }
            records.Add(new(value.File, value.Parent, value.Usn, value.Reason, (FileAttributes)value.Attributes, name));
            offset = checked(offset + (int)value.Length);
        }
        return new(BinaryPrimitives.ReadUInt64LittleEndian(bytes), records);
    }

    public string? Resolve(ulong id)
    {
        var descriptor = new FileIdDescriptor { Size = 24, Id = id };
        using var file = OpenFileById(handle, ref descriptor, 0x80, 7, IntPtr.Zero, 0x02200000);
        if (file.IsInvalid)
        {
            return null;
        }
        string? resolved = FinalPath(file);
        return resolved is not null && resolved.StartsWith("\\\\?\\", StringComparison.Ordinal) ? resolved[4..] : null;
    }

    public bool Inaccessible(ulong id)
    {
        var descriptor = new FileIdDescriptor { Size = 24, Id = id };
        using var file = OpenFileById(handle, ref descriptor, 0x80, 7, IntPtr.Zero, 0x02200000);
        return file.IsInvalid && Marshal.GetLastWin32Error() == 5;
    }

    public IReadOnlyList<string> Links(ulong id)
    {
        var descriptor = new FileIdDescriptor { Size = 24, Id = id };
        using var file = OpenFileById(handle, ref descriptor, 0x80, 7, IntPtr.Zero, 0x02200000);
        if (file.IsInvalid || !GetFileInformationByHandle(file, out var info) || info.NumberOfLinks <= 1)
        {
            return [];
        }
        string? final = FinalPath(file);
        if (final is null || !final.StartsWith("\\\\?\\", StringComparison.Ordinal))
        {
            return [];
        }
        // FindFirstFileNameW returns names relative to the volume root ("\dir\name").
        string volumeRoot = Path.GetPathRoot(final[4..])?.TrimEnd('\\') ?? "";
        if (volumeRoot.Length == 0)
        {
            return [];
        }
        var links = new List<string>();
        var buffer = new char[1024];
        uint length = (uint)buffer.Length;
        IntPtr find = FindFirstFileNameW(final, 0, ref length, buffer);
        if (find == new IntPtr(-1) && Marshal.GetLastWin32Error() == 234)
        {
            buffer = new char[Math.Min(length, FinalPathLimit)];
            length = (uint)buffer.Length;
            find = FindFirstFileNameW(final, 0, ref length, buffer);
        }
        if (find == new IntPtr(-1))
        {
            return [];
        }
        try
        {
            while (true)
            {
                int end = Array.IndexOf(buffer, '\0');
                links.Add(volumeRoot + new string(buffer, 0, end >= 0 ? end : (int)Math.Min(length, (uint)buffer.Length)));
                if (links.Count >= 1024)
                {
                    break;
                }
                length = (uint)buffer.Length;
                if (FindNextFileNameW(find, ref length, buffer))
                {
                    continue;
                }
                if (Marshal.GetLastWin32Error() != 234 || length > FinalPathLimit)
                {
                    break;
                }
                buffer = new char[length];
                if (!FindNextFileNameW(find, ref length, buffer))
                {
                    break;
                }
            }
        }
        finally
        {
            FindClose(find);
        }
        return links;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ByHandleFileInformation
    {
        public uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh,
            VolumeSerial, SizeHigh, SizeLow, NumberOfLinks, IndexHigh, IndexLow;
    }
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation info);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr FindFirstFileNameW(string path, uint flags, ref uint length, [Out] char[] name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool FindNextFileNameW(IntPtr find, ref uint length, [Out] char[] name);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool FindClose(IntPtr find);

    const int FinalPathLimit = 32768;

    static string? FinalPath(SafeFileHandle file)
    {
        Span<char> small = stackalloc char[512];
        uint length = GetFinalPathNameByHandleW(file, ref MemoryMarshal.GetReference(small), (uint)small.Length, 0);
        if (length == 0)
        {
            return null;
        }
        if (length < small.Length)
        {
            return new string(small[..(int)length]);
        }
        while (true)
        {
            if (length > FinalPathLimit)
            {
                return null;
            }
            char[] rented = ArrayPool<char>.Shared.Rent((int)length);
            try
            {
                uint capacity = (uint)Math.Min(rented.Length, FinalPathLimit);
                uint written = GetFinalPathNameByHandleW(file, ref rented[0], capacity, 0);
                if (written == 0)
                {
                    return null;
                }
                if (written < capacity)
                {
                    return new string(rented, 0, (int)written);
                }
                if (capacity >= FinalPathLimit)
                {
                    return null;
                }
                length = written;
            }
            finally
            {
                ArrayPool<char>.Shared.Return(rented);
            }
        }
    }

    public static ulong? DirectoryId(string path)
    {
        using var file = CreateFileW(path, 0x80, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        var identity = FileIdentity.Read(file);
        return TryParseDirectoryId(identity?.NativeId);
    }

    internal static ulong? TryParseDirectoryId(string? nativeId)
    {
        if (nativeId is null || nativeId.Length != 32 || !nativeId.AsSpan(16).SequenceEqual("0000000000000000"))
        {
            return null;
        }
        return ulong.TryParse(nativeId.AsSpan(0, 16), System.Globalization.NumberStyles.HexNumber, null, out ulong value) ? value : null;
    }
    static void Check(uint error){if(error!=0)throw new Win32Exception(unchecked((int)error));}
    public void Dispose()=>handle.Dispose();
    [StructLayout(LayoutKind.Sequential)]struct JournalData{public ulong Id;public long First,Next,Lowest,Maximum;public ulong Size,Delta;}
    [StructLayout(LayoutKind.Sequential)]struct RecordData{public ulong File,Parent;public long Usn;public uint Reason,Attributes,Length,NameOffset,NameBytes,Reserved;}
    [StructLayout(LayoutKind.Sequential)]struct FileIdDescriptor{public uint Size,Type;public ulong Id,High;}
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory|DllImportSearchPath.System32)]
    [DllImport("scout_identity.dll",EntryPoint="scout_ntfs_query",CallingConvention=CallingConvention.Cdecl)]static extern uint QueryNative(SafeFileHandle handle,out JournalData output,uint size);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory|DllImportSearchPath.System32)]
    [DllImport("scout_identity.dll",EntryPoint="scout_ntfs_enum",CallingConvention=CallingConvention.Cdecl)]static extern uint EnumNative(SafeFileHandle handle,ulong start,long high,[Out]byte[] output,uint size,out uint returned);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory|DllImportSearchPath.System32)]
    [DllImport("scout_identity.dll",EntryPoint="scout_ntfs_read",CallingConvention=CallingConvention.Cdecl)]static extern uint ReadNative(SafeFileHandle handle,long start,ulong journal,[Out]byte[] output,uint size,out uint returned);
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory|DllImportSearchPath.System32)]
    [DllImport("scout_identity.dll",EntryPoint="scout_ntfs_record",CallingConvention=CallingConvention.Cdecl)]static extern uint RecordNative(in byte bytes,uint count,out RecordData record,uint size);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern bool GetVolumeNameForVolumeMountPointW(string path,StringBuilder volume,int size);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern uint GetFinalPathNameByHandleW(SafeFileHandle file,ref char path,uint size,uint flags);
    [DllImport("kernel32.dll",SetLastError=true)]static extern SafeFileHandle OpenFileById(SafeFileHandle volume,ref FileIdDescriptor descriptor,uint access,uint share,IntPtr security,uint flags);
    [DllImport("kernel32.dll",EntryPoint="DuplicateHandle",SetLastError=true)]static extern bool DuplicateRemote(IntPtr source,SafeFileHandle handle,IntPtr target,out IntPtr duplicate,uint access,bool inherit,uint options);
    [DllImport("kernel32.dll")]static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool DuplicateHandle(IntPtr source,SafeFileHandle handle,IntPtr target,out SafeFileHandle duplicate,uint access,bool inherit,uint options);
}
