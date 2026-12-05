using Scout.Core;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text.Json;

// Explicit backup copy only. Never point a Scout constructor at the user's live database.
if(args.Length==1&&args[0]=="--fixture")
{
    await RunDomainFixtureAsync();
    return;
}
if(args.Length!=2) throw new ArgumentException("Expected --fixture or backup index.sqlite and new destination under .evaluation");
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

static async Task RunDomainFixtureAsync()
{
    int passed=0;
    void Check(bool ok,string name){if(!ok)throw new Exception(name);passed++;Console.WriteLine("PASS "+name);}
    string root=Path.Combine(Path.GetTempPath(),"Scout-migration-fixture-"+Guid.NewGuid().ToString("N"));
    string data=Path.Combine(root,"data"),corpus=Path.Combine(root,"corpus");
    Directory.CreateDirectory(data);Directory.CreateDirectory(corpus);
    try
    {
        string doc=Path.Combine(corpus,"fixture.txt");
        await File.WriteAllTextAsync(doc,"domain consolidation fixture searchable-token");
        string indexPath=Path.Combine(data,ScoutStoragePaths.LegacyIndexFileName);
        var index=new IndexStore(indexPath);index.ConfigureAccess([corpus]);
        await index.IndexMetadataAsync([corpus],null,default);
        while(await index.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
        var docRow=index.Documents().Single();
        string nativePath=ScoutStoragePaths.NativeVectors(data,"fixture-profile");
        var vec=new float[SemanticModelContract.Dimension];vec[0]=1f;
        using(var vs=new SemanticStore(nativePath))vs.Put(docRow,"fixture-profile",["c"],[vec],SemanticModelContract.Dimension);
        SqliteConnection.ClearAllPools();
        byte[] vecBefore=SHA256.HashData(File.ReadAllBytes(nativePath));
        using(var jobs=new SemanticJobStore(Path.Combine(data,ScoutStoragePaths.LegacySemanticJobsFileName))){jobs.Paused=true;jobs.Cursor("fixture-profile",doc);}
        _ = new PdfPageTextStore(index.PdfTextPath);
        _ = new TranscriptStore(Path.Combine(data,ScoutStoragePaths.LegacyTranscriptsFileName));
        _ = new MultimodalStore(Path.Combine(data,ScoutStoragePaths.LegacySemanticMultimodalFileName));
        _ = new QueryAffinityStore(Path.Combine(data,ScoutStoragePaths.LegacyQueryPreferencesFileName));
        _ = new ResumableFileHashStore(Path.Combine(data,ScoutStoragePaths.LegacyContentHashesFileName));
        await using(var cj=new ChangeJournal(Path.Combine(data,ScoutStoragePaths.LegacyChangesFileName))){cj.TryRecord(corpus,doc,true);await cj.FlushAsync();}
        SqliteConnection.ClearAllPools();
        var r1=StorageDomainMigration.MigrateDirectory(data,diskMarginBytes:1024*1024);
        var r2=StorageDomainMigration.MigrateDirectory(data,diskMarginBytes:1024*1024);
        Check(r1.Changed&&!r2.Changed&&r2.Domains.All(d=>d.Outcome==DomainMigrationOutcome.AlreadyMigrated),"domain fixture migration runs once and is idempotent");
        Check(SHA256.HashData(File.ReadAllBytes(nativePath)).SequenceEqual(vecBefore),"domain fixture preserves 256D vector store bit-for-bit");
        Check(new IndexStore(ScoutStoragePaths.Catalog(data)).SearchContent("searchable-token").Count==1,"consolidated catalog preserves FTS search");
        Check(new DurableWorkGraph(ScoutStoragePaths.Catalog(data)).Paused,"consolidated graph preserves paused state");
        Console.WriteLine($"PASS migration fixture ({passed} checks)");
    }
    finally{SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}
}
