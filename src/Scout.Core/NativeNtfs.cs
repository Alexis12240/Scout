using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Scout.Core;

public sealed record NtfsJournalState(ulong Id,long First,long Next,long Lowest);
public sealed record NtfsRecord(ulong File,ulong Parent,long Usn,uint Reason,FileAttributes Attributes,string Name);
public sealed record NtfsPage(ulong Next,IReadOnlyList<NtfsRecord> Records,bool End=false,bool Reconcile=false);

/// <summary>Read-only Rust NTFS transport. Never creates a journal or requests elevation.</summary>
public interface INtfsChangeSource : IDisposable
{
    string Key {get;}
    NtfsJournalState Query();
    NtfsPage Read(long start,ulong journal);
    string? Resolve(ulong id);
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
            SafeFileHandle opened;
            lock(authorizedGate)
            {
                if(authorized.TryGetValue(drive,out var cached))
                {
                    if(!DuplicateHandle(GetCurrentProcess(),cached,GetCurrentProcess(),out opened,0,false,2))
                    {authorized.Remove(drive);cached.Dispose();opened=CreateFileW(key.ToString().TrimEnd('\\'),0x80000000,7,IntPtr.Zero,3,0,IntPtr.Zero);}
                }
                else opened=CreateFileW(key.ToString().TrimEnd('\\'),0x80000000,7,IntPtr.Zero,3,0,IntPtr.Zero);
            }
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
    NtfsPage Page(bool enumerate,ulong start,ulong journal,long high)
    {
        var bytes=new byte[64*1024];uint count;
        uint error=enumerate?EnumNative(handle,start,high,bytes,(uint)bytes.Length,out count):ReadNative(handle,unchecked((long)start),journal,bytes,(uint)bytes.Length,out count);
        if(enumerate&&error==38)return new(start,[],true); // ERROR_HANDLE_EOF
        Check(error);
        if(count<8||count>bytes.Length)throw new InvalidDataException("Invalid NTFS page length.");
        return DecodePage(bytes.AsSpan(0,(int)count).ToArray());
    }
    // Public for reproducible ABI fixtures; the native decoder validates all offsets.
    public static NtfsPage DecodePage(byte[] bytes)
    {
        if(bytes.Length<8||bytes.Length>1024*1024)throw new InvalidDataException("Invalid NTFS page.");
        var records=new List<NtfsRecord>();var pin=GCHandle.Alloc(bytes,GCHandleType.Pinned);
        try
        {
            int offset=8;
            while(offset<bytes.Length)
            {
                Check(RecordNative(IntPtr.Add(pin.AddrOfPinnedObject(),offset),(uint)(bytes.Length-offset),out var value,48));
                var name=Encoding.Unicode.GetString(bytes,checked(offset+(int)value.NameOffset),checked((int)value.NameBytes));
                if(name==".."||name.IndexOfAny(['\0','\\','/'])>=0)throw new InvalidDataException("Invalid NTFS filename.");
                records.Add(new(value.File,value.Parent,value.Usn,value.Reason,(FileAttributes)value.Attributes,name));
                offset=checked(offset+(int)value.Length);
            }
        }
        finally{pin.Free();}
        return new(BinaryPrimitives.ReadUInt64LittleEndian(bytes),records);
    }
    public string? Resolve(ulong id)
    {
        var descriptor=new FileIdDescriptor{Size=24,Id=id};
        using var file=OpenFileById(handle,ref descriptor,0x80,7,IntPtr.Zero,0x02200000);
        if(file.IsInvalid)return null;
        var path=new StringBuilder(32768);uint length=GetFinalPathNameByHandleW(file,path,(uint)path.Capacity,0);
        if(length==0||length>=path.Capacity)return null;
        var resolved=path.ToString();return resolved.StartsWith("\\\\?\\",StringComparison.Ordinal)?resolved[4..]:null;
    }
    public static ulong? DirectoryId(string path)
    {
        using var file=CreateFileW(path,0x80,7,IntPtr.Zero,3,0x02200000,IntPtr.Zero);
        var identity=FileIdentity.Read(file);
        return identity is null?null:Convert.ToUInt64(identity.NativeId[..16],16);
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
    [DllImport("scout_identity.dll",EntryPoint="scout_ntfs_record",CallingConvention=CallingConvention.Cdecl)]static extern uint RecordNative(IntPtr bytes,uint count,out RecordData record,uint size);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern bool GetVolumeNameForVolumeMountPointW(string path,StringBuilder volume,int size);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern uint GetFinalPathNameByHandleW(SafeFileHandle file,StringBuilder path,uint size,uint flags);
    [DllImport("kernel32.dll",SetLastError=true)]static extern SafeFileHandle OpenFileById(SafeFileHandle volume,ref FileIdDescriptor descriptor,uint access,uint share,IntPtr security,uint flags);
    [DllImport("kernel32.dll",EntryPoint="DuplicateHandle",SetLastError=true)]static extern bool DuplicateRemote(IntPtr source,SafeFileHandle handle,IntPtr target,out IntPtr duplicate,uint access,bool inherit,uint options);
    [DllImport("kernel32.dll")]static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool DuplicateHandle(IntPtr source,SafeFileHandle handle,IntPtr target,out SafeFileHandle duplicate,uint access,bool inherit,uint options);
}
