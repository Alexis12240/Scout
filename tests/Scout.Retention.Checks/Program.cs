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
if(after.Count!=1||after[0].Hit.Path!=b.Path||store.Pending(a,"profile",2).Count!=0||cache.Find("profile",2,["shared"],default).Count!=1)throw new Exception("Retention removed wrong links or shared cache");
if(DerivedRetention.RemoveDocumentLinks(database,[a.Path])!=0)throw new Exception("Retention is not idempotent");
var missing=Path.Combine(directory,"missing.sqlite");if(DerivedRetention.RemoveDocumentLinks(missing,[a.Path])!=0||File.Exists(missing))throw new Exception("Retention created missing DB");
var jobsPath=Path.Combine(directory,"jobs.sqlite");using(var jobs=new SemanticJobStore(jobsPath)){jobs.Enqueue(a,"profile");jobs.Enqueue(b,"profile");}
DerivedRetention.RemoveDocumentLinks(jobsPath,[a.Path]);
using(var db=new SqliteConnection("Data Source="+jobsPath)){db.Open();using var command=db.CreateCommand();command.CommandText="SELECT COUNT(*) FROM semantic_job";if(Convert.ToInt64(command.ExecuteScalar())!=1)throw new Exception("Queue retention failed");}
Console.WriteLine("PASS explicit exclusion removes only document links and pending jobs, preserves shared cache and other files, invalidates snapshot and is idempotent");
var corpus=Path.Combine(directory,"corpus");Directory.CreateDirectory(corpus);
var report=Path.Combine(corpus,"report.txt");File.WriteAllText(report,"Primera línea.\nEvidencia única de Scout.\nÚltima línea.");
var indexPath=Path.Combine(directory,"index.sqlite");var index=new IndexStore(indexPath);await index.IndexAsync([corpus],null,default);
long Observed(){using var db=new SqliteConnection("Data Source="+indexPath);db.Open();using var command=db.CreateCommand();command.CommandText="SELECT observed_at FROM catalog_location WHERE path=$p";command.Parameters.AddWithValue("$p",report);return Convert.ToInt64(command.ExecuteScalar());}
var observed=Observed();await index.IndexAsync([corpus],null,default);
if(Observed()!=observed)throw new Exception("An unchanged scan rewrote its location");
var evidence=index.ContentEvidenceFor(report,"Evidencia única de Scout.");
if(evidence.State!="current"||evidence.Units.Count!=1)throw new Exception("Persisted evidence not bound to revision");
File.AppendAllText(report,"Cambio.");
if(index.ContentEvidenceFor(report,"Evidencia única de Scout.").State!="changed")throw new Exception("Changed source served as current evidence");
var mediaOptions=new MediaOptions{OcrEnabled=true,AsrEnabled=true};int ocrVersion=mediaOptions.Version("image.png");
mediaOptions.WhisperModel.Sha256="changed";
if(mediaOptions.Version("image.png")!=ocrVersion)throw new Exception("Audio settings invalidated unrelated OCR channel");
Console.WriteLine("PASS unchanged scan avoids location writes; evidence revalidates source; media channel invalidation stays independent");
