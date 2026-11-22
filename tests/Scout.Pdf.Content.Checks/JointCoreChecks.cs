using Scout.Core;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
static class JointCoreChecks
{
 public static async Task Run()
 {
  string root=Path.Combine(Path.GetTempPath(),"Scout-Joint-Core-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);int checks=0;
  void Check(bool ok,string msg){if(!ok)throw new Exception(msg);Console.WriteLine("PASS "+msg);checks++;}
  try
  {
   string a=Path.Combine(root,"A"),b=Path.Combine(root,"B");Directory.CreateDirectory(a);Directory.CreateDirectory(b);string path=Path.Combine(a,"source.pdf");File.WriteAllText(path,"physical identity fixture; parser tested elsewhere");
   var index=new IndexStore(Path.Combine(root,"index.sqlite"));await index.UpdatePathsAsync([path],[a,b]);var doc=index.MediaDocuments().Single();var text=new PdfPageTextStore(index.PdfTextPath);text.Commit(doc,0,new(3,[new(1,"native digital header",true),new(2,"native second page")]),()=>index.IsMediaCurrent(doc),text.PrepareSourceProof(doc,CancellationToken.None));
   var region=new MediaRegion(10,20,100,30,1280,1600);var ocr=new PdfPageOcr("laboratorio oceano",[new("pdf_ocr",0,11,1,Region:region)],"test-ocr");text.SaveOcr(doc,1,ocr,()=>index.IsMediaCurrent(doc));
   Check(index.SearchContent("laboratorio").Single().Media is {Page:1,Channel:"pdf_ocr",Region:not null},"OCR exact search retains page and measured bitmap region");
   int calls=0;bool rejected=false;try{text.SaveOcr(doc,1,ocr with{Text="uncommitted"},()=>++calls==1);}catch(IOException){rejected=true;}
   Check(rejected&&text.ReadOcr(doc,1,"test-ocr")!.Text=="laboratorio oceano","OCR rollback preserves prior text and evidence");
   string mediaPath=Path.Combine(root,"media.sqlite");var media=new MultimodalStore(mediaPath);float[] vector=new float[256];vector[0]=1;string profile="test";var state=new MediaDocumentState(path,doc.Title,doc.Root,doc.Stamp,doc.Bytes,profile,"partial","one page");
   media.PublishPdfPage(state,1,3,[new("kept","pdf_visual",1,null,null,vector)],()=>true,"processor-v2",media.PrepareSourceProof(doc,CancellationToken.None));
   Check(media.PdfProgress(doc,profile,"processor-v2").Completed==1&&media.PdfProgress(doc,profile,"other").Completed==0,"OCR processor changes require page coverage revalidation");
   string BlobHash(){using var db=new SqliteConnection("Data Source="+mediaPath);db.Open();using var c=db.CreateCommand();c.CommandText="SELECT vector FROM media_units ORDER BY ordinal";using var r=c.ExecuteReader();using var h=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);while(r.Read())h.AppendData((byte[])r.GetValue(0));return Convert.ToHexString(h.GetHashAndReset());}
   string before=BlobHash(),moved=Path.Combine(b,"renamed.pdf");File.Move(path,moved);await index.UpdatePathsAsync([path,moved],[a,b]);var now=index.MediaDocuments().Single();
   Check(DerivedMediaRelocation.Relocate(index,mediaPath,index.CatalogMetadataForPaths([moved]))==2,"physical rename between folders relocates both PDF stores");
   Check(text.Progress(now)==new PdfTextProgress(2,3)&&text.ReadOcr(now,1,"test-ocr")?.Text=="laboratorio oceano","partial text and OCR checkpoints survive move without extraction");
   Check(media.PdfProgress(now,profile,"processor-v2").Completed==1&&BlobHash()==before,"moved partial semantic page vectors remain byte-identical");
   Check(index.SearchContent("laboratorio").Single().Path==moved&&text.Progress(doc).Completed==0,"search ownership and root follow the new path");
   Check(DerivedMediaRelocation.Relocate(index,mediaPath,index.CatalogMetadataForPaths([moved]))==0,"derived relocation is idempotent");
   string edit=Path.Combine(a,"edited.pdf");File.WriteAllText(edit,"original bytes");await index.UpdatePathsAsync([edit],[a,b]);var ed=index.MediaDocuments().Single(d=>d.Path==edit);text.Commit(ed,0,new(1,[new(1,"original")]),()=>index.IsMediaCurrent(ed));
   File.WriteAllText(edit,"modified bytes");File.SetLastWriteTimeUtc(edit,new DateTime(ed.Stamp,DateTimeKind.Utc));string editedMove=Path.Combine(b,"edited.pdf");File.Move(edit,editedMove);await index.UpdatePathsAsync([edit,editedMove],[a,b]);
   Check(DerivedMediaRelocation.Relocate(index,mediaPath,index.CatalogMetadataForPaths([editedMove]))==0,"same physical identity/stamp/size cannot reuse page data when SHA-256 differs");
   string timed=Path.Combine(a,"timeline.wav");File.WriteAllText(timed,"temporal fixture");await index.UpdatePathsAsync([timed],[a,b]);var t=index.MediaDocuments().Single(d=>d.Path==timed);var ts=new MediaDocumentState(t.Path,t.Title,t.Root,t.Stamp,t.Bytes,profile,"partial","60/70 seconds");
   media.PublishTimeline(ts,0,60,70,[new("a","audio_native",null,0,30,vector),new("v","video_frame",null,55,55,vector)],()=>true);
   media=new MultimodalStore(mediaPath);Check(media.TimelineProgress(t,profile)==new MediaTimelineProgress(60,70)&&!media.IsCurrent(t,profile),"partial timeline reopens and remains eligible");
   calls=0;rejected=false;try{media.PublishTimeline(ts,60,70,70,[new("tail","audio_native",null,64,70,vector)],()=>++calls==1);}catch(IOException){rejected=true;}
   Check(rejected&&media.TimelineProgress(t,profile).Completed==60,"timeline transaction rolls back units and progress on source change");
   media.PublishTimeline(ts with{Coverage="complete"},60,70,70,[new("tail","audio_native",null,64,70,vector)],()=>true);
   Check(media.IsCurrent(t,profile)&&media.TimelineProgress(t,profile).Completed==70,"final interval completes the timeline without losing earlier units");
   rejected=false;try{media.PublishTimeline(ts,60,70,70,[new("tail","audio_native",null,64,70,vector)],()=>true);}catch(InvalidOperationException){rejected=true;}
   Check(rejected,"replayed temporal batch cannot duplicate published units");
   Check(media.TimelineProgress(t with{Stamp=t.Stamp+1},profile).Completed==0,"new media revision cannot inherit temporal coverage");
   File.Move(timed,timed+".old");File.WriteAllText(timed,"temporal fixture");File.SetLastWriteTimeUtc(timed,new DateTime(t.Stamp,DateTimeKind.Utc));await index.UpdatePathsAsync([timed],[a,b]);var replacement=index.MediaDocuments().Single(d=>d.Path==timed);
   Check(replacement.RevisionEpoch>t.RevisionEpoch&&!media.IsCurrent(replacement,profile)&&media.TimelineProgress(replacement,profile).Completed==0,"replacement with identical size and timestamp invalidates the old timeline by catalog epoch");
   byte[] pdfBytes=File.ReadAllBytes(moved);File.Move(moved,moved+".old");File.WriteAllBytes(moved,pdfBytes);File.SetLastWriteTimeUtc(moved,new DateTime(now.Stamp,DateTimeKind.Utc));await index.UpdatePathsAsync([moved],[a,b]);var pdfReplacement=index.MediaDocuments().Single(d=>d.Path==moved);
   Check(pdfReplacement.RevisionEpoch>now.RevisionEpoch&&text.Progress(pdfReplacement).Completed==0&&text.ReadOcr(pdfReplacement,1,"test-ocr")==null&&index.SearchContent("laboratorio").Count==0,"same-signature file replacement hides stale native text, OCR, and PDF page coverage");
   text.Commit(pdfReplacement,0,new(1,[new(1,"replacement native")]),()=>index.IsMediaCurrent(pdfReplacement));media.PublishPdfPage(state with{Path=moved,Title=pdfReplacement.Title,Root=pdfReplacement.Root,Stamp=pdfReplacement.Stamp,Bytes=pdfReplacement.Bytes,RevisionEpoch=pdfReplacement.RevisionEpoch,Coverage="complete"},1,1,[new("replacement","pdf_visual",1,null,null,vector)],()=>index.IsMediaCurrent(pdfReplacement),"processor-v2");
   Check(text.Progress(pdfReplacement)==new PdfTextProgress(1,1)&&media.IsCurrent(pdfReplacement,profile,"processor-v2"),"replacement is admitted again after new revision and vectors are committed atomically");
   DerivedRetention.RemoveDocumentLinks(index.PdfTextPath,[moved]);DerivedRetention.RemoveDocumentLinks(mediaPath,[moved,timed]);Check(text.ReadOcr(now,1,"test-ocr")==null&&media.TimelineProgress(t,profile).Completed==0,"explicit exclusions remove OCR and temporal links");
   Console.WriteLine($"{checks} joint core checks passed");
  }
  finally{SqliteConnection.ClearAllPools();if(Path.GetDirectoryName(Path.GetFullPath(root))==Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar))Directory.Delete(root,true);}
 }
}
