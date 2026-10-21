using System.Security.Cryptography;
using System.Text;
namespace Scout.Core;

public sealed record ContentIdentityResult(string State, string? ContentId = null, long BytesRead = 0);

internal static class ContentIdentity
{
    internal sealed record Verified(string Hash, string Key, long Bytes, FileIdentity Identity);
    // Explicit opt-in, bounded full read. Read sharing denies concurrent write/delete
    // on Windows; cloud placeholders and reparse targets never hydrate through this API.
    public static Verified? Read(string path,string scope,long budget,CancellationToken token)
    {
        if(!OperatingSystem.IsWindows())return null;
        var attributes=File.GetAttributes(path);
        if((attributes&(FileAttributes.Offline|FileAttributes.ReparsePoint|(FileAttributes)0x400000|(FileAttributes)0x40000))!=0)return null;
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan);
        var before=FileIdentity.Read(stream.SafeFileHandle);
        if(before is null||before.Bytes>budget)return null;
        using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer=new byte[65536];long read=0;int n;
        while((n=stream.Read(buffer))>0){token.ThrowIfCancellationRequested();ResourceGovernor.Process.PaceIo(n,false,token);read+=n;if(read>budget)return null;sha.AppendData(buffer,0,n);}
        var after=FileIdentity.Read(stream.SafeFileHandle);
        if(before!=after||read!=before.Bytes)return null;
        var hash=Convert.ToHexString(sha.GetHashAndReset());
        // BinaryWriter writes a length-prefixed UTF8 string, avoiding concatenation ambiguity.
        using var canonical=new MemoryStream();using(var writer=new BinaryWriter(canonical,Encoding.UTF8,true))
        {writer.Write("scout.content.v1");writer.Write(scope);writer.Write("SHA-256");writer.Write(hash);writer.Write(read);}
        return new(hash,Convert.ToHexString(SHA256.HashData(canonical.ToArray())),read,before);
    }
}
