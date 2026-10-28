using Scout.Core;
using Microsoft.Data.Sqlite;
static class LegacyReviewChecks
{
    static float[] V(){var x=new float[256];x[0]=1;return x;}
    static void Sql(string file,string sql){using var db=new SqliteConnection("Data Source="+file);db.Open();using var c=db.CreateCommand();c.CommandText=sql;c.ExecuteNonQuery();}
    static long Count(string file,string sql){using var db=new SqliteConnection("Data Source="+file);db.Open();using var c=db.CreateCommand();c.CommandText=sql;return Convert.ToInt64(c.ExecuteScalar());}
    public static async Task Run(string folder,Action<bool,string> check)
    {
        string root=Path.Combine(folder,"legacy-review");Directory.CreateDirectory(root);string pdf=Path.Combine(root,"legacy.pdf");File.WriteAllText(pdf,"synthetic PDF source");
        string audio=Path.Combine(root,"legacy.wav");File.WriteAllText(audio,"synthetic audio source");
        var store=new IndexStore(Path.Combine(root,"catalog.sqlite"));store.ConfigureAccess([root]);await store.UpdatePathsAsync([pdf,audio],[root]);
        var doc=store.CatalogDocuments().Single(d=>d.Path==pdf);var timed=store.CatalogDocuments().Single(d=>d.Path==audio);
        string mediaDb=Path.Combine(root,"media.sqlite"),speechDb=Path.Combine(root,"transcripts.sqlite");
        var sidecar=new MultimodalStore(mediaDb);var pages=new PdfPageTextStore(store.PdfTextPath);var options=new MediaOptions();string processor=PdfMediaProcessor.Contract(options);
        pages.Commit(doc,0,new(2,[new(1,"",true),new(2,"",true)]),()=>true);
        pages.SaveOcr(doc,1,new("historical",[],processor),()=>true);
        pages.SaveOcr(doc,2,new("known",[],processor){Coverage=ExtractionCoverage.Complete},()=>true);
        var state=new MediaDocumentState(doc.Path,doc.Title,doc.Root,doc.Stamp,doc.Bytes,"profile","complete","",doc.RevisionEpoch);
        MediaVectorUnit Page(int n)=>new("visual-"+n,"pdf_visual",n,null,null,V());
        sidecar.PublishPdfPage(state,1,2,[Page(1)],()=>true,processor);sidecar.PublishPdfPage(state,2,2,[Page(2)],()=>true,processor);
        check(sidecar.IsCurrent(doc,"profile",processor),"fixture represents an old complete PDF whose OCR coverage was never recorded");
        int added=LegacyDerivedReview.Review(store,sidecar,doc,"profile",options,()=>store.IsMediaCurrent(doc));
        check(added==1&&!sidecar.IsCurrent(doc,"profile",processor)&&sidecar.PdfProgress(doc,"profile",processor).Completed==2&&sidecar.State().Units==2,"legacy OCR becomes pending without rewinding PDF frontier or deleting visual outputs");
        check(pages.ReadOcr(doc,1,processor)?.Text=="historical"&&Count(mediaDb,"SELECT count(*) FROM derived_source_proof")==0,"review preserves existing OCR and never certifies it with a new source proof");
        var delay=DateTimeOffset.UtcNow.AddMinutes(30);sidecar.PublishPdfPage(state,1,2,[Page(1)],()=>true,processor,revisit:true,ocrPending:"still unavailable",retryAt:delay);
        LegacyDerivedReview.ReviewPdf(pages,sidecar,doc,"profile",processor,()=>true);
        check(sidecar.PendingPdfOcr(doc,"profile",processor)?.RetryAt.ToUnixTimeMilliseconds()==delay.ToUnixTimeMilliseconds(),"repeated legacy inspection cannot bypass a failed OCR retry deadline");
        int calls=0;
        check(sidecar.RequestLegacyOcrReview(doc,"profile",processor,[2],()=>++calls==1)==0&&Count(mediaDb,"SELECT count(*) FROM pdf_ocr_pending")==1,"source change at review commit rolls back new repair requests");
        check(sidecar.RequestLegacyOcrReview(doc with{RevisionEpoch=doc.RevisionEpoch+1},"profile",processor,[2],()=>true)==0,"legacy review cannot attach old pages to a different source epoch");
        pages.SaveOcr(doc,1,new("revalidated",[],processor){Coverage=ExtractionCoverage.Complete},()=>true);
        sidecar.PublishPdfPage(state,1,2,[Page(1)],()=>true,processor,revisit:true);
        check(sidecar.IsCurrent(doc,"profile",processor)&&Count(store.PdfTextPath,"SELECT count(*) FROM pdf_legacy_ocr_archive WHERE text='historical'")==1,"successful page repair clears pending coverage and archives historical OCR in the same text transaction");
        check(LegacyDerivedReview.ReviewPdf(pages,sidecar,doc,"profile",processor,()=>true)==0,"verified OCR does not generate an endless legacy review loop");
        // Force 129 legacy pages with real text/sidecar transactions. Each discovery
        // call is bounded, and pending early pages do not starve the next batch.
        var many=doc with{Path=Path.Combine(root,"many.pdf"),Title="many.pdf"};
        pages.Commit(many,0,new(129,Enumerable.Range(1,129).Select(p=>new PdfTextPage(p,"",true)).ToArray()),()=>true);
        var manyState=state with{Path=many.Path,Title=many.Title};
        for(int i=1;i<=129;i++){pages.SaveOcr(many,i,new("legacy",[],processor),()=>true);sidecar.PublishPdfPage(manyState,i,129,[Page(i)],()=>true,processor);}
        check(LegacyDerivedReview.ReviewPdf(pages,sidecar,many,"profile",processor,()=>true)==128&&LegacyDerivedReview.ReviewPdf(pages,sidecar,many,"profile",processor,()=>true)==1,"legacy OCR discovery is bounded to 128 pages and reaches page 129 while prior repairs remain pending");
        bool bounded=false;try{pages.LegacyOcrPages(many,processor,129,129);}catch(ArgumentOutOfRangeException){bounded=true;}check(bounded,"unbounded legacy OCR page requests are rejected");
        var transcripts=new TranscriptStore(speechDb);
        options.AsrEnabled=true;options.AllowExternalProcesses=true;options.Whisper=new(){Path=Path.Combine(root,"whisper.exe"),Sha256=new string('A',64),License="fixture",Build="fixture"};options.WhisperModel=new(){Path=Path.Combine(root,"speech.gguf"),Sha256=new string('B',64),License="fixture",Build="fixture"};
        string speech=MediaTimelineProcessor.SpeechContract(options)!,timeline=MediaTimelineProcessor.Contract(options);
        transcripts.Put(timed,speech,0,10,new("old transcript",[]),()=>true);
        Sql(speechDb,"UPDATE transcript_window SET validated_origin=0;");
        var timedState=new MediaDocumentState(timed.Path,timed.Title,timed.Root,timed.Stamp,timed.Bytes,"profile","partial","",timed.RevisionEpoch);
        sidecar.PublishTimeline(timedState,0,20,20,[new("raw-audio","audio_native",null,0,10,V())],()=>true,timeline);
        check(!transcripts.Contains(timed,speech,0)&&transcripts.NeedsLegacyReview(timed,speech),"legacy transcript with matching signature is not accepted as a reusable verified window");
        long units=sidecar.State().Units;
        check(LegacyDerivedReview.Review(store,sidecar,timed,"profile",options,()=>store.IsMediaCurrent(timed))==1&&sidecar.TimelineProgress(timed,"profile",timeline).Completed==0&&sidecar.State().Units==units,"planner schedules legacy ASR recheck from zero without deleting published raw vectors");
        sidecar.PublishTimeline(timedState,0,10,20,[new("raw-audio","audio_native",null,0,10,V())],()=>true,timeline);
        check(!new MultimodalStore(mediaDb).RequestLegacyAsrReview(timed,"profile",timeline,()=>true)&&sidecar.TimelineProgress(timed,"profile",timeline).Completed==10,"reopened legacy review preserves its new temporal checkpoint instead of restarting every pass");
        Sql(speechDb,"CREATE TRIGGER fail_refresh BEFORE UPDATE OF text ON transcript_window BEGIN SELECT RAISE(ABORT,'legacy refresh failed'); END;");
        bool failed=false;try{transcripts.Put(timed,speech,0,10,new("new transcript",[]),()=>true);}catch(SqliteException){failed=true;}
        check(failed&&!transcripts.Contains(timed,speech,0)&&Count(speechDb,"SELECT count(*) FROM transcript_legacy_archive")==0,"failed transcript refresh rolls back archive and validation together");
        Sql(speechDb,"DROP TRIGGER fail_refresh;");transcripts=new TranscriptStore(speechDb);transcripts.Put(timed,speech,0,10,new("new transcript",[]),()=>true);
        check(transcripts.Contains(timed,speech,0)&&Count(speechDb,"SELECT count(*) FROM transcript_legacy_archive WHERE text='old transcript'")==1,"fresh ASR replaces unknown origin only after archiving its historical window");
        check(Count(speechDb,"SELECT count(*) FROM transcript_fts WHERE transcript_fts MATCH 'new'")==1&&Count(speechDb,"SELECT count(*) FROM transcript_fts WHERE transcript_fts MATCH 'old'")==0,"transcript refresh updates FTS atomically without keeping obsolete searchable text");
        transcripts.Put(timed,speech,0,10,new("must not replace verified",[]),()=>true);
        check(Count(speechDb,"SELECT count(*) FROM transcript_window WHERE text='new transcript'")==1,"replaying a verified window keeps its committed evidence stable");
        sidecar.PublishTimeline(timedState,10,20,20,[new("raw-b","audio_native",null,10,20,V())],()=>true,timeline);
        check(sidecar.IsCurrent(timed,"profile",timelineProcessor:timeline)&&!sidecar.RequestLegacyAsrReview(timed,"profile",timeline,()=>true),"completed ASR review is durable and cannot trigger an endless rewind");
        check(Count(speechDb,"SELECT count(*) FROM derived_source_proof")==0,"reprocessing without a strong hash never invents relocation proof");
        Sql(store.PdfTextPath,"UPDATE pdf_page_ocr SET coverage=NULL WHERE page=1;");
        using var jobs=new SemanticJobStore(Path.Combine(root,"review-jobs.sqlite"));var graph=new DurableWorkGraph(store.WorkGraphPath);var dispatcher=new DurableWorkDispatcher(graph);
        var definition=new MediaPlanDefinition("text","profile",options,10,false);
        var planned=await new MediaWorkPlanner(store,jobs,sidecar,graph,mediaDb).PrepareAsync(definition,dispatcher);
        check(planned.Scheduled==1&&dispatcher.RegisteredCount==1&&!sidecar.IsCurrent(doc,"profile",processor),"production media planner routes an apparently complete legacy PDF for repair before accepting its old receipt");

    }
}
