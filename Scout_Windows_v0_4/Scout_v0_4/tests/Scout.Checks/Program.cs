using Scout.Core;
using System.IO.Compression;
var temp=Path.Combine(Path.GetTempPath(),"ScoutChecks-"+Guid.NewGuid());
Directory.CreateDirectory(temp);
var root=Path.Combine(temp,"IGNIS"); Directory.CreateDirectory(root);
var other=Path.Combine(temp,"SIMA"); Directory.CreateDirectory(other);
var file=Path.Combine(root,"gateway.py");
File.WriteAllText(file,"def reconnect_shome():\n    # reconexión temperatura emergencia\n    return True\n");
Directory.CreateDirectory(Path.Combine(root,"node_modules"));
File.WriteAllText(Path.Combine(root,"node_modules","noise.txt"),"secret_noise");
File.WriteAllText(Path.Combine(root,".env"),"secret_noise");
File.WriteAllText(Path.Combine(other,"clima.md"),"temperatura de cultivo");
var checks=0;
void Assert(bool ok,string message) { if(!ok)throw new Exception(message); checks++; Console.WriteLine("PASS "+message); }
try
{
    var store=new IndexStore(Path.Combine(temp,"index.sqlite"));
    await store.IndexAsync([root,other],null,default);
    Assert(store.Count()==2,"Excludes dependencies and hidden secrets");
    Assert(store.Search("reconexion").Single().Path==file,"Accent-insensitive content search");
    Assert(store.Search("reconnect_sho").Single().Path==file,"Code prefix search");
    Assert(store.Search("temperatura",other).Single().Project=="SIMA","Project filter");
    Assert(store.Search("\" OR * NEAR( '). --").Count==0,"Punctuation safely converted to FTS tokens");
    var reopened=new IndexStore(Path.Combine(temp,"index.sqlite"));
    Assert(reopened.Search("emergencia").Count==1,"Persistent index across reopen");
    var last=new IndexProgress(0,0,0,"");
    await store.IndexAsync([root,other],new InlineProgress(p=>last=p),default);
    Assert(last.Updated==0,"Unchanged files are not extracted again");
    File.WriteAllText(file,"def changed():\n    return 'new_unique_content'\n");
    await store.IndexAsync([root,other],null,default);
    Assert(store.Search("emergencia").Count==0 && store.Search("new_unique_content").Count==1,"Updates remove stale FTS content");
    File.Move(file,Path.Combine(root,"renamed.py"));
    await store.IndexAsync([root,other],null,default);
    Assert(store.Search("new_unique_content").Single().Title=="renamed.py" && store.Count()==2,"Rename reconciliation");
    File.Delete(Path.Combine(root,"renamed.py"));
    await store.IndexAsync([root,other],null,default);
    Assert(store.Count()==1,"Deleted files removed from index");
    using(var cancelled=new CancellationTokenSource())
    { cancelled.Cancel(); try { await store.IndexAsync([root,other],null,cancelled.Token); throw new Exception("Cancellation ignored"); } catch(OperationCanceledException) { checks++; Console.WriteLine("PASS cancellation"); } }
    await store.IndexAsync([root],null,default);
    Assert(store.Count()==0 && File.Exists(Path.Combine(other,"clima.md")),"Removing root clears index without touching files");
    var document=Path.Combine(root,"notes.docx");
    using(var zip=ZipFile.Open(document,ZipArchiveMode.Create))
    { var entry=zip.CreateEntry("word/document.xml"); using var writer=new StreamWriter(entry.Open()); writer.Write("<w:document xmlns:w='urn:w'><w:p><w:r><w:t>Proyecto documental</w:t></w:r></w:p></w:document>"); }
    await store.IndexAsync([root],null,default);
    Assert(store.Search("documental").Single().Title=="notes.docx","DOCX extraction");
    File.WriteAllText(Path.Combine(root,"broken.docx"),"not a zip");
    await store.IndexAsync([root],null,default);
    Assert(store.Search("broken").Single().Title=="broken.docx","Unreadable document still searchable by filename");
    var offline=Path.Combine(temp,"offline"); Directory.Move(root,offline);
    await store.IndexAsync([root],null,default);
    Assert(store.Search("documental").Count==1,"Offline root retains existing records");
    Directory.Move(offline,root);
    var pdfPath=Path.Combine(root,"reactor.pdf");
    var objects=new[] {
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 800] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        "<< /Length 62 >>\nstream\nBT /F1 12 Tf 50 700 Td (reactor_temperature_unique) Tj ET\nendstream" };
    var pdf=new System.Text.StringBuilder("%PDF-1.4\n"); var offsets=new List<int>();
    for(int i=0;i<objects.Length;i++) { offsets.Add(pdf.Length); pdf.Append($"{i+1} 0 obj\n{objects[i]}\nendobj\n"); }
    var xref=pdf.Length; pdf.Append($"xref\n0 {objects.Length+1}\n0000000000 65535 f \n");
    foreach(var offset in offsets)pdf.Append($"{offset:0000000000} 00000 n \n");
    pdf.Append($"trailer\n<< /Size {objects.Length+1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF");
    File.WriteAllText(pdfPath,pdf.ToString(),System.Text.Encoding.ASCII);
    await store.IndexAsync([root],null,default);
    Assert(store.Search("reactor_temperature_unique").Single().Title=="reactor.pdf","PDF text extraction");
    var uri=new Uri(Queries.Google("PID & control # español"));
    Assert(uri.Host=="www.google.com" && !uri.Fragment.Any(),"Google query encoded safely");
    Assert(!Queries.IsWeb("file:///C:/windows") && !Queries.IsWeb("javascript:alert(1)") && Queries.IsWeb("https://google.com"),"Web scheme allowlist");
    Assert(Ranking.Score("MATLAB R2025b","matlab")>Ranking.Score("Activate MATLAB R2025b","matlab"),"Main application ranks above activation utility");
    Assert(Ranking.Score("MATLAB R2025b","matl")>Ranking.Score("Deactivate MATLAB R2025b","matl"),"Prefix ranks above deactivation utility");
    Assert(Ranking.Score("MATLAB","matlab")>Ranking.Score("MATLAB R2025b","matlab"),"Exact title ranks above prefix");
    Assert(Ranking.Score("Configuración","configuracion")>0,"Ranking ignores accents");
    Assert(Ranking.Score("MATLAB","not a matching query")==int.MinValue,"Unrelated applications excluded");
    Assert(Ranking.Score("MATLAB","",10)>Ranking.Score("MATLAB","",0),"Usage improves suggestions");
    Assert(Ranking.Score("Reiniciar equipo","restart",0,"restart reboot")>0,"English command aliases");
    Assert(CommandCatalog.All.Select(c=>c.Id).Distinct().Count()==CommandCatalog.All.Count,"Command IDs unique");
    Assert(CommandCatalog.All.Count>=40,"Expanded system command catalog");
    Assert(CommandCatalog.All.Where(c=>new[]{"close-active","close-all","close-others","restart","shutdown","signout"}.Contains(c.Id)).All(c=>c.Confirm),"Destructive or session actions require confirmation");
    var legacySettings=System.Text.Json.JsonSerializer.Deserialize<ScoutSettings>("{\"Roots\":[\"C:/IGNIS\"]}")!;
    Assert(legacySettings.Roots.Count==1 && legacySettings.RecentPaths.Count==0 && legacySettings.UseCounts.Count==0,"Version 0.1 settings compatible with new history fields");
    File.WriteAllBytes(Path.Combine(root,"app.ICO"),new byte[]{0,1,2});
    File.WriteAllText(Path.Combine(root,"mentions.txt"),"ico ico icon");
    await store.IndexAsync([root],null,default);
    Assert(store.Search(".ico").Count==1 && store.Search(".ICO").Single().Title=="app.ICO","Extension filter ignores content and letter case");
    Assert(store.Search(".ico",other).Count==0,"Extension filter respects project root");
    Assert(Hotkeys.Valid(3,32) && Hotkeys.Valid(9,32),"Hotkey modifiers accept classic and Windows combinations");
    Assert(!Hotkeys.Valid(0,32) && !Hotkeys.Valid(8,91) && !Hotkeys.Valid(3,123),"Windows alone and reserved F12 rejected");
    Assert(Hotkeys.Describe(3,32)=="Ctrl + Alt + Espacio" && Hotkeys.Describe(9,32)=="Alt + Win + Espacio","Hotkey display uses correct modifier mapping");
    Assert(legacySettings.HotkeyModifiers==3 && legacySettings.HotkeyKey==32 && legacySettings.Typeface=="Inter","Existing settings migrate without losing default shortcut");
    Assert(SemanticMath.Chunks(new string('x',7000)).Select(c=>c.Length).SequenceEqual(new[]{3000,3000,1700}),"Semantic chunks overlap without losing tail");
    var semantic=new SemanticStore(Path.Combine(temp,"semantic.sqlite"));
    var doc=new IndexedDocument("/a.txt","a.txt",root,1,10);
    semantic.Put(doc,"profile-a",new[]{"heat","water"},new[]{new float[]{1,0},new float[]{0,1}},2);
    Assert(semantic.Current(doc,"profile-a") && !semantic.Current(doc with{Stamp=2},"profile-a"),"Semantic signature detects changes");
    Assert(!semantic.Current(doc,"profile-b") && semantic.Search(new float[]{1,0},"profile-b",2,null,default).Count==0,"Model profiles cannot mix");
    Assert(semantic.Search(new float[]{2,0},"profile-a",2,root,default).Single().Hit.Preview=="heat","Best matching chunk per file with normalization");
    Assert(semantic.Search(new float[]{1,0},"profile-a",2,other,default).Count==0,"Semantic root filter");
    bool invalid=false;try{semantic.Put(doc,"profile-a",new[]{"bad"},new[]{new float[]{float.NaN,0}},2);}catch(ArgumentException){invalid=true;}
    Assert(invalid && semantic.Search(new float[]{1,0},"profile-a",2,null,default).Single().Hit.Preview=="heat","Invalid vectors rejected before atomic update");
    semantic.Put(doc with{Stamp=2},"profile-a",new[]{"new"},new[]{new float[]{0,1}},2);
    Assert(semantic.Count()==1 && semantic.Search(new float[]{1,0},"profile-a",2,null,default).Single().Hit.Preview=="new","Replacing document removes obsolete chunks");
    semantic.Reconcile(Array.Empty<IndexedDocument>());
    Assert(semantic.Count()==0 && semantic.Search(new float[]{1,0},"profile-a",2,null,default).Count==0,"Deleting documents cascades to semantic chunks");
    Assert(legacySettings.IconPack=="Lucide" && !legacySettings.SemanticEnabled && legacySettings.IconOverrides.Count==0,"Existing settings preserve optional semantics disabled");
    Console.WriteLine($"{checks} checks passed.");
    if(args.Contains("--benchmark"))
    {
        var bulk=Path.Combine(temp,"bulk"); Directory.CreateDirectory(bulk);
        for(int i=0;i<2000;i++)File.WriteAllText(Path.Combine(bulk,$"project_{i}.py"),$"def monitor_{i}():\n    return 'sensor temperatura test_content_{i}'\n");
        var timer=System.Diagnostics.Stopwatch.StartNew(); await store.IndexAsync([bulk],null,default); timer.Stop();
        Console.WriteLine($"BENCHMARK 2000 small code files: first pass {timer.Elapsed.TotalSeconds:F3}s");
        timer.Restart(); await store.IndexAsync([bulk],null,default); timer.Stop();
        Console.WriteLine($"BENCHMARK unchanged metadata scan: {timer.Elapsed.TotalSeconds:F3}s");
        timer.Restart(); var hits=store.Search("test_content_1234"); timer.Stop();
        Assert(hits.Count==1,"Benchmark query matches correct file");
        Console.WriteLine($"BENCHMARK query: {timer.Elapsed.TotalMilliseconds:F3}ms");
    }
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(temp,true); }
sealed class InlineProgress(Action<IndexProgress> action) : IProgress<IndexProgress> { public void Report(IndexProgress p)=>action(p); }
