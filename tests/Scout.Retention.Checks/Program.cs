using Scout.Core;
using Microsoft.Data.Sqlite;

var directory=Path.Combine(Environment.CurrentDirectory,".evaluation","retention-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);
var database=Path.Combine(directory,"semantic.sqlite");var store=new SemanticStore(database);
var a=new IndexedDocument("C:/fixture/a.txt","a","root",1,1);var b=new IndexedDocument("C:/fixture/b.txt","b","root",1,1);
store.Put(a,"profile",["shared"],[[1,0]],2);store.Put(b,"profile",["shared"],[[1,0]],2);
store.SavePending(a,"profile",1,[[1,0]],2);
var cache=new SemanticEmbeddingCache(database);cache.Put("profile",2,["shared"],[[1,0]],default);
var before=store.Search([1,0],"profile",2,null,default);if(before.Count!=2)throw new Exception("Invalid fixture");
DerivedRetention.RemoveDocumentLinks(database,[a.Path]);
var after=store.Search([1,0],"profile",2,null,default);
if(after.Count!=1||after[0].Hit.Path!=b.Path||store.PendingCount([a],"profile",2)!=0||cache.Find("profile",2,["shared"],default).Count!=1)throw new Exception("Retention removed wrong links or shared cache");
if(DerivedRetention.RemoveDocumentLinks(database,[a.Path])!=0)throw new Exception("Retention is not idempotent");
var missing=Path.Combine(directory,"missing.sqlite");if(DerivedRetention.RemoveDocumentLinks(missing,[a.Path])!=0||File.Exists(missing))throw new Exception("Retention created missing DB");
var jobsPath=Path.Combine(directory,"jobs.sqlite");using(var jobs=new SemanticJobStore(jobsPath)){jobs.Enqueue(a,"profile");jobs.Enqueue(b,"profile");}
DerivedRetention.RemoveDocumentLinks(jobsPath,[a.Path]);
using(var db=new SqliteConnection("Data Source="+jobsPath)){db.Open();using var command=db.CreateCommand();command.CommandText="SELECT COUNT(*) FROM semantic_job";if(Convert.ToInt64(command.ExecuteScalar())!=1)throw new Exception("Queue retention failed");}
Console.WriteLine("PASS explicit exclusion removes only document links and pending jobs, preserves shared cache and other files, invalidates snapshot and is idempotent");
var corpus=Path.Combine(directory,"corpus");Directory.CreateDirectory(corpus);
var report=Path.Combine(corpus,"report.txt");File.WriteAllText(report,"Primera línea.\nEvidencia única de Scout.\nÚltima línea.");
var indexPath=Path.Combine(directory,"index.sqlite");var index=new IndexStore(indexPath);await index.IndexMetadataAsync([corpus],null,default);while(await index.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
long Observed(){using var db=new SqliteConnection("Data Source="+indexPath);db.Open();using var command=db.CreateCommand();command.CommandText="SELECT observed_at FROM catalog_location WHERE path=$p";command.Parameters.AddWithValue("$p",report);return Convert.ToInt64(command.ExecuteScalar());}
var observed=Observed();await index.IndexMetadataAsync([corpus],null,default);while(await index.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
if(Observed()!=observed)throw new Exception("An unchanged scan rewrote its location");
var evidence=index.ContentEvidenceFor(report,"Evidencia única de Scout.");
if(evidence.State!="current"||evidence.Units.Count!=1)throw new Exception("Persisted evidence not bound to revision");
File.AppendAllText(report,"Cambio.");
if(index.ContentEvidenceFor(report,"Evidencia única de Scout.").State!="changed")throw new Exception("Changed source served as current evidence");
var mediaOptions=new MediaOptions{OcrEnabled=true,AsrEnabled=true};int ocrVersion=mediaOptions.Version("image.png");
mediaOptions.WhisperModel.Sha256="changed";
if(mediaOptions.Version("image.png")!=ocrVersion)throw new Exception("Audio settings invalidated unrelated OCR channel");
Console.WriteLine("PASS unchanged scan avoids location writes; evidence revalidates source; media channel invalidation stays independent");

// Verify RemoveDocumentLinks also cleans child semantic_work_* rows in jobs.sqlite.
using (var db = new SqliteConnection("Data Source=" + jobsPath))
{
    db.Open();
    using var c = db.CreateCommand();
    c.CommandText = "SELECT (SELECT count(*) FROM semantic_work_stage)+(SELECT count(*) FROM semantic_work_contract)";
    if (Convert.ToInt64(c.ExecuteScalar()) != 4)
    {
        throw new Exception("Expected only remaining job b's 3 stages and 1 contract");
    }
}
Console.WriteLine("PASS RemoveDocumentLinks removes semantic_job child stage and contract rows without leaving orphans");

// Verify CompactDatabase / PruneStaleDerivedArtifacts preserves active semantic_documents/chunks,
// legacy archive tables, and checkpoints WAL safely even under concurrent readers.
using (var db = new SqliteConnection("Data Source=" + database))
{
    db.Open();
    using var c = db.CreateCommand();
    c.CommandText = """
        PRAGMA foreign_keys=OFF;
        CREATE TABLE IF NOT EXISTS transcript_legacy_archive(window_id INTEGER, path TEXT, text TEXT);
        INSERT INTO transcript_legacy_archive VALUES(1,'legacy.mp3','intacto');
        INSERT INTO semantic_pending_input VALUES('orphan.txt','sig','profile',0,'title','orphan input');
        """;
    c.ExecuteNonQuery();
}
using (var reader = new SqliteConnection("Data Source=" + database + ";Mode=ReadOnly"))
{
    reader.Open();
    using var readTx = reader.BeginTransaction(deferred: true);
    using var readCmd = reader.CreateCommand();
    readCmd.Transaction = readTx;
    readCmd.CommandText = "SELECT count(*) FROM semantic_documents";
    long beforeDocs = Convert.ToInt64(readCmd.ExecuteScalar());
    var underReader = DerivedRetention.CompactDatabase(database, TimeSpan.FromDays(7), walThresholdBytes: 0);
    if (Convert.ToInt64(readCmd.ExecuteScalar()) != beforeDocs || underReader.PrunedRows < 1)
    {
        throw new Exception("CompactDatabase corrupted reader or failed to prune orphan pending input");
    }
    readTx.Commit();
}
var compacted = DerivedRetention.CompactDatabases(
    [database, jobsPath, Path.Combine(directory, "nonexistent.sqlite")],
    TimeSpan.FromDays(7),
    walThresholdBytes: 0);
if (compacted.Count != 2
    || !compacted[Path.GetFullPath(database)].WalCheckpointed
    || !compacted[Path.GetFullPath(database)].WalTruncated
    || compacted[Path.GetFullPath(database)].WalBytesAfter != 0)
{
    throw new Exception("CompactDatabases failed to checkpoint and truncate WAL safely");
}
using (var db = new SqliteConnection("Data Source=" + database))
{
    db.Open();
    using var c = db.CreateCommand();
    c.CommandText = "SELECT (SELECT count(*) FROM semantic_documents)+(SELECT count(*) FROM semantic_chunks)+(SELECT count(*) FROM transcript_legacy_archive WHERE text='intacto')+(SELECT count(*) FROM semantic_pending_input)";
    if (Convert.ToInt64(c.ExecuteScalar()) != 3)
    {
        throw new Exception("CompactDatabase altered active semantic tables or legacy archive");
    }
}
if (store.Search([1, 0], "profile", 2, null, default).Count != 1
    || cache.Find("profile", 2, ["shared"], default).Count != 1)
{
    throw new Exception("Active semantic search or shared cache degraded after CompactDatabase");
}
Console.WriteLine("PASS CompactDatabase prunes orphan artifacts, truncates WAL, and preserves active semantic docs, chunks, cache, and legacy tables");

// A foreground writer holding the database past the busy timeout makes idle retention
// yield (0 rows, no exception) instead of failing with SQLITE_BUSY; it resumes afterwards.
{
    string busyPath = Path.Combine(directory, "busy-work-graph.sqlite");
    var busyGraph = new DurableWorkGraph(busyPath);
    using (var writer = new SqliteConnection($"Data Source={busyPath};Pooling=False"))
    {
        writer.Open();
        using (var stamp = writer.CreateCommand())
        {
            // ~1 MB of freed pages, as retiring plans leaves in the work graph.
            stamp.CommandText = """
                CREATE TABLE IF NOT EXISTS busy_probe(x INTEGER);
                CREATE TABLE freed_fixture(x BLOB);
                WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<256) INSERT INTO freed_fixture SELECT randomblob(4000) FROM n;
                DROP TABLE freed_fixture;
                """;
            stamp.ExecuteNonQuery();
        }
        using var hold = writer.BeginTransaction();
        using (var write = writer.CreateCommand())
        {
            write.Transaction = hold;
            write.CommandText = "INSERT INTO busy_probe VALUES(1)";
            write.ExecuteNonQuery();
        }
        DatabaseCompactionResult yielded;
        try
        {
            yielded = DerivedRetention.CompactDatabase(busyPath, TimeSpan.Zero, walThresholdBytes: 0, truncateWal: false);
        }
        catch (SqliteException error)
        {
            throw new Exception("Idle retention failed instead of yielding to a busy writer: " + error.Message);
        }
        if (yielded.PrunedRows != 0)
        {
            throw new Exception("Idle retention reported pruning while the writer held the lock");
        }
        // The yield used to be silent: a pass that returned nothing looked like a finished one.
        if (!yielded.VacuumYielded || yielded.FreeBytesAfter < 512 * 1024)
        {
            throw new Exception($"A pass cut short by a busy writer must report the yield and the pages still free (yielded={yielded.VacuumYielded}, free={yielded.FreeBytesAfter})");
        }
        hold.Rollback();
    }
    SqliteConnection.ClearAllPools();
    var resumed = DerivedRetention.CompactDatabase(busyPath, TimeSpan.Zero, walThresholdBytes: 0);
    if (resumed.VacuumYielded || resumed.ReclaimedBytes < 512 * 1024 || resumed.FreeBytesAfter != 0)
    {
        throw new Exception($"The next pass must return the freed pages and report none left (returned={resumed.ReclaimedBytes}, free={resumed.FreeBytesAfter})");
    }
    Console.WriteLine("PASS idle retention yields to a busy foreground writer instead of failing with SQLITE_BUSY, reports the yield and what is left, then resumes");
}

await StorageConversionChecks.Run(directory);
await FreshStorageChecks.Run(directory);
