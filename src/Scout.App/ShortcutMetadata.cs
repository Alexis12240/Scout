using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
namespace Scout;
internal record ShortcutInfo(string Target,string Icon,int Index);
internal static class ShortcutMetadata
{
    static readonly ConcurrentDictionary<string,ShortcutInfo> cache=new(StringComparer.OrdinalIgnoreCase);
    static readonly byte[] ShellLinkClsid=[0x01,0x14,0x02,0x00,0x00,0x00,0x00,0x00,0xC0,0x00,0x00,0x00,0x00,0x00,0x00,0x46];
    internal static void Invalidate(string path)=>cache.TryRemove(path,out _);
    internal static ShortcutInfo? Cached(string path)=>cache.TryGetValue(path,out var info)?info:null;
    internal static void Clear()=>cache.Clear();
    internal static string CachedTarget(string path)=>cache.TryGetValue(path,out var info)?info.Target:path;
    internal static ShortcutInfo Read(string path)=>cache.GetOrAdd(path,Resolve);
    internal static Task<ShortcutInfo> ReadAsync(string path,CancellationToken cancellationToken=default)
        =>cache.TryGetValue(path,out var info)?Task.FromResult(info):Task.Run(()=>Read(path),cancellationToken);
    static ShortcutInfo Resolve(string path)
    {
        if(!Path.GetExtension(path).Equals(".lnk",StringComparison.OrdinalIgnoreCase))return new(path,path,0);
        if(TryReadBinary(path,out var parsed))return parsed;
        object? shell=null,link=null;
        try
        {
            shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!);
            dynamic automation=shell!;link=automation.CreateShortcut(path);dynamic shortcut=link;
            string target=shortcut.TargetPath;string location=shortcut.IconLocation;var comma=location.LastIndexOf(',');int index=0;
            if(comma>=0 && int.TryParse(location[(comma+1)..],out index))location=location[..comma];
            location=Environment.ExpandEnvironmentVariables(location.Trim().Trim('"'));
            return new(target,File.Exists(location)?location:target,index);
        }
        catch{return new(path,path,0);}
        finally{if(link is not null)Marshal.ReleaseComObject(link);if(shell is not null)Marshal.ReleaseComObject(shell);}
    }
    // Parse standard [MS-SHLLINK] shortcuts directly in managed code to avoid
    // COM activation and STA/MTA marshalling on the UI thread or discovery pool.
    internal static bool TryReadBinary(string path,out ShortcutInfo info)
    {
        info=default!;
        try
        {
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            if(stream.Length<76||stream.Length>65536)return false;
            var data=new byte[(int)stream.Length];
            stream.ReadExactly(data);
            ReadOnlySpan<byte> span=data;
            if(BinaryPrimitives.ReadUInt32LittleEndian(span)!=0x4C)return false;
            if(!span.Slice(4,16).SequenceEqual(ShellLinkClsid))return false;
            uint flags=BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(20,4));
            int iconIndex=BinaryPrimitives.ReadInt32LittleEndian(span.Slice(56,4));
            int pos=76;
            if((flags&0x01)!=0)
            {
                if(pos+2>span.Length)return false;
                ushort idListSize=BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(pos,2));
                pos+=2+idListSize;
            }
            string? target=null;
            if((flags&0x02)!=0)
            {
                if(pos+28>span.Length)return false;
                uint linkInfoSize=BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(pos,4));
                uint headerSize=BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(pos+4,4));
                uint linkInfoFlags=BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(pos+8,4));
                if(linkInfoSize<28||pos+linkInfoSize>span.Length)return false;
                if((linkInfoFlags&0x01)!=0)
                {
                    ReadOnlySpan<byte> block=span.Slice(pos,(int)linkInfoSize);
                    string basePath="";
                    string suffix="";
                    if(headerSize>=0x24)
                    {
                        int baseOff=checked((int)BinaryPrimitives.ReadUInt32LittleEndian(block.Slice(0x1C,4)));
                        int suffixOff=checked((int)BinaryPrimitives.ReadUInt32LittleEndian(block.Slice(0x20,4)));
                        if(baseOff>0&&baseOff<block.Length)basePath=ReadNullTerminatedUnicode(block[baseOff..]);
                        if(suffixOff>0&&suffixOff<block.Length)suffix=ReadNullTerminatedUnicode(block[suffixOff..]);
                    }
                    else
                    {
                        int baseOff=checked((int)BinaryPrimitives.ReadUInt32LittleEndian(block.Slice(0x10,4)));
                        int suffixOff=checked((int)BinaryPrimitives.ReadUInt32LittleEndian(block.Slice(0x18,4)));
                        if(baseOff>0&&baseOff<block.Length)basePath=ReadNullTerminatedAnsi(block[baseOff..]);
                        if(suffixOff>0&&suffixOff<block.Length)suffix=ReadNullTerminatedAnsi(block[suffixOff..]);
                    }
                    if(!string.IsNullOrEmpty(basePath))
                        target=string.IsNullOrEmpty(suffix)?basePath:Path.Combine(basePath,suffix);
                }
                pos+=(int)linkInfoSize;
            }
            bool unicode=(flags&0x80)!=0;
            string iconLocation="";
            foreach(uint mask in new uint[]{0x04,0x08,0x10,0x20,0x40})
            {
                if((flags&mask)==0)continue;
                if(pos+2>span.Length)return false;
                int charCount=BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(pos,2));
                int byteCount=charCount*(unicode?2:1);
                pos+=2;
                if(pos+byteCount>span.Length)return false;
                if(mask==0x40)iconLocation=unicode?Encoding.Unicode.GetString(span.Slice(pos,byteCount)):Encoding.Default.GetString(span.Slice(pos,byteCount));
                pos+=byteCount;
            }
            string? envTarget=null;
            while(pos+4<=span.Length)
            {
                uint blockSize=BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(pos,4));
                if(blockSize<4||pos+blockSize>span.Length)break;
                if(blockSize>=788&&BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(pos+4,4))==0xA0000001u)
                {
                    envTarget=Environment.ExpandEnvironmentVariables(ReadNullTerminatedUnicode(span.Slice(pos+268,520)));
                    break;
                }
                pos+=(int)blockSize;
            }
            string resolvedTarget=!string.IsNullOrWhiteSpace(envTarget)&&(File.Exists(envTarget)||Directory.Exists(envTarget))
                ?envTarget
                :(!string.IsNullOrWhiteSpace(target)?Environment.ExpandEnvironmentVariables(target):"");
            if(string.IsNullOrWhiteSpace(resolvedTarget)||(!File.Exists(resolvedTarget)&&!Directory.Exists(resolvedTarget)))return false;
            string expandedIcon=string.IsNullOrWhiteSpace(iconLocation)?"":Environment.ExpandEnvironmentVariables(iconLocation.Trim().Trim('"'));
            info=new(resolvedTarget,File.Exists(expandedIcon)?expandedIcon:resolvedTarget,iconIndex);
            return true;
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or OverflowException or ArgumentException){return false;}
    }
    static string ReadNullTerminatedUnicode(ReadOnlySpan<byte> bytes)
    {
        int end=bytes.Length-(bytes.Length%2);
        for(int i=0;i+1<end;i+=2)if(bytes[i]==0&&bytes[i+1]==0)return Encoding.Unicode.GetString(bytes[..i]);
        return Encoding.Unicode.GetString(bytes[..end]);
    }
    static string ReadNullTerminatedAnsi(ReadOnlySpan<byte> bytes)
    {
        int zero=bytes.IndexOf((byte)0);
        return Encoding.Default.GetString(zero>=0?bytes[..zero]:bytes);
    }
}
