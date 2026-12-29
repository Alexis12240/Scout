using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace Scout.Core;

public sealed record LocalStorageSize(long LogicalBytes,long AllocatedBytes,bool OnlineOnly)
{public string? Identity {get;init;}}
/// <summary>Reads attributes and allocation metadata, never a file data stream.
/// Cloud placeholders are not hydrated to measure them.</summary>
public static class LocalStorageFootprint
{
    const uint Offline=0x1000,RecallOpen=0x40000,RecallData=0x400000;
    public static bool IsCloudTag(uint tag)=>(tag&0xFFFF0FFF)==0x9000001A;
    public static bool RecallRequired(FileAttributes attributes)=>((uint)attributes&(Offline|RecallOpen|RecallData))!=0;
    public static bool CanEnumerateDirectory(string path)
    {
        var attributes=File.GetAttributes(path);if(RecallRequired(attributes))return false;
        if((attributes&FileAttributes.ReparsePoint)==0)return true;
        if(!OperatingSystem.IsWindows())return false;
        using var handle=CreateFileW(path,0x80,7,IntPtr.Zero,3,0x02300000,IntPtr.Zero);
        return !handle.IsInvalid&&GetTag(handle,9,out var tag,8)&&IsCloudTag(tag.Tag);
    }
    public static LocalStorageSize? Read(string path)
    {
        if(!OperatingSystem.IsWindows()){long size=new FileInfo(path).Length;return new(size,size,false);}
        using var handle=CreateFileW(path,0x80,7,IntPtr.Zero,3,0x00300000,IntPtr.Zero);
        if(handle.IsInvalid||!GetTag(handle,9,out var attributes,8))return null;
        if((attributes.Attributes&(uint)FileAttributes.Directory)!=0)return null;
        if((attributes.Attributes&(uint)FileAttributes.ReparsePoint)!=0&&!IsCloudTag(attributes.Tag))return null;
        if(!GetStandard(handle,1,out var info,24)||info.Allocation<0||info.EndOfFile<0)return null;
        bool online=info.Allocation==0&&(RecallRequired((FileAttributes)attributes.Attributes)||IsCloudTag(attributes.Tag)&&info.EndOfFile>0);
        // Only hard-linked files (Links > 1) can be double-counted across paths; skip FileIdentity.Read for 99.9% of single-link files.
        var identity=info.Links>1?FileIdentity.Read(handle):null;
        return new(info.EndOfFile,info.Allocation,online){Identity=identity is null?null:identity.Volume+":"+identity.NativeId};
    }
    [StructLayout(LayoutKind.Sequential)]struct AttributeTag{public uint Attributes,Tag;}
    [StructLayout(LayoutKind.Sequential)]struct Standard{public long Allocation,EndOfFile;public uint Links;[MarshalAs(UnmanagedType.U1)]public bool DeletePending;[MarshalAs(UnmanagedType.U1)]public bool Directory;}
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern SafeFileHandle CreateFileW(string name,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll",EntryPoint="GetFileInformationByHandleEx",SetLastError=true)][return:MarshalAs(UnmanagedType.Bool)]static extern bool GetTag(SafeFileHandle handle,int kind,out AttributeTag info,uint size);
    [DllImport("kernel32.dll",EntryPoint="GetFileInformationByHandleEx",SetLastError=true)][return:MarshalAs(UnmanagedType.Bool)]static extern bool GetStandard(SafeFileHandle handle,int kind,out Standard info,uint size);
}
