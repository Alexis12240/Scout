using Scout.Core;
using System.Security.Cryptography;
using System.Text.Json;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

static class PdfPagesChecks
{
 public static async Task Run()
 {
  string root=Path.Combine(Path.GetTempPath(),"Scout-Pdf-Pages-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);int checks=0;
  void Check(bool ok,string message){if(!ok)throw new Exception(message);checks++;Console.WriteLine("PASS "+message);}
  try
  {
   var builder=new PdfDocumentBuilder();var font=builder.AddStandard14Font(Standard14Font.Helvetica);
   for(int p=1;p<=620;p++)
   {
    var page=builder.AddPage(PageSize.A4);
    for(int line=0;line<20;line++)page.AddText($"Pagina {p} linea {line} mediciones astronomicas de galaxias y estrellas lejanas.",10,new PdfPoint(30,780-line*32),font);
    if(p==619)page.AddText("marcadorultrafinal neburosa",10,new PdfPoint(30,80),font);
   }
   string file=Path.Combine(root,"book.pdf");File.WriteAllBytes(file,builder.Build());string hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
   var index=new IndexStore(Path.Combine(root,"index.sqlite"));await index.UpdatePathsAsync([file],[root]);var doc=index.MediaDocuments().Single();
   string database=index.PdfTextPath;var store=new PdfPageTextStore(database);
   PdfTextBatch Read(int first,int count)
   {
    string request=Path.Combine(root,"request.json"),response=Path.Combine(root,"response.json");File.Delete(response);
    File.WriteAllText(request,JsonSerializer.Serialize(new PdfPageTextWorker.Request(file,doc.Stamp,doc.Bytes,first,count)));
    if(PdfPageTextWorker.TryRun(["--pdf-text-worker",request,response])!=0)throw new Exception("PDF worker failed at page "+first);
    return JsonSerializer.Deserialize<PdfTextBatch>(File.ReadAllText(response))!;
   }
   var first=Read(1,20);store.Commit(doc,0,first,()=>index.IsMediaCurrent(doc));
   Check(store.Progress(doc)==new PdfTextProgress(20,620),"first batch exposes confirmed pages without claiming the document complete");
   store=new PdfPageTextStore(database);Check(store.Read(doc,1,1).Pages.Single().Text.Contains("galaxias"),"confirmed text survives reopening the store");
   bool rejected=false;try{store.Commit(doc,20,Read(21,20),()=>false);}catch(IOException){rejected=true;}
   Check(rejected&&store.Progress(doc).Completed==20,"access/source rejection leaves the checkpoint intact");
   int calls=0;rejected=false;try{store.Commit(doc,20,Read(21,20),()=>++calls==1);}catch(IOException){rejected=true;}
   Check(rejected&&store.Progress(doc).Completed==20&&store.Read(doc,21,20).Pages.Count==0,"source change at transaction confirmation rolls back all batch rows");
   rejected=false;try{store.Commit(doc,20,new(620,[new(22,"bad sequence")]),()=>true);}catch(InvalidDataException){rejected=true;}
   Check(rejected,"out-of-order pages cannot skip coverage");
   for(int p=21;p<=620;){var batch=Read(p,20);store.Commit(doc,p-1,batch,()=>index.IsMediaCurrent(doc));p+=batch.Pages.Count;}
   Check(store.Progress(doc)==new PdfTextProgress(620,620)&&store.Next([doc]) is null,"resumed batches reach page 620 and remove the document from pending work");
   var all=store.Read(doc,1,620);Check(all.Pages.Sum(p=>p.Text.Length)>500000,"complete stored text exceeds the former 500000 character limit");
   var hit=index.SearchContent("marcadorultrafinal").Single(h=>h.Path==file);
   Check(hit.Media?.Page==619,"production FTS retrieves the exact evidence page beyond page 500");
   var located=PdfEvidence.Locate(file,hit.Preview,"marcadorultrafinal",CancellationToken.None,619);
   Check(located.Page==619&&located.Boxes.Count>0,"known-page glyph evidence highlights page 619 without the broad lookup cap");
   Check(store.Search("marcadorultrafinal",null,_=>false,default).Count==0&&store.Search("marcadorultrafinal","other-root",_=>true,default).Count==0,"page FTS enforces admission callback and root scope");
   var changed=doc with{Stamp=doc.Stamp+1};Check(store.Progress(changed)==new PdfTextProgress(0,0),"a new source revision cannot inherit old page coverage");
   Check(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))==hash,"source PDF remains byte-identical");
   var media=new MultimodalStore(Path.Combine(root,"media.sqlite"));var vector=new float[256];vector[0]=1;
   var state=new MediaDocumentState(file,doc.Title,doc.Root,doc.Stamp,doc.Bytes,"test-profile","partial","legacy sample");
   media.Publish(state,[new("old-page","pdf_visual",2,null,null,vector)],()=>true);
   Check(!media.IsCurrent(doc,"test-profile")&&media.CurrentPaths([doc],"test-profile").Count==0,"legacy partial PDF stays eligible for continuation");
   Check(media.CachedPublished("old-page","test-profile",doc) is not null,"published legacy vectors remain reusable even without a cache entry");
   media.PublishPdfPage(state,1,2,[new("page1","pdf_visual",1,null,null,vector),new("text1","pdf_text",1,null,null,vector)],()=>true);
   media=new MultimodalStore(Path.Combine(root,"media.sqlite"));
   Check(media.PdfProgress(doc,"test-profile")==new PdfTextProgress(1,2)&&media.State().Units==3&&!media.IsCurrent(doc,"test-profile"),"per-page checkpoint survives reopening and preserves untouched legacy pages");
   calls=0;rejected=false;try{media.PublishPdfPage(state with{Coverage="complete"},2,2,[new("page2","pdf_visual",2,null,null,vector)],()=>++calls==1);}catch(IOException){rejected=true;}
   Check(rejected&&media.PdfProgress(doc,"test-profile").Completed==1&&media.State().Units==3,"failed media confirmation rolls back page replacement and checkpoint together");
   media.PublishPdfPage(state with{Coverage="complete"},2,2,[new("page2","pdf_visual",2,null,null,vector)],()=>true);
   Check(media.IsCurrent(doc,"test-profile")&&media.CurrentPaths([doc],"test-profile").Count==1&&media.State().Units==3,"only complete per-page coverage is current and page replacement creates no duplicate units");
   Check(media.PdfProgress(changed,"test-profile").Completed==0&&media.PdfProgress(doc,"changed-profile").Completed==0,"source and model changes invalidate media page checkpoints");
   media.Publish(state with{Coverage="complete",Profile="old-profile"},[new("old","pdf_visual",1,null,null,vector)],()=>true);
   Check(!media.IsCurrent(doc,"old-profile"),"legacy complete PDF without page-text checkpoint is upgraded rather than skipped");
   store.Fail(changed,"temporary decoder error");store.Commit(changed,0,new(1,[new(1,"new revision")]),()=>true);
   Check(store.Progress(changed)==new PdfTextProgress(1,1)&&store.Read(changed,1,2).Pages.Count==1,"failure on a changed source clears stale page rows before its successful restart");
   DerivedRetention.RemoveDocumentLinks(database,[file]);DerivedRetention.RemoveDocumentLinks(Path.Combine(root,"media.sqlite"),[file]);
   Check(store.State().Pages==0&&media.PdfProgress(doc,"test-profile").Completed==0,"explicit exclusion can remove both page text and semantic checkpoints");
   Console.WriteLine($"{checks} PDF page checks passed; pages=620; text_characters={all.Pages.Sum(p=>p.Text.Length)}");
  }
  finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();if(Path.GetDirectoryName(Path.GetFullPath(root))==Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar))Directory.Delete(root,true);}
 }
}
