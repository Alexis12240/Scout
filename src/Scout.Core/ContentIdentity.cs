using System.Security.Cryptography;
using System.Text;
namespace Scout.Core;

public sealed record ContentIdentityResult(string State, string? ContentId = null, long BytesRead = 0);

internal static class ContentIdentity
{
    internal sealed record Verified(string Hash, string Key, long Bytes, FileIdentity Identity);
    // Explicit opt-in, bounded full read. Read sharing denies concurrent write/delete
    // on Windows; cloud placeholders and reparse targets never hydrate through this API.
    internal static string CheckpointDatabase(string database)
    {
        string full = Path.GetFullPath(database);
        string dir = Path.GetDirectoryName(full)!;
        string name = Path.GetFileName(full);
        if (name.Equals(ScoutStoragePaths.CatalogFileName, StringComparison.OrdinalIgnoreCase)
            || name.Equals(ScoutStoragePaths.MediaFileName, StringComparison.OrdinalIgnoreCase)
            || name.Equals(ScoutStoragePaths.PreferencesFileName, StringComparison.OrdinalIgnoreCase)
            || File.Exists(Path.Combine(dir, ScoutStoragePaths.CatalogFileName)))
        {
            return Path.Combine(dir, ScoutStoragePaths.CatalogFileName);
        }
        return Path.Combine(dir, ScoutStoragePaths.LegacyContentHashesFileName);
    }
    internal static FileHashProgress Continue(string path,string scope,ResumableFileHashStore checkpoints,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();using var locked=WindowsHashSource.Open(path);
        if(locked is null)return new("unsupported_revision",0,0,0);
        return checkpoints.Advance(path,scope,locked.Stream,locked.Revision,token:token,pace:(bytes,ct)=>ResourceGovernor.Process.PaceIo(bytes,false,ct));
    }
    public static Verified? Read(string path,string scope,long budget,CancellationToken token,string? checkpointDatabase=null,bool completedOnly=false)
    {
        token.ThrowIfCancellationRequested();
        using var locked=WindowsHashSource.Open(path);if(locked is null||locked.Identity.Bytes>budget)return null;
        var stream=locked.Stream;var before=locked.Identity;
        if(checkpointDatabase is not null&&(before.Bytes>ContentReader.MaxFileBytes||completedOnly))
        {
            var progress=new ResumableFileHashStore(checkpointDatabase).Advance(path,scope,stream,locked.Revision,token:token,pace:(bytes,ct)=>ResourceGovernor.Process.PaceIo(bytes,false,ct),completedOnly:completedOnly);
            return progress.State=="complete"?Create(progress.Sha256!,before,scope):null;
        }
        if(completedOnly)return null;
        using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer=new byte[65536];long read=0;int n;
        while((n=stream.Read(buffer))>0){token.ThrowIfCancellationRequested();ResourceGovernor.Process.PaceIo(n,false,token);read+=n;if(read>budget)return null;sha.AppendData(buffer,0,n);}
        var after=FileIdentity.Read(stream.SafeFileHandle);
        if(before!=after||read!=before.Bytes)return null;
        var hash=Convert.ToHexString(sha.GetHashAndReset());
        return Create(hash,before,scope);
    }
    static Verified Create(string hash,FileIdentity before,string scope)
    {
        long read=before.Bytes;
        // BinaryWriter writes a length-prefixed UTF8 string, avoiding concatenation ambiguity.
        using var canonical=new MemoryStream();using(var writer=new BinaryWriter(canonical,Encoding.UTF8,true))
        {writer.Write("scout.content.v1");writer.Write(scope);writer.Write("SHA-256");writer.Write(hash);writer.Write(read);}
        return new(hash,Convert.ToHexString(SHA256.HashData(canonical.ToArray())),read,before);
    }
}
