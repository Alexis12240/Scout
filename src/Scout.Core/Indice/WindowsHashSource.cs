using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
namespace Scout.Core;

internal sealed class WindowsHashSource:IDisposable
{
    internal FileStream Stream {get;}
    internal FileIdentity Identity {get;}
    WindowsHashSource(FileStream stream,FileIdentity identity){Stream=stream;Identity=identity;}
    internal static WindowsHashSource? Open(string path)
    {
        if(!OperatingSystem.IsWindows())return null;
        const uint forbidden=(uint)(FileAttributes.Offline|FileAttributes.ReparsePoint)|0x400000|0x40000;
        if(((uint)File.GetAttributes(path)&forbidden)!=0)return null;
        // Open the object itself, suppress remote-storage recall, and deny writes, never
        // deletes or moves: they change the revision, which is read again at the end. Check the opened handle too, closing the path/attribute race.
        var handle=CreateFileW(path,0x80000000,5,IntPtr.Zero,3,0x00200000|0x00100000|0x08000000,IntPtr.Zero);
        if(handle.IsInvalid){int error=Marshal.GetLastWin32Error();handle.Dispose();throw new IOException("No se pudo abrir la revisión para hashing.",new Win32Exception(error));}
        try
        {
            if(!GetTag(handle,9,out var tag,8)||((tag.Attributes&forbidden)!=0)){handle.Dispose();return null;}
            var identity=FileIdentity.Read(handle);if(identity is null){handle.Dispose();return null;}
            return new(new FileStream(handle,FileAccess.Read,64*1024,false),identity);
        }
        catch{handle.Dispose();throw;}
    }
    internal string? Revision()=>Revision(Stream.SafeFileHandle,Identity);
    /// <summary>The same revision token as <see cref="Revision()"/>, observed from an
    /// attributes-only handle. Identity, change time and USN need no data access; a data
    /// open is what antivirus scans on every cold file and what an exclusive lock blocks,
    /// which made checking a library after a suspend take minutes. Hashing still uses
    /// <see cref="Open"/>, whose read handle also denies writers while bytes are read.</summary>
    internal static string? ObserveRevision(string path)
    {
        if(!OperatingSystem.IsWindows())return null;
        const uint forbidden=(uint)(FileAttributes.Offline|FileAttributes.ReparsePoint)|0x400000|0x40000;
        if(((uint)File.GetAttributes(path)&forbidden)!=0)return null;
        // FILE_READ_ATTRIBUTES only; open the object itself and never recall remote storage.
        using var handle=CreateFileW(path,0x80,7,IntPtr.Zero,3,0x00200000|0x00100000,IntPtr.Zero);
        if(handle.IsInvalid)return null;
        if(!GetTag(handle,9,out var tag,8)||(tag.Attributes&forbidden)!=0)return null;
        var identity=FileIdentity.Read(handle);
        return identity is null?null:Revision(handle,identity);
    }
    internal static string? Revision(SafeFileHandle handle,FileIdentity identity)
    {
        if(FileIdentity.Read(handle)!=identity||!GetBasic(handle,0,out var info,40)||info.ChangeTime<=0)return null;
        var input=new byte[]{2,0,3,0};var output=new byte[4096];
        if(!DeviceIoControl(handle,0x000900eb,input,4,output,(uint)output.Length,out uint returned,IntPtr.Zero)||returned<32||returned>output.Length)return null;
        uint length=BinaryPrimitives.ReadUInt32LittleEndian(output);ushort major=BinaryPrimitives.ReadUInt16LittleEndian(output.AsSpan(4));
        int position=major==2?24:major==3?40:-1;
        if(position<0||length>returned||length<position+8)return null;
        long usn=BinaryPrimitives.ReadInt64LittleEndian(output.AsSpan(position));if(usn<=0)return null;
        string contract=JsonSerializer.Serialize(new object[]{identity.Volume,identity.NativeId,identity.Created,identity.Stamp,identity.Bytes,info.ChangeTime,usn});
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(contract)));
    }
    public void Dispose()=>Stream.Dispose();
    [StructLayout(LayoutKind.Sequential)]struct TagInfo{public uint Attributes,Tag;}
    [StructLayout(LayoutKind.Sequential)]struct BasicInfo{public long Created,Accessed,Written,ChangeTime;public uint Attributes;}
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("kernel32.dll",EntryPoint="GetFileInformationByHandleEx",SetLastError=true)]static extern bool GetTag(SafeFileHandle handle,int kind,out TagInfo info,uint size);
    [DllImport("kernel32.dll",EntryPoint="GetFileInformationByHandleEx",SetLastError=true)]static extern bool GetBasic(SafeFileHandle handle,int kind,out BasicInfo info,uint size);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool DeviceIoControl(SafeFileHandle handle,uint code,byte[] input,uint inputSize,[Out]byte[] output,uint outputSize,out uint returned,IntPtr overlapped);
}
