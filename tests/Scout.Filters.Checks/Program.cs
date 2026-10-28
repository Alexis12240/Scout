using System.Globalization;
using Microsoft.Data.Sqlite;
using Scout.Core;
int checks=0;
void Check(bool condition,string label){if(!condition)throw new Exception(label);checks++;Console.WriteLine("PASS "+label);}
long At(int year,int month,int day,int hour=0,int minute=0,int second=0)=>new DateTime(year,month,day,hour,minute,second,DateTimeKind.Utc).Ticks;
SearchQuery Q(string value)=>SearchQuery.Parse(value);
bool M(string value,long stamp,long bytes=1024)=>Q(value).Matches("/fixture/report.pdf",stamp,bytes);
var query=Q("tipo:pdf en:projects fecha:2026-10-27 tamaño:>=1,5MiB presupuesto anual");
Check(query.Text=="presupuesto anual"&&query.HasMetadataFilters&&query.Filters.Count==5,"structured filters leave only document words in encoder text while composing existing filters");
Check(query.Matches("/fixture/projects/report.pdf",At(2026,10,27,15),1572864)&&!query.Matches("/fixture/projects/report.pdf",At(2026,10,27,15),1572863),"Spanish size decimal comma and UTC date compose with extension and root segment filters");
Check(M("date:2026-10-27",At(2026,10,27))&&M("date:2026-10-27",At(2026,10,28)-1)&&!M("date:2026-10-27",At(2026,10,28)),"exact date includes every tick of its UTC day and excludes the next day");
Check(!M("after:2026-10-27",At(2026,10,27,23,59,59))&&M("after:2026-10-27",At(2026,10,28)),"after excludes the named UTC day rather than making a locale-dependent time assumption");
Check(M("antes:2026-10-27",At(2026,10,27)-1)&&!M("antes:2026-10-27",At(2026,10,27)),"before excludes the named UTC day with a strict upper boundary");
Check(M("modified:>=2026-10-27",At(2026,10,27))&&!M("modified:>2026-10-27",At(2026,10,27))&&M("modified:>2026-10-27",At(2026,10,28)),"modified greater-than comparators distinguish a whole excluded day from inclusive midnight");
Check(M("modificada:<=2026-10-27",At(2026,10,28)-1)&&!M("modified:<2026-10-27",At(2026,10,27)),"modified less-than comparators preserve exact end-of-day and start-of-day semantics");
Check(M("date:2024-02-29",At(2024,2,29))&&Q("date:2023-02-29").Text=="date:2023-02-29","leap-day validation preserves an invalid calendar date as literal text");
Check(M("date:9999-12-31",DateTime.MaxValue.Ticks)&&M("date:0001-01-01",DateTime.MinValue.Ticks),"minimum and maximum calendar dates do not overflow when creating an exclusive day boundary");
Check(!M("after:9999-12-31",DateTime.MaxValue.Ticks)&&!M("before:0001-01-01",DateTime.MinValue.Ticks),"impossible open date ranges match no valid metadata stamp");
Check(M("size:1KB",At(2026,1,1),1000)&&M("size:1KiB",At(2026,1,1),1024)&&!M("size:1KB",At(2026,1,1),1024),"decimal KB and binary KiB have explicit different byte meanings");
Check(M("minsize:1.5MB maxsize:2MB",At(2026,1,1),1500000)&&M("tammin:1.5MB tammax:2MB",At(2026,1,1),2000000),"minimum and maximum size aliases are inclusive and accept exact decimal byte values");
Check(!M("size:>10B",At(2026,1,1),10)&&M("size:>10B",At(2026,1,1),11)&&!M("size:<10B",At(2026,1,1),10),"strict size comparisons do not round away byte boundaries");
Check(M("size:0",At(2026,1,1),0)&&!M("size:0",At(2026,1,1),-1),"zero-byte files remain queryable while invalid negative sizes cannot satisfy filters");
foreach(string bad in new[]{"size:-1MB","size:1.1B","size:1e6","size:1,000.5MB","size:9223372036854775808B","size:999999999999999999999999999999999TB","date:27/10/2026","date:2026-13-01","after:>=2026-10-27","minsize:>1KB","modified:tomorrow"})
    Check(Q(bad).Filters.Count==0&&Q(bad).Text==bad,"invalid value is retained literally: "+bad);
Check(!M("minsize:2KB maxsize:1KB",At(2026,1,1),1500)&&!M("after:2026-10-27 before:2026-10-26",At(2026,10,27)),"contradictory filters intersect instead of the last value silently replacing an earlier constraint");
Check(Q("\"date:2026-10-27\" author:Ana").Filters.Count==0&&Q("\"date:2026-10-27\" author:Ana").Text=="\"date:2026-10-27\" author:Ana","fully quoted and unknown prefixes remain literal");
Check(Q("code: retry ext:cs in:source").CodeOnly&&Q("code: retry ext:cs in:source").Matches("/fixture/source/test.cs"),"legacy code extension and folder syntax keeps its existing meaning");
Check(Q("date:2026-10-27").Matches("/fixture/report.pdf")&&!Q("date:2026-10-27").MatchesMetadata(At(2020,1,1),0),"path-only callers do not falsely reject a file merely because date metadata has not been supplied");
var originalCulture=CultureInfo.CurrentCulture;var originalUi=CultureInfo.CurrentUICulture;
try
{
    CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("ar-SA");CultureInfo.CurrentUICulture=CultureInfo.GetCultureInfo("es-MX");
    Check(M("fecha:2026-10-27 tamaño:1,5MB",At(2026,10,27),1500000),"Gregorian ISO dates and size interpretation do not change with the system culture or calendar");
}
finally{CultureInfo.CurrentCulture=originalCulture;CultureInfo.CurrentUICulture=originalUi;}
var malformed=new SearchQuery("",[new("size-min","not-number")]);
Check(!malformed.MatchesMetadata(At(2026,1,1),100),"programmatically malformed canonical metadata filters fail closed");
using(var database=new SqliteConnection("Data Source=:memory:"))
{
    database.Open();var mutable=new List<SearchFilter>{new("size-min","100")};IndexStore.RegisterStructuredFilter(database,new("",mutable));mutable.Clear();mutable.Add(new("size-min","99999"));
    using var command=database.CreateCommand();command.CommandText="SELECT scout_filter('/fixture/a.txt',0,100),scout_filter('/fixture/a.txt',0,99)";using var reader=command.ExecuteReader();reader.Read();
    Check(reader.GetInt32(0)==1&&reader.GetInt32(1)==0,"active SQLite filter owns an immutable snapshot of the caller's filter list");
}
string folder=Path.Combine(Path.GetTempPath(),"scout-filter-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
try
{
    var index=new IndexStore(Path.Combine(folder,"index.sqlite"));index.ConfigureAccess([folder]);
    using(var database=new SqliteConnection("Data Source="+index.DatabasePath))
    {
        database.Open();using var transaction=database.BeginTransaction();using var insert=database.CreateCommand();insert.Transaction=transaction;
        insert.CommandText="INSERT INTO files(path,name,root,stamp,bytes,body,body_stamp,body_version,extension) VALUES($path,$name,$root,$stamp,$bytes,'needle control phrase',$stamp,1,'.txt')";
        insert.Parameters.Add("$path",SqliteType.Text);insert.Parameters.Add("$name",SqliteType.Text);insert.Parameters.AddWithValue("$root",folder);insert.Parameters.Add("$stamp",SqliteType.Integer);insert.Parameters.Add("$bytes",SqliteType.Integer);
        for(int i=0;i<153;i++)
        {
            bool eligible=i>=150;string name=$"record-{(eligible?'z':'a')}-{i:D3}.txt",path=Path.Combine(folder,name);File.WriteAllText(path,new string('x',eligible?32:4));
            long stamp=eligible?At(2026,10,27):At(2020,1,1);File.SetLastWriteTimeUtc(path,new DateTime(stamp,DateTimeKind.Utc));
            insert.Parameters["$path"].Value=path;insert.Parameters["$name"].Value=name;insert.Parameters["$stamp"].Value=stamp;insert.Parameters["$bytes"].Value=eligible?32L:4L;insert.ExecuteNonQuery();
        }
        transaction.Commit();
    }
    var filter=Q("modified:>=2026-10-01 size:>=16B");
    var names=index.SearchNames("record",filter:filter);
    Check(names.Count==3&&names.All(h=>h.Title.StartsWith("record-z-",StringComparison.Ordinal)),"production name search applies metadata filters before its eighty-document result budget");
    var content=index.SearchContent("needle control phrase",filter:filter);
    Check(content.Count==3&&content.All(h=>h.Title.StartsWith("record-z-",StringComparison.Ordinal)),"production phrase and body retrieval retain late eligible rows beyond one hundred ineligible matches");
    Check(index.SearchNames("",filter:filter).Count==3,"metadata-only queries enter the production extension/catalogue route without requiring a text token");
    Check(index.SearchNames("record",filter:Q("type:pdf modified:>=2026-10-01")).Count==0,"production SQL intersects path type filters with date filters");
    using var cancellation=new CancellationTokenSource();cancellation.Cancel();bool stopped=false;try{index.SearchNames("record",token:cancellation.Token,filter:filter);}catch(OperationCanceledException){stopped=true;}
    Check(stopped,"cancelled filtered search cannot publish cached eligible names");
}
finally{SqliteConnection.ClearAllPools();Directory.Delete(folder,true);}
Console.WriteLine($"{checks} structured filter checks passed; temporary catalogue only, no model or Windows acceptance.");
