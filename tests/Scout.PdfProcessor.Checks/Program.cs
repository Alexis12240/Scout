using Scout.Core;
using Microsoft.Data.Sqlite;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

int checks=0;
void Check(bool value,string name){if(!value)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
async Task Reject<T>(Func<Task> action,string name) where T:Exception
{try{await action();throw new Exception("Expected "+typeof(T).Name+": "+name);}catch(T){Check(true,name);}}
string root=Path.Combine(Path.GetTempPath(),"Scout-pdf-processor-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
try
{
    using var jobs=new SemanticJobStore(Path.Combine(root,"jobs.sqlite"));
    Fixture Make(string name,int total=6,bool ocr=false)=>new(root,name,total,jobs,ocr);
    var basic=Make("basic");int start=-1,limit=-1;
    var first=await basic.Run([1,2,3,4],(from,total,count)=>{start=from;limit=count;});
    Check(!first.Complete&&first.Completed==4&&first.Total==6&&start==0&&limit==4,"one PDF quantum confirms at most four pages and returns partial");
    Check(basic.Sidecar.State().Units==8&&basic.EncodedVisual==4&&basic.EncodedText==1,"page links remain distinct while identical native text reuses inference");
    Check(basic.Sidecar.PdfProgress(basic.Document,basic.Profile,PdfMediaProcessor.Contract(basic.Options))==new PdfTextProgress(4,6),"page checkpoint is durable in real SQLite");
    var reopened=Make("basic");var finished=await reopened.Run([5,6],(from,_,_)=>start=from);
    Check(finished.Complete&&start==4&&reopened.Sidecar.State().Units==12,"reopened processor appends remaining pages without replacing prior links");
    Check(reopened.Sidecar.IsCurrent(reopened.Document,reopened.Profile,PdfMediaProcessor.Contract(reopened.Options)),"all required PDF channels have a completed page checkpoint");
    await reopened.Run([],(_,_,_)=>throw new Exception("complete reader must not reopen"));
    Check(reopened.EncodedVisual==2,"already complete PDF reconciles job receipt without decoding again");

    var mixed=Make("mixed",total:2,ocr:true);mixed.NeedsOcr=page=>page==2;
    mixed.NativeText=page=>page==1?"digital":"digital text";
    mixed.OnOcr=page=>Ocr("digital text\n  scanned 🌙\n",page);
    await mixed.Run([1,2]);
    var saved=mixed.Pages.ReadOcr(mixed.Document,2,PdfMediaProcessor.Contract(mixed.Options));
    Check(mixed.OcrCalls==1&&mixed.Pages.ReadOcr(mixed.Document,1,PdfMediaProcessor.Contract(mixed.Options)) is null,"selective OCR runs only on pages marked for OCR");
    Check(saved is {Text:"  scanned 🌙\n"}&&saved.Evidence.Count==1&&saved.Evidence.All(e=>e.Page==2&&e.Channel=="pdf_ocr"&&e.StartUtf16>=0&&e.StartUtf16+e.LengthUtf16<=saved.Text.Length),"native duplicate lines are removed while UTF-16 page/region evidence is remapped");
    using(var db=new SqliteConnection("Data Source="+mixed.Database))
    {
        db.Open();using var c=db.CreateCommand();c.CommandText="SELECT json_extract(payload,'$.Channel') FROM media_units ORDER BY ordinal";
        using var r=c.ExecuteReader();var channels=new List<string>();while(r.Read())channels.Add(r.GetString(0));
        Check(channels.Count(x=>x=="pdf_visual")==2&&channels.Count(x=>x=="pdf_text")==2&&channels.Count(x=>x=="pdf_ocr")==1,"visual, native text and OCR remain separate published channels");
    }
    var fallback=Make("ocr-replay",total:1,ocr:true);fallback.OnText=(_,_)=>throw new IOException("synthetic model failure");
    await Reject<IOException>(()=>fallback.Run([1]),"model failure after OCR keeps the page unconfirmed");
    Check(fallback.Pages.ReadOcr(fallback.Document,1,PdfMediaProcessor.Contract(fallback.Options)) is not null&&fallback.Sidecar.State().Units==0,"revision-bound OCR survives a later inference failure without false coverage");
    fallback.OnText=null;await fallback.Run([1]);
    Check(fallback.OcrCalls==1,"replay consumes the durable OCR result instead of running OCR again");

    foreach(var coverage in new[]{ExtractionCoverage.Partial,ExtractionCoverage.Unsupported,ExtractionCoverage.Skipped})
    {
        var bad=Make("bad-ocr-"+coverage,total:1,ocr:true);bad.OnOcr=page=>Ocr("incomplete",page) with{Coverage=coverage};
        var partialOcr=await bad.Run([1]);
        Check(!partialOcr.Complete&&bad.Sidecar.PdfProgress(bad.Document,bad.Profile,PdfMediaProcessor.Contract(bad.Options)).Completed==1,"incomplete OCR preserves page progress without claiming full coverage: "+coverage);
        Check(bad.Sidecar.State().Units>=2&&!bad.Sidecar.IsCurrent(bad.Document,bad.Profile,PdfMediaProcessor.Contract(bad.Options)),"native text and visual output remain published independently of OCR: "+coverage);
        Check(bad.Sidecar.PendingPdfOcr(bad.Document,bad.Profile,PdfMediaProcessor.Contract(bad.Options)) is not null,"incomplete OCR has a durable per-page retry: "+coverage);
    }
    var partialPages=Make("partial-pages",total:2,ocr:true);
    partialPages.OnOcr=page=>Ocr(page==1?"early words":"recognized",page) with{Coverage=page==1?ExtractionCoverage.Partial:ExtractionCoverage.Complete};
    var partialResult=await partialPages.Run([1,2]);
    string partialContract=PdfMediaProcessor.Contract(partialPages.Options);
    Check(!partialResult.Complete&&partialResult.Completed==2&&partialPages.Sidecar.State().Units==6,"partial OCR on the first page cannot block native visual or OCR publication of later pages");
    var partialQuery=new float[256];partialQuery[0]=1;
    Check(partialPages.Sidecar.Search(partialQuery,partialPages.Profile,null,_=>true,default).Count>0,"semantic search keeps already published PDF evidence available while OCR is pending");
    Check(partialPages.Sidecar.PendingPdfOcr(partialPages.Document with{RevisionEpoch=1},partialPages.Profile,partialContract) is null&&partialPages.Sidecar.PendingPdfOcr(partialPages.Document,"other-profile",partialContract) is null,"pending OCR cannot cross source epochs or vector profiles");
    Check(partialPages.Pages.Search("early",null,_=>true,default).Count>0,"partial OCR words remain available through lexical evidence");
    Check(partialPages.Sidecar.PdfState(partialPages.Profile,partialContract).Pending==1&&partialPages.Sidecar.PendingPdfOcr(partialPages.Document,partialPages.Profile,partialContract)?.Page==1,"all examined pages can coexist with an explicit pending OCR channel");
    Check(jobs.Claim(jobs.Enqueue(partialPages.Document,partialPages.Profile)) is null,"OCR retry deadline prevents repeated decoder or model work before it is due");
    void Due(Fixture f)
    {
        using var db=new SqliteConnection("Data Source="+f.Database);db.Open();using var c=db.CreateCommand();c.CommandText="UPDATE pdf_ocr_pending SET retry_ms=0";c.ExecuteNonQuery();
        using var queue=new SqliteConnection("Data Source="+Path.Combine(root,"jobs.sqlite"));queue.Open();using var command=queue.CreateCommand();command.CommandText="UPDATE semantic_job SET retry_ms=0 WHERE path=$p";command.Parameters.AddWithValue("$p",f.Document.Path);command.ExecuteNonQuery();
    }
    int priorVisual=partialPages.EncodedVisual,priorOcr=partialPages.OcrCalls;Due(partialPages);
    partialPages.OnOcr=page=>Ocr("recognized",page);partialPages.OnVisual=(_,_)=>throw new Exception("visual must be reused");
    var repaired=await partialPages.Run([1],(first,_,count)=>Check(first==0&&count==1,"OCR repair requests only the pending page under a one-page quantum"));
    Check(repaired.Complete&&repaired.Completed==2&&partialPages.OcrCalls==priorOcr+1&&partialPages.EncodedVisual==priorVisual,"due OCR repair completes without re-encoding visuals or revisiting the following page");
    Check(partialPages.Sidecar.State().Units==6&&partialPages.Sidecar.PendingPdfOcr(partialPages.Document,partialPages.Profile,partialContract) is null,"successful OCR repair replaces page links without duplicates and clears its pending receipt");
    Check(partialPages.Pages.ReadOcr(partialPages.Document,1,partialContract)?.Coverage==ExtractionCoverage.Complete,"OCR cache persists explicit completion rather than treating any cached text as complete");
    var unavailable=Make("ocr-timeout",total:1,ocr:true);unavailable.OnOcr=_=>throw new TimeoutException("fixture");
    Check(!(await unavailable.Run([1])).Complete&&unavailable.Sidecar.State().Units==2,"OCR timeout leaves native and visual results available with retry coverage");
    var invalidOcr=Make("invalid-ocr-contract",total:1,ocr:true);invalidOcr.OnOcr=page=>Ocr("bad",page) with{ExtractorProfile="other"};
    await Reject<InvalidDataException>(()=>invalidOcr.Run([1]),"malformed OCR profile cannot enter the partial-result fallback");
    var cancelOcr=Make("cancel-partial-ocr",total:2,ocr:true);cancelOcr.OnOcr=page=>Ocr("saved words",page) with{Coverage=ExtractionCoverage.Partial};
    using(var stopOcr=new CancellationTokenSource())
    {
        cancelOcr.AfterPage=_=>stopOcr.Cancel();
        await Reject<OperationCanceledException>(()=>cancelOcr.Run([1,2],token:stopOcr.Token),"cancellation after partial OCR publication stops the next page");
    }
    Check(cancelOcr.Sidecar.PdfProgress(cancelOcr.Document,cancelOcr.Profile,PdfMediaProcessor.Contract(cancelOcr.Options)).Completed==1&&new MultimodalStore(cancelOcr.Database).PendingPdfOcr(cancelOcr.Document,cancelOcr.Profile,PdfMediaProcessor.Contract(cancelOcr.Options)) is not null,"reopening after cancellation retains the page and its independent OCR retry");
    var atomicOcr=Make("atomic-partial-ocr",total:1);int commitChecks=0;bool staleOcr=false;
    try{atomicOcr.Sidecar.PublishPdfPage(new(atomicOcr.Document.Path,atomicOcr.Document.Title,atomicOcr.Document.Root,100,1000,atomicOcr.Profile,"partial","fixture"),1,1,[new("visual","pdf_visual",1,null,null,partialQuery)],()=>++commitChecks==1,ocrPending:"Partial");}catch(IOException){staleOcr=true;}
    Check(staleOcr&&atomicOcr.Sidecar.State().Units==0&&atomicOcr.Sidecar.PendingPdfOcr(atomicOcr.Document,atomicOcr.Profile,"") is null,"source loss rolls back visual units page progress and OCR retry as one sidecar transaction");
    var legacyOcr=Make("legacy-ocr-coverage",total:1,ocr:true);await legacyOcr.Run([1]);int legacyCalls=legacyOcr.OcrCalls;
    using(var oldCache=new SqliteConnection("Data Source="+Path.Combine(legacyOcr.Document.Root,"pages.sqlite")))
    {oldCache.Open();using var c=oldCache.CreateCommand();c.CommandText="UPDATE pdf_page_ocr SET coverage=NULL";c.ExecuteNonQuery();}
    using(var oldOutput=new SqliteConnection("Data Source="+legacyOcr.Database))
    {oldOutput.Open();using var c=oldOutput.CreateCommand();c.CommandText="DELETE FROM media_documents;DELETE FROM media_units;DELETE FROM pdf_progress";c.ExecuteNonQuery();}
    await legacyOcr.Run([1]);
    Check(legacyOcr.OcrCalls==legacyCalls+1,"legacy OCR cache without a coverage marker is checked again during materialization rebuild");
    var off=Make("ocr-off",total:1,ocr:true);off.Options.PdfSelectiveOcrEnabled=false;await off.Run([1]);
    Check(off.OcrCalls==0&&off.Sidecar.State().Units==2,"disabled OCR preserves the native/visual channels and existing empty processor contract");

    var cancel=Make("cancel",total:3);using(var cts=new CancellationTokenSource())
    {
        cancel.AfterPage=page=>{if(page==1)cts.Cancel();};
        await Reject<OperationCanceledException>(()=>cancel.Run([1,2,3],token:cts.Token),"cancellation between pages stops the active PDF quantum");
        Check(cancel.ReadDisposed&&cancel.Sidecar.PdfProgress(cancel.Document,cancel.Profile,PdfMediaProcessor.Contract(cancel.Options)).Completed==1,"cancellation disposes reader and retains the last confirmed page");
    }
    cancel.AfterPage=null;await cancel.Run([2,3]);
    Check(cancel.Sidecar.State().Units==6,"resumption after cancellation publishes each page link exactly once");

    foreach(bool visual in new[]{true,false})
    {
        var bad=Make("wrong-profile-"+visual,total:1);
        if(visual)bad.OnVisual=(_,_)=>Task.FromResult(new PdfEncodedVector("wrong",Vector(),1));
        else bad.OnText=(_,_)=>Task.FromResult(new PdfEncodedVector("wrong",Vector(),1));
        await Reject<InvalidDataException>(()=>bad.Run([1]),"wrong "+(visual?"visual":"text")+" profile is refused before cache publication");
        string key=visual?VisualKey(1):TextKey(bad.TextProfile,"title: fixture | text: native");
        Check(bad.Sidecar.Cached(key,bad.Profile) is null&&bad.Sidecar.State().Units==0,"mismatched profile leaves its vector and page absent");
    }
    foreach(var vector in new[]{new float[255],new float[256],Enumerable.Repeat(float.NaN,256).ToArray()})
    {
        var bad=Make("bad-vector-"+checks,total:1);bad.OnVisual=(_,_)=>Task.FromResult(new PdfEncodedVector(bad.Profile,vector,1));
        await Reject<InvalidDataException>(()=>bad.Run([1]),"invalid PDF vector cannot enter the cache "+checks);
    }
    foreach(var sequence in new[]{new[]{2},new[]{1,1},Array.Empty<int>(),new[]{1,2,3,4,5}})
    {
        var bad=Make("sequence-"+checks);
        await Reject<InvalidDataException>(()=>bad.Run(sequence),"missing/out-of-order/oversized PDF quantum is rejected "+checks);
        Check(bad.ReadDisposed,"invalid page sequence drains the decoder enumerator "+checks);
    }
    var stale=Make("stale",total:1);stale.OnVisual=(_,_)=>{stale.Current=false;return Task.FromResult(new PdfEncodedVector(stale.Profile,Vector(),1));};
    await Reject<SemanticSourceChangedException>(()=>stale.Run([1]),"source change after visual inference prevents cache and page publication");
    Check(stale.Sidecar.Cached(VisualKey(1),stale.Profile) is null&&stale.Sidecar.State().Units==0,"changed source leaves materialization absent");
    var fence=Make("fence",total:1);fence.OnVisual=(_,_)=>{jobs.Yield(fence.Lease!);return Task.FromResult(new PdfEncodedVector(fence.Profile,Vector(),1));};
    await Reject<InvalidOperationException>(()=>fence.Run([1]),"lost semantic lease cannot seed PDF vector cache");
    Check(fence.Sidecar.Cached(VisualKey(1),fence.Profile) is null,"cache writes obey the job fence");

    var noText=Make("no-text",total:1);noText.SkipTextCommit=true;
    await Reject<InvalidDataException>(()=>noText.Run([1]),"text prerequisite without committed progress cannot loop indefinitely");
    Check(noText.EncodedVisual==0,"missing text prerequisite prevents visual inference");

    // An extraction contract change replaces obsolete links, retaining exact
    // vectors in cache. A same-revision total change is rejected transactionally.
    var contract=Make("contract",total:3);await contract.Run([1,2]);
    contract.Options.OcrLanguage="es";await contract.Run([1]);
    Check(contract.Sidecar.State().Units==2&&contract.Sidecar.PdfProgress(contract.Document,contract.Profile,PdfMediaProcessor.Contract(contract.Options)).Completed==1,"processor change removes obsolete later-page links before rebuilding");
    Check(contract.EncodedVisual==2,"processor change preserves inference for identical visual payloads");
    var state=new MediaDocumentState(contract.Document.Path,"fixture",contract.Document.Root,contract.Document.Stamp,contract.Document.Bytes,contract.Profile,"partial","fixture");
    await Reject<InvalidDataException>(()=>Task.Run(()=>contract.Sidecar.PublishPdfPage(state,2,4,[new("fixture","pdf_visual",2,null,null,Vector())],()=>true,PdfMediaProcessor.Contract(contract.Options))),"same revision cannot change total page count during publication");
    Check(contract.Sidecar.PdfProgress(contract.Document,contract.Profile,PdfMediaProcessor.Contract(contract.Options)).Total==3,"invalid total rolls back the preceding PDF checkpoint");

    var epoch=Make("epoch",total:2,ocr:true);await epoch.Run([1]);epoch.Document=epoch.Document with{RevisionEpoch=1};await epoch.Run([1]);
    Check(epoch.OcrCalls==2&&epoch.Sidecar.State().Units==3,"source epoch rebuilds OCR and page links without mixing revisions");
    Check(epoch.EncodedVisual==1,"exact visual inference remains reusable across source revisions");
    var wrongOcr=Make("wrong-ocr",total:1,ocr:true);wrongOcr.OnOcr=page=>Ocr("recognized",page) with{ExtractorProfile="other"};
    await Reject<InvalidDataException>(()=>wrongOcr.Run([1]),"unrelated extractor cannot be published as native OCR");
    var badRegion=Make("bad-region",total:1,ocr:true);badRegion.OnOcr=page=>Ocr("recognized",page) with{Media=[new("image_ocr",0,10,Region:new(200,0,10,10,100,100))]};
    await Reject<InvalidDataException>(()=>badRegion.Run([1]),"invalid OCR bitmap region rolls back OCR publication");
    Check(badRegion.Pages.ReadOcr(badRegion.Document,1,PdfMediaProcessor.Contract(badRegion.Options)) is null,"malformed OCR retains no durable evidence");
    await Reject<InvalidDataException>(()=>Task.Run(()=>PdfMediaProcessor.FilterOcr(1,"",Ocr("word",1) with{Media=[new("image_ocr",int.MaxValue,10)]},"fixture")),"overflowing OCR offsets are rejected without indexing outside text");
    var longPage=Make("long-page",total:1);longPage.NativeText=_=>new string('x',12000);await longPage.Run([1]);
    Check(longPage.EncodedText==2&&longPage.Sidecar.State().Units==6,"long page retains five chunk links while deduplicating repeated inputs and retaining one visual unit");
    var empty=Make("empty-native",total:1);empty.NativeText=_=>"";await empty.Run([1]);
    Check(empty.EncodedText==0&&empty.Sidecar.State().Units==1,"textless page preserves visual evidence without fabricating text embeddings");
    await IntegrationChecks.Run(root,jobs,Check);
    // Synthetic verified-move persistence gate; native identity remains a Windows check.
    var rename=Make("rename",2,true);await rename.Run([1,2]);int oldVisual=rename.EncodedVisual,oldOcr=rename.OcrCalls;
    var beforeRename=rename.Document;rename.Document=beforeRename with{Path=Path.Combine(beforeRename.Root,"renamed.pdf"),Title="Renamed title",RevisionEpoch=1};
    void ApplyMove(string database,string parent,string[] children)
    {
        using var db=new SqliteConnection("Data Source="+database);db.Open();
        var result=typeof(DerivedMediaRelocation).GetMethod("MoveVerified",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!
            .Invoke(null,[db,parent,children,beforeRename.Path,rename.Document,(Func<bool>)(()=>true),CancellationToken.None,false]);
        Check(result is true,"synthetic verified PDF move updates "+parent);
    }
    ApplyMove(Path.Combine(beforeRename.Root,"pages.sqlite"),"pdf_sources",["pdf_pages","pdf_page_ocr","derived_source_proof","derived_revision"]);
    ApplyMove(rename.Database,"media_documents",["media_units","pdf_progress","media_timeline","derived_source_proof","derived_revision"]);
    using(var db=new SqliteConnection("Data Source="+rename.Database))
    {db.Open();using var command=db.CreateCommand();command.CommandText="DELETE FROM media_cache WHERE profile=$p";command.Parameters.AddWithValue("$p",rename.Profile);command.ExecuteNonQuery();}
    var titleInputs=new List<string>();rename.OnText=(input,_)=>{titleInputs.Add(input);var vector=new float[256];vector[0]=1;return Task.FromResult(new PdfEncodedVector(rename.TextProfile,vector,1));};
    rename.OnVisual=(_,_)=>throw new Exception("visual must reuse published output");rename.OnOcr=_=>throw new Exception("OCR text must reuse stored page evidence");
    await rename.Run([1,2]);
    Check(titleInputs.Count>0&&titleInputs.All(input=>input.StartsWith("title: Renamed title | text: ",StringComparison.Ordinal)),"production PDF rebuild encodes only text inputs containing the new title");
    Check(rename.EncodedVisual==oldVisual&&rename.OcrCalls==oldOcr&&rename.Sidecar.IsCurrent(rename.Document,rename.Profile,PdfMediaProcessor.Contract(rename.Options)),"renamed PDF reuses visual vectors and OCR text after cache eviction and confirms fresh semantic pages");
    var legacy=Make("legacy-complete",2,true);await legacy.Run([1,2]);int legacyReviewCalls=legacy.OcrCalls,legacyVisual=legacy.EncodedVisual;
    string legacyPages=Path.Combine(Path.GetDirectoryName(legacy.Database)!,"pages.sqlite");
    using(var db=new SqliteConnection("Data Source="+legacyPages)){db.Open();using var c=db.CreateCommand();c.CommandText="UPDATE pdf_page_ocr SET coverage=NULL";c.ExecuteNonQuery();}
    var repairFirst=await legacy.Run([1]);
    Check(!repairFirst.Complete&&legacy.OcrCalls==legacyReviewCalls+1&&legacy.EncodedVisual==legacyVisual,"production PDF processor rechecks one unknown legacy OCR page while reusing its visual vector");
    var repairSecond=await legacy.Run([2]);
    Check(repairSecond.Complete&&legacy.OcrCalls==legacyReviewCalls+2&&legacy.Sidecar.PdfProgress(legacy.Document,legacy.Profile,PdfMediaProcessor.Contract(legacy.Options)).Completed==2,"legacy PDF repair continues with the next pending page and restores complete coverage");
    using(var db=new SqliteConnection("Data Source="+legacyPages)){db.Open();using var c=db.CreateCommand();c.CommandText="SELECT count(*) FROM pdf_legacy_ocr_archive";Check(Convert.ToInt32(c.ExecuteScalar())==2,"production legacy OCR repair preserves both original page records in its archive");}

    // Chunk-offset-mapped OCR regions: each pdf_ocr chunk receives the region at its own offset.
    var regioned=Make("chunk-ocr-regions",1,true);
    string firstHalf=new string('a',2900),secondHalf=new string('b',800);
    string fullOcr=firstHalf+"\n"+secondHalf;
    var r1=new MediaRegion(1,1,10,10,100,100);
    var r2=new MediaRegion(50,60,20,20,100,100);
    regioned.NativeText=_=>"";
    regioned.OnOcr=_=>new(fullOcr,"windows-ocr-v1-fixture",1,ExtractionCoverage.Complete,"fixture",[],
        Media:[new("image_ocr",10,5,Region:r1),new("image_ocr",3100,5,Region:r2)]);
    await regioned.Run([1]);
    using(var db=new SqliteConnection("Data Source="+regioned.Database))
    {
        db.Open();using var c=db.CreateCommand();
        c.CommandText="SELECT payload FROM media_units WHERE json_extract(payload,'$.Channel')='pdf_ocr' ORDER BY ordinal";
        using var r=c.ExecuteReader();var regions=new List<MediaRegion?>();
        while(r.Read())regions.Add(System.Text.Json.JsonSerializer.Deserialize<MediaVectorUnit>(r.GetString(0))?.Region);
        Check(regions.Count==2&&regions[0]==r1&&regions[1]==r2,"OCR region per chunk maps by UTF-16 chunk offset rather than FirstOrDefault");
    }

    // InvalidOperationException from host.Ocr degrades cleanly to Partial coverage with pending OCR.
    var ocrInvalidOp=Make("ocr-invalid-op",1,true);
    ocrInvalidOp.OnOcr=_=>throw new InvalidOperationException("ocr-engine-error");
    var partialInvalidOp=await ocrInvalidOp.Run([1]);
    Check(!partialInvalidOp.Complete&&ocrInvalidOp.Sidecar.State().Units==2&&ocrInvalidOp.Sidecar.PendingPdfOcr(ocrInvalidOp.Document,ocrInvalidOp.Profile,PdfMediaProcessor.Contract(ocrInvalidOp.Options)) is not null,
        "InvalidOperationException in OCR engine falls back to partial coverage while preserving native/visual");

    // Reusing published pdf_text vectors via CachedPublished after media_cache eviction during OCR repair.
    var textCacheReuse=Make("ocr-repair-text-reuse",1,true);
    textCacheReuse.OnOcr=page=>Ocr("partial",page) with{Coverage=ExtractionCoverage.Partial};
    await textCacheReuse.Run([1]);
    int textCallsBeforeRepair=textCacheReuse.EncodedText;
    using(var db=new SqliteConnection("Data Source="+textCacheReuse.Database))
    {db.Open();using var c=db.CreateCommand();c.CommandText="DELETE FROM media_cache; UPDATE pdf_ocr_pending SET retry_ms=0";c.ExecuteNonQuery();}
    using(var db=new SqliteConnection("Data Source="+Path.Combine(root,"jobs.sqlite")))
    {db.Open();using var c=db.CreateCommand();c.CommandText="UPDATE semantic_job SET retry_ms=0 WHERE path=$p";c.Parameters.AddWithValue("$p",textCacheReuse.Document.Path);c.ExecuteNonQuery();}
    textCacheReuse.OnOcr=page=>Ocr("complete",page);
    await textCacheReuse.Run([1]);
    Check(textCacheReuse.EncodedText==textCallsBeforeRepair+1,"OCR repair reuses published pdf_text vector after media_cache eviction and encodes only updated pdf_ocr");

    // ContentReader: encrypted PDF, DOCX tabs/breaks + XmlException -> InvalidDataException.
    string encPdf=Path.Combine(root,"encrypted.pdf");
    {
        var sb=new StringBuilder("%PDF-1.4\n");var offs=new List<int>{0};
        void Obj(string body){offs.Add(sb.Length);sb.Append($"{offs.Count-1} 0 obj\n{body}\nendobj\n");}
        Obj("<< /Type /Catalog /Pages 2 0 R >>");
        Obj("<< /Type /Pages /Kids [] /Count 0 >>");
        Obj("<< /Filter /Standard /V 1 /R 2 /O (01234567890123456789012345678901) /U (01234567890123456789012345678901) /P -4 >>");
        int xref=sb.Length;sb.Append($"xref\n0 {offs.Count}\n0000000000 65535 f \n");
        foreach(int o in offs.Skip(1))sb.Append(o.ToString("D10")+" 00000 n \n");
        sb.Append($"trailer\n<< /Size {offs.Count} /Root 1 0 R /Encrypt 3 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        File.WriteAllText(encPdf,sb.ToString(),Encoding.ASCII);
    }
    var encResult=ContentReader.ReadDetailed(encPdf);
    Check(encResult.Coverage==ExtractionCoverage.Skipped&&encResult.Reason=="pdf_encrypted","encrypted PDF classifies cleanly as Skipped(pdf_encrypted)");

    string tabDocx=Path.Combine(root,"tabs.docx");
    using(var zip=System.IO.Compression.ZipFile.Open(tabDocx,System.IO.Compression.ZipArchiveMode.Create))
    {
        var e=zip.CreateEntry("word/document.xml");using var w=new StreamWriter(e.Open());
        w.Write("<w:document xmlns:w='http://schemas.openxmlformats.org/wordprocessingml/2006/main'><w:body><w:p><w:r><w:t>uno</w:t></w:r><w:tab/><w:r><w:t>dos</w:t></w:r><w:br/><w:r><w:t>tres</w:t></w:r></w:p></w:body></w:document>");
    }
    string tabText=ContentReader.ReadDetailed(tabDocx).Text;
    Check(tabText=="uno\tdos\ntres","incremental DOCX XmlReader keeps tab and break separators between runs");

    string badXmlDocx=Path.Combine(root,"bad-xml.docx");
    using(var zip=System.IO.Compression.ZipFile.Open(badXmlDocx,System.IO.Compression.ZipArchiveMode.Create))
    {
        var e=zip.CreateEntry("word/document.xml");using var w=new StreamWriter(e.Open());
        w.Write("<w:document><w:p><w:t>broken");
    }
    await Reject<InvalidDataException>(()=>Task.Run(()=>ContentReader.ReadDetailed(badXmlDocx)),"malformed Office XML translates XmlException to InvalidDataException");

    // Multi-chunk batching across pdf_text + pdf_ocr up to EncodeBatchMax (16).
    string UniqueChunks(string prefix,int chunkCount,char seedBase)
    {
        var sb=new StringBuilder();
        for(int i=0;i<chunkCount;i++)
        {
            char c=(char)(seedBase+(i%26));
            sb.Append($"{prefix}-{i:D2}-").Append(new string(c,2700)).Append('\n');
        }
        return sb.ToString();
    }
    var batched=Make("batched-chunks",total:1,ocr:true);
    string batchedNative=UniqueChunks("native",18,'a');
    string batchedOcrText=UniqueChunks("scanned",4,'g');
    int expectedNativeChunks=SemanticMath.Chunks(batchedNative).Count;
    int expectedOcrChunks=SemanticMath.Chunks(batchedOcrText).Count;
    batched.NativeText=_=>batchedNative;
    batched.OnOcr=page=>Ocr(batchedOcrText,page);
    var batchSizes=new List<int>();
    batched.OnText=(_,_)=>throw new Exception("single-chunk EncodeText must not be called when EncodeTextBatch is supplied");
    batched.OnTextBatch=(inputs,_)=>
    {
        batchSizes.Add(inputs.Count);
        return Task.FromResult(new PdfEncodedTextBatch(batched.TextProfile,inputs.Select(_=>Vector()).ToArray(),1));
    };
    var batchedResult=await batched.Run([1]);
    int totalUniqueBatched=expectedNativeChunks+expectedOcrChunks;
    Check(batchedResult.Complete&&totalUniqueBatched>16&&batchSizes.SequenceEqual([16,totalUniqueBatched-16])&&batched.EncodedTextBatches==2,
        "multi-chunk PDF page batches pdf_text and pdf_ocr into multi-text calls capped at EncodeBatchMax");
    Check(batched.Sidecar.State().Units==1+totalUniqueBatched,
        "batched PDF page publishes visual, all pdf_text chunks and all pdf_ocr chunks");

    // Deduplication and media_cache reuse inside EncodeTextBatch.
    var dedupBatch=Make("batched-dedup",total:1);
    dedupBatch.NativeText=_=>new string('x',12000);
    var dedupBatchSizes=new List<int>();
    dedupBatch.OnTextBatch=(inputs,_)=>
    {
        dedupBatchSizes.Add(inputs.Count);
        return Task.FromResult(new PdfEncodedTextBatch(dedupBatch.TextProfile,inputs.Select(_=>Vector()).ToArray(),1));
    };
    await dedupBatch.Run([1]);
    Check(dedupBatchBatchSizesOk(dedupBatchSizes)&&dedupBatch.Sidecar.State().Units==6,
        "EncodeTextBatch deduplicates repeated identical chunks within a page before calling backend");
    static bool dedupBatchBatchSizesOk(List<int> sizes)=>sizes.Count==1&&sizes[0]==2;

    // Mid-batch cancellation preserves prior page checkpoint and caches completed sub-batch without publishing partial page.
    var cancelBatch=Make("batched-cancel",total:2);
    cancelBatch.EncodeBatchMax=4;
    cancelBatch.NativeText=p=>p==1?"page one":UniqueChunks("native",7,'m');
    using(var cts=new CancellationTokenSource())
    {
        int page2Batches=0;
        cancelBatch.OnTextBatch=(inputs,ct)=>
        {
            if(inputs[0].Contains("native-00-"))page2Batches++;
            else if(page2Batches>0){cts.Cancel();ct.ThrowIfCancellationRequested();}
            return Task.FromResult(new PdfEncodedTextBatch(cancelBatch.TextProfile,inputs.Select(_=>Vector()).ToArray(),1));
        };
        await Reject<OperationCanceledException>(()=>cancelBatch.Run([1,2],token:cts.Token),
            "cancellation on second EncodeTextBatch sub-batch stops page publication");
    }
    Check(cancelBatch.Sidecar.PdfProgress(cancelBatch.Document,cancelBatch.Profile,PdfMediaProcessor.Contract(cancelBatch.Options)).Completed==1,
        "mid-batch cancellation preserves prior committed page without publishing incomplete page");
    var resumedBatchSizes=new List<int>();
    cancelBatch.OnTextBatch=(inputs,_)=>
    {
        resumedBatchSizes.Add(inputs.Count);
        return Task.FromResult(new PdfEncodedTextBatch(cancelBatch.TextProfile,inputs.Select(_=>Vector()).ToArray(),1));
    };
    var resumedBatch=await cancelBatch.Run([2]);
    Check(resumedBatch.Complete&&resumedBatchSizes.Count==1&&resumedBatchSizes[0]<SemanticMath.Chunks(cancelBatch.NativeText(2)).Count,
        "resuming after mid-batch cancellation reuses already cached sub-batch vectors");

    // Batch validation & lease fence guards.
    var badBatchProfile=Make("batched-wrong-profile",total:1);
    badBatchProfile.NativeText=_=>UniqueChunks("native",3,'p');
    badBatchProfile.OnTextBatch=(inputs,_)=>Task.FromResult(new PdfEncodedTextBatch("wrong",inputs.Select(_=>Vector()).ToArray(),1));
    await Reject<InvalidDataException>(()=>badBatchProfile.Run([1]),"mismatched profile in EncodeTextBatch is rejected before caching");
    Check(badBatchProfile.Sidecar.State().Units==0,"rejected EncodeTextBatch leaves no published units");

    var badBatchVec=Make("batched-nan-vector",total:1);
    badBatchVec.NativeText=_=>UniqueChunks("native",3,'q');
    badBatchVec.OnTextBatch=(inputs,_)=>Task.FromResult(new PdfEncodedTextBatch(badBatchVec.TextProfile,[Vector(),Enumerable.Repeat(float.NaN,256).ToArray(),Vector()],1));
    await Reject<InvalidDataException>(()=>badBatchVec.Run([1]),"invalid vector inside EncodeTextBatch is rejected atomically before caching");

    var fenceBatch=Make("batched-fence",total:1);
    fenceBatch.NativeText=_=>UniqueChunks("native",3,'r');
    fenceBatch.OnTextBatch=(inputs,_)=>{jobs.Yield(fenceBatch.Lease!);return Task.FromResult(new PdfEncodedTextBatch(fenceBatch.TextProfile,inputs.Select(_=>Vector()).ToArray(),1));};
    await Reject<InvalidOperationException>(()=>fenceBatch.Run([1]),"lost lease during EncodeTextBatch prevents cache writes");

    Console.WriteLine($"{checks} PDF processor checks passed; native readers/OCR/model remain excluded from portable acceptance.");
}
finally{SqliteConnection.ClearAllPools();Directory.Delete(root,true);}

static float[] Vector(){var v=new float[256];v[0]=1;return v;}
static string VisualKey(int page)=>Convert.ToHexString(SHA256.HashData(BitConverter.GetBytes(page)));
static string TextKey(string profile,string input)=>"pdf-text:"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profile+"\n"+input)));
static ContentExtraction Ocr(string text,int page)
{
    var words=new List<MediaEvidence>();int offset=0;
    foreach(string line in text.Split('\n')){if(line.Length>0)words.Add(new("image_ocr",offset,line.Length,Region:new(0,0,10,10,100,100)));offset+=line.Length+1;}
    return new(text,"windows-ocr-v1-fixture",1,ExtractionCoverage.Complete,"fixture",[],Media:words);
}

sealed class Fixture
{
    readonly SemanticJobStore jobs;readonly PdfMediaProcessor processor;readonly int total;
    public IndexedDocument Document {get;set;}
    public string Profile="media-profile",TextProfile="text-profile",Database;
    public MediaOptions Options=new();public MultimodalStore Sidecar;public PdfPageTextStore Pages;
    public bool Current=true,ReadDisposed,SkipTextCommit;public int EncodedVisual,EncodedText,EncodedTextBatches,OcrCalls;
    public int EncodeBatchMax=16;
    public SemanticJobLease? Lease;public Action<int>? AfterPage;
    public Func<int,bool> NeedsOcr=_=>false;public Func<int,string> NativeText=_=>"native";
    public Func<int,ContentExtraction>? OnOcr;
    public Func<PdfVisualPage,CancellationToken,Task<PdfEncodedVector>>? OnVisual;
    public Func<string,CancellationToken,Task<PdfEncodedVector>>? OnText;
    public Func<IReadOnlyList<string>,CancellationToken,Task<PdfEncodedTextBatch>>? OnTextBatch;
    public Fixture(string root,string name,int total,SemanticJobStore jobs,bool ocr)
    {
        this.jobs=jobs;this.total=total;string folder=Path.Combine(root,name);Directory.CreateDirectory(folder);
        Document=new(Path.Combine(folder,"fixture.pdf"),"fixture",folder,100,1000);Database=Path.Combine(folder,"media.sqlite");
        Sidecar=new(Database);Pages=new(Path.Combine(folder,"pages.sqlite"));processor=new(Sidecar,Pages,jobs,_=>Current);
        NeedsOcr=_=>ocr;OnOcr=page=>new("recognized","windows-ocr-v1-fixture",1,ExtractionCoverage.Complete,"fixture",[],Media:[new("image_ocr",0,10,Region:new(0,0,10,10,100,100))]);
    }
    public async Task<PdfMediaResult> Run(int[] sequence,Action<int,int,int>? started=null,CancellationToken token=default)
    {
        var lease=Lease=jobs.Claim(jobs.Enqueue(Document,Profile,rebuildMissing:true))??throw new Exception("No fixture lease");ReadDisposed=false;
        async IAsyncEnumerable<PdfVisualPage> Read(int first,int known,int count,[EnumeratorCancellation]CancellationToken ct)
        {try{started?.Invoke(first,known,count);foreach(int page in sequence){ct.ThrowIfCancellationRequested();await Task.Yield();yield return new(page,BitConverter.GetBytes(page));}}finally{ReadDisposed=true;}}
        try{return await processor.RunAsync(Document,TextProfile,Profile,Options,lease,new()
        {
            Read=Read,Wait=(_,renew)=>{renew();return Task.CompletedTask;},CheckBudget=ct=>{ct.ThrowIfCancellationRequested();return Task.CompletedTask;},
            EnsureText=(count,ct)=>
            {
                var before=Pages.Progress(Document);
                if(!SkipTextCommit)Pages.Commit(Document,before.Completed,new(total,Enumerable.Range(before.Completed+1,Math.Min(count,total-before.Completed)).Select(p=>new PdfTextPage(p,NativeText(p),NeedsOcr(p))).ToArray()),()=>Current);
                return Task.FromResult(Pages.Progress(Document));
            },
            EncodeVisual=(page,ct)=>
            {EncodedVisual++;if(OnVisual is not null)return OnVisual(page,ct);var v=new float[256];v[0]=1;return Task.FromResult(new PdfEncodedVector(Profile,v,1));},
            EncodeText=(input,ct)=>
            {EncodedText++;if(OnText is not null)return OnText(input,ct);var v=new float[256];v[0]=1;return Task.FromResult(new PdfEncodedVector(TextProfile,v,1));},
            EncodeBatchMax=EncodeBatchMax,
            EncodeTextBatch=OnTextBatch is null?null:(inputs,ct)=>{EncodedTextBatches++;return OnTextBatch(inputs,ct);},
            Ocr=(page,_,_,_)=>{OcrCalls++;return Task.FromResult(OnOcr!(page));},
            Progress=activity=>{if(activity.Stage=="published")AfterPage?.Invoke(activity.Page);}
        },token);}
        finally{jobs.Retry(lease);}
    }
}
