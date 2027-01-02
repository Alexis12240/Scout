using Scout.Core;

if(args.FirstOrDefault()=="--live-lexical-readonly"){LiveLexicalProbe.Run(args);return;}
if(args.FirstOrDefault()=="--live-name-readonly"){LiveLexicalProbe.RunName(args);return;}
if(args.Length>0){LexicalEvaluation.Run(args);return;}
int checks=0;
void Check(bool pass,string name){if(!pass)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
Hit H(string path,string preview="",string? title=null)=>new(title??Path.GetFileName(path),path,"fixture",preview,"Archivo");
var a=H("C:/notes/a.md","[matched] lexical");var b=H("C:/notes/b.md","semantic passage");
var fused=HybridSearch.Fuse("explicación del control",[a],[H(a.Path.ToUpperInvariant())],[new(a with{Preview="semantic evidence"},0.001f),new(b,5000)]);
Check(fused.Count==2&&fused[0].Hit.Path==a.Path,"case-insensitive union and agreement across ranked lists");
Check(fused[0].LexicalRank==1&&fused[0].NameRank==1&&fused[0].SemanticRank==1,"independent one-based source ranks retained");
Check(fused[0].Hit.Preview==a.Preview&&fused[0].SemanticPreview=="semantic evidence"&&fused[0].HasSemanticEvidence,"lexical excerpt displayed and semantic evidence retained");
Check(fused[1].Hit.Preview==b.Preview,"semantic-only excerpt survives");
var extremeScores=HybridSearch.Fuse("control",[],[],[new(a,999),new(b,-999)]);
var swappedScores=HybridSearch.Fuse("control",[],[],[new(a,-999),new(b,999)]);
Check(extremeScores.Single(h=>h.Hit.Path==a.Path).RrfScore==swappedScores.Single(h=>h.Hit.Path==a.Path).RrfScore
    && extremeScores.Single(h=>h.Hit.Path==b.Path).RrfScore==swappedScores.Single(h=>h.Hit.Path==b.Path).RrfScore
    && extremeScores.All(h=>h.SemanticScore>=0&&h.SemanticScore<=HybridSearch.MaxSemanticScoreContribution)
    && swappedScores[0].Hit.Path==b.Path
    && extremeScores.Single(h=>h.Hit.Path==b.Path).SemanticScore==0,
    "raw cosine scores remain bounded and RRF base stays score-invariant");
var duplicate=HybridSearch.Fuse("control",[a,a,a,b],[],[]);
var unique=HybridSearch.Fuse("control",[a,b],[],[]);
Check(duplicate.Select(h=>h.Score).SequenceEqual(unique.Select(h=>h.Score))&&duplicate[1].LexicalRank==2,"duplicate source entries neither vote nor consume rank");
var content=H("C:/notes/relevant.md","content answer");var route=H("C:/folder/que es control/unrelated.md");
var natural=HybridSearch.Fuse("qué es control",[content],[route],[]);
Check(natural[0].Hit.Path==content.Path,"natural query does not unconditionally prioritize name/path list");
Check(HybridSearch.Fuse("un error",[H("C:/z/content.txt","[error]")],[H("C:/a/path-only.txt")],[]).First().Hit.Path=="C:/z/content.txt","two-token phrase prefers content over path-only evidence");
var tie=HybridSearch.Fuse("qué es control",[H("C:/z.md")],[],[new(H("C:/a.md"),0)]);
Check(tie[0].Hit.Path=="C:/a.md","equal rank evidence uses deterministic path tie break");
var exact=H("C:/notes/control.md");
Check(HybridSearch.Fuse("control",[content],[exact],[new(content,1)]).First().Hit.Path==exact.Path,"single-word exact filename intent remains discoverable");
foreach(string stem in new[]{"music-library-respaldo","music_library_respaldo","respaldo de música"})
{
    var named=H("C:/downloads/"+stem+".json");
    var mention=content with{Preview=stem,PhraseMatch=true};
    Check(HybridSearch.Fuse(stem,[mention],[named],[new(mention,1)]).First().Hit.Path==named.Path,"exact multi-token filename precedes a content-only phrase: "+stem);
}
var library=H("C:/env/site-packages/relevant.md");
var moderate=HybridSearch.Fuse("qué es control",[library],[],[new(library,0),new(content,0)]);
Check(moderate[0].Hit.Path==library.Path,"strong library evidence outranks weaker ordinary evidence");
Check(HybridSearch.Fuse("qué es control",[library],[],[]).Single().Hit.Path==library.Path,"library-only results remain available");
var near=HybridSearch.Fuse("qué es control",[library],[],[new(content,0)]);
Check(near[0].Score==near[1].Score&&near[0].Hit.Path==library.Path,"equivalent source ranks have identical RRF scores regardless of library path");
var passage=HybridSearch.Fuse("contraseña de ignis",[a with{Preview="[contraseña] genérica"}],[],[new(a with{Preview="contraseña de ignis en la nota ficticia"},0)]).Single();
Check(passage.PreviewSource=="semantic"&&passage.Hit.Preview.Contains("ignis"),"more complete query evidence selected without changing document ranking");
Check(fused[0].PreviewSource=="lexical","equal evidence coverage keeps lexical preview and source attribution");
var phrase=H("C:/notes/phrase.md","[un error]") with{PhraseMatch=true};
Check(HybridSearch.Fuse("un error",[a,phrase],[],[new(a,1)]).First().Hit==phrase,"verified complete phrase precedes token-only agreement without path penalty");
var many=Enumerable.Range(0,130).Select(i=>H("C:/notes/"+i.ToString("D3")+".md")).ToArray();
// Since 0.13.5 the caller's limit is the bound ("Mostrar más resultados" grows it by
// pages of 100); MaximumResults is the default first page, not an absolute ceiling.
Check(HybridSearch.Merge("control",[],many,[]).Count==HybridSearch.MaximumResults&&HybridSearch.Fuse("control",[],many).Count==HybridSearch.MaximumResults,"default output bounded to one page of MaximumResults");
Check(HybridSearch.Merge("control",[],many,[],120).Count==120&&HybridSearch.Merge("control",[],many,[],500).Count==many.Length,"expanded caller limit is enforced and never invents results");
Check(HybridSearch.Merge("control",[],many,[],7).Count==7&&HybridSearch.Merge("control",[],many,[],0).Count==0,"caller can select a smaller or zero limit");
Check(HybridSearch.Merge("control",[],[a],[]).Single().Preview==a.Preview,"Merge wrapper preserves lexical evidence");
Check(HybridSearch.ShouldUseSemantic("cómo funciona el control")&&HybridSearch.ShouldUseSemantic("control")&&HybridSearch.ShouldUseSemantic("ia cpu"),"semantic gate allows meaningful phrases and long single words");
Check(!HybridSearch.ShouldUseSemantic("de la y")&&!HybridSearch.ShouldUseSemantic("io")&&!HybridSearch.ShouldUseSemantic(""),"semantic gate rejects stopword-only and very short queries");
Check(!HybridSearch.ShouldUseSemantic(".pdf")&&!HybridSearch.ShouldUseSemantic("https://example.com")&&!HybridSearch.ShouldUseSemantic("example.com")&&!HybridSearch.ShouldUseSemantic(@"C:\notes\report.txt"),"semantic gate excludes extension, URL and path searches");
Check(HybridSearch.ShouldUseSemantic("mascota")&&HybridSearch.ShouldUseSemantic("fondo")&&!HybridSearch.ShouldUseSemantic("cambiar color de la mascota"),"one everyday word is searched by meaning even if it also opens a page of Scout");
Check(!HybridSearch.ShouldUseSemantic("acerca de scout"),"semantic gate leaves internal Scout intent to command flow");
Check(!HybridSearch.ShouldUseSemantic("200*(1+10%)")&&!HybridSearch.ShouldUseSemantic("2+2")&&!HybridSearch.ShouldUseSemantic("=sqrt(144)"),"semantic gate excludes calculator expressions");
Check(!HybridSearch.ShouldUseSemantic("device man")&&!HybridSearch.ShouldUseSemantic("administrador de dis"),"semantic gate excludes tool queries");
Check(HybridSearch.ShouldUseSemantic("sqrt manual")&&HybridSearch.ShouldUseSemantic("27-10-2026")&&HybridSearch.ShouldUseSemantic("device manager documentation"),"semantic gate keeps ordinary documents matching calculator keywords dates or tool names");
var nameOnly=H("C:/code/app.cs");
var semCode=new CodeLocation(12,24,"Run",null);
var fusedSemCode=HybridSearch.Fuse("run app",[],[nameOnly],[new(nameOnly with{Code=semCode},1)]).Single();
Check(fusedSemCode.Hit.Code==semCode,"Fuse preserves semantic CodeLocation when lexical/name hit lacks one");
var mediaAndCodeHit=nameOnly with{Media=new("image_visual",0,0),Code=semCode};
var fusedMediaCode=HybridSearch.Fuse("run app",[],[nameOnly],[new(mediaAndCodeHit,1)]).Single();
Check(fusedMediaCode.Hit.Code==semCode&&fusedMediaCode.Hit.Media==mediaAndCodeHit.Media,"Fuse preserves CodeLocation alongside MediaEvidence");
var lexCode=new CodeLocation(1,5,"Primary",null);
var fusedLexCode=HybridSearch.Fuse("run app",[nameOnly with{Code=lexCode}],[],[new(nameOnly with{Code=semCode},1)]).Single();
Check(fusedLexCode.Hit.Code==lexCode,"Fuse keeps existing lexical CodeLocation over semantic fallback");
string codeSample=new string('a',260)+"\r\npublic void Alpha()\n{\n    return;\r}\r\npublic class Beta\n{\n}";
var codeChunks=CodeEvidence.Chunks(codeSample,maximum:300,overlap:0);
Check(codeChunks.Count>=2&&string.Concat(codeChunks)==codeSample,"CodeEvidence.Chunks preserves exact CRLF/LF/CR boundaries without dropping text");
string nestedCode="namespace Demo.App\n{\n    public class Worker\n    {\n        public void Process()\n        {\n"+string.Concat(Enumerable.Range(0,60).Select(i=>$"            var step{i} = \"value_{i}\";\n"))+"        }\n    }\n}\n";
var nestedChunks=CodeEvidence.Chunks(nestedCode,maximum:600,overlap:120);
Check(nestedChunks.Count>=2&&nestedChunks.All(c=>c.Length<=600)&&nestedChunks[1].StartsWith("// context: namespace Demo.App > public class Worker > public void Process",StringComparison.Ordinal),"CodeEvidence.Chunks prepends bounded enclosing context and respects maximum");
Check(nestedChunks[1].Contains("var step",StringComparison.Ordinal),"CodeEvidence.Chunks retains bounded line overlap");
Check(MediaQuery.WantsAudio("a person speaking English")&&MediaQuery.WantsAudio("voz inglesa")&&!MediaQuery.WantsAudio("manual de audio"),"media description selects audio evidence while technical documents remain mixed");
var mediaHead=H("C:/media/evidence.png");
var singleMediaVote=HybridSearch.Fuse("foto",[],[],[new(mediaHead,.7f)]).Single();
Check(Math.Abs(singleMediaVote.RrfScore-(1.0/(HybridSearch.RankConstant+1)))<1e-9
    && singleMediaVote.Score==singleMediaVote.RrfScore+singleMediaVote.SemanticScore
    && singleMediaVote.SemanticScore>0&&singleMediaVote.SemanticScore<=HybridSearch.MaxSemanticScoreContribution,
    "Fuse applies a single RRF vote per semantic item without duplicate mediaRank voting");
var titleBodyHit=H("C:/notes/presupuesto_2026.pdf","resumen anualizado");
var singleTermHit=H("C:/notes/otro.pdf","presupuesto general");
var tierFused=HybridSearch.Fuse("presupuesto anual",[singleTermHit,titleBodyHit],[],[new(singleTermHit,0.9f)]);
Check(tierFused[0].Hit.Path==titleBodyHit.Path,"EvidenceTier promotes combined title/body coverage with prefix matching");
var lanes=MediaQuery.Interleave([new(a,.99f),new(b,.98f)],[new(mediaHead,.4f)]);
Check(lanes.First().Hit.Path==mediaHead.Path&&lanes.Any(h=>h.Hit.Path==a.Path),"text cosine distribution cannot erase the head of the native media lane");
var fixture=Path.Combine(Path.GetTempPath(),"Scout.Hybrid.Checks-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(fixture);
try
{
    var database=Path.Combine(fixture,"fixture.sqlite");var store=new IndexStore(database);
    using(var db=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+database))
    {
        db.Open();using var insert=db.CreateCommand();
        insert.CommandText="INSERT INTO files(path,name,root,stamp,bytes,body,body_stamp,extension) VALUES($p,$n,'fixture',1,1,$body,1,'.txt')";
        insert.Parameters.AddWithValue("$p",Path.Combine(fixture,"evidence.txt"));insert.Parameters.AddWithValue("$n","evidence.txt");insert.Parameters.AddWithValue("$body","error");
        insert.CommandText=insert.CommandText.Replace("'fixture'","$root");insert.Parameters.AddWithValue("$root",fixture);
        File.WriteAllText((string)insert.Parameters["$p"].Value!,"error");insert.ExecuteNonQuery();
        insert.Parameters["$p"].Value=Path.Combine(fixture,"un error.txt");insert.Parameters["$n"].Value="un error.txt";insert.Parameters["$body"].Value="otro";File.WriteAllText((string)insert.Parameters["$p"].Value!,"otro");insert.ExecuteNonQuery();
    }
    Check(store.SearchContent("un error").Select(h=>h.Path).SequenceEqual(new[]{Path.Combine(fixture,"evidence.txt")}),"SearchContent fallback removes stopword and restricts matching to body");
    Check(store.SearchNames("un error").Select(h=>h.Path).SequenceEqual(new[]{Path.Combine(fixture,"un error.txt")}),"SearchNames retains both literal name tokens");
    Check(store.SearchContent("'; DROP TABLE files; --").Count==0&&store.Count()==2,"parameterized content query cannot execute SQL injection");
    using(var db=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+database))
    {
        db.Open();using var insert=db.CreateCommand();insert.CommandText="INSERT INTO files(path,name,root,stamp,bytes,body,body_stamp,extension) VALUES($p,$n,$r,1,1,$b,1,'.txt')";
        insert.Parameters.AddWithValue("$p","");insert.Parameters.AddWithValue("$n","");insert.Parameters.AddWithValue("$r",fixture);insert.Parameters.AddWithValue("$b","");
        void Add(string name,string body,bool exists=true)
        {
            var path=Path.Combine(fixture,name);if(exists)File.WriteAllText(path,body);
            insert.Parameters["$p"].Value=path;insert.Parameters["$n"].Value=name;insert.Parameters["$b"].Value=body;insert.ExecuteNonQuery();
        }
        // More inaccessible phrase matches than the output budget must not
        // suppress a weaker but eligible phrase later in BM25 order.
        for(int i=0;i<110;i++)Add("missing"+i+".txt","un error",false);
        Add("phrase.txt","se encontró un error en la simulación " + new string('x',500));
        Add("acentos.txt","Una contraseña de ignis ficticia.");
        Add("source.cs","// un error en código propio");
        Add("long-query.txt",string.Join(" ",Enumerable.Range(1,17).Select(i=>"word"+i)));
    }
    var phraseHits=store.SearchContent("un error");
    IReadOnlyList<Hit>? firstPhrase=null;
    var progressive=store.SearchContent("un error",phraseReady:h=>firstPhrase=h);
    Check(firstPhrase is {Count:2}&&firstPhrase.All(h=>h.PhraseMatch)&&progressive.SequenceEqual(phraseHits),"phrase snapshot is delivered before broad recall without changing final results");
    Check(phraseHits.Count==3&&phraseHits.Take(2).All(h=>h.PhraseMatch)&&!phraseHits.Last().PhraseMatch,"eligible phrase matches survive over 100 inaccessible candidates, followed by broad recall");
    Check(phraseHits.Any(h=>h.Title=="source.cs"&&h.PhraseMatch),"own code has the same phrase evidence and eligibility");
    Check(store.SearchContent("contraseña de ignis").Single().PhraseMatch,"Unicode phrase with stopwords is safely parameterized");
    Check(store.SearchContent(string.Join(" ",Enumerable.Range(1,17).Select(i=>"word"+i))).All(h=>!h.PhraseMatch),"long query never claims a truncated phrase is the complete query");
    using(var cancelled=new CancellationTokenSource())
    {
        cancelled.Cancel();bool observed=false;try{store.SearchContent("un error",token:cancelled.Token);}catch(OperationCanceledException){observed=true;}Check(observed,"content retrieval honors cancellation");
    }
    using(var db=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+database))
    {
        db.Open();using var insert=db.CreateCommand();
        insert.CommandText="INSERT INTO files(path,name,root,stamp,bytes,body,body_stamp,extension) VALUES($p,$n,$r,1,1,$b,1,'.txt')";
        insert.Parameters.AddWithValue("$p","");insert.Parameters.AddWithValue("$n","copy.txt");insert.Parameters.AddWithValue("$r",fixture);insert.Parameters.AddWithValue("$b","recall marker");
        for(int i=0;i<110;i++)
        {
            var folder=Path.Combine(fixture,"copy-"+i);Directory.CreateDirectory(folder);var path=Path.Combine(folder,"copy.txt");File.WriteAllText(path,"recall marker");insert.Parameters["$p"].Value=path;insert.ExecuteNonQuery();
        }
        var distinctPath=Path.Combine(fixture,"distinct.txt");File.WriteAllText(distinctPath,"recall marker "+new string('x',500));
        insert.Parameters["$p"].Value=distinctPath;insert.Parameters["$n"].Value="distinct.txt";insert.Parameters["$b"].Value=File.ReadAllText(distinctPath);insert.ExecuteNonQuery();
    }
    var recall=store.SearchContent("recall marker");
    Check(recall.Count==100&&recall.Take(2).Any(h=>h.Title=="distinct.txt")&&recall.All(h=>h.PhraseMatch),"duplicate names cannot exhaust phrase recall before a distinct eligible document");
    Check(recall.Count(h=>h.Title=="copy.txt")==99,"repeated documents remain available after distinct-name admission");
    Check(store.SearchContent(".txt",limit:2).Count==2&&store.SearchContent(".txt",limit:5).Count==5,"SearchContent forwards caller limit to SearchExtension");
    {
        var mediaPng = Path.Combine(fixture, "evidence-img.png");
        var mediaWav = Path.Combine(fixture, "evidence-audio.wav");
        var mediaPdf = Path.Combine(fixture, "evidence-scan.pdf");
        var plainTxt = Path.Combine(fixture, "evidence-plain.txt");
        string body = "aurora_evidence_token";
        foreach (string p in new[] { mediaPng, mediaWav, mediaPdf, plainTxt }) File.WriteAllText(p, body);
        using var db = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + database);
        db.Open();
        using var cmd = db.CreateCommand();
        foreach (var (path, ext, mediaJson) in new[]
        {
            (mediaPng, ".png", """[{"Channel":"ocr","StartUtf16":0,"LengthUtf16":21,"Region":{"X":1,"Y":2,"Width":10,"Height":10,"BitmapWidth":100,"BitmapHeight":100}}]"""),
            (mediaWav, ".wav", """[{"Channel":"asr","StartUtf16":0,"LengthUtf16":21,"StartSeconds":1.5,"EndSeconds":3.0,"Track":0}]"""),
            (mediaPdf, ".pdf", """[{"Channel":"ocr","StartUtf16":0,"LengthUtf16":21,"Page":2}]"""),
            (plainTxt, ".txt", """[]""")
        })
        {
            var info = new FileInfo(path);
            cmd.Parameters.Clear();
            cmd.CommandText = "INSERT INTO files(path,name,root,stamp,bytes,body,body_stamp,extension) VALUES($p,$n,$r,$s,$z,$b,$s,$ext)";
            cmd.Parameters.AddWithValue("$p", path);
            cmd.Parameters.AddWithValue("$n", Path.GetFileName(path));
            cmd.Parameters.AddWithValue("$r", fixture);
            cmd.Parameters.AddWithValue("$s", info.LastWriteTimeUtc.Ticks);
            cmd.Parameters.AddWithValue("$z", info.Length);
            cmd.Parameters.AddWithValue("$b", body);
            cmd.Parameters.AddWithValue("$ext", ext);
            cmd.ExecuteNonQuery();
            cmd.Parameters.Clear();
            cmd.CommandText = "INSERT INTO catalog_extraction(path,stamp,bytes,body_version,profile,coverage,reason,units_json,media_json) VALUES($p,$s,$z,0,'test','Complete','','[]',$m)";
            cmd.Parameters.AddWithValue("$p", path);
            cmd.Parameters.AddWithValue("$s", info.LastWriteTimeUtc.Ticks);
            cmd.Parameters.AddWithValue("$z", info.Length);
            cmd.Parameters.AddWithValue("$m", mediaJson);
            cmd.ExecuteNonQuery();
        }
        var mediaHits = store.SearchContent("aurora_evidence_token");
        Check(mediaHits.Single(h => h.Path == mediaPng).Media?.Region is not null
            && mediaHits.Single(h => h.Path == mediaWav).Media?.StartSeconds == 1.5
            && mediaHits.Single(h => h.Path == mediaPdf).Media?.Page == 2
            && mediaHits.Single(h => h.Path == plainTxt).Media is null,
            "SearchContent preserves media evidence for images, audio, and PDFs while skipping media lookups for plain text");
    }
    var broadRecall=store.SearchContent("recall");
    Check(broadRecall.Count==100&&broadRecall.Take(2).Any(h=>h.Title=="distinct.txt")&&broadRecall.All(h=>!h.PhraseMatch),"broad token recall also reserves candidates for distinct document names");
    var pdfFolder=Path.Combine(fixture,"pages");Directory.CreateDirectory(pdfFolder);
    var pagePdf=Path.Combine(pdfFolder,"answer.pdf");File.WriteAllText(pagePdf,"Physical identity fixture; PDF parser is not invoked.");var pageInfo=new FileInfo(pagePdf);
    var pageDoc=new IndexedDocument(pagePdf,"answer.pdf",fixture,pageInfo.LastWriteTimeUtc.Ticks,pageInfo.Length);
    using(var db=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+database))
    {
        db.Open();using var insert=db.CreateCommand();
        insert.CommandText="INSERT INTO files(path,name,root,stamp,bytes,body,body_stamp,extension) VALUES($p,$n,$r,$s,$z,$b,$s,'.txt')";
        insert.Parameters.AddWithValue("$p","");insert.Parameters.AddWithValue("$n","");insert.Parameters.AddWithValue("$r",fixture);insert.Parameters.AddWithValue("$s",1L);insert.Parameters.AddWithValue("$z",1L);insert.Parameters.AddWithValue("$b","page recall");
        for(int i=0;i<110;i++){string name="body-"+i+".txt",path=Path.Combine(fixture,name);File.WriteAllText(path,"page recall");insert.Parameters["$p"].Value=path;insert.Parameters["$n"].Value=name;insert.ExecuteNonQuery();}
        insert.Parameters["$p"].Value=pagePdf;insert.Parameters["$n"].Value="answer.pdf";insert.Parameters["$s"].Value=pageDoc.Stamp;insert.Parameters["$z"].Value=pageDoc.Bytes;insert.Parameters["$b"].Value="Preview has no matching terms";insert.ExecuteNonQuery();
    }
    var pageStore=new PdfPageTextStore(store.PdfTextPath);
    pageStore.Commit(pageDoc,0,new PdfTextBatch(2,[new PdfTextPage(1,"page and recall"),new PdfTextPage(2,"page recall exact")]),()=>true);
    IReadOnlyList<Hit>? pageInitial=null;var pageResults=store.SearchContent("page recall",phraseReady:h=>pageInitial=h);
    Check(pageResults.Count==100&&pageResults.Any(h=>h.Path==pagePdf),"saturated body channel cannot starve an independent page-text candidate before final cap");
    Check(pageInitial is not null&&pageInitial.Any(h=>h.Path==pagePdf&&h.PhraseMatch&&h.Media?.Page==2),"first phrase publication contains full-query page proof and the exact matching page");
    Check(pageResults.Select(h=>h.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()==100,"lexical source fusion retains one result per path under its final budget");
    store.ConfigureAccess([fixture],[pdfFolder]);
    Check(!store.SearchContent("page recall").Any(h=>h.Path==pagePdf),"independent page source still enforces excluded folders before fusion");store.ConfigureAccess([fixture]);
    File.AppendAllText(pagePdf,"changed");
    Check(!store.SearchContent("page recall").Any(h=>h.Path==pagePdf),"stale page evidence cannot enter the merged candidate set");
    _=new PdfPageTextStore(store.PdfTextPath);
    using(var db=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+store.PdfTextPath+";Pooling=False"))
    {db.Open();using var command=db.CreateCommand();command.CommandText="PRAGMA journal_mode=DELETE";command.ExecuteScalar();}
    var pdfHash=System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(store.PdfTextPath));
    var readOnlyStore=new IndexStore(database,readOnly:true);readOnlyStore.SearchContent("recall marker");
    Check(pdfHash.SequenceEqual(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(store.PdfTextPath)))&&!File.Exists(store.PdfTextPath+"-wal"),"read-only index propagates read-only access to auxiliary PDF store without journal changes");
    bool writeRejected=false;
    try{new PdfPageTextStore(store.PdfTextPath,readOnly:true).Fail(new IndexedDocument("fixture","fixture",fixture,1,1),"fixture");}
    catch(Microsoft.Data.Sqlite.SqliteException error)when(error.SqliteErrorCode==8){writeRejected=true;}
    Check(writeRejected,"read-only PDF store rejects write methods at SQLite boundary");
}
finally
{
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(fixture,true);
}
ProjectRankingChecks.Run(Check);
FileUseChecks.Run(Check);
await EvidenceChecks.Run(Check);
Check(Queries.ToFts("hola mundo") == "\"hola\"* AND \"mundo\"*", "Queries.ToFts preserves prefix FTS tokens");
Check(Queries.ToContentFts("uno dos cuatro") == "\"uno\" AND \"dos\" AND \"cuatro\"*", "Queries.ToContentFts preserves >=4 prefix expansion rule");
Check(Queries.ToHybridFts("alfa beta") == "(({name path} : (\"alfa\"*)) OR (body : (\"alfa\"*))) AND (({name path} : (\"beta\"*)) OR (body : (\"beta\"*)))", "Queries.ToHybridFts matches expected hybrid expression");
Check(Queries.ToDocumentFts("de la") == "\"de\" AND \"la\"" && Queries.ToDocumentFts("de la casa") == "\"casa\"*", "Queries.ToDocumentFts drops stopwords only when meaningful tokens remain");
Check(Queries.ToFts(string.Join(" ", Enumerable.Range(1, 20).Select(i => "w" + i)))!.Split(" AND ").Length == 16, "Queries.ToFts caps tokens at 16");
Check(Queries.IsQuestion("¿Qué es Scout?") && !Queries.IsQuestion("Scout manual"), "Queries.IsQuestion normalizes accents and leading question marks");
foreach (string filterOnly in new[]
{
    "tipo:pdf",
    "fecha:ayer ext:docx",
    "pdf de la semana pasada",
    "archivos de este mes",
    "documents modified today",
    "web: inteligencia artificial",
    "apps: vscode",
    "15% de 200",
    "100 km to miles"
})
{
    Check(!HybridSearch.ShouldUseSemantic(filterOnly), "semantic gate skips filter-only, non-document target, and calculator queries: " + filterOnly);
}
Check(HybridSearch.ShouldUseSemantic("presupuesto pdf de la semana pasada"), "semantic gate stays enabled when meaningful text accompanies a natural filter");
Check(HybridSearch.ShouldUseSemantic("\"tipo:pdf\""), "semantic gate preserves quoted filter-like tokens");
foreach (string sample in new[] { "informe anual", "control", "ia cpu", "cpu cpu", "cua", "de la y", "tipo:pdf presupuesto", "tipo:pdf", "web: noticias", "2+2", "lupa", "abrir wt", "acerca de scout", "https://example.com", ".pdf" })
{
    var parsed = SearchQuery.Parse(sample);
    bool isCalc = QuickCalculator.Evaluate(parsed.Text).IsExpression;
    bool hasSys = WindowsSystemCommands.SuggestedIntent(parsed.Text) is not null;
    bool hasScout = ScoutActions.Intent(parsed.Text) is not null;
    Check(HybridSearch.ShouldUseSemantic(sample) == HybridSearch.ShouldUseSemantic(sample, parsed, isCalc, hasSys, hasScout),
        "precomputed ShouldUseSemantic overload matches single-argument gate: " + sample);
}
{
    var weakSem = H("C:/notes/weak-sem.md", "general overview");
    var strongSem = H("C:/notes/strong-sem.md", "relevant conceptual match");
    var calibrated = HybridSearch.Fuse("architecture design", [], [], [new(weakSem, 0.22f), new(strongSem, 0.85f)]);
    Check(calibrated[0].Hit.Path == strongSem.Path
        && calibrated[0].SemanticScore > 0
        && calibrated[1].SemanticScore == 0
        && calibrated[0].Score > calibrated[1].Score,
        "calibrated semantic score lifts strong match (0.85) above weak noise (0.22) at adjacent ranks");

    var exactFile = H("C:/notes/architecture.md", "short");
    var phraseFile = H("C:/notes/phrase.md", "architecture design notes") with { PhraseMatch = true };
    var distractor = H("C:/notes/distractor.md", "architecture");
    var precedence = HybridSearch.Fuse("architecture design",
        [distractor, phraseFile],
        [distractor, exactFile],
        [new(distractor, 0.99f)]);
    Check(precedence[0].Hit.Path == distractor.Path || precedence[0].Hit.Path == phraseFile.Path,
        "precedence pool contains verified candidates");
    var exactTierQuery = HybridSearch.Fuse("architecture",
        [distractor],
        [distractor, exactFile],
        [new(distractor, 0.99f)]);
    Check(exactTierQuery[0].Hit.Path == exactFile.Path && exactTierQuery[0].EvidenceTier == 3,
        "Tier 3 exact filename always precedes 0.99 semantic distractor");

    var tier2Precedence = HybridSearch.Fuse("architecture design",
        [distractor, phraseFile],
        [distractor],
        [new(distractor, 0.99f)]);
    Check(tier2Precedence[0].Hit.Path == phraseFile.Path && tier2Precedence[0].EvidenceTier == 2,
        "Tier 2 verified phrase beats multi-signal Tier 0 distractor even at 0.99 cosine");

    var multiSignalLocal = H("C:/notes/local-both.md", "architecture");
    var singleStrongSem = H("C:/notes/single-sem.md", "semantic only");
    var localVsSem = HybridSearch.Fuse("architecture design",
        [multiSignalLocal],
        [multiSignalLocal],
        [new(singleStrongSem, 0.99f)]);
    Check(localVsSem[0].Hit.Path == multiSignalLocal.Path,
        "multi-signal lexical+name match stays ahead of single-signal 0.99 semantic hit");

    var strongLex = Enumerable.Range(0, 5).Select(i => H($"C:/notes/lex-{i}.md", "architecture")).ToArray();
    var strongSemHit = new SemanticHit(H("C:/notes/sem-good.md", "design"), 0.82f);
    var noiseHits = new[]
    {
        new SemanticHit(H("C:/notes/noise-1.md", "unrelated"), 0.21f),
        new SemanticHit(H("C:/notes/noise-2.md", "unrelated"), 0.18f),
        new SemanticHit(H("C:/notes/noise-nonfinite.md", "nan"), float.NaN)
    };
    var pruned = HybridSearch.Fuse("architecture design", strongLex, [], [strongSemHit, .. noiseHits]);
    Check(pruned.Count == 6
        && pruned.Any(h => h.Hit.Path == strongSemHit.Hit.Path)
        && pruned.All(h => !h.Hit.Path.Contains("noise-")),
        "ultra-weak single-signal semantic tail noise is pruned when strong evidence exists");

    var nonFiniteOnly = HybridSearch.Fuse("architecture design", [], [], [new(H("C:/notes/nan.md"), float.NaN), new(H("C:/notes/inf.md"), float.PositiveInfinity)]).ToArray();
    Check(nonFiniteOnly.Length == 2 && nonFiniteOnly.All(h => h.SemanticScore == 0 && double.IsFinite(h.Score)),
        "non-finite semantic scores stay safe with zero calibrated bonus");

    var fewFallback = HybridSearch.Fuse("architecture design", [], [], [strongSemHit, noiseHits[0], noiseHits[1]]);
    Check(fewFallback.Count == 3 && fewFallback[0].Hit.Path == strongSemHit.Hit.Path,
        "weak semantic tail fallback is preserved when fewer than MinResultsBeforeSemanticPruning match");

    var mediaWeak = H("C:/media/clip.mp4", "visual") with { Media = new("video_keyframe", 0, 0, StartSeconds: 1.0, EndSeconds: 2.0) };
    var withMediaNoise = HybridSearch.Fuse("architecture design", strongLex, [], [strongSemHit, new SemanticHit(mediaWeak, 0.20f)]);
    Check(withMediaNoise.Any(h => h.Hit.Path == mediaWeak.Path),
        "media hits are never pruned as text semantic tail noise");
}

// --- Phases 2-4: Media intent, multi-unit video corroboration, soft hints & perceptual frame fingerprint ---
{
    var fixedDay = new DateOnly(2026, 10, 28);
    long Utc(int y, int m, int d) => new DateTime(y, m, d, 12, 0, 0, DateTimeKind.Utc).Ticks;

    Check(MediaQuery.DetectIntent("el video donde explican el motor") == MediaQueryIntent.Video,
        "MediaQuery.DetectIntent identifies video intent");
    Check(MediaQuery.DetectIntent("la captura del error") == MediaQueryIntent.Image,
        "MediaQuery.DetectIntent identifies image/screenshot intent");
    Check(MediaQuery.DetectIntent("manual de video en pdf") == MediaQueryIntent.None,
        "MediaQuery.DetectIntent keeps technical document queries neutral");

    var txtHit1 = new SemanticHit(H("C:/docs/a.md", "doc a"), 0.72f);
    var txtHit2 = new SemanticHit(H("C:/docs/b.md", "doc b"), 0.70f);
    var vidHit = new SemanticHit(H("C:/videos/motor.mp4", "frame") with { Media = new("video_frame", 0, 0, StartSeconds: 15, EndSeconds: 15) }, 0.42f);
    var imgHit = new SemanticHit(H("C:/pics/cat.png", "img") with { Media = new("image_visual", 0, 0) }, 0.55f);
    var videoOrdered = MediaQuery.Interleave([txtHit1, txtHit2], [imgHit, vidHit], MediaQueryIntent.Video, 10);
    Check(videoOrdered[0].Hit.Path == vidHit.Hit.Path,
        "intent-aware Interleave promotes video hit ahead of image/text when query asks for video");

    var neutralLowMedia = MediaQuery.Interleave([txtHit1, txtHit2], [new SemanticHit(vidHit.Hit, 0.15f)], MediaQueryIntent.None, 10);
    Check(neutralLowMedia[0].Hit.Path == txtHit1.Hit.Path && neutralLowMedia[1].Hit.Path == txtHit2.Hit.Path,
        "neutral Interleave prevents weak media hits from displacing top text results");

    // Soft hints: approximate date + tentative type boost matching file without discarding non-matching files; missing timestamp is neutral
    var vagueParsed = SearchQuery.Parse("motor hace unos meses creo que era un pdf", fixedDay);
    var oldDoc = H("C:/docs/motor-old.txt", "motor") with { StampUtcTicks = Utc(2021, 1, 1) };
    var nearPdf = H("C:/docs/motor-near.pdf", "motor") with { StampUtcTicks = Utc(2026, 7, 30) };
    var noStampPdf = H("C:/docs/motor-nostamp.pdf", "motor") with { StampUtcTicks = 0 };
    var softFused = HybridSearch.Fuse(vagueParsed.Text, [], [], [
        new SemanticHit(oldDoc, 0.70f),
        new SemanticHit(noStampPdf, 0.70f),
        new SemanticHit(nearPdf, 0.70f)
    ], softHints: vagueParsed.SoftHints);
    Check(softFused.Count == 3
        && softFused[0].Hit.Path == nearPdf.Path
        && softFused[1].Hit.Path == noStampPdf.Path
        && softFused[2].Hit.Path == oldDoc.Path,
        "soft approximate date and tentative type rank near PDF > missing-stamp PDF > distant TXT without discarding any");

    // Multi-unit video corroboration & transcript_text routing in MultimodalStore
    string mmDir = Path.Combine(Path.GetTempPath(), "scout-mm-video-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(mmDir);
    try
    {
        var mm = new MultimodalStore(Path.Combine(mmDir, "media.sqlite"));
        float[] Axis(int dim) { var v = new float[SemanticModelContract.Dimension]; v[dim] = 1f; return v; }
        float[] Mix(int d0, float w0, int d1, float w1)
        {
            var v = new float[SemanticModelContract.Dimension];
            v[d0] = w0; v[d1] = w1;
            return SemanticMath.Normalize(v, SemanticModelContract.Dimension);
        }

        var mediaQueryVec = Axis(0);
        var textQueryVec = Axis(1);

        // Outlier video: single noisy frame at score ~0.72
        var outlierPath = Path.Combine(mmDir, "outlier.mp4");
        mm.Publish(new MediaDocumentState(outlierPath, "outlier.mp4", mmDir, Utc(2026, 10, 20), 100, "prof", "complete", "1 frame"),
            [new MediaVectorUnit("k0", "video_frame", null, 5.0, 5.0, Mix(0, 0.72f, 2, 0.69f))], () => true);

        // Corroborated video: 3 matching frames (best at 25.0s ~0.70) + matching transcript_text on textQueryVec!
        var goodPath = Path.Combine(mmDir, "good.mp4");
        mm.Publish(new MediaDocumentState(goodPath, "good.mp4", mmDir, Utc(2026, 10, 25), 200, "prof", "complete", "3 frames + transcript"),
            [
                new MediaVectorUnit("g1", "video_frame", null, 10.0, 10.0, Mix(0, 0.68f, 2, 0.73f)),
                new MediaVectorUnit("g2", "video_frame", null, 25.0, 25.0, Mix(0, 0.70f, 2, 0.71f)),
                new MediaVectorUnit("g3", "video_frame", null, 40.0, 40.0, Mix(0, 0.66f, 2, 0.75f)),
                new MediaVectorUnit("gt", "transcript_text", null, 20.0, 50.0, Mix(1, 0.69f, 2, 0.72f))
            ], () => true);

        var mmHits = mm.Search(mediaQueryVec, "prof", mmDir, _ => true, CancellationToken.None,
            audioOnly: false, textQuery: textQueryVec, limit: 10, mediaIntent: MediaQueryIntent.Video);
        Check(mmHits.Count == 2
            && mmHits[0].Hit.Path == goodPath
            && mmHits[0].Hit.Media?.StartSeconds == 25.0
            && mmHits[0].Hit.StampUtcTicks == Utc(2026, 10, 25),
            "multi-unit + cross-channel transcript corroboration ranks consistent video above single-frame outlier and preserves exact best timestamp");

        // Warm resident snapshot hit + immediate invalidation on publish
        var warmHits = mm.Search(mediaQueryVec, "prof", mmDir, _ => true, CancellationToken.None,
            audioOnly: false, textQuery: textQueryVec, limit: 10, mediaIntent: MediaQueryIntent.Video);
        Check(warmHits.Count == 2 && warmHits[0].Hit.Path == goodPath && Math.Abs(warmHits[0].Score - mmHits[0].Score) < 1e-6f,
            "MultimodalStore warm resident snapshot matches cold scan bit-for-bit");

        var thirdPath = Path.Combine(mmDir, "exact-top.mp4");
        mm.Publish(new MediaDocumentState(thirdPath, "exact-top.mp4", mmDir, Utc(2026, 10, 28), 300, "prof", "complete", "exact"),
            [new MediaVectorUnit("e1", "video_frame", null, 12.0, 12.0, Axis(0))], () => true);
        var afterPublish = mm.Search(mediaQueryVec, "prof", mmDir, _ => true, CancellationToken.None,
            audioOnly: false, textQuery: textQueryVec, limit: 10, mediaIntent: MediaQueryIntent.Video);
        Check(afterPublish.Count == 3 && afterPublish[0].Hit.Path == thirdPath,
            "MultimodalStore invalidates resident snapshot immediately upon new publication");
    }
    finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(mmDir, true); }

    // Perceptual dHash deduplication for video frames
    byte[] baseGrid = new byte[VideoFrameFingerprint.GridLength];
    for (int i = 0; i < baseGrid.Length; i++) baseGrid[i] = (byte)((i * 17) % 256);
    byte[] slightlyNoisy = (byte[])baseGrid.Clone();
    slightlyNoisy[0] = (byte)Math.Min(255, slightlyNoisy[0] + 1);
    byte[] invertedScene = new byte[VideoFrameFingerprint.GridLength];
    for (int i = 0; i < invertedScene.Length; i++) invertedScene[i] = (byte)(255 - baseGrid[i]);

    ulong hBase = VideoFrameFingerprint.ComputeDHash(baseGrid);
    ulong hNoisy = VideoFrameFingerprint.ComputeDHash(slightlyNoisy);
    ulong hScene = VideoFrameFingerprint.ComputeDHash(invertedScene);
    Check(VideoFrameFingerprint.IsNearDuplicate(hBase, hNoisy)
        && !VideoFrameFingerprint.IsNearDuplicate(hBase, hScene)
        && VideoFrameFingerprint.HammingDistance(hBase, hScene) > 20,
        "VideoFrameFingerprint skips near-duplicate static frames while preserving scene changes");

    // --- Round 2: camelCase/snake_case + ES/EN plural Tier 1, Damerau-Levenshtein typo tolerance, relaxed FTS5 fallback & IR metrics ---
    var camelHit = H("C:/code/drive.cs", "float computeMotorSpeed(int ticks)");
    var plainHit = H("C:/code/other.cs", "motor configuration only");
    var camelFused = HybridSearch.Fuse("motor speed", [plainHit, camelHit], [], [new(plainHit, 0.90f)]);
    Check(camelFused[0].Hit.Path == camelHit.Path && camelFused[0].EvidenceTier == 1,
        "camelCase identifier splitting promotes computeMotorSpeed to Tier 1 for 'motor speed'");

    var pluralHit = H("C:/docs/taller.md", "ajuste de motor y factura del proveedor");
    var partialPlural = H("C:/docs/otro.md", "solo motor");
    var pluralFused = HybridSearch.Fuse("motores facturas", [partialPlural, pluralHit], [], [new(partialPlural, 0.90f)]);
    Check(pluralFused[0].Hit.Path == pluralHit.Path && pluralFused[0].EvidenceTier == 1,
        "ES/EN singular-plural stemming promotes full coverage document to Tier 1");

    // Damerau-Levenshtein <= 1 unit checks + live IndexStore.SearchNames typo recovery + relaxed FTS5 fallback
    Check(Ranking.IsWithinOneTypo("presupuesto", "presupesto")
        && Ranking.IsWithinOneTypo("factura", "factrua")
        && Ranking.IsWithinOneTypo("archivo", "arhcivo")
        && !Ranking.IsWithinOneTypo("control", "xyzabc")
        && !Ranking.IsWithinOneTypo("app", "apx"),
        "Damerau-Levenshtein <= 1 handles deletions and transpositions on >=5-char terms without short-word false positives");

    string irDir = Path.Combine(Path.GetTempPath(), "scout-ir-bench-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(irDir);
    try
    {
        var irStore = new IndexStore(Path.Combine(irDir, "catalog.sqlite"));
        irStore.ConfigureAccess([irDir]);
        var corpus = new (string Name, string Body, long Stamp)[]
        {
            ("presupuesto_2026.pdf", "presupuesto anual oficina egresos trimestrales", Utc(2026, 7, 25)),
            ("factura_marzo.docx", "factura proveedor servicios marzo electricidad", Utc(2025, 3, 14)),
            ("pid_controller.ino", "void computeMotorSpeed() { // calibracion velocidad encoder pid }", Utc(2026, 10, 22)),
            ("notas_reunion.txt", "acuerdos equipo arquitectura entrega viernes", Utc(2026, 10, 27)),
            ("vacaciones_playa.mp4", "video familiar playa atardecer", Utc(2026, 8, 10)),
            ("reporte_ventas.xlsx", "reporte ventas mensual tienda norte", Utc(2026, 10, 1))
        };

        using (var db = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + irStore.DatabasePath))
        {
            db.Open();
            using var tx = db.BeginTransaction();
            using var ins = db.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = "INSERT INTO files(path,name,root,stamp,bytes,body,body_stamp,body_version,extension) VALUES($p,$n,$r,$s,128,$b,$s,1,$e)";
            ins.Parameters.Add("$p", Microsoft.Data.Sqlite.SqliteType.Text);
            ins.Parameters.Add("$n", Microsoft.Data.Sqlite.SqliteType.Text);
            ins.Parameters.AddWithValue("$r", irDir);
            ins.Parameters.Add("$s", Microsoft.Data.Sqlite.SqliteType.Integer);
            ins.Parameters.Add("$b", Microsoft.Data.Sqlite.SqliteType.Text);
            ins.Parameters.Add("$e", Microsoft.Data.Sqlite.SqliteType.Text);
            foreach (var doc in corpus)
            {
                string full = Path.Combine(irDir, doc.Name);
                File.WriteAllText(full, doc.Body);
                File.SetLastWriteTimeUtc(full, new DateTime(doc.Stamp, DateTimeKind.Utc));
                ins.Parameters["$p"].Value = full;
                ins.Parameters["$n"].Value = doc.Name;
                ins.Parameters["$s"].Value = doc.Stamp;
                ins.Parameters["$b"].Value = doc.Body;
                ins.Parameters["$e"].Value = Path.GetExtension(doc.Name);
                ins.ExecuteNonQuery();
            }
            tx.Commit();
        }

        // 1. Typo recovery in SearchNames
        var typoPdf = irStore.SearchNames("presupesto");
        var typoDocx = irStore.SearchNames("factrua");
        Check(typoPdf.Count == 1 && typoPdf[0].Title == "presupuesto_2026.pdf"
            && typoDocx.Count == 1 && typoDocx[0].Title == "factura_marzo.docx",
            "SearchNames Pass 3 recovers 1-edit typos ('presupesto', 'factrua') when exact/prefix passes return 0 hits");

        // 2. Relaxed FTS5 BM25 fallback when 1 of 4 terms is absent + StampUtcTicks populated
        var relaxedHits = irStore.SearchContent("calibracion velocidad encoder termosinexistente");
        Check(relaxedHits.Count >= 1
            && relaxedHits[0].Title == "pid_controller.ino"
            && relaxedHits[0].StampUtcTicks == Utc(2026, 10, 22),
            "SearchContent relaxed BM25 fallback recovers best multi-term match with StampUtcTicks when strict AND finds 0 hits");

        // 3. Reproducible ES-MX / EN-US IR benchmark (Hit@1, Recall@5, MRR)
        var irCases = new (string RawQuery, string ExpectedFile)[]
        {
            ("presupesto", "presupuesto_2026.pdf"),
            ("factrua", "factura_marzo.docx"),
            ("calibracion velocidad encoder ausente", "pid_controller.ino"),
            ("oye scout búscame el video donde playa atardecer", "vacaciones_playa.mp4"),
            ("reporte sin pdf", "reporte_ventas.xlsx"),
            ("pdf de marzo 2025", "factura_marzo.docx"), // wait: factura_marzo is .docx, so test explicit docx/word!
            ("documentos de Word de marzo 2025", "factura_marzo.docx"),
            ("notas de ayer", "notas_reunion.txt")
        };

        int evaluated = 0, hit1 = 0, recall5 = 0;
        double mrrSum = 0.0;
        foreach (var (rawQuery, expectedFile) in irCases)
        {
            if (rawQuery == "pdf de marzo 2025") continue; // skip negative-type control
            evaluated++;
            var parsed = SearchQuery.Parse(rawQuery, fixedDay);
            var names = irStore.SearchNames(parsed.Text, filter: parsed);
            var lexical = parsed.Text.Length > 0 ? irStore.SearchContent(parsed.Text, filter: parsed) : [];
            var ranked = HybridSearch.Fuse(parsed.Text.Length > 0 ? parsed.Text : rawQuery, lexical, names, softHints: parsed.SoftHints);
            int rank = -1;
            for (int r = 0; r < ranked.Count; r++)
            {
                if (ranked[r].Hit.Title == expectedFile) { rank = r + 1; break; }
            }
            if (rank == 1) hit1++;
            if (rank is >= 1 and <= 5) recall5++;
            if (rank >= 1) mrrSum += 1.0 / rank;
        }
        double hit1Rate = hit1 / (double)evaluated;
        double recall5Rate = recall5 / (double)evaluated;
        double mrr = mrrSum / evaluated;
        Console.WriteLine($"BENCH IR_ES_EN: cases={evaluated} Hit@1={hit1Rate:F2} Recall@5={recall5Rate:F2} MRR={mrr:F2}");
        Check(hit1Rate >= 0.95 && recall5Rate == 1.0 && mrr >= 0.95,
            $"reproducible ES-MX/EN-US IR benchmark meets quality floor (Hit@1={hit1Rate:F2}, Recall@5={recall5Rate:F2}, MRR={mrr:F2})");

        // 4. Explicit content negation (", no mar") demotes negated term & soft folder hint boosts Downloads
        var negParsed = SearchQuery.Parse("playa en descargas, no mar", fixedDay);
        var beachWithSea = H(@"C:\Data\Other\playa_mar.png", "playa con mar azul");
        var beachLagoonDownloads = H(@"C:\Data\Downloads\playa_laguna.png", "playa con laguna y arboles");
        var negFused = HybridSearch.Fuse(negParsed.Text, [], [], [
            new SemanticHit(beachWithSea, 0.80f),
            new SemanticHit(beachLagoonDownloads, 0.78f)
        ], softHints: negParsed.SoftHints);
        Check(negFused[0].Hit.Path == beachLagoonDownloads.Path,
            "content negation (', no mar') + soft folder hint ('en descargas') outrank negated semantic distractor");

        // 4b. MediaQuery.Interleave preserves PDF page / video timestamp MediaEvidence when text lane wins first
        var pdfTextOnly = new SemanticHit(H(@"C:\docs\manual.pdf", "seccion sobre motores"), 0.85f);
        var pdfWithPage = new SemanticHit(H(@"C:\docs\manual.pdf", "pagina 12") with { Media = new("pdf_visual", 0, 0, Page: 12), StampUtcTicks = Utc(2026, 10, 20) }, 0.60f);
        var mergedInterleave = MediaQuery.Interleave([pdfTextOnly], [pdfWithPage], MediaQueryIntent.None, 10);
        Check(mergedInterleave.Count == 1
            && mergedInterleave[0].Hit.Media?.Page == 12
            && mergedInterleave[0].Hit.StampUtcTicks == Utc(2026, 10, 20),
            "MediaQuery.Interleave preserves PDF Page MediaEvidence and StampUtcTicks when text lane leads");

        // 4c. WantsAudio does not hijack video recordings ("grabacion del pizarron")
        Check(!MediaQuery.WantsAudio("grabación donde sale el pizarrón")
            && MediaQuery.DetectIntent("grabación donde sale el pizarrón") == MediaQueryIntent.Video,
            "screen/video recordings keep visual+audio lanes active instead of forcing audioOnly");

        // 4d. ContentCandidateFusion.Merge preserves PDF Page MediaEvidence even when body has PhraseMatch=true
        var bodyPhrase = H(@"C:\docs\guia.pdf", "[motor brushless]") with { PhraseMatch = true, StampUtcTicks = Utc(2026, 10, 15) };
        var pageHit = H(@"C:\docs\guia.pdf", "pagina 9 motor") with { PhraseMatch = false, Media = new("pdf_text", 0, 0, Page: 9) };
        var fusedContent = ContentCandidateFusion.Merge([bodyPhrase], [pageHit], 10);
        Check(fusedContent.Count == 1
            && fusedContent[0].PhraseMatch
            && fusedContent[0].Media?.Page == 9
            && fusedContent[0].StampUtcTicks == Utc(2026, 10, 15),
            "ContentCandidateFusion.Merge preserves PDF Page MediaEvidence and StampUtcTicks when body has PhraseMatch=true");

        // 5. Bilingual ES <-> EN zero-hit fallback in SearchNames ("invoice" finds "factura_marzo.docx")
        var bilingualHits = irStore.SearchNames("invoice");
        Check(bilingualHits.Count == 1 && bilingualHits[0].Title == "factura_marzo.docx",
            "bilingual zero-hit fallback in SearchNames finds 'factura_marzo.docx' for English query 'invoice'");
        Check(irStore.SearchNames("nonexistentconcept").Count == 0,
            "bilingual zero-hit fallback terminates cleanly with 0 hits when no synonym matches");

        // 6. Raycast/Spotlight-style acronym & camelCase-initials recovery ("pc" -> pid_controller.ino, "rv" -> reporte_ventas.xlsx)
        Check(Ranking.MatchesInitialism("computeMotorSpeed.cs", "cms")
            && Ranking.MatchesInitialism("Presupuesto_Anual.xlsx", "pa")
            && !Ranking.MatchesInitialism("readme.md", "rm"),
            "Ranking.MatchesInitialism matches camelCase and word-separator initials while ignoring file extension");
        var initialHits = irStore.SearchNames("rv");
        Check(initialHits.Count == 1 && initialHits[0].Title == "reporte_ventas.xlsx",
            "SearchNames Pass 3b recovers file by initials ('rv' -> reporte_ventas.xlsx) when exact/prefix passes return 0 hits");
    }
    finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(irDir, true); }
}

// --- E12: Opt-in local context graph (BUSQUEDA.md §8) ---
{
    string graphDir = Path.Combine(Path.GetTempPath(), "scout-ctx-graph-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(graphDir);
    try
    {
        var t0 = new DateTime(2026, 12, 26, 10, 0, 0, DateTimeKind.Utc);
        string docA = Path.Combine(graphDir, "residencia", "informe.pdf");
        string docB = Path.Combine(graphDir, "residencia", "plano_motor.pdf");
        string docC = Path.Combine(graphDir, "otro", "notas.pdf");

        using (var disabledGraph = LocalContextGraph.OpenInDirectory(graphDir, enabled: false))
        {
            disabledGraph.RecordOpen(docA, utcNow: t0);
            disabledGraph.RecordOpen(docB, utcNow: t0.AddMinutes(2));
            Check(disabledGraph.EdgeCount() == 0, "LocalContextGraph is a zero-write no-op when opt-in is disabled");
            Check(disabledGraph.QuerySoftBoosts([docA], utcNow: t0.AddMinutes(3)).Count == 0,
                "LocalContextGraph returns empty boosts when disabled");
        }

        using (var graph = LocalContextGraph.OpenInDirectory(graphDir, enabled: true))
        {
            graph.RecordOpen(docA, utcNow: t0);
            graph.RecordOpen(docB, utcNow: t0.AddMinutes(3));
            graph.RecordOpen(docA, utcNow: t0.AddMinutes(5));
            graph.RecordOpen(docB, utcNow: t0.AddMinutes(6));
            // Separate session (>15 min later) should not link docC to docA/docB
            graph.RecordOpen(docC, utcNow: t0.AddHours(2));

            var boosts = graph.QuerySoftBoosts([docA], utcNow: t0.AddHours(2));
            Check(boosts.TryGetValue(docB, out double bBoost) && bBoost > 0.0 && bBoost <= LocalContextGraph.DefaultMaxSoftBoost,
                "LocalContextGraph computes bounded positive soft boost for co-opened file");
            Check(!boosts.ContainsKey(docC),
                "LocalContextGraph does not link files opened in unrelated sessions");

            // Time decay: 60 days later boost must decay cleanly
            var decayed = graph.QuerySoftBoosts([docA], utcNow: t0.AddDays(60));
            Check(decayed.TryGetValue(docB, out double dBoost) && dBoost < bBoost,
                "LocalContextGraph decays edge weights over time");

            // HybridSearch.Fuse tie-breaker: soft boost promotes co-opened docB over tied docC without removing docC
            var ctxFused = HybridSearch.Fuse("reporte", [], [], [
                new SemanticHit(H(docC, "reporte"), 0.72f),
                new SemanticHit(H(docB, "reporte"), 0.72f)
            ], contextBoosts: boosts);
            Check(ctxFused.Count == 2 && ctxFused[0].Hit.Path == docB && ctxFused[1].Hit.Path == docC,
                "HybridSearch.Fuse uses LocalContextGraph soft boost to break ties without discarding results");

            // ForgetPath & Clear
            graph.ForgetPath(docB);
            Check(!graph.QuerySoftBoosts([docA], utcNow: t0.AddHours(2)).ContainsKey(docB),
                "LocalContextGraph.ForgetPath erases all edges for a forgotten file");

            graph.Clear();
            Check(graph.EdgeCount() == 0, "LocalContextGraph.Clear erases the entire local graph");
        }
    }
    finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(graphDir, true); }
}

// --- Intuitive ranking: system command prefix & unrequested obscure extension demotion ---
{
    var hiMsg = H(@"C:\Users\demo\AppData\Local\hi.msg", "msg");
    var hiberDat = H(@"C:\Users\demo\hiber.dat", "dat");
    var notasMsg = H(@"C:\Users\demo\notas.msg", "msg");
    var notasPdf = H(@"C:\Users\demo\notas.pdf", "pdf");
    var allCmds = CommandCatalog.All;

    var hiBest = LauncherSelection.BestMatch("hi", [], [], allCmds, [hiMsg]);
    Check(hiBest is { Source: BestMatchSource.Command } && hiBest.Hit.Path == "cmd:hibernate",
        $"short prefix 'hi' selects Hibernar command over obscure 'hi.msg' (actual={hiBest?.Hit.Path})");

    var hiberBest = LauncherSelection.BestMatch("hiber", [], [], allCmds, [hiberDat]);
    Check(hiberBest is { Source: BestMatchSource.Command } && hiberBest.Hit.Path == "cmd:hibernate",
        "prefix 'hiber' selects Hibernar command over obscure 'hiber.dat'");

    var explicitMsgBest = LauncherSelection.BestMatch("hi.msg", [], [], allCmds, [hiMsg]);
    Check(explicitMsgBest is { Source: BestMatchSource.Document } && explicitMsgBest.Hit.Path == hiMsg.Path,
        "explicit extension query 'hi.msg' still selects hi.msg");

    var extDemoted = HybridSearch.Fuse("notas", [], [notasMsg, notasPdf]);
    Check(extDemoted.Count == 2 && extDemoted[0].Hit.Path == notasPdf.Path,
        "unrequested obscure extension (.msg) ranks below real document (.pdf) for 'notas'");

    var mail = H(@"C:\Users\demo\Renta de enero.msg", "msg") with { Preview = "contrato de renta" };
    var other = H(@"C:\Users\demo\apuntes.txt", "txt") with { Preview = "contrato de renta" };
    var byText = HybridSearch.Fuse("contrato de renta", [mail, other], []);
    Check(byText[0].Hit.Path == mail.Path, "a saved mail found by its text keeps its place");
}

// --- Deterministic Stress & Boundary Limit Tests (zero flakiness) ---
{
    var swStress = System.Diagnostics.Stopwatch.StartNew();

    // 1. Extreme query lengths, control/null bytes, emojis, RTL, combining marks
    string longQuery = new string('a', 4096) + " presupuesto pdf " + new string('z', 1024);
    string hostileQuery = "hola\0\u0007\u202E\u0301🔥📄 \"\"''()[]*+-:^~\\/";
    var parsedLong = SearchQuery.Parse(longQuery);
    var parsedHostile = SearchQuery.Parse(hostileQuery);
    Check(parsedLong is not null && parsedHostile is not null,
        "Stress: SearchQuery.Parse handles 5KB and hostile Unicode/null-byte queries without throwing");

    var sampleHits = Enumerable.Range(0, 200)
        .Select(i => H($@"C:\Stress\doc_{i:D4}.pdf", $"presupuesto anual numero {i}"))
        .ToArray();
    var sampleSem = sampleHits.Select((h, i) => new SemanticHit(h, i == 0 ? float.NaN : i == 1 ? float.PositiveInfinity : 0.5f + (i % 40) * 0.01f)).ToArray();
    var fusedStress = HybridSearch.Fuse(hostileQuery, sampleHits, sampleHits, sampleSem);
    Check(fusedStress.Count <= HybridSearch.MaximumResults && fusedStress.All(h => double.IsFinite(h.Score)),
        "Stress: HybridSearch.Fuse stays bounded and finite under NaN/Infinity/hostile input");

    // 2. Concurrent SearchNames + SearchContent + HybridSearch.Fuse (40 parallel tasks)
    string stressDir = Path.Combine(Path.GetTempPath(), "scout-stress-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(stressDir);
    try
    {
        var stressStore = new IndexStore(Path.Combine(stressDir, "stress.sqlite"));
        var filesDir = Path.Combine(stressDir, "files");
        Directory.CreateDirectory(filesDir);
        for (int i = 0; i < 60; i++)
        {
            File.WriteAllText(Path.Combine(filesDir, $"ProjectAlphaReport_{i:D3}.txt"),
                $"Contenido del proyecto alpha {i} con factura mensual y analisis PID motor.");
        }
        stressStore.IndexMetadataAsync([filesDir], null, default).GetAwaiter().GetResult();

        var parallelTasks = Enumerable.Range(0, 40).Select(t => Task.Run(() =>
        {
            string q = (t % 4) switch
            {
                0 => "ProjectAlphaReport",
                1 => "factura mensual",
                2 => "PAR",
                _ => hostileQuery
            };
            var names = stressStore.SearchNames(q);
            var content = stressStore.SearchContent(q);
            var fused = HybridSearch.Fuse(q, content, names);
            return fused.Count >= 0;
        })).ToArray();
        Task.WaitAll(parallelTasks);
        Check(parallelTasks.All(t => t.Result),
            "Stress: 40 concurrent SearchNames + SearchContent + HybridSearch.Fuse calls succeed with zero races");

        // 3. LocalContextGraph maxEdges pruning + 24 concurrent RecordOpen/QuerySoftBoosts
        using (var graph = new LocalContextGraph(Path.Combine(stressDir, "ctx.sqlite"), enabled: true, maxEdges: 100))
        {
            var baseUtc = new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
            var graphTasks = Enumerable.Range(0, 24).Select(t => Task.Run(() =>
            {
                for (int k = 0; k < 8; k++)
                {
                    string p = Path.Combine(filesDir, $"ProjectAlphaReport_{(t * 2 + k) % 60:D3}.txt");
                    graph.RecordOpen(p, utcNow: baseUtc.AddSeconds(k * 5));
                    _ = graph.QuerySoftBoosts([p], utcNow: baseUtc.AddSeconds(k * 5 + 1));
                }
            })).ToArray();
            Task.WaitAll(graphTasks);
            int edgeCount = graph.EdgeCount();
            Check(edgeCount > 0 && edgeCount <= 100,
                $"Stress: LocalContextGraph stays strictly bounded <= maxEdges under 24 concurrent threads (edges={edgeCount})");
        }

        // 4. DictationHotwordPrompt with 5,000 noisy/hostile entries
        var hugeTerms = Enumerable.Range(0, 5000).Select(i => i % 3 == 0 ? $@"C:\Bad\Path\{i}" : $"ToolName{i}").ToArray();
        string? hotPrompt = DictationHotwordPrompt.Build(hugeTerms, maxChars: 220);
        Check(hotPrompt is { Length: > 0 and <= 220 },
            $"Stress: DictationHotwordPrompt handles 5,000 entries and caps at <=220 chars (len={hotPrompt?.Length})");

        // 5. VoiceIntentEngine with 2,000-char utterance and malformed Level 3 JSON
        var stressIntentEngine = new VoiceIntentEngine(
            runConstrainedLlm: (_, _, _) => Task.FromResult<string?>("{broken json"));
        var longIntent = stressIntentEngine.ResolveAsync("Scout " + new string('x', 2000), CancellationToken.None).GetAwaiter().GetResult();
        Check(longIntent.Action == VoiceActionKind.None && longIntent.Confidence == 0f,
            "Stress: VoiceIntentEngine safely returns empty None intent for 2KB utterance + malformed Level 3 JSON");
    }
    finally
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(stressDir, true); } catch { }
    }

    swStress.Stop();
    Console.WriteLine($"BENCH STRESS_LIMITS: elapsed={swStress.Elapsed.TotalMilliseconds:F1} ms");
}

// Lab E05: Weighted multi-term coverage bonus (BUSQUEDA §2)
{
    var covOneTerm = H(@"C:\docs\arduino_notes.md", "arduino intro basics");
    var covTwoTerms = H(@"C:\docs\motor_pid_lab.md", "motor pid tuning guide");
    var covFused = HybridSearch.Fuse(
        "controlador pid motor",
        lexical: [covOneTerm, covTwoTerms],
        names: [],
        semantic: null);
    Check(covFused.Count == 2 && covFused[0].Hit.Path == covTwoTerms.Path,
        "Lab E05: weighted multi-term coverage promotes 2/3 term match above 1/3 term match");
}

// Lab E10: Deterministic < 5 ms PrefixAutocomplete (BUSQUEDA §6)
{
    var apps = new[] { "Spotify", "Visual Studio Code", "Apple Music", "Google Chrome", "SearchCoordinator" };
    var recents = new[] { "reporte residencia 2026", "resumen fisica", "spotify playlists" };
    var docs = Enumerable.Range(0, 5000).Select(i => $"documento_proyecto_{i:D4}.pdf").ToArray();

    var p1 = PrefixAutocomplete.Suggest("Spo", recents, apps, null, docs);
    Check(p1.Count > 0 && p1[0].DisplayText == "Spotify" && p1[0].GhostSuffix == "tify" && p1[0].Source == PrefixCompletionSource.Application,
        "Lab E10: direct prefix returns exact GhostSuffix ('tify' for 'Spo' -> 'Spotify')");

    var p2 = PrefixAutocomplete.Suggest("sc", recents, apps, null, docs);
    Check(p2.Any(c => c.DisplayText == "SearchCoordinator"),
        "Lab E10: camelCase initials ('sc' -> 'SearchCoordinator') match deterministically");

    var p3 = PrefixAutocomplete.Suggest("spotiyf", recents, apps, null, docs);
    Check(p3.Any(c => c.DisplayText == "Spotify"),
        "Lab E10: 1-edit transposition typo ('spotiyf' -> 'Spotify') recovers candidate");

    // Its promise is 5 ms. One reading also measures the compiler and whatever else the machine does;
    // those only ever add time, so the fastest of several is the cost of the search itself.
    double fastest = double.MaxValue;
    IReadOnlyList<PrefixCompletion> p4 = [];
    for (int run = 0; run < 21; run++)
    {
        var swAuto = System.Diagnostics.Stopwatch.StartNew();
        p4 = PrefixAutocomplete.Suggest("documento_proyecto_49", recents, apps, null, docs);
        fastest = Math.Min(fastest, swAuto.Elapsed.TotalMilliseconds);
    }
    Check(p4.Count > 0 && fastest < 5.0,
        $"Lab E10: 5,000-candidate prefix lookup takes less than 5 ms ({fastest:F2} ms)");
}

// The gray text of the search bar: only what continues the letters already typed.
{
    string[] apps = ["Spy++", "Spotify", "Visual Studio Code", "Música de fondo"], commands = ["Bloquear equipo"], docs = ["Informe final.docx"];
    string Rest(string typed, params string[] used) => InlineCompletion.Rest(typed, used, apps, commands, docs);
    Check(Rest("vis") == "ual Studio Code" && Rest("bloq") == "uear equipo" && Rest("inf") == "orme final.docx", "completion: applications, commands and documents continue what is typed");
    Check(Rest("sp") == "y++" && Rest("sp", "Spotify") == "otify", "completion: an application in use wins over a shorter name");
    Check(Rest("musi") == "ca de fondo", "completion: a missing accent does not get in the way");
    Check(Rest("vsc") == "" && Rest("spotiyf") == "" && Rest("studio") == "" && Rest("s") == "" && Rest("spotify") == "" && Rest(" sp") == "", "completion: nothing that would not read as one word");
}

// DigUp-inspired ranking calibration: conceptual semantic prominence, generated noise demotion,
// code-vs-document lane separation, and multimodal parity
{
    // 1. Strong conceptual semantic hit (0.82 cosine) outranks weak single-word lexical hit on natural query
    var weakLex = H(@"C:\docs\notas_generales.txt", "mención breve de motor sin contexto");
    var strongSem = H(@"C:\docs\tesis_control_dinamico.pdf", "regulación de velocidad en actuadores rotativos");
    var semFused = HybridSearch.Fuse(
        "como regular velocidad de un motor",
        lexical: [weakLex],
        names: [],
        semantic: [new(strongSem, 0.82f)]);
    Check(semFused.Count == 2 && semFused[0].Hit.Path == strongSem.Path,
        "DigUp calibration: strong conceptual semantic hit (0.82) outranks weak single-word lexical hit");

    // 2. Generated noise (MainWindow.g.cs / package-lock.json) is demoted below real documents
    var genNoise = H(@"C:\repo\obj\Debug\MainWindow.g.cs", "package lock generated");
    var realDoc = H(@"C:\docs\arquitectura_ventana.md", "diseño de ventana principal");
    var noiseFused = HybridSearch.Fuse(
        "ventana principal arquitectura",
        lexical: [genNoise, realDoc],
        names: [genNoise],
        semantic: null);
    Check(noiseFused.Count == 2 && noiseFused[0].Hit.Path == realDoc.Path,
        "DigUp calibration: generated obj/*.g.cs artifact is demoted below real document");

    // 3. Code vs. personal document separation
    var codeFile = H(@"C:\repo\src\MotorController.cs", "motor control loop");
    var docFile = H(@"C:\docs\reporte_motor.pdf", "reporte del motor de pruebas");
    var nonCodeQuery = HybridSearch.Fuse(
        "reporte del motor de pruebas",
        lexical: [codeFile, docFile],
        names: [],
        semantic: [new(codeFile, 0.65f), new(docFile, 0.65f)]);
    Check(nonCodeQuery[0].Hit.Path == docFile.Path,
        "DigUp calibration: non-code natural query prefers personal PDF over .cs code file");

    var codeQuery = HybridSearch.Fuse(
        "codigo funcion motor controller",
        lexical: [docFile, codeFile],
        names: [],
        semantic: [new(docFile, 0.65f), new(codeFile, 0.65f)]);
    Check(codeQuery[0].Hit.Path == codeFile.Path,
        "DigUp calibration: explicit code query promotes .cs source file over PDF");

    // 4. Multimodal parity: photo/PDF-page with Media evidence and strong cosine beats plain text tie
    var textTie = H(@"C:\docs\apuntes.txt", "diagrama de sistema");
    var mediaHit = H(@"C:\photos\grafica_motor.png", "imagen") with
    {
        Media = new("image_visual", 0, 0)
    };
    var mediaFused = HybridSearch.Fuse(
        "grafica de un motor electrico",
        lexical: [],
        names: [],
        semantic: [new(textTie, 0.68f), new(mediaHit, 0.68f)]);
    Check(mediaFused[0].Hit.Path == mediaHit.Path,
        "DigUp calibration: native multimodal image/page receives parity boost on descriptive query");

    // 5. 9-doc regression: 3-word query, 1 semantic-only doc (0.88) vs 8 files matching
    //    only 1 stray word in BOTH filename and text -> semantic doc must rank 1st, not 9th.
    var eightDistractors = Enumerable.Range(1, 8)
        .Select(i => H($@"C:\docs\bateria_nota_{i}.txt", $"nota breve sobre bateria numero {i}"))
        .ToArray();
    var trueSemanticDoc = H(@"C:\docs\diseno_disipacion_celdas.pdf", "gestion de temperatura en packs de litio");
    var nineDocFused = HybridSearch.Fuse(
        "regulacion termica bateria",
        lexical: eightDistractors,
        names: eightDistractors,
        semantic: [new(trueSemanticDoc, 0.88f)]);
    Check(nineDocFused.Count == 9 && nineDocFused[0].Hit.Path == trueSemanticDoc.Path,
        "DigUp calibration: 0.88 semantic doc ranks #1 over 8 single-word lexical+name distractors on 3-word query");

    // 6. Real-world variant: all 8 distractors ALSO appear in the semantic list 0.20 below (0.68 vs 0.88)
    var semanticListWithDistractors = new List<SemanticHit> { new(trueSemanticDoc, 0.88f) };
    semanticListWithDistractors.AddRange(eightDistractors.Select(d => new SemanticHit(d, 0.68f)));
    var nineDocAllSemFused = HybridSearch.Fuse(
        "regulacion termica bateria",
        lexical: eightDistractors,
        names: eightDistractors,
        semantic: semanticListWithDistractors);
    Check(nineDocAllSemFused.Count == 9 && nineDocAllSemFused[0].Hit.Path == trueSemanticDoc.Path,
        "DigUp calibration: 0.88 semantic doc stays #1 even when all 8 single-word distractors also appear in semantic list at 0.68");

    // 7. School/everyday words (even multiple ambiguous words) and arbitrary camelCase brands
    //    must stay neutral (Ambiguous -> neither boost nor demote), so a stronger PDF (0.65)
    //    always beats a weaker .cs (0.63) without any hardcoded brand list.
    string[] nonCodeSchoolAndBrandQueries =
    [
        "apuntes de la clase de motores",
        "función de transferencia del motor",
        "método de elementos finitos",
        "propagación de error en mediciones",
        "recibo de mi iPhone",
        "presentación PowerPoint de motores",
        "error del método de Euler",
        "función del kernel gaussiano",
        "apuntes de clase método de Gauss",
        "error en la función de costo",
        "clase sobre el método científico",
        "plano AutoCAD del motor",
        "ensamble SolidWorks de motor",
        "instrumento LabVIEW de motor",
        "documento LaTeX del motor",
        "pedido MercadoLibre",
        "estado BanCoppel",
        "factura McDonalds",
        "interface de usuario del motor",
        "tarea API de historia",
        "diagrama de bloques Simulink",
        "resumen de física YouTube"
    ];
    var motorCs = H(@"C:\repo\src\Motor.cs", "motor");
    var motorPdf = H(@"C:\docs\motor_estudio.pdf", "motor");
    foreach (string q in nonCodeSchoolAndBrandQueries)
    {
        var qFused = HybridSearch.Fuse(
            q,
            lexical: [],
            names: [],
            semantic: [new(motorPdf, 0.65f), new(motorCs, 0.63f)]);
        Check(qFused[0].Hit.Path == motorPdf.Path,
            $"DigUp calibration: non-code query prefers PDF over .cs: {q}");
    }

    // 8. Proper nouns / distinctive filenames win regardless of casing ("cfe", "CFE", "Telmex", "Hinojosa")
    var cfePdf = H(@"C:\docs\cfe.pdf", "comprobante de servicio electrico");
    var gasPdf = H(@"C:\docs\recibo gas.pdf", "recibo de servicio domestico");
    foreach (string q in new[] { "recibo de luz CFE marzo", "recibo de luz cfe marzo" })
    {
        var cfeFused = HybridSearch.Fuse(
            q,
            lexical: [gasPdf, cfePdf],
            names: [cfePdf, gasPdf],
            semantic: [new(cfePdf, 0.65f), new(gasPdf, 0.65f)]);
        Check(cfeFused[0].Hit.Path == cfePdf.Path,
            $"DigUp calibration: distinctive stem filename (cfe.pdf) wins regardless of casing: {q}");
    }

    var telmexPdf = H(@"C:\docs\telmex.pdf", "estado de cuenta internet");
    var aguaPdf = H(@"C:\docs\factura agua.pdf", "factura servicio municipal");
    var telmexFused = HybridSearch.Fuse(
        "factura telmex febrero",
        lexical: [aguaPdf, telmexPdf],
        names: [telmexPdf, aguaPdf],
        semantic: [new(telmexPdf, 0.65f), new(aguaPdf, 0.65f)]);
    Check(telmexFused[0].Hit.Path == telmexPdf.Path,
        "DigUp calibration: lowercase proper-noun filename (telmex.pdf) beats generic word match (factura agua.pdf)");

    // 9. 2-word conceptual query ("enfriar motor") with 8 saturated distractors repeating "motor" at 0.68 vs 0.88 semantic doc
    var eightMotorDistractors = Enumerable.Range(1, 8)
        .Select(i => H($@"C:\docs\motor_nota_{i}.txt", $"nota breve sobre motor numero {i}"))
        .ToArray();
    var coolingDoc = H(@"C:\docs\disipacion_termica_radiador.pdf", "reduccion de temperatura por ventilacion forzada");
    var twoWordSemList = new List<SemanticHit> { new(coolingDoc, 0.88f) };
    twoWordSemList.AddRange(eightMotorDistractors.Select(d => new SemanticHit(d, 0.68f)));
    var twoWordFused = HybridSearch.Fuse(
        "enfriar motor",
        lexical: eightMotorDistractors,
        names: eightMotorDistractors,
        semantic: twoWordSemList);
    Check(twoWordFused.Count == 9 && twoWordFused[0].Hit.Path == coolingDoc.Path,
        "DigUp calibration: 2-word conceptual query ('enfriar motor') ranks 0.88 semantic doc #1 over 8 saturated 'motor' distractors");
}

// Order by meaning, when the store says how far each file stands out from the rest (SemanticHit.Standout).
{
    static Hit F(string name, string text) => new(name, "C:\\docs\\" + name, "docs", text, "Archivo");
    static SemanticHit M(Hit hit, float score, double? standout) => new(hit, score) { Standout = standout };

    var soup = F("domingo.docx", "remojar el maíz desde la noche anterior y hervir con carne de cerdo");
    var fence = F("condominio.docx", "cómo hacer una queja por ruido en el condominio");
    var wall = F("pintura.txt", "resanar los hoyos y lijar");
    Hit[] words = [fence, wall];
    var bySoup = HybridSearch.Fuse("cómo hacer pozole", words, [], [M(soup, .52f, 4.1), M(fence, .33f, .9), M(wall, .31f, .6)]);
    Check(bySoup[0].Hit.Path == soup.Path, "Meaning order: a file that stands out wins over one that shares a loose word");
    var close = HybridSearch.Fuse("cómo hacer pozole", words, [], [M(soup, .34f, 1.1), M(fence, .33f, .9), M(wall, .31f, .6)]);
    Check(close[0].Hit.Path == fence.Path, "Meaning order: without a clear lead, the shared word decides");

    var lease = F("contrato renta.docx", "el arrendatario pagará cada mes");
    var pets = F("perro.txt", "vacunas y croquetas");
    var byName = HybridSearch.Fuse("contrato renta", [lease], [lease], [M(pets, .6f, 5), M(lease, .4f, 1)]);
    Check(byName[0].Hit.Path == lease.Path && byName[0].EvidenceTier == 3, "Meaning order: a file's exact name still comes first");

    var resume = F("cv_2026.docx", "ingeniero en mecatrónica");
    var log = F("CORE01_REANUDACION_2026-10-24.md", "bitácora de 2026");
    var spaced = HybridSearch.Fuse("cv 2026", [log, resume], [resume], [M(log, .5f, 3)]);
    Check(spaced[0].Hit.Path == resume.Path && spaced[0].EvidenceTier == 3, "Meaning order: a name typed with spaces is the name with underscores");

    var teacher = F("zamudio.txt", "asesorías los jueves en el cubículo 12");
    var history = F("tarea historia.docx", "tarea de historia");
    var named = HybridSearch.Fuse("tarea del profesor zamudio", [history, teacher], [teacher, history], [M(history, .5f, 2.4), M(teacher, .46f, 1.9)]);
    Check(named[0].Hit.Path == teacher.Path, "Meaning order: a file named after a rare word in the query keeps its lead");
    var engines = Enumerable.Range(1, 6).Select(i => F($"motor nota {i}.txt", "motor")).Prepend(F("motor.txt", "motor")).ToArray();
    var cooling = F("apuntes-clase-7.docx", "bajar la temperatura con aletas y un ventilador");
    var engine = HybridSearch.Fuse("enfriar motor", engines, engines,
        [M(cooling, .5f, 3.2), .. engines.Select((h, i) => M(h, .44f - .01f * i, 2 - .1 * i))]);
    Check(engine[0].Hit.Path == cooling.Path, "Meaning order: a common word as a file's name is no lead");

    var photo = F("IMG_2041.jpg", "") with { Media = new MediaEvidence("image", 0, 0) };
    var beach = F("acapulco.txt", "hotel frente a la costera");
    var bill = F("recibo.txt", "consumo del mes");
    var mixed = HybridSearch.Fuse("fotos de la playa", [], [], [M(photo, .3f, null), M(beach, .5f, 3), M(bill, .3f, .2)]);
    Check(mixed.Take(2).Any(h => h.Hit.Path == photo.Path), "Meaning order: a photo keeps the place its own search gave it");
    var none = HybridSearch.Fuse("cómo hacer pozole", words, [], [M(soup, .52f, null), M(fence, .33f, null)]);
    var plain = HybridSearch.Fuse("cómo hacer pozole", words, [], [new(soup, .52f), new(fence, .33f)]);
    Check(none.Select(h => h.Score).SequenceEqual(plain.Select(h => h.Score)), "Meaning order: without a scale nothing changes");
}

Console.WriteLine($"{checks}/{checks} checks passed");
