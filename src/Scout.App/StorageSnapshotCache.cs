using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Scout.Core;
namespace Scout;

// Only storage metadata. Never read or write the search databases here.
internal static class StorageSnapshotCache
{
    internal sealed record Entry(int Version,string Profile,string Application,DateTime Measured,StorageSnapshot Snapshot);
    static string CachePath=>Path.Combine(ScoutSettings.DataDirectory,"storage-snapshot-v1.json");
    internal static Entry? Read()
    {
        try
        {
            var file=new FileInfo(CachePath);if(!file.Exists||file.Length>1024*1024)return null;
            var entry=JsonSerializer.Deserialize<Entry>(File.ReadAllText(file.FullName));
            if(entry is null||entry.Version!=1||entry.Profile!=ScoutSettings.DataDirectory||entry.Application!=AppContext.BaseDirectory||entry.Measured>DateTime.Now.AddMinutes(1)||entry.Snapshot is not {} snapshot||snapshot.Buckets is null||snapshot.Volumes is null)return null;
            if(snapshot.Buckets.Count>64||snapshot.Volumes.Count>64||snapshot.Buckets.Any(b=>b is null||b.Bytes<0||b.Bytes>long.MaxValue/4096)||snapshot.Volumes.Any(v=>v is null||v.TotalBytes<0||v.FreeBytes<0||v.FreeBytes>v.TotalBytes))return null;
            if(snapshot.General is {} general&&(general.Categories is null||general.Programs is null||general.Roots is null||general.LargestFiles is null||general.Categories.Count>1024||general.Programs.Count>4096||general.Categories.Any(c=>c is null||c.Bytes<0||c.Bytes>long.MaxValue/4096)))return null;
            return entry;
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException or ArgumentException){return null;}
    }
    internal static void Write(StorageSnapshot snapshot,DateTime measured)
    {
        try
        {
            Directory.CreateDirectory(ScoutSettings.DataDirectory);
            string temporary=CachePath+".tmp";
            File.WriteAllText(temporary,JsonSerializer.Serialize(new Entry(1,ScoutSettings.DataDirectory,AppContext.BaseDirectory,measured,snapshot)));
            File.Move(temporary,CachePath,true);
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException){}
    }
    internal static void Invalidate()
    {
        try{File.Delete(CachePath);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
    }
}
