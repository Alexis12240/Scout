using Scout.Core;
using Microsoft.Data.Sqlite;
using System.Diagnostics;
using System.Text.Json;

int checks=0;
void Check(bool condition,string label){if(!condition)throw new Exception(label);checks++;Console.WriteLine("PASS "+label);}
SqliteConnection Open(string path){var db=new SqliteConnection("Data Source="+path);db.Open();return db;}
object? Scalar(SqliteConnection db,string sql){using var c=db.CreateCommand();c.CommandText=sql;return c.ExecuteScalar();}
void Execute(SqliteConnection db,string sql){using var c=db.CreateCommand();c.CommandText=sql;c.ExecuteNonQuery();}
var fixture=Path.Combine(Directory.GetCurrentDirectory(),".evaluation","metadata-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(fixture);var root=Path.Combine(fixture,"library");Directory.CreateDirectory(root);
var path=Path.Combine(root,"planet.txt");File.WriteAllText(path,"planeta observado");
var database=Path.Combine(fixture,"index.sqlite");var store=new IndexStore(database);
await MetadataRingChecks.Run(fixture,Check);
await store.IndexMetadataAsync([root],null,CancellationToken.None);
while(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
var doc=store.Documents().Single();var scope=store.CreateSemanticEligibility();
Check(scope.Documents.Single()==doc&&scope.CanAdmit(path),"query snapshot preserves exact document signature and validates live path");
using(var db=Open(database))
{
    Check(Convert.ToInt32(Scalar(db,"SELECT body_chars=length(body) AND body_has_text=(length(trim(body))>0) FROM files"))==1,"insert bookkeeping matches SQLite text semantics");
    Execute(db,"UPDATE files SET body='  🪐 planeta  ',body_version=body_version+1,content_epoch=content_epoch+1");
    Check(Convert.ToInt32(Scalar(db,"SELECT body_chars=length(body) AND body_has_text=1 FROM files"))==1,"external body UPDATE maintains metadata atomically");
    var changed=store.Documents().Single();
    Check(changed.ContentVersion==doc.ContentVersion+1&&changed.RevisionEpoch==doc.RevisionEpoch+1&&changed.Title==doc.Title,"versions epoch and title remain authoritative");
    Check(!store.IsCurrent(doc)&&store.IsCurrent(changed),"final current check rejects catalog change after query snapshot");
    Execute(db,"BEGIN; UPDATE files SET body=''; ROLLBACK;");
    Check(store.Documents().Count==1,"body and metadata roll back together");
    Execute(db,"UPDATE files SET body='   '");Check(store.Documents().Count==0,"space-only body excluded exactly as legacy trim");
    Execute(db,"UPDATE files SET body=char(9)");Check(store.Documents().Count==0,"tab-only body is not an embedding task");
    Execute(db,"UPDATE files SET body=char(10,13,160,8232,12288)");Check(store.Documents().Count==0,"Unicode whitespace-only body is excluded without rewriting source text");
    Execute(db,"UPDATE files SET body='a'||char(0)||'unread suffix'");Check(store.Documents().Single().Characters==1,"embedded NUL preserves SQLite length semantics");
    Execute(db,"UPDATE files SET body='planeta';");
    Execute(db,"INSERT INTO search(search,rank) VALUES('integrity-check',1)");checks++;Console.WriteLine("PASS FTS integrity after metadata triggers and external writes");
    Execute(db,"UPDATE files SET body_stamp=-1");Check(store.CreateSemanticEligibility().Documents.Count==0,"pending bodies cannot enter eligibility snapshot");
    Execute(db,"UPDATE files SET body_stamp=stamp");
    var before=Convert.ToInt64(Scalar(db,"SELECT total_changes()"));Execute(db,"UPDATE files SET body_chars=body_chars");
    Check(Convert.ToInt64(Scalar(db,"SELECT total_changes()"))-before==1,"metadata update never wakes FTS update trigger");
}
scope=store.CreateSemanticEligibility();
using(var locked=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None))Check(!scope.CanAdmit(path),"fresh permission handle rejects locked candidate");
if(OperatingSystem.IsWindows())
{
    var stamp=File.GetLastWriteTimeUtc(path);var replacement=Path.Combine(root,"replacement.txt");File.WriteAllText(replacement,File.ReadAllText(path));File.SetLastWriteTimeUtc(replacement,stamp);File.Move(replacement,path,true);
    Check(!scope.CanAdmit(path),"replaced native identity rejected despite same stamp and byte length");
}
File.AppendAllText(path," changed");Check(!scope.CanAdmit(path),"live file change rejected without a per-candidate database query");
await store.IndexMetadataAsync([root],null,CancellationToken.None);while(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}scope=store.CreateSemanticEligibility();
var excluded=new IndexStore(database);excluded.ConfigureAccess([root],[path]);Check(!excluded.CreateSemanticEligibility().CanAdmit(path),"query-scoped policy respects exclusions");
File.Delete(path);Check(!scope.CanAdmit(path),"deleted candidate rejected even after snapshot created");

// A legacy database has neither metadata columns nor modern narrow FTS trigger.
var legacy=Path.Combine(fixture,"legacy.sqlite");
using(var db=Open(legacy))Execute(db,"CREATE TABLE files(id INTEGER PRIMARY KEY,path TEXT NOT NULL UNIQUE COLLATE NOCASE,name TEXT NOT NULL,root TEXT NOT NULL,stamp INTEGER NOT NULL,bytes INTEGER NOT NULL,body TEXT NOT NULL); INSERT INTO files VALUES(1,'legacy','Legacy title','root',42,9,'  🪐 planeta  ')");
var upgraded=new IndexStore(legacy);var upgradedDoc=upgraded.Documents().Single();
Check(upgradedDoc.Characters==13&&upgradedDoc.Title=="Legacy title"&&upgradedDoc.ContentVersion==0&&upgradedDoc.RevisionEpoch==0,"legacy backfill preserves codepoint count title and zero-version signatures");
Check(new IndexStore(legacy).Documents().Single()==upgradedDoc,"reopening migration is idempotent");
using(var db=Open(legacy))Execute(db,"INSERT INTO search(search) VALUES('rebuild'); DROP TRIGGER files_body_metadata_ai; CREATE TRIGGER files_body_metadata_ai AFTER INSERT ON files BEGIN UPDATE files SET body_has_text=1 WHERE id=new.id; END; UPDATE files SET body=char(10); UPDATE files SET body_has_text=1");
var repairedBlank=new IndexStore(legacy);Check(repairedBlank.Documents().Count==0,"one-time upgrade removes old newline-only eligibility");
using(var db=Open(legacy))Check(Convert.ToInt64(Scalar(db,"SELECT body=char(10) AND stamp=42 AND body_version=0 AND content_epoch=0 FROM files"))==1,"blank eligibility upgrade preserves body and source signatures");
Console.WriteLine($"{checks} checks passed. Fixture: {fixture}");

if(args.Length==2&&args[0]=="--benchmark-copy")
{
    var copied=Path.Combine(fixture,"real-copy.sqlite");File.Copy(args[1],copied);
    long rows,characters;var legacyMs=new List<double>();
    using(var db=Open(copied))
    {
        rows=Convert.ToInt64(Scalar(db,"SELECT count(*) FROM files"));characters=Convert.ToInt64(Scalar(db,"SELECT sum(length(body)) FROM files"));
        for(int pass=0;pass<3;pass++)
        {
            var timer=Stopwatch.StartNew();using var c=db.CreateCommand();c.CommandText="SELECT path,name,root,stamp,bytes,length(body),body_version,content_epoch FROM files WHERE length(trim(body))>0 ORDER BY root,name";
            using var r=c.ExecuteReader();while(r.Read()){}legacyMs.Add(timer.Elapsed.TotalMilliseconds);
        }
    }
    var migration=Stopwatch.StartNew();var real=new IndexStore(copied);migration.Stop();
    var metadataMs=new List<double>();var eligibilityMs=new List<double>();int documents=0;
    for(int pass=0;pass<3;pass++)
    {
        var timer=Stopwatch.StartNew();documents=real.Documents().Count;metadataMs.Add(timer.Elapsed.TotalMilliseconds);
        timer.Restart();var e=real.CreateSemanticEligibility();eligibilityMs.Add(timer.Elapsed.TotalMilliseconds);
    }
    var report=new{source=args[1],copy=copied,rows,characters,documents,legacyMs,metadataMs,eligibilityMs,migrationMs=migration.Elapsed.TotalMilliseconds};
    var json=JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true});File.WriteAllText(Path.Combine(fixture,"metadata-benchmark.json"),json);Console.WriteLine(json);
}
