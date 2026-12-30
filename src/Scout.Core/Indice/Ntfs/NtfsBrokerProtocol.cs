using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Scout.Core;

/// <summary><paramref name="Protocol"/> 2 on open: the client carries unplaced records across
/// pages (<see cref="NtfsPage.Held"/>) instead of reconciling at every page boundary. An
/// older service ignores the field and keeps answering with per-page reconciliation.</summary>
public sealed record NtfsRequest(string Operation,string[]? Roots=null,ulong Position=0,ulong Journal=0,long High=long.MaxValue,int Protocol=1);
/// <summary><paramref name="Detail"/> is a code that says why the volume did not open; never a path.</summary>
public sealed record NtfsReply(string? Key=null,NtfsJournalState? Journal=null,NtfsPage? Page=null,string? Path=null,string? Error=null,string? Detail=null);

/// <summary>Metadata-only protocol. No raw volume handle, file content or general IOCTL is exposed.</summary>
public static class NtfsBrokerProtocol
{
    public const int Version=1,MaxFrame=2*1024*1024;
    public static string Name(string sid)=>"ScoutNtfs-"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sid)))[..16];
    public static async Task WriteAsync<T>(Stream stream,T value,CancellationToken token)
    {
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(value);
        if(bytes.Length>MaxFrame)throw new InvalidDataException("NTFS frame too large.");
        byte[] header=new byte[4];BinaryPrimitives.WriteInt32LittleEndian(header,bytes.Length);
        await stream.WriteAsync(header,token).ConfigureAwait(false);await stream.WriteAsync(bytes,token).ConfigureAwait(false);await stream.FlushAsync(token).ConfigureAwait(false);
    }
    public static async Task<T> ReadAsync<T>(Stream stream,CancellationToken token)
    {
        byte[] header=new byte[4];await stream.ReadExactlyAsync(header,token).ConfigureAwait(false);int count=BinaryPrimitives.ReadInt32LittleEndian(header);
        if(count<=0||count>MaxFrame)throw new InvalidDataException("Invalid NTFS frame.");
        byte[] bytes=new byte[count];await stream.ReadExactlyAsync(bytes,token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(bytes)??throw new InvalidDataException("Empty NTFS frame.");
    }
}
