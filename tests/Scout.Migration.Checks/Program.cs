using Scout.Core;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text.Json;

// Explicit backup copy only. Never point a Scout constructor at the user's live database.
if(args.Length!=2) throw new ArgumentException("Expected backup index.sqlite and new destination under .evaluation");
var source=Path.GetFullPath(args[0]);var destination=Path.GetFullPath(args[1]);
var evaluation=Path.GetFullPath(Path.Combine(Environment.CurrentDirectory,".evaluation"))+Path.DirectorySeparatorChar;
if(!destination.StartsWith(evaluation,StringComparison.OrdinalIgnoreCase)||File.Exists(destination)||source==destination)
    throw new ArgumentException("Destination must be a new isolated .evaluation file");
Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
File.Copy(source,destination);
if(File.Exists(source+"-wal")) File.Copy(source+"-wal",destination+"-wal");
SqliteConnection Open(){var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=destination,Pooling=false}.ToString());db.Open();return db;}
long Scalar(SqliteConnection db,string sql){using var command=db.CreateCommand();command.CommandText=sql;return Convert.ToInt64(command.ExecuteScalar());}
long count,characters;using(var db=Open()){count=Scalar(db,"SELECT count(*) FROM files");characters=Scalar(db,"SELECT coalesce(sum(length(body)),0) FROM files");}
var store=new IndexStore(destination); // Only additive constructor migrations, no scans or extraction.
if(store.Count()!=count)throw new Exception("Migration lost file rows");
using(var db=Open())
{
    if(Scalar(db,"SELECT coalesce(sum(length(body)),0) FROM files")!=characters)throw new Exception("Migration rewrote bodies");
    using var command=db.CreateCommand();command.CommandText="PRAGMA integrity_check";
    if((string?)command.ExecuteScalar()!="ok")throw new Exception("Post-migration integrity failed");
    command.CommandText="PRAGMA foreign_key_check";using(var rows=command.ExecuteReader())if(rows.Read())throw new Exception("Post-migration foreign keys failed");
    command.CommandText="SELECT sql FROM sqlite_master WHERE type='trigger' AND name='files_au'";
    if(!(command.ExecuteScalar() as string??"").Contains("UPDATE OF name,path,body",StringComparison.OrdinalIgnoreCase))throw new Exception("FTS update scope regressed");
}
// Reopening proves idempotence without scanning or changing the vector database.
if(new IndexStore(destination).Count()!=count)throw new Exception("Second migration is not idempotent");
var report=new {Version=1,Database="isolated backup copy",RowsPreserved=count,BodyCharactersPreserved=characters,Integrity="ok",ForeignKeys="ok",Reopen="ok",VectorDatabaseOpened=false};
// A new migration run must not overwrite the historical local-17 report.
var reportPath=Path.Combine(Path.GetDirectoryName(destination)!,"migration-report.json");
Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);File.WriteAllText(reportPath,JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
Console.WriteLine("PASS migrated real backup copy: rows/bodies preserved, integrity, foreign keys, trigger scope, idempotent reopen; no vectors opened");
