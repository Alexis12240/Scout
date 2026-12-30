using System.Globalization;
using Microsoft.Data.Sqlite;
using Scout.Core;
int checks=0;
void Check(bool condition,string label){if(!condition)throw new Exception(label);checks++;Console.WriteLine("PASS "+label);}
long At(int year,int month,int day,int hour=0,int minute=0,int second=0)=>new DateTime(year,month,day,hour,minute,second,DateTimeKind.Utc).Ticks;
SearchQuery Q(string value)=>SearchQuery.Parse(value,DateTime.UtcNow,TimeZoneInfo.Utc);
bool M(string value,long stamp,long bytes=1024)=>Q(value).Matches("/fixture/report.pdf",stamp,bytes);
// Eight in the evening of December 30 in Mexico City is already December 31 in UTC.
var mexico=TimeZoneInfo.CreateCustomTimeZone("mexico-fixture",TimeSpan.FromHours(-6),null,null);
SearchQuery Evening(string value)=>SearchQuery.Parse(value,new DateTime(2026,12,31,2,0,0,DateTimeKind.Utc),mexico);
bool E(string value,long stamp)=>Evening(value).Matches("/fixture/report.pdf",stamp,1024);
foreach(string today in new[]{"date:today","archivos de hoy","pdf de hoy"})
    Check(E(today,At(2026,12,30,16))&&E(today,At(2026,12,31,1))&&!E(today,At(2026,12,30,5)),"in the evening, today is still the day of the user: "+today);
Check(E("archivos de ayer",At(2026,12,30,3))&&!E("archivos de ayer",At(2026,12,30,16)),"yesterday ends at the midnight of the user");
Check(E("date:2026-12-30",At(2026,12,31,5))&&!E("date:2026-12-30",At(2026,12,31,6)),"a written date is a day of the user too");
Check(Evening("contrato").Text=="contrato"&&!Evening("contrato").HasMetadataFilters,"a search without dates does not change");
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
var fixedToday = new DateOnly(2026, 10, 28);
SearchQuery FixedQ(string value) => SearchQuery.Parse(value, fixedToday);
bool FixedMatches(string value, string path, long stamp, long bytes = 1024) => FixedQ(value).Matches(path, stamp, bytes);
Check(
    FixedMatches("date:hoy", "/fixture/a.pdf", At(2026, 10, 28, 12))
    && !FixedMatches("date:hoy", "/fixture/a.pdf", At(2026, 10, 27, 23, 59, 59))
    && FixedMatches("fecha:today", "/fixture/a.pdf", At(2026, 10, 28, 23, 59, 59))
    && !FixedMatches("fecha:today", "/fixture/a.pdf", At(2026, 10, 29, 0, 0, 0)),
    "structured relative today filter spans only the fixed UTC day in Spanish and English");
Check(
    FixedMatches("fecha:ayer", "/fixture/a.pdf", At(2026, 10, 27, 0))
    && FixedMatches("date:yesterday", "/fixture/a.pdf", At(2026, 10, 27, 23, 59, 59))
    && !FixedMatches("date:yesterday", "/fixture/a.pdf", At(2026, 10, 28, 0))
    && FixedMatches("fecha:anteayer", "/fixture/a.pdf", At(2026, 10, 26, 12)),
    "structured relative yesterday and day-before-yesterday filters use fixed UTC day bounds");
Check(
    FixedMatches("after:last-week", "/fixture/a.pdf", At(2026, 10, 26, 0))
    && !FixedMatches("after:last-week", "/fixture/a.pdf", At(2026, 10, 25, 23, 59, 59)),
    "after:last-week begins at the start of the current ISO UTC week");
Check(
    FixedMatches("despues:hace-7-dias", "/fixture/a.pdf", At(2026, 10, 22, 0))
    && !FixedMatches("despues:hace-7-dias", "/fixture/a.pdf", At(2026, 10, 21, 23, 59, 59)),
    "despues:hace-7-dias excludes the day seven days before fixedToday");
Check(
    FixedMatches("modified:this-month", "/fixture/a.pdf", At(2026, 10, 1, 0))
    && FixedMatches("modificado:este-mes", "/fixture/a.pdf", At(2026, 10, 31, 23, 59, 59))
    && !FixedMatches("modificado:este-mes", "/fixture/a.pdf", At(2026, 11, 1, 0)),
    "this-month and este-mes cover the full UTC calendar month");
Check(
    FixedMatches("modified:>=last-month", "/fixture/a.pdf", At(2026, 9, 1, 0))
    && !FixedMatches("modified:>=last-month", "/fixture/a.pdf", At(2026, 8, 31, 23, 59, 59))
    && FixedMatches("before:this-week", "/fixture/a.pdf", At(2026, 10, 25, 23, 59, 59))
    && !FixedMatches("before:this-week", "/fixture/a.pdf", At(2026, 10, 26, 0)),
    "structured comparators compose with relative week and month ranges");
Check(
    FixedMatches("modified:ultimos-7-dias", "/fixture/a.pdf", At(2026, 10, 22, 0))
    && !FixedMatches("modified:ultimos-7-dias", "/fixture/a.pdf", At(2026, 10, 21, 23, 59, 59))
    && FixedMatches("date:last-7-days", "/fixture/a.pdf", At(2026, 10, 28, 23, 59, 59))
    && FixedMatches("fecha:este-año", "/fixture/a.pdf", At(2026, 1, 1, 0))
    && FixedMatches("modified:last-year", "/fixture/a.pdf", At(2025, 12, 31, 23, 59, 59)),
    "structured last-N-days and year relative filters honor UTC bounds");
foreach (string literalBad in new[] { "fecha:\"ayer\"", "\"date:hoy\"", "date:hace-0-dias", "date:ultimos-9999-dias", "modified:tomorrow" })
{
    var parsedBad = FixedQ(literalBad);
    Check(parsedBad.Filters.Count == 0 && parsedBad.Text == literalBad, "quoted or invalid relative filter remains literal: " + literalBad);
}

var pdfLastWeek = FixedQ("pdf de la semana pasada");
Check(
    pdfLastWeek.Text == ""
    && pdfLastWeek.Matches("/fixture/informe.pdf", At(2026, 10, 19, 0), 10)
    && pdfLastWeek.Matches("/fixture/informe.pdf", At(2026, 10, 25, 23, 59, 59), 10)
    && !pdfLastWeek.Matches("/fixture/informe.pdf", At(2026, 10, 26, 0), 10)
    && !pdfLastWeek.Matches("/fixture/informe.txt", At(2026, 10, 22, 0), 10),
    "Spotlight ES 'pdf de la semana pasada' parses type:pdf and last-week UTC bounds");

var docsYesterday = FixedQ("documentos de ayer");
Check(
    docsYesterday.Text == ""
    && docsYesterday.Matches("/fixture/contrato.docx", At(2026, 10, 27, 10), 10)
    && !docsYesterday.Matches("/fixture/foto.png", At(2026, 10, 27, 10), 10)
    && !docsYesterday.Matches("/fixture/contrato.docx", At(2026, 10, 28, 0), 10),
    "Spotlight ES 'documentos de ayer' parses type:document and yesterday");

var codeToday = FixedQ("código de hoy");
Check(
    codeToday.Text == ""
    && codeToday.CodeOnly
    && codeToday.Matches("/fixture/program.cs", At(2026, 10, 28, 9), 10)
    && !codeToday.Matches("/fixture/program.cs", At(2026, 10, 27, 23), 10),
    "Spotlight ES 'código de hoy' parses type:code and today");

var filesThisMonth = FixedQ("archivos de este mes");
Check(
    filesThisMonth.Text == ""
    && filesThisMonth.Target == "files"
    && filesThisMonth.Matches("/fixture/cualquiera.bin", At(2026, 10, 1, 0), 10)
    && !filesThisMonth.Matches("/fixture/cualquiera.bin", At(2026, 9, 30, 23, 59, 59), 10),
    "Spotlight ES 'archivos de este mes' targets files within the current UTC month");

var imagesLast7Days = FixedQ("imágenes de los últimos 7 días");
Check(
    imagesLast7Days.Text == ""
    && imagesLast7Days.Matches("/fixture/captura.png", At(2026, 10, 22, 0), 10)
    && imagesLast7Days.Matches("/fixture/captura.png", At(2026, 10, 28, 20), 10)
    && !imagesLast7Days.Matches("/fixture/captura.png", At(2026, 10, 21, 23, 59, 59), 10)
    && !imagesLast7Days.Matches("/fixture/doc.pdf", At(2026, 10, 28, 20), 10),
    "Spotlight ES 'imágenes de los últimos 7 días' parses type:image and 7-day UTC window");

var enPdfsLastWeek = FixedQ("pdfs from last week");
Check(
    enPdfsLastWeek.Text == ""
    && enPdfsLastWeek.Matches("/fixture/a.pdf", At(2026, 10, 20, 12), 10)
    && !enPdfsLastWeek.Matches("/fixture/a.pdf", At(2026, 10, 26, 0), 10),
    "Spotlight EN 'pdfs from last week' parses type:pdf and last-week");

var enFilesYesterday = FixedQ("files from yesterday");
Check(
    enFilesYesterday.Text == ""
    && enFilesYesterday.Target == "files"
    && enFilesYesterday.Matches("/fixture/any.dat", At(2026, 10, 27, 15), 10)
    && !enFilesYesterday.Matches("/fixture/any.dat", At(2026, 10, 28, 0), 10),
    "Spotlight EN 'files from yesterday' targets files modified yesterday");

var enDocsToday = FixedQ("documents modified today");
Check(
    enDocsToday.Text == ""
    && enDocsToday.Matches("/fixture/notes.md", At(2026, 10, 28, 8), 10)
    && !enDocsToday.Matches("/fixture/notes.md", At(2026, 10, 27, 8), 10),
    "Spotlight EN 'documents modified today' parses type:document and today");

var budgetPdfLastWeek = FixedQ("presupuesto pdf de la semana pasada");
Check(
    budgetPdfLastWeek.Text == "presupuesto"
    && budgetPdfLastWeek.Matches("/fixture/presupuesto.pdf", At(2026, 10, 21, 12), 10)
    && !budgetPdfLastWeek.Matches("/fixture/presupuesto.docx", At(2026, 10, 21, 12), 10)
    && !budgetPdfLastWeek.Matches("/fixture/presupuesto.pdf", At(2026, 10, 28, 12), 10),
    "Spotlight query preserves free document terms alongside extracted type and date filters");

var scopeAndType = FixedQ("archivos de código de hoy");
Check(
    scopeAndType.Text == ""
    && scopeAndType.CodeOnly
    && scopeAndType.Matches("/fixture/app.ts", At(2026, 10, 28, 1), 10),
    "compound 'archivos de código de hoy' emits type:code without leftover 'archivos'");

var enScopeAndType = FixedQ("pdf files from yesterday");
Check(
    enScopeAndType.Text == ""
    && enScopeAndType.Matches("/fixture/bill.pdf", At(2026, 10, 27, 12), 10)
    && !enScopeAndType.Matches("/fixture/bill.txt", At(2026, 10, 27, 12), 10),
    "compound 'pdf files from yesterday' emits type:pdf without leftover 'files'");

var modifiedVerbOnly = FixedQ("informe modificado ayer");
Check(
    modifiedVerbOnly.Text == "informe"
    && modifiedVerbOnly.Matches("/fixture/informe.pdf", At(2026, 10, 27, 14), 10)
    && !modifiedVerbOnly.Matches("/fixture/informe.pdf", At(2026, 10, 28, 14), 10),
    "explicit modification verb extracts date filter while keeping document title words");

var combinedStructuredAndNatural = FixedQ("in:finanzas pdf desde hace 7 días");
Check(
    combinedStructuredAndNatural.Text == ""
    && combinedStructuredAndNatural.Matches("/fixture/finanzas/q4.pdf", At(2026, 10, 21, 0), 10)
    && !combinedStructuredAndNatural.Matches("/fixture/personal/q4.pdf", At(2026, 10, 21, 0), 10)
    && !combinedStructuredAndNatural.Matches("/fixture/finanzas/q4.pdf", At(2026, 10, 20, 23), 10),
    "structured scope filters compose cleanly with natural Spotlight phrases");

var quotedFreeTerm = FixedQ("\"presupuesto\" pdf de la semana pasada");
Check(
    quotedFreeTerm.Text == "\"presupuesto\""
    && quotedFreeTerm.Matches("/fixture/presupuesto.pdf", At(2026, 10, 22, 0), 10),
    "quoted free term stays intact while unquoted Spotlight phrase becomes filters");

var standalonePdfFiles = FixedQ("archivos pdf");
Check(standalonePdfFiles.Text == "" && standalonePdfFiles.Matches("/fixture/a.pdf", At(2026, 10, 28), 10) && !standalonePdfFiles.Matches("/fixture/a.txt", At(2026, 10, 28), 10),
    "standalone 'archivos pdf' parses type:pdf without requiring a date connector");

var standaloneCodeFiles = FixedQ("archivos de código");
Check(standaloneCodeFiles.Text == "" && standaloneCodeFiles.CodeOnly && standaloneCodeFiles.Matches("/fixture/app.cs", At(2026, 10, 28), 10),
    "standalone 'archivos de código' parses type:code without requiring a date connector");

var standaloneWithTerm = FixedQ("presupuesto archivos pdf");
Check(standaloneWithTerm.Text == "presupuesto" && standaloneWithTerm.Matches("/fixture/presupuesto.pdf", At(2026, 10, 28), 10),
    "standalone 'archivos pdf' preserves free document query terms");

foreach (string literalQuery in new[]
{
    "\"pdf de la semana pasada\"",
    "presupuesto \"pdf de la semana pasada\"",
    "pdf \"de ayer\"",
    "manual de pdf",
    "notas de ayer",
    "acta de la semana pasada",
    "resumen de este mes",
    "device manager manual PDF",
    "archivos",
    "hoy",
    "ayer",
    "last week"
})
{
    var parsedLiteral = FixedQ(literalQuery);
    Check(parsedLiteral.Filters.Count == 0 && parsedLiteral.Text == literalQuery, "quoted or ambiguous query remains literal: " + literalQuery);
}

var wordThisWeek = FixedQ("documentos de Word de esta semana");
Check(
    wordThisWeek.Text == ""
    && wordThisWeek.Matches("/fixture/contrato.docx", At(2026, 10, 27, 12), 10)
    && wordThisWeek.Matches("/fixture/carta.doc", At(2026, 10, 26, 0), 10)
    && !wordThisWeek.Matches("/fixture/contrato.pdf", At(2026, 10, 27, 12), 10)
    && !wordThisWeek.Matches("/fixture/contrato.docx", At(2026, 10, 25, 23, 59, 59), 10),
    "Spotlight ES 'documentos de Word de esta semana' parses type:word and this-week window");

var excelYesterday = FixedQ("hojas de cálculo de ayer");
Check(
    excelYesterday.Text == ""
    && excelYesterday.Matches("/fixture/presupuesto.xlsx", At(2026, 10, 27, 10), 10)
    && !excelYesterday.Matches("/fixture/presupuesto.docx", At(2026, 10, 27, 10), 10),
    "Spotlight ES 'hojas de cálculo de ayer' parses type:excel and yesterday");

var pptToday = FixedQ("presentaciones de hoy");
Check(
    pptToday.Text == ""
    && pptToday.Matches("/fixture/pitch.pptx", At(2026, 10, 28, 9), 10)
    && !pptToday.Matches("/fixture/pitch.pdf", At(2026, 10, 28, 9), 10),
    "Spotlight ES 'presentaciones de hoy' parses type:powerpoint and today");

var recentOpenedEs = FixedQ("¿Cuáles fueron los últimos archivos que abrí?");
Check(
    recentOpenedEs.Text == ""
    && recentOpenedEs.RecentOnly
    && recentOpenedEs.Target == "files"
    && recentOpenedEs.Matches("/fixture/cualquiera.docx", At(2026, 10, 28, 9), 10),
    "Conversational ES '¿Cuáles fueron los últimos archivos que abrí?' resolves recent files intent");

var recentPdfsEs = FixedQ("últimos PDFs que abrí");
Check(
    recentPdfsEs.Text == ""
    && recentPdfsEs.RecentOnly
    && recentPdfsEs.Matches("/fixture/factura.pdf", At(2026, 10, 28, 9), 10)
    && !recentPdfsEs.Matches("/fixture/factura.docx", At(2026, 10, 28, 9), 10),
    "Natural ES 'últimos PDFs que abrí' composes recent with type:pdf");

var recentWordEn = FixedQ("recent word documents");
Check(
    recentWordEn.Text == ""
    && recentWordEn.RecentOnly
    && recentWordEn.Matches("/fixture/notes.docx", At(2026, 10, 28, 9), 10)
    && !recentWordEn.Matches("/fixture/notes.pdf", At(2026, 10, 28, 9), 10),
    "Natural EN 'recent word documents' composes recent with type:word");

var recentThisWeekEs = FixedQ("últimos archivos que abrí esta semana");
Check(
    recentThisWeekEs.Text == ""
    && recentThisWeekEs.RecentOnly
    && recentThisWeekEs.Matches("/fixture/a.txt", At(2026, 10, 27, 9), 10)
    && !recentThisWeekEs.Matches("/fixture/a.txt", At(2026, 10, 20, 9), 10),
    "Natural ES 'últimos archivos que abrí esta semana' composes recent with this-week date bounds");

string orderFolder = Path.Combine(Path.GetTempPath(), "scout-filter-order-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(orderFolder);
try
{
    var orderIndex = new IndexStore(Path.Combine(orderFolder, "index.sqlite"));
    orderIndex.ConfigureAccess([orderFolder]);
    using (var database = new SqliteConnection("Data Source=" + orderIndex.DatabasePath))
    {
        database.Open();
        using var tx = database.BeginTransaction();
        using var insert = database.CreateCommand();
        insert.Transaction = tx;
        insert.CommandText = "INSERT INTO files(path,name,root,stamp,bytes,body,body_stamp,body_version,extension) VALUES($path,$name,$root,$stamp,128,'',$stamp,1,'.pdf')";
        insert.Parameters.Add("$path", SqliteType.Text);
        insert.Parameters.Add("$name", SqliteType.Text);
        insert.Parameters.AddWithValue("$root", orderFolder);
        insert.Parameters.Add("$stamp", SqliteType.Integer);
        void AddPdf(string name, long stamp)
        {
            string p = Path.Combine(orderFolder, name);
            File.WriteAllText(p, "pdf");
            File.SetLastWriteTimeUtc(p, new DateTime(stamp, DateTimeKind.Utc));
            insert.Parameters["$path"].Value = p;
            insert.Parameters["$name"].Value = name;
            insert.Parameters["$stamp"].Value = stamp;
            insert.ExecuteNonQuery();
        }
        AddPdf("aaa-older.pdf", At(2026, 10, 26, 10));
        AddPdf("zzz-newest.pdf", At(2026, 10, 28, 15));
        AddPdf("mmm-middle.pdf", At(2026, 10, 27, 12));
        tx.Commit();
    }
    var ordered = orderIndex.SearchNames("", filter: FixedQ("PDFs de esta semana"));
    Check(
        ordered.Count == 3
        && ordered[0].Title == "zzz-newest.pdf"
        && ordered[1].Title == "mmm-middle.pdf"
        && ordered[2].Title == "aaa-older.pdf",
        "filter-only date queries sort newest-first instead of alphabetically");
}
finally { SqliteConnection.ClearAllPools(); Directory.Delete(orderFolder, true); }

// --- Natural query understanding: calendar months/years, negations, soft vague dates, tentative types & voice cleanup ---
{
    var march2025 = FixedQ("pdf de marzo 2025");
    Check(
        march2025.Text == ""
        && march2025.Matches("/fixture/informe.pdf", At(2025, 3, 15), 10)
        && !march2025.Matches("/fixture/informe.pdf", At(2025, 4, 1), 10)
        && !march2025.Matches("/fixture/informe.txt", At(2025, 3, 15), 10),
        "natural ES month+year 'pdf de marzo 2025' enforces exact month UTC bounds");

    var aprilImplicit = FixedQ("videos de abril");
    Check(
        aprilImplicit.Text == ""
        && aprilImplicit.SoftHints.MediaIntent == MediaQueryIntent.Video
        && aprilImplicit.Matches("/fixture/demo.mp4", At(2026, 4, 10), 10)
        && !aprilImplicit.Matches("/fixture/demo.mp4", At(2026, 5, 1), 10),
        "natural ES implicit-year month 'videos de abril' selects most recent past occurrence and video intent");

    var yearFilter = FixedQ("archivos de 2024");
    Check(
        yearFilter.Text == ""
        && yearFilter.Matches("/fixture/old.bin", At(2024, 6, 1), 10)
        && !yearFilter.Matches("/fixture/old.bin", At(2025, 1, 1), 10),
        "natural ES year filter 'archivos de 2024' covers exact UTC year");

    var last3Months = FixedQ("presentaciones de los últimos 3 meses");
    Check(
        last3Months.Text == ""
        && last3Months.Matches("/fixture/deck.pptx", At(2026, 8, 1), 10)
        && !last3Months.Matches("/fixture/deck.pptx", At(2026, 7, 27), 10),
        "natural ES 'presentaciones de los últimos 3 meses' parses powerpoint type and 3-month rolling window");

    var negatedNatural = FixedQ("presupuesto sin pdf");
    Check(
        negatedNatural.Text == "presupuesto"
        && negatedNatural.Matches("/fixture/presupuesto.xlsx", At(2026, 10, 28), 10)
        && !negatedNatural.Matches("/fixture/presupuesto.pdf", At(2026, 10, 28), 10),
        "natural negation 'presupuesto sin pdf' excludes PDFs and strips negation from encoder text");

    var negatedStructured = FixedQ("-ext:log -type:image reporte");
    Check(
        negatedStructured.Text == "reporte"
        && negatedStructured.Matches("/fixture/reporte.txt", At(2026, 10, 28), 10)
        && !negatedStructured.Matches("/fixture/reporte.log", At(2026, 10, 28), 10)
        && !negatedStructured.Matches("/fixture/reporte.png", At(2026, 10, 28), 10),
        "structured exclusions -ext:log and -type:image filter out matching paths");

    var vagueMemory = FixedQ("trabajo de la escuela hace unos meses creo que era un pdf");
    Check(
        vagueMemory.Filters.Count == 0
        && vagueMemory.Text == "trabajo de la escuela"
        && vagueMemory.SoftHints.ApproximateDate is not null
        && vagueMemory.SoftHints.MatchesPreferredType("/fixture/tarea.pdf")
        && vagueMemory.SoftHints.ApproximateDate.ScoreFor(At(2026, 7, 30)) > vagueMemory.SoftHints.ApproximateDate.ScoreFor(At(2022, 1, 1)),
        "vague memory extracts non-excluding soft date and tentative type while leaving clean topic text");

    var spokenVideo = FixedQ("oye scout búscame el video donde salimos en la playa");
    Check(
        spokenVideo.Filters.Count == 0
        && spokenVideo.Text == "salimos en la playa"
        && spokenVideo.SoftHints.MediaIntent == MediaQueryIntent.Video
        && spokenVideo.SoftHints.MatchesPreferredType("/fixture/playa.mp4"),
        "spoken video query strips conversational wrapper and sets soft Video intent");

    var ambientLiteral = FixedQ("notas de ayer");
    Check(
        ambientLiteral.Filters.Count == 0
        && ambientLiteral.Text == "notas de ayer"
        && ambientLiteral.SoftHints.ApproximateDate is not null
        && ambientLiteral.SoftHints.ApproximateDate.ScoreFor(At(2026, 10, 27, 12)) > 0.9,
        "ambiguous literal phrase 'notas de ayer' preserves literal text/no hard filters while providing ambient soft date hint");

    var vagueExcel = FixedQ("el archivo de excel donde tengo mis gastos");
    Check(
        vagueExcel.Text == "gastos"
        && vagueExcel.Matches("/fixture/finanzas.xlsx", At(2026, 10, 28), 10)
        && !vagueExcel.Matches("/fixture/finanzas.pdf", At(2026, 10, 28), 10),
        "vague phrasing 'el archivo de excel donde tengo mis gastos' extracts explicit excel type and clean topic 'gastos'");

    var vagueSlides = FixedQ("esa presentación donde explicábamos el proyecto");
    Check(
        vagueSlides.Filters.Count == 0
        && vagueSlides.Text == "proyecto"
        && vagueSlides.SoftHints.MatchesPreferredType("/fixture/pitch.pptx"),
        "vague phrasing 'esa presentación donde explicábamos el proyecto' extracts soft powerpoint type and clean topic");

    var folderAndNegation = FixedQ("laguna en descargas, no mar");
    Check(
        folderAndNegation.Filters.Count == 0
        && folderAndNegation.Text == "laguna"
        && folderAndNegation.SoftHints.MatchesPreferredFolder(@"C:\Data\Downloads\foto.png")
        && folderAndNegation.SoftHints.NegatedTerms.Contains("mar"),
        "soft folder hint ('en descargas') and explicit content negation (', no mar') extract cleanly without hard-filtering");

    var positiveSin = FixedQ("receta sin gluten");
    Check(
        positiveSin.Filters.Count == 0
        && positiveSin.Text == "receta sin gluten"
        && positiveSin.SoftHints.NegatedTerms.Count == 0,
        "positive attribute phrase 'receta sin gluten' is NOT falsely turned into an excluded term");

    var tentativeWithDate = FixedQ("creo que era un pdf de la semana pasada sobre motores");
    Check(
        tentativeWithDate.Filters.Count == 0
        && tentativeWithDate.Text == "motores"
        && tentativeWithDate.SoftHints.MatchesPreferredType("/fixture/guia.pdf")
        && tentativeWithDate.SoftHints.ApproximateDate is not null,
        "tentative type + natural date absorbs date into SoftDateHint and leaves clean topic 'motores'");

    var whereSavedEs = FixedQ("¿dónde guardé el contrato de renta?");
    Check(
        whereSavedEs.Filters.Count == 0
        && whereSavedEs.Text == "contrato de renta?",
        "interrogative ES location wrapper '¿dónde guardé el ...' strips location filler cleanly");

    var whereSavedEn = FixedQ("where did i save my resume?");
    Check(
        whereSavedEn.Filters.Count == 0
        && whereSavedEn.Text == "resume?",
        "interrogative EN location wrapper 'where did i save my ...' strips location filler cleanly");

    var knowledgeQuestion = FixedQ("¿cómo funciona el motor?");
    Check(
        knowledgeQuestion.Filters.Count == 0
        && knowledgeQuestion.Text == "¿cómo funciona el motor?",
        "knowledge question '¿cómo funciona el motor?' is preserved intact");
}

Console.WriteLine($"{checks} structured filter checks passed; temporary catalogue only, no model or Windows acceptance.");
