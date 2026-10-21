using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text.Json;

internal static class QuiescentBackup
{
    internal static SqliteConnection Open(string path,bool readOnly=false)
    {
        var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=readOnly?SqliteOpenMode.ReadOnly:SqliteOpenMode.ReadWrite,Pooling=false,DefaultTimeout=10}.ToString());
        try{db.Open();return db;}catch{db.Dispose();throw;}
    }
    internal static string Hash(string path){using var input=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(input));}
    internal static void Create(string source,string destination,Action afterVerified)
    {
        if(!Path.IsPathFullyQualified(source)||!Path.IsPathFullyQualified(destination))throw new ArgumentException("Absolute paths required.");
        if(Directory.Exists(destination)||File.Exists(destination))throw new IOException("Backup destination already exists.");
        var databases=Directory.GetFiles(source,"*.sqlite").Order(StringComparer.OrdinalIgnoreCase).ToArray();
        if(databases.Length==0||!File.Exists(Path.Combine(source,"settings.json")))throw new IOException("No source databases/settings.");
        var locks=new List<(SqliteConnection Db,SqliteTransaction Tx)>();var files=new List<FileStream>();
        try
        {
            // Freeze configuration first, then reserve the writer on EVERY DB.
            // An active writer must finish before its reservation is acquired.
            var aux=Directory.GetFiles(source).Where(p=>Path.GetFileName(p).StartsWith("settings.json",StringComparison.OrdinalIgnoreCase)||p.EndsWith(".sqlite.issues.jsonl",StringComparison.OrdinalIgnoreCase)).ToArray();
            foreach(string file in aux)files.Add(new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read));
            foreach(string path in databases)
            {
                var db=Open(path);
                try{locks.Add((db,db.BeginTransaction(deferred:false)));}catch{db.Dispose();throw;}
            }
            Directory.CreateDirectory(destination);var manifest=new List<object>();
            foreach(string path in databases)
            {
                string target=Path.Combine(destination,Path.GetFileName(path));
                // Read from a second connection: the reservation holder has an
                // active transaction and cannot itself be the backup source.
                using(var input=Open(path,true))
                using(var output=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=target,Pooling=false}.ToString()))
                {
                    output.Open();input.BackupDatabase(output);
                    using var mode=output.CreateCommand();mode.CommandText="PRAGMA journal_mode=DELETE";mode.ExecuteScalar();
                }
                using(var verify=Open(target,true))
                {
                    using var check=verify.CreateCommand();check.CommandText="PRAGMA quick_check";
                    if(check.ExecuteScalar() as string!="ok")throw new InvalidDataException("Snapshot failed quick_check: "+Path.GetFileName(path));
                }
                manifest.Add(new{Name=Path.GetFileName(path),Bytes=new FileInfo(target).Length,SHA256=Hash(target)});
                Console.WriteLine("VERIFIED "+Path.GetFileName(path));
            }
            foreach(var input in files)
            {
                string target=Path.Combine(destination,Path.GetFileName(input.Name));
                using(var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None))input.CopyTo(output);
                manifest.Add(new{Name=Path.GetFileName(target),Bytes=new FileInfo(target).Length,SHA256=Hash(target)});
            }
            if(!Directory.GetFiles(source,"*.sqlite").Order(StringComparer.OrdinalIgnoreCase).SequenceEqual(databases,StringComparer.OrdinalIgnoreCase))throw new IOException("Source database set changed; residual process will not be stopped.");
            File.WriteAllText(Path.Combine(destination,"manifest.json"),JsonSerializer.Serialize(manifest,new JsonSerializerOptions{WriteIndented=true}));
            File.WriteAllText(Path.Combine(destination,"snapshot.json"),JsonSerializer.Serialize(new{method="SQLite online backup under simultaneous writer reservations",databases=databases.Length,wal_consolidated=true,all_snapshots_verified=true,created_utc=DateTimeOffset.UtcNow}));
            // This callback is never reached on backup/verification failure, and
            // reservations remain held until the requested exit has completed.
            afterVerified();
        }
        finally
        {
            foreach(var item in Enumerable.Reverse(locks)){item.Tx.Dispose();item.Db.Dispose();}
            foreach(var file in files)file.Dispose();
        }
    }
}
