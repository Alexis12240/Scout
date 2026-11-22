using Scout.Core;
using Microsoft.Data.Sqlite;

int checks=0;
void Check(bool value,string name){if(!value)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
string folder=Path.Combine(Path.GetTempPath(),"scout-query-affinity-"+Guid.NewGuid().ToString("N")),root=Path.Combine(folder,"files");Directory.CreateDirectory(root);
var clock=new Clock();
void Sql(string file,string sql)
{using var db=new SqliteConnection("Data Source="+file);db.Open();using var c=db.CreateCommand();c.CommandText=sql;c.ExecuteNonQuery();}
try
{
    string[] paths=Enumerable.Range(0,12).Select(i=>Path.Combine(root,$"document-{i:D2}.txt")).ToArray();foreach(string file in paths)File.WriteAllText(file,"neutral fixture "+Path.GetFileName(file));
    var index=new IndexStore(Path.Combine(folder,"catalog.sqlite"));index.ConfigureAccess([root]);await index.IndexMetadataAsync([root],null,default);while(await index.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
    string database=Path.Combine(folder,"query-affinity.sqlite");var affinity=new QueryAffinityStore(database,clock);
    Hit H(int i,string? title=null,string preview="",bool phrase=false)=>new(title??Path.GetFileName(paths[i]),paths[i],root,preview,"Archivo"){PhraseMatch=phrase};
    var hits=new[]{H(0),H(1),H(2),H(3)};
    Check(!affinity.RecordSelection("presupuesto",index,paths[2],false)&&affinity.Count==0,"click without a successful open never records query preferences");
    Check(affinity.RecordSelection("presupuesto",index,paths[2],true)&&affinity.Count==1,"successful authorized file open stores one revision-bound local preference");
    var ordered=affinity.Reorder("presupuesto",index,hits);
    Check(ordered.Select(h=>h.Path).SequenceEqual(new[]{paths[0],paths[2],paths[1],paths[3]}),"first preference makes a small adjacent promotion without replacing retrieval rank wholesale");
    Check(affinity.Reorder("PRESUPUESTO",index,hits).SequenceEqual(ordered)&&affinity.Reorder("  presupuesto \t",index,hits).SequenceEqual(ordered),"normalization equates casing and whitespace while keeping one explicit query intent");
    Check(affinity.Reorder("contrato",index,hits).SequenceEqual(hits),"selection does not promote the file for an unrelated query");
    var unrelated = affinity.Reorder("sin coincidencias", index, hits);
    Check(!ReferenceEquals(unrelated, hits) && unrelated.SequenceEqual(hits), "zero-affinity fast path returns an independent copy in original order");
    Check(affinity.Reorder("presupuesto",index,[H(0),H(1)]).Select(h=>h.Path).SequenceEqual(new[]{paths[0],paths[1]}),"a remembered path absent from current eligible hits is never inserted");
    for(int i=0;i<20;i++)affinity.RecordSelection("presupuesto",index,paths[3],true);
    Check(affinity.Reorder("presupuesto",index,[H(0),H(1),H(2),H(3)]).ToList().FindIndex(h=>h.Path==paths[3])>=1,"even repeated selections cannot promote by more than two positions");
    var exact=new[]{H(0,"presupuesto"),H(1),H(3)};
    Check(affinity.Reorder("presupuesto",index,exact).First()==exact[0],"learned preference never crosses an exact-name result");
    var phrase=new[]{H(0,preview:"evidence",phrase:true),H(1),H(3)};
    Check(affinity.Reorder("presupuesto",index,phrase).First()==phrase[0],"verified lexical phrase remains an immovable evidence barrier");
    for(int i=0;i<4;i++)affinity.RecordSelection("control recursos",index,paths[3],true);
    var coverage=new[]{H(0,preview:"Control de recursos"),H(1),H(3)};
    Check(affinity.Reorder("control recursos",index,coverage).First()==coverage[0],"complete meaningful query evidence cannot be displaced by local preferences");
    var duplicate=new[]{H(0),H(2),H(2)};var dup=affinity.Reorder("presupuesto",index,duplicate);
    Check(dup.Count==duplicate.Length&&dup.GroupBy(h=>h.Path).All(g=>g.Count()==duplicate.Count(h=>h.Path==g.Key)),"reranking preserves duplicate input multiplicities rather than inventing or dropping results");
    index.ConfigureAccess([root],[paths[3]]);
    Check(!affinity.RecordSelection("secret",index,paths[3],true),"current exclusion blocks learning even if caller reports a successful earlier open");
    Check(affinity.Reorder("control recursos",index,new[]{H(0),H(1),H(3)}).Select(h=>h.Path).SequenceEqual(new[]{paths[0],paths[1],paths[3]}),"excluded stale selections cannot influence even a caller-provided candidate list");
    index.ConfigureAccess([root],[]);
    affinity.Clear();affinity.RecordSelection("revision",index,paths[2],true);
    Sql(index.DatabasePath,"UPDATE files SET content_epoch=content_epoch+1 WHERE name='document-02.txt'");
    Check(affinity.Reorder("revision",index,hits).SequenceEqual(hits),"same-size same-date epoch change rejects preference belonging to an obsolete source revision");
    affinity.RecordSelection("revision",index,paths[2],true);
    Check(affinity.Reorder("revision",index,hits)[1].Path==paths[2],"opening the newly verified revision can establish its own preference");
    Sql(database,"UPDATE query_affinity SET file_id='recycled-native-id' WHERE query='REVISION'");
    Check(affinity.Reorder("revision",index,hits).SequenceEqual(hits),"a mismatched physical instance cannot inherit a preference through its reused path");
    affinity.RecordSelection("scope",index,paths[2],true);
    var other=new IndexStore(Path.Combine(folder,"other-catalog.sqlite"));other.ConfigureAccess([root]);await other.IndexMetadataAsync([root],null,default);while(await other.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
    Check(affinity.Reorder("scope",other,hits).SequenceEqual(hits)&&affinity.ForgetQuery("scope",other)==0,"catalogue scopes cannot read or forget another catalogue's learned associations");
    Sql(index.DatabasePath,"UPDATE catalog_metadata_generation SET identity='recreated-catalogue'");
    Check(affinity.Reorder("scope",index,hits).SequenceEqual(hits),"recreated catalogue does not inherit preferences from a prior catalogue at the same database path");
    affinity.Clear();affinity.RecordSelection("año",index,paths[2],true);
    Check(affinity.Reorder("ano",index,hits).SequenceEqual(hits),"normalization preserves meaningful accents instead of learning across different Spanish words");
    Check(affinity.ForgetQuery("AÑO",index)==1&&affinity.Count==0,"forget query removes only its normalized association atomically");
    affinity.RecordSelection("prune",index,paths[2],true);clock.Advance(TimeSpan.FromDays(15));
    Check(affinity.Reorder("prune",index,hits).SequenceEqual(hits),"weak learned preferences decay naturally instead of persisting as permanent ranking overrides");
    clock.Advance(TimeSpan.FromDays(76));Check(affinity.Prune()==1&&affinity.Count==0,"expired query preferences are removed by explicit retention maintenance");
    for(int i=0;i<12;i++){clock.Advance(TimeSpan.FromSeconds(1));affinity.RecordSelection("bounded",index,paths[i],true);}
    Check(affinity.Count==8,"one query retains at most eight associations");
    var batchTargets=index.CaptureAffinityTargets([paths[4],paths[6],Path.Combine(root,"missing.txt"),paths[6]],default);
    Check(batchTargets.Count==2&&batchTargets.ContainsKey(paths[4])&&batchTargets.ContainsKey(paths[6]),"batch CaptureAffinityTargets resolves multiple valid paths in one call and omits missing paths");
    var batchHits=new[]{H(0),H(1),H(2),H(3),H(6),H(8)};
    var batchReordered=affinity.Reorder("bounded",index,batchHits);
    Check(batchReordered.Select(h=>h.Path).ToList().FindIndex(p=>p==paths[6])<4,"Reorder uses batch affinity targets to promote multiple bound results");
    affinity.Clear();var limited=new QueryAffinityStore(database,clock,4);
    for(int i=0;i<8;i++){clock.Advance(TimeSpan.FromSeconds(1));limited.RecordSelection("query "+i,index,paths[i],true);}
    Check(limited.Count==4,"global retention limits private history across distinct queries");
    Check(limited.ForgetQuery("query 0",index)==0&&limited.ForgetQuery("query 7",index)==1,"bounded pruning retains the newest selections deterministically");
    limited.Clear();limited.RecordSelection("valid",index,paths[1],true);
    Sql(database,"CREATE TRIGGER reject_learning BEFORE INSERT ON query_affinity BEGIN SELECT RAISE(ABORT,'fixture'); END");
    bool failed=false;try{limited.RecordSelection("failed",index,paths[2],true);}catch(SqliteException){failed=true;}
    Check(failed&&limited.Count==1,"failed affinity transaction preserves existing preferences without reporting false success");
    Sql(database,"DROP TRIGGER reject_learning");
    Check(limited.RecordSelection("recovered",index,paths[2],true),"later affinity transaction can recover after storage failure");
    int count=limited.Count;
    Check(!limited.RecordSelection(new string('a',257),index,paths[2],true)&&!limited.RecordSelection("\0bad",index,paths[2],true)&&!limited.RecordSelection(" ",index,paths[2],true)&&limited.Count==count,"unbounded empty or control-character queries are not persisted");
    using var stop=new CancellationTokenSource();stop.Cancel();bool cancelled=false;
    try{limited.RecordSelection("cancelled",index,paths[2],true,stop.Token);}catch(OperationCanceledException){cancelled=true;}
    Check(cancelled&&limited.Count==count,"cancelled selection cannot mutate local query history");
    limited.Clear();Check(limited.Count==0&&index.Count()==12,"clear forgets all query history without touching catalogue files or documents");
    Console.WriteLine($"{checks} query-affinity checks passed; temporary SQLite only, no model or Windows acceptance.");
}
finally{SqliteConnection.ClearAllPools();Directory.Delete(folder,true);}
sealed class Clock:TimeProvider
{
    DateTimeOffset current=new(2026,10,27,12,0,0,TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow()=>current;
    public void Advance(TimeSpan value)=>current=current.Add(value);
}
