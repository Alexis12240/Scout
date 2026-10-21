using Microsoft.Data.Sqlite;
using System.Diagnostics;

namespace Scout.Core;

/// <summary>Persists scoped metadata and the next MFT cursor together. A new turn resumes,
/// rather than discarding a million volume records and starting again.</summary>
internal static class ScopedMftDiscovery
{
    public static IReadOnlyList<string> Seed(string root,INtfsChangeSource source,string cache,CancellationToken token,out string report)
    {
        string scope=Path.GetFullPath(root).TrimEnd('\\').ToUpperInvariant();
        string rootId=NtfsVolume.DirectoryId(root)?.ToString("X16")??throw new IOException("MFT root identity unavailable.");
        string journal=source.Query().Id.ToString("X16");
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=cache,DefaultTimeout=10}.ToString());db.Open();
        Execute(db,"""
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS discovery_cursor(root TEXT PRIMARY KEY,volume TEXT,journal TEXT,root_id TEXT,next TEXT,complete INTEGER);
            CREATE TABLE IF NOT EXISTS discovery_record(root TEXT,file TEXT,parent TEXT,name TEXT,attrs INTEGER,PRIMARY KEY(root,file));
            CREATE INDEX IF NOT EXISTS discovery_parent ON discovery_record(root,parent);
            """);
        ulong next=0;bool complete=false,reset=true;
        using(var read=db.CreateCommand())
        {
            read.CommandText="SELECT volume,journal,root_id,next,complete FROM discovery_cursor WHERE root=$r";read.Parameters.AddWithValue("$r",scope);using var rows=read.ExecuteReader();
            if(rows.Read()&&rows.GetString(0)==source.Key&&rows.GetString(1)==journal&&rows.GetString(2)==rootId)
            {next=Convert.ToUInt64(rows.GetString(3),16);complete=rows.GetInt64(4)!=0;reset=false;}
        }
        if(reset)
        {
            using var transaction=db.BeginTransaction();Execute(db,"DELETE FROM discovery_record WHERE root=$r",("$r",scope));
            Execute(db,"INSERT OR REPLACE INTO discovery_cursor VALUES($r,$v,$j,$id,'0000000000000000',0)",("$r",scope),("$v",source.Key),("$j",journal),("$id",rootId));transaction.Commit();
        }
        var watch=Stopwatch.StartNew();int pages=0;
        while(!complete&&watch.Elapsed.TotalMilliseconds<(ResourceGovernor.Process.Policy.DelayMilliseconds==0?1500:250)&&pages++<64)
        {
            ResourceGovernor.Process.WaitAsync(token).GetAwaiter().GetResult();ResourceGovernor.Process.PaceIo(65536,false,token);
            var page=source.Enumerate(next,long.MaxValue);if(!page.End&&page.Next<=next)throw new InvalidDataException("MFT cursor did not progress.");
            using var transaction=db.BeginTransaction();
            foreach(var record in page.Records)
                Execute(db,"INSERT OR REPLACE INTO discovery_record VALUES($r,$f,$p,$n,$a)",("$r",scope),("$f",record.File.ToString("X16")),("$p",record.Parent.ToString("X16")),("$n",record.Name),("$a",(long)record.Attributes));
            next=page.Next;complete=page.End;
            Execute(db,"UPDATE discovery_cursor SET next=$n,complete=$c WHERE root=$r",("$n",next.ToString("X16")),("$c",complete?1:0),("$r",scope));transaction.Commit();
        }
        var queue=new Queue<(string Id,string Path)>();queue.Enqueue((rootId,root));var visited=new HashSet<string>();var files=new List<string>();
        while(queue.TryDequeue(out var parent)&&files.Count<100_000)
        {
            token.ThrowIfCancellationRequested();if(!visited.Add(parent.Id))continue;
            using var children=db.CreateCommand();children.CommandText="SELECT file,name,attrs FROM discovery_record WHERE root=$r AND parent=$p AND file!=parent";children.Parameters.AddWithValue("$r",scope);children.Parameters.AddWithValue("$p",parent.Id);
            using var rows=children.ExecuteReader();
            while(rows.Read()&&files.Count<100_000)
            {
                var attrs=(FileAttributes)rows.GetInt64(2);if((attrs&(FileAttributes.ReparsePoint|FileAttributes.Hidden|FileAttributes.Offline))!=0)continue;
                string path=Path.Combine(parent.Path,rows.GetString(1));if((attrs&FileAttributes.Directory)!=0)queue.Enqueue((rows.GetString(0),path));else files.Add(path);
            }
        }
        report=$"MFT por servicio: {(complete?"exploración completada":"continuación guardada")} · cursor {next:X16} · {files.Count} candidatos; Win32 reconcilia";
        return files;
    }
    static void Execute(SqliteConnection db,string sql,params(string Key,object Value)[] parameters)
    {using var command=db.CreateCommand();command.CommandText=sql;foreach(var p in parameters)command.Parameters.AddWithValue(p.Key,p.Value);command.ExecuteNonQuery();}
}
