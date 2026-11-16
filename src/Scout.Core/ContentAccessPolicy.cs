using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Scout.Core;

public sealed record ContentAccessDecision(bool Allowed,string Reason);

// Single-user local policy. A cache scope or hash never grants access to a path.
public sealed class ContentAccessPolicy
{
    readonly string[] roots, exclusions;
    public ContentAccessPolicy(IEnumerable<string> roots,IEnumerable<string>? exclusions=null)
    {
        this.roots=roots.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        this.exclusions=(exclusions??[]).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
    public static bool IsWithin(string path,string root)
        =>path.Equals(root,StringComparison.OrdinalIgnoreCase)||path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    public bool IsAllowed(string path)=>Check(path).Allowed;
    public ContentAccessDecision Check(string path)=>Check(path,out _);
    public ContentAccessDecision CheckDirectory(string path)=>CheckEntry(path,true,out _);
    // Query eligibility can compare identity on the same authorized handle.
    internal ContentAccessDecision Check(string path,out FileIdentity? observed)
        =>CheckEntry(path,false,out observed);
    ContentAccessDecision CheckEntry(string path,bool directory,out FileIdentity? observed)
    {
        observed=null;
        try
        {
            path=Path.GetFullPath(path);
            if(!roots.Any(r=>IsWithin(path,r)))return new(false,"outside_roots");
            if(exclusions.Any(r=>IsWithin(path,r)))return new(false,"excluded");
            // Check every ancestor, including a selected root that itself is a link.
            var cursor=Path.GetPathRoot(path)!;
            foreach(var segment in path[cursor.Length..].Split(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar))
            {
                if(segment.Length==0)continue;cursor=Path.Combine(cursor,segment);
                var attributes=File.GetAttributes(cursor);
                if((attributes&FileAttributes.ReparsePoint)!=0)return new(false,"reparse_point");
                if((attributes&(FileAttributes.Offline|(FileAttributes)0x400000|(FileAttributes)0x40000))!=0)return new(false,"not_hydrated");
            }
            if(Directory.Exists(path)!=directory)return new(false,directory?"not_directory":"not_file");
            if(OperatingSystem.IsWindows())
            {
                // Request ordinary read permission without reading any file bytes.
                using var handle=CreateFileW(path,1,7,IntPtr.Zero,3,directory?0x02300000u:0x00300000u,IntPtr.Zero);
                if(handle.IsInvalid)return new(false,"denied_or_unavailable");
                var resolved=FinalPath(handle);
                if(resolved is null)return new(false,"unresolved_handle");
                if(resolved.StartsWith("\\\\?\\UNC\\",StringComparison.OrdinalIgnoreCase))resolved="\\\\"+resolved[8..];
                else if(resolved.StartsWith("\\\\?\\",StringComparison.Ordinal))resolved=resolved[4..];
                if(!resolved.Equals(path,StringComparison.OrdinalIgnoreCase))return new(false,"path_changed");
                observed=FileIdentity.Read(handle);
                if(observed is null)return new(false,"unresolved_identity");
            }
            else
            {
                if(directory){using var entries=Directory.EnumerateFileSystemEntries(path).GetEnumerator();entries.MoveNext();}
                else {using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);}
            }
            return new(true,"allowed");
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {return new(false,"denied_or_unavailable");}
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFileW(string path,uint access,uint sharing,IntPtr security,uint disposition,uint flags,IntPtr template);
    // Final path of an opened handle, or null when it cannot be resolved within
    // FinalPathLimit characters. This is the decision the previous single call
    // with a 32768-character buffer made, without allocating that 64 KB buffer
    // on every access check: typical paths fit the stack buffer; a longer one is
    // retried with a buffer of the size the API reports (terminator included).
    const int FinalPathLimit=32768;
    static string? FinalPath(SafeFileHandle handle)
    {
        Span<char> small=stackalloc char[512];
        uint length=GetFinalPathNameByHandleW(handle,ref MemoryMarshal.GetReference(small),(uint)small.Length,0);
        if(length==0)return null;
        if(length<small.Length)return new string(small[..(int)length]);
        while(true)
        {
            // length is now the required size including the terminator.
            if(length>FinalPathLimit)return null;
            var rented=System.Buffers.ArrayPool<char>.Shared.Rent((int)length);
            try
            {
                uint capacity=(uint)Math.Min(rented.Length,FinalPathLimit);
                uint written=GetFinalPathNameByHandleW(handle,ref rented[0],capacity,0);
                if(written==0)return null;
                if(written<capacity)return new string(rented,0,(int)written);
                // The path grew between the calls (or the limit was reached).
                if(capacity>=FinalPathLimit)return null;
                length=written;
            }
            finally{System.Buffers.ArrayPool<char>.Shared.Return(rented);}
        }
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle,ref char path,uint length,uint flags);
}
