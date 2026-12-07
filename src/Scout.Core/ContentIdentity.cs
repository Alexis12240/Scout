using System.Buffers;
using System.Buffers.Binary;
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
        return HashOpenStream(stream,before,scope,budget,token);
    }
    internal static Verified? ReadFromOpenStream(FileStream stream,string scope,long budget,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!stream.CanSeek)return null;
        var before=FileIdentity.Read(stream.SafeFileHandle);
        if(before is null||before.Bytes>budget)return null;
        stream.Position=0;
        return HashOpenStream(stream,before,scope,budget,token);
    }
    static Verified? HashOpenStream(FileStream stream,FileIdentity before,string scope,long budget,CancellationToken token)
    {
        using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer=ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            long read=0;int n;
            while((n=stream.Read(buffer,0,buffer.Length))>0){token.ThrowIfCancellationRequested();ResourceGovernor.Process.PaceIo(n,false,token);read+=n;if(read>budget)return null;sha.AppendData(buffer,0,n);}
            var after=FileIdentity.Read(stream.SafeFileHandle);
            if(before!=after||read!=before.Bytes)return null;
            var hash=Convert.ToHexString(sha.GetHashAndReset());
            return Create(hash,before,scope);
        }
        finally{ArrayPool<byte>.Shared.Return(buffer);}
    }
    internal static Verified? TryCreateFromOpenHandle(FileStream stream, FileIdentity before, string sha256Hex, long bytesRead, long budget, string scope)
    {
        if (before.Bytes > budget || bytesRead != before.Bytes) return null;
        var after = FileIdentity.Read(stream.SafeFileHandle);
        if (before != after) return null;
        return Create(sha256Hex, before, scope);
    }
    internal static Verified Create(string hash,FileIdentity before,string scope)
    {
        long read=before.Bytes;
        const string Domain = "scout.content.v1";
        const string Algorithm = "SHA-256";
        int maxBytes = 1 + Domain.Length + 5 + Encoding.UTF8.GetMaxByteCount(scope.Length) + 1 + Algorithm.Length + 1 + hash.Length + 8;
        byte[]? pooled = maxBytes > 256 ? ArrayPool<byte>.Shared.Rent(maxBytes) : null;
        try
        {
            Span<byte> buf = pooled is not null ? pooled.AsSpan(0, maxBytes) : stackalloc byte[256];
            int offset = 0;
            WriteLengthPrefixedAscii(buf, ref offset, Domain);
            WriteLengthPrefixedUtf8(buf, ref offset, scope);
            WriteLengthPrefixedAscii(buf, ref offset, Algorithm);
            WriteLengthPrefixedAscii(buf, ref offset, hash);
            BinaryPrimitives.WriteInt64LittleEndian(buf.Slice(offset, 8), read);
            offset += 8;
            Span<byte> keyDigest = stackalloc byte[32];
            SHA256.HashData(buf[..offset], keyDigest);
            return new(hash, Convert.ToHexString(keyDigest), read, before);
        }
        finally
        {
            if (pooled is not null) ArrayPool<byte>.Shared.Return(pooled);
        }
    }

    static void WriteLengthPrefixedAscii(Span<byte> dst, ref int offset, string ascii)
    {
        Write7BitEncodedInt(dst, ref offset, ascii.Length);
        offset += Encoding.UTF8.GetBytes(ascii.AsSpan(), dst[offset..]);
    }

    static void WriteLengthPrefixedUtf8(Span<byte> dst, ref int offset, string text)
    {
        int byteCount = Encoding.UTF8.GetByteCount(text);
        Write7BitEncodedInt(dst, ref offset, byteCount);
        offset += Encoding.UTF8.GetBytes(text.AsSpan(), dst[offset..]);
    }

    static void Write7BitEncodedInt(Span<byte> dst, ref int offset, int value)
    {
        uint uValue = (uint)value;
        while (uValue >= 0x80u)
        {
            dst[offset++] = (byte)(uValue | 0x80u);
            uValue >>= 7;
        }
        dst[offset++] = (byte)uValue;
    }
}
