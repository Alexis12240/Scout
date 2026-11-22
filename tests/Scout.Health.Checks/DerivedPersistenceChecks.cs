using Scout.Core;
using Microsoft.Data.Sqlite;
static class DerivedPersistenceChecks
{
    static float[] Vector(){var v=new float[256];v[0]=1;return v;}
    static void Sql(string file,string sql){using var db=new SqliteConnection("Data Source="+file);db.Open();using var c=db.CreateCommand();c.CommandText=sql;c.ExecuteNonQuery();}
    static long Count(string file,string sql){using var db=new SqliteConnection("Data Source="+file);db.Open();using var c=db.CreateCommand();c.CommandText=sql;return Convert.ToInt64(c.ExecuteScalar());}
    static void Reject<T>(Action operation,Action<bool,string> check,string name)where T:Exception
    {bool rejected=false;try{operation();}catch(T){rejected=true;}check(rejected,name);}
    public static void Run(string root,Action<bool,string> check)
    {
        var health=new CoordinatorHealthSupervisor();
        ComponentHealthSnapshot State(ScoutComponent c)=>health.Snapshot.Components.Single(s=>s.Component==c);
        string vectorDb=Path.Combine(root,"derived-vectors.sqlite"),jobDb=Path.Combine(root,"derived-jobs.sqlite");
        var old=new IndexedDocument(Path.Combine(root,"document.txt"),"document.txt",root,1,20,20,0,0);var doc=old with{RevisionEpoch=1};
        var vectors=new SemanticStore(vectorDb,0,false,health);vectors.Put(old,"text",["old"],[Vector()],256);
        vectors.SavePending(doc,"text",0,[Vector(),Vector()],256,["alpha","beta"],doc.Title);
        Sql(vectorDb,"CREATE TRIGGER fail_pending BEFORE INSERT ON semantic_pending_input WHEN NEW.ordinal=1 BEGIN SELECT RAISE(ABORT,'private checkpoint failure'); END;");
        Reject<SqliteException>(()=>vectors.SavePending(doc,"text",0,[Vector(),Vector()],256,["changed","beta"],doc.Title),check,"checkpoint proof failure rolls back its vector and exact-input batch");
        check(vectors.PendingVerified(doc,"text",256,["alpha","beta"],doc.Title).Count==2&&State(ScoutComponent.PersistenceVectorCheckpoint).State==ComponentHealthState.Degraded,"failed checkpoint retains the preceding exact inputs and a distinct current fault");
        Sql(vectorDb,"DROP TRIGGER fail_pending;");
        DateTimeOffset now=DateTimeOffset.FromUnixTimeSeconds(100000);
        using(var jobs=new SemanticJobStore(jobDb,()=>now,TimeSpan.FromSeconds(1)))
        {
            var key=jobs.Enqueue(doc,"text");var lease=jobs.Claim(key)!;
            Sql(vectorDb,"CREATE TRIGGER fail_vectors BEFORE INSERT ON semantic_chunks WHEN NEW.ordinal=1 BEGIN SELECT RAISE(ABORT,'private vector failure'); END;");
            Reject<SqliteException>(()=>jobs.Checkpoint(lease,2,()=>true,()=>vectors.Put(doc,"text",["alpha","beta"],[Vector(),Vector()],256),commit:true),check,"vector transaction failure propagates through the production job checkpoint boundary");
            check(vectors.Current(old,"text")&&!vectors.Current(doc,"text")&&vectors.PendingVerified(doc,"text",256,["alpha","beta"],doc.Title).Count==2,"failed replacement preserves previous vectors and exact resumable input checkpoints atomically");
            check(Count(jobDb,"SELECT count(*) FROM semantic_job WHERE state='committed'")==0,"failed vector publication cannot create a committed job receipt");
            var reopened=new SemanticStore(vectorDb,0,false,health);reopened.SavePending(doc,"text",0,[Vector()],256,["alpha"],doc.Title);
            check(State(ScoutComponent.PersistenceVectorPublication).State==ComponentHealthState.Degraded&&State(ScoutComponent.PersistenceVectorCheckpoint).State==ComponentHealthState.Healthy,"successful checkpoint on a reopened store cannot erase final vector publication failure");
            check(!jobs.ReconcilePublished(doc,"text",()=>reopened.Current(doc,"text")),"recovery refuses a job receipt while only old published vectors and pending checkpoints exist");
            Sql(vectorDb,"DROP TRIGGER fail_vectors;");reopened.Put(doc,"text",["alpha","beta"],[Vector(),Vector()],256);
            check(State(ScoutComponent.PersistenceVectorPublication).Recovered==1&&reopened.Current(doc,"text")&&reopened.PendingCount([doc],"text",256)==0,"validated vector publication recovers its own health and retires checkpoints in the same transaction");
            check(Count(jobDb,"SELECT count(*) FROM semantic_job WHERE state='committed'")==0,"materialized vectors remain distinct from the unconfirmed job receipt across the simulated crash window");
        }
        now=now.AddSeconds(2);
        using(var jobs=new SemanticJobStore(jobDb,()=>now,TimeSpan.FromSeconds(1)))
        {
            var reopened=new SemanticStore(vectorDb,0,false,health);
            check(jobs.ReconcilePublished(doc,"text",()=>reopened.Current(doc,"text"))&&Count(jobDb,"SELECT count(*) FROM semantic_job WHERE state='committed' AND checkpoint=0")==1,"reopened job owner repairs the verified materialization receipt without inventing progress or recomputing vectors");
        }
        string mediaDb=Path.Combine(root,"derived-media.sqlite");var media=new MultimodalStore(mediaDb,health);
        var pdf=new MediaDocumentState(Path.Combine(root,"document.pdf"),"document.pdf",root,2,200,"media","partial","");
        MediaVectorUnit Page(int n)=>new("page-"+n,"pdf_visual",n,null,null,Vector());
        media.PublishPdfPage(pdf,1,2,[Page(1)],()=>true,"pdf-test");
        Sql(mediaDb,"CREATE TRIGGER fail_pdf BEFORE UPDATE ON pdf_progress WHEN NEW.completed=2 BEGIN SELECT RAISE(ABORT,'private page failure'); END;");
        Reject<SqliteException>(()=>media.PublishPdfPage(pdf,2,2,[Page(2)],()=>true,"pdf-test"),check,"PDF checkpoint failure propagates after its units were tentatively written");
        var pdfDoc=new IndexedDocument(pdf.Path,pdf.Title,pdf.Root,pdf.Stamp,pdf.Bytes);
        check(media.PdfProgress(pdfDoc,"media","pdf-test")==new PdfTextProgress(1,2)&&media.State().Units==1,"failed PDF transaction preserves its page frontier and earlier evidence without partial page links");
        media.Cache("healthy-cache","media",Vector());
        check(State(ScoutComponent.PersistenceMediaPdf).State==ComponentHealthState.Degraded,"working raw-vector cache cannot falsely recover a PDF publication failure");
        Reject<IOException>(()=>media.PublishPdfPage(pdf,2,2,[Page(2)],()=>false,"pdf-test"),check,"stale PDF revision retains the original IOException caller contract");
        Reject<InvalidOperationException>(()=>media.PublishPdfPage(pdf,1,2,[Page(1)],()=>true,"pdf-test"),check,"replayed PDF frontier retains the checkpoint conflict contract");
        check(State(ScoutComponent.PersistenceMediaPdf) is {State:ComponentHealthState.Degraded,Deferred:2,Failed:1},"source and checkpoint conflicts defer publication without masking the actual SQLite fault");
        Sql(mediaDb,"DROP TRIGGER fail_pdf;");int checksOfCurrent=0;
        Reject<IOException>(()=>media.PublishPdfPage(pdf,2,2,[Page(2)],()=>++checksOfCurrent==1,"pdf-test"),check,"revision change at the final PDF guard rolls back the transaction");
        check(media.PdfProgress(pdfDoc,"media","pdf-test").Completed==1&&media.State().Units==1,"final source guard cannot leave new PDF units ahead of their durable frontier");
        media=new MultimodalStore(mediaDb,health);media.PublishPdfPage(pdf,2,2,[Page(2)],()=>true,"pdf-test");
        check(media.PdfProgress(pdfDoc,"media","pdf-test").Completed==2&&media.State().Units==2&&State(ScoutComponent.PersistenceMediaPdf).Recovered==1,"reopened media owner resumes at the confirmed frontier and recovers PDF publication health");
        var timeline=pdf with{Path=Path.Combine(root,"clip.mp4"),Title="clip.mp4",Coverage="partial"};
        MediaVectorUnit Segment(double begin,double end)=>new("segment-"+begin,"video",null,begin,end,Vector());
        media.PublishTimeline(timeline,0,10,20,[Segment(0,10)],()=>true,"timeline-test");
        Sql(mediaDb,"CREATE TRIGGER fail_timeline BEFORE UPDATE ON media_timeline BEGIN SELECT RAISE(ABORT,'private interval failure'); END;");
        Reject<SqliteException>(()=>media.PublishTimeline(timeline,10,20,20,[Segment(10,20)],()=>true,"timeline-test"),check,"timeline checkpoint failure propagates through its own storage boundary");
        var timedDoc=new IndexedDocument(timeline.Path,timeline.Title,timeline.Root,timeline.Stamp,timeline.Bytes);
        check(media.TimelineProgress(timedDoc,"media","timeline-test").Completed==10&&State(ScoutComponent.PersistenceMediaTimeline).State==ComponentHealthState.Degraded,"failed temporal publication preserves the preceding interval and distinct component fault");
        Sql(mediaDb,"DROP TRIGGER fail_timeline;");new MultimodalStore(mediaDb,health).PublishTimeline(timeline,10,20,20,[Segment(10,20)],()=>true,"timeline-test");
        check(State(ScoutComponent.PersistenceMediaTimeline).Recovered==1,"reopened temporal publication confirms its own recovery");
        var image=pdf with{Path=Path.Combine(root,"photo.png"),Title="photo.png",Coverage="complete"};
        var imageDoc=new IndexedDocument(image.Path,image.Title,image.Root,image.Stamp,image.Bytes);
        MediaVectorUnit Image(string key)=>new(key,"image",null,null,null,Vector());
        media.Publish(image,[Image("old-image")],()=>true);
        Sql(mediaDb,"CREATE TRIGGER fail_image BEFORE INSERT ON media_units WHEN NEW.ordinal=1 BEGIN SELECT RAISE(ABORT,'private image failure'); END;");
        Reject<SqliteException>(()=>media.Publish(image with{RevisionEpoch=1},[Image("new-a"),Image("new-b")],()=>true),check,"image replacement failure rolls back partially inserted vectors");
        check(media.IsCurrent(imageDoc,"media")&&!media.IsCurrent(imageDoc with{RevisionEpoch=1},"media")&&State(ScoutComponent.PersistenceMediaImage).State==ComponentHealthState.Degraded,"failed image replacement retains the previous revision manifest and publication fault");
        Sql(mediaDb,"DROP TRIGGER fail_image;");new MultimodalStore(mediaDb,health).Publish(image with{RevisionEpoch=1},[Image("new-a")],()=>true);
        check(media.IsCurrent(imageDoc with{RevisionEpoch=1},"media")&&State(ScoutComponent.PersistenceMediaImage).Recovered==1,"reopened image publication commits vectors with its new revision and recovers health");
        TranscriptAndCache(root,health,check);
        check(health.Snapshot.Active==0,"all derived persistence observations drain without retaining a model or health task");
    }
    static void TranscriptAndCache(string root,CoordinatorHealthSupervisor health,Action<bool,string> check)
    {
        string db=Path.Combine(root,"derived-transcript.sqlite");var transcripts=new TranscriptStore(db,health);var doc=new IndexedDocument(Path.Combine(root,"voice.wav"),"voice.wav",root,3,300);
        Sql(db,"CREATE TRIGGER fail_transcript BEFORE INSERT ON transcript_window BEGIN SELECT RAISE(ABORT,'private transcript failure'); END;");
        Reject<SqliteException>(()=>transcripts.Put(doc,"speech",0,10,new("recuperada",[]),()=>true),check,"transcript failure includes the FTS and evidence publication boundary");
        check(!transcripts.Contains(doc,"speech",0)&&Count(db,"SELECT count(*) FROM transcript_fts WHERE transcript_fts MATCH 'recuperada'")==0,"failed transcript cannot leave a search-only FTS orphan");
        Sql(db,"DROP TRIGGER fail_transcript;");transcripts=new TranscriptStore(db,health);transcripts.Put(doc,"speech",0,10,new("recuperada",[]),()=>true);
        check(transcripts.Contains(doc,"speech",0)&&Count(db,"SELECT count(*) FROM transcript_fts WHERE transcript_fts MATCH 'recuperada'")==1&&health.Snapshot.Components.Single(c=>c.Component==ScoutComponent.PersistenceTranscript).Recovered==1,"reopened transcript writer commits window and searchable evidence together and recovers its health");
        string cacheDb=Path.Combine(root,"derived-cache.sqlite");var media=new MultimodalStore(cacheDb,health);
        // Tiny placeholder payloads exercise the real 65536-row eviction boundary
        // without allocating 64 MiB of synthetic vectors.
        Sql(cacheDb,"WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i<65536) INSERT INTO media_cache SELECT 'old-'||i,'cache',zeroblob(1) FROM n; CREATE TRIGGER fail_eviction BEFORE DELETE ON media_cache BEGIN SELECT RAISE(ABORT,'private eviction failure'); END;");
        Reject<SqliteException>(()=>media.Cache("new-entry","cache",Vector()),check,"failed eviction aborts multimedia cache update");
        check(media.Cached("new-entry","cache") is null&&Count(cacheDb,"SELECT count(*) FROM media_cache")==65536,"cache insertion rolls back with failed eviction instead of leaving a partial cache update");
        Sql(cacheDb,"DROP TRIGGER fail_eviction;");new MultimodalStore(cacheDb,health).Cache("new-entry","cache",Vector());
        check(media.Cached("new-entry","cache")?.Length==256&&Count(cacheDb,"SELECT count(*) FROM media_cache")==65536,"cache retry keeps its existing payload bound and publishes the new entry atomically");
    }
}
