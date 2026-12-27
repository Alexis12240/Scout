using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Scout.Core;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

if(PdfPageTextWorker.TryRun(args) is int workerExit){Environment.ExitCode=workerExit;return;}
if(args.Contains("--pages")){await PdfPagesChecks.Run();return;}
if(args.Contains("--joint")){await JointCoreChecks.Run();return;}

if(args.Length>0&&args[0]=="--inspect-pdf")
{
    foreach(string path in args.Skip(1))
    {
        var timer=System.Diagnostics.Stopwatch.StartNew();string body=ContentReader.Read(path);timer.Stop();
        var pages=Regex.Matches(body,@"\[Página (\d+)\](.*?)(?=\[Página \d+\]|\z)",RegexOptions.Singleline);
        var phrasePages=pages.Cast<Match>().Where(match=>Regex.IsMatch(match.Groups[2].Value,@"\bun\s+error\b",RegexOptions.IgnoreCase)).Select(match=>int.Parse(match.Groups[1].Value)).ToArray();
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{File=Path.GetFileName(path),Characters=body.Length,Pages=pages.Count,UnTokens=Regex.Matches(body,@"\bun\b",RegexOptions.IgnoreCase).Count,ErrorTokens=Regex.Matches(body,@"\berror\b",RegexOptions.IgnoreCase).Count,PhraseCount=Regex.Matches(body,@"\bun\s+error\b",RegexOptions.IgnoreCase).Count,PhrasePages=phrasePages,ElapsedSeconds=timer.Elapsed.TotalSeconds}));
    }
    return;
}

var root=Path.Combine(Path.GetTempPath(),"Scout-Pdf-Content-Checks-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
try
{
    var builder=new PdfDocumentBuilder();var font=builder.AddStandard14Font(Standard14Font.Helvetica);
    var page=builder.AddPage(PageSize.A4);
    // Visually separated words drawn by separate PDF operators, with no stored
    // whitespace. Reverse drawing order of lines also exercises reading order.
    page.AddText("segunda",12,new PdfPoint(50,650),font);page.AddText("linea",12,new PdfPoint(110,650),font);
    page.AddText("un",12,new PdfPoint(50,700),font);page.AddText("error",12,new PdfPoint(80,700),font);page.AddText("visible",12,new PdfPoint(125,700),font);
    var second=builder.AddPage(PageSize.A4);second.AddText("Otra",12,new PdfPoint(50,700),font);second.AddText("pagina",12,new PdfPoint(90,700),font);
    var file=Path.Combine(root,"positioned-words.pdf");File.WriteAllBytes(file,builder.Build());
    using(var original=PdfDocument.Open(file))
        if(Regex.IsMatch(original.GetPage(1).Text,@"\bun\s+error\b"))throw new Exception("Fixture unexpectedly already contains literal word separators.");
    string text=ContentReader.Read(file);
    if(!Regex.IsMatch(text,@"\bun\s+error\s+visible\b"))throw new Exception("Positioned words were not reconstructed with separators.");
    if(text.IndexOf("un error",StringComparison.Ordinal)>text.IndexOf("segunda linea",StringComparison.Ordinal))throw new Exception("Geometric reading order did not recover the upper line first.");
    if(!text.Contains("[Página 1]")||!text.Contains("[Página 2]")||!text.Contains("Otra pagina"))throw new Exception("Page markers or second page text lost.");
    Console.WriteLine("PASS PDF positioned words: no literal spaces in original stream; reconstructed word boundaries, reading order and page markers.");
    var index=new IndexStore(Path.Combine(root,"index.sqlite"));
    using(var db=new SqliteConnection("Data Source="+Path.Combine(root,"index.sqlite")))
    {
        db.Open();using var insert=db.CreateCommand();insert.CommandText="INSERT INTO files(path,name,root,stamp,bytes,body,body_stamp,extension) VALUES($p,'positioned-words.pdf',$r,1,1,$text,1,'.pdf')";
        insert.Parameters.AddWithValue("$p",file);insert.Parameters.AddWithValue("$r",root);insert.Parameters.AddWithValue("$text",text);insert.ExecuteNonQuery();
    }
    if(!index.SearchContent("error").Any(hit=>hit.Path==file)||!index.SearchContent("un error").Any(hit=>hit.Path==file))throw new Exception("Reconstructed content not discoverable through FTS.");
    Console.WriteLine("PASS reconstructed PDF content is discoverable by error and un error in isolated FTS index.");
    var evidence=PdfEvidence.Locate(file,"un error visible","un error",CancellationToken.None);
    if(evidence.Page!=1||evidence.Boxes.Count==0)throw new Exception("Existing glyph-based evidence cannot locate reconstructed phrase.");
    Console.WriteLine("PASS existing PDF evidence still maps spaced content to actual page/glyph boxes.");
    var searched=PdfEvidence.SearchPages(file,2,CancellationToken.None).ToArray();
    if(!searched.Select(p=>p.Number).SequenceEqual([2,1]))throw new Exception("The search did not start at the page of the result and go round.");
    int phrase=searched[1].Text.IndexOf("un error visible",StringComparison.Ordinal);
    if(phrase<0||!searched[1].Text.Contains("segunda linea"))throw new Exception("Searchable text lost the separation between positioned words: "+searched[1].Text);
    var marked=searched[1].Boxes(phrase,16);
    if(marked.Count!=1||marked[0].X is <.08 or >.09||marked[0].Y is <.15 or >.17||marked[0].Width is <.1 or >.25)throw new Exception("The place of a found phrase is wrong: "+string.Join(";",marked));
    Console.WriteLine("PASS every page can be searched from the one of the result, and a phrase has one box on its line.");
    PdfHighlightChecks.Run(root,(ok,name)=>{if(!ok)throw new Exception(name);Console.WriteLine("PASS "+name);});
    var pageOnly=PdfEvidence.Locate(file,"","edge",CancellationToken.None,2);
    if(pageOnly.Page!=2||pageOnly.Boxes.Count!=0)throw new Exception("Unlocated semantic evidence lost its known page or invented highlights.");
    Console.WriteLine("PASS semantic-only page match preserves its page and has no invented glyph boxes.");
    var repairRoot=Path.Combine(root,"repair-source");Directory.CreateDirectory(repairRoot);
    var repairFile=Path.Combine(repairRoot,"legacy.pdf");File.Copy(file,repairFile);
    var repairIndex=new IndexStore(Path.Combine(root,"repair-index.sqlite"));
    await repairIndex.UpdatePathsAsync([repairFile],[repairRoot]);
    using(var db=new SqliteConnection("Data Source="+Path.Combine(root,"repair-index.sqlite")))
    {
        db.Open();using var seed=db.CreateCommand();seed.CommandText="UPDATE files SET body='unerrorvisible',body_stamp=stamp,body_version=0 WHERE path=$p";seed.Parameters.AddWithValue("$p",repairFile);seed.ExecuteNonQuery();
    }
    var legacy=repairIndex.Documents().Single();
    var semantic=new SemanticStore(Path.Combine(root,"repair-semantic.sqlite"));
    semantic.Put(legacy,"fixture-profile",["unerrorvisible"],[new float[]{1,0}],2);
    semantic.SavePending(legacy,"fixture-profile",0,[new float[]{1,0}],2);
    if(!semantic.Current(legacy,"fixture-profile"))throw new Exception("Legacy fixture semantic signature was not current before repair.");
    bool oldBodyPreserved=false;
    await repairIndex.IndexMetadataAsync([repairRoot],new InlineProgress(value=>
    {
        if(value.Current=="Nombres disponibles")oldBodyPreserved=repairIndex.DocumentBody(repairFile)=="unerrorvisible";
    }),CancellationToken.None);
    while(await repairIndex.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
    var repaired=repairIndex.Documents().Single();
    if(!oldBodyPreserved||repaired.ContentVersion!=1||!repairIndex.SearchContent("un error").Any(hit=>hit.Path==repairFile))throw new Exception("Legacy PDF repair lost old text prematurely, version or searchable replacement.");
    if(repairIndex.IsCurrent(legacy)||repairIndex.DocumentBodySnapshot(legacy)!=null||!repairIndex.IsCurrent(repaired))throw new Exception("Text snapshot did not invalidate legacy extraction version.");
    if(semantic.Current(repaired,"fixture-profile")||semantic.PendingCount([repaired],"fixture-profile",2)!=0)throw new Exception("Repaired PDF reused stale semantic completion or pending vectors.");
    using(var db=new SqliteConnection("Data Source="+Path.Combine(root,"repair-index.sqlite")))
    {
        db.Open();using var guard=db.CreateCommand();guard.CommandText="UPDATE files SET body=body||' extraction-pass-marker' WHERE path=$p";guard.Parameters.AddWithValue("$p",repairFile);guard.ExecuteNonQuery();
    }
    var alreadyRepaired=repairIndex.DocumentBody(repairFile);
    await repairIndex.IndexMetadataAsync([repairRoot],null,CancellationToken.None);
    while(await repairIndex.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
    if(repairIndex.DocumentBody(repairFile)!=alreadyRepaired)throw new Exception("Version 1 PDF was extracted again without a source change.");
    Console.WriteLine("PASS legacy PDF repair preserves text until replacement, invalidates old text/semantic snapshots and pending vectors, and skips unchanged version 1 PDFs.");
    var fixtures=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../tests/fixtures"));
    foreach(string name in new[]{"evidence.pdf","bookmarks.pdf"})
    {
        string fixture=Path.Combine(fixtures,name);if(!File.Exists(fixture))continue;
        string extracted=ContentReader.Read(fixture);
        if(!extracted.Contains("[Página 1]")||extracted.Length<30)throw new Exception("Existing PDF fixture lost its text: "+name);
        Console.WriteLine("PASS existing local fixture: "+name+"; extracted text present with page marker.");
    }
}

finally
{
    SqliteConnection.ClearAllPools();string resolved=Path.GetFullPath(root),parent=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
    if(Path.GetDirectoryName(resolved)==parent&&Path.GetFileName(resolved).StartsWith("Scout-Pdf-Content-Checks-",StringComparison.Ordinal))Directory.Delete(resolved,true);
}

sealed class InlineProgress(Action<IndexProgress> action):IProgress<IndexProgress>
{
    public void Report(IndexProgress value)=>action(value);
}
