using Microsoft.Data.Sqlite;
using Scout.Core;
using System.Reflection;
using System.Runtime.ExceptionServices;

// These calls isolate the SQL boundary after a synthetic verified-content gate.
// Public production entrypoints still require native identity + full source proof.
static class MoveChecks
{
    static T Invoke<T>(Type type,string method,params object[] args)
    {
        try{return (T)type.GetMethod(method,BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,args)!;}
        catch(TargetInvocationException e)when(e.InnerException is not null){ExceptionDispatchInfo.Capture(e.InnerException).Throw();throw;}
    }
    static SqliteConnection Open(string path){var db=new SqliteConnection("Data Source="+path);db.Open();return db;}
    static void Seed(string path,IndexedDocument doc)
    {
        using var db=Open(path);using var c=db.CreateCommand();c.CommandText="INSERT OR REPLACE INTO derived_source_proof(path,stamp,bytes,hash,epoch) VALUES($p,$s,$b,$h,$e)";
        c.Parameters.AddWithValue("$p",doc.Path);c.Parameters.AddWithValue("$s",doc.Stamp);c.Parameters.AddWithValue("$b",doc.Bytes);c.Parameters.AddWithValue("$h",new string('A',64));c.Parameters.AddWithValue("$e",doc.RevisionEpoch);c.ExecuteNonQuery();
    }
    static long Count(string path,string sql){using var db=Open(path);using var c=db.CreateCommand();c.CommandText=sql;return Convert.ToInt64(c.ExecuteScalar());}
    static float[] Vector(){var v=new float[256];v[0]=1;return v;}
    static MediaDocumentState State(IndexedDocument d,string coverage="complete")=>new(d.Path,d.Title,d.Root,d.Stamp,d.Bytes,"media",coverage,"fixture",d.RevisionEpoch);
    static bool Move(string path,IndexedDocument old,IndexedDocument doc,Func<bool>? current=null,bool resetSpeech=false)
    {
        using var db=Open(path);
        return Invoke<bool>(typeof(DerivedMediaRelocation),"MoveVerified",db,"media_documents",new[]{"media_units","pdf_progress","media_timeline","derived_source_proof","derived_revision"},old.Path,doc,current??(()=>true),CancellationToken.None,resetSpeech);
    }
    static bool TranscriptMove(string path,IndexedDocument old,IndexedDocument doc,Func<bool>? current=null)
    {using var db=Open(path);return Invoke<bool>(typeof(TranscriptStore),"RelocateVerified",db,old.Path,doc,current??(()=>true),CancellationToken.None);}
    public static void Run(string folder,Action<bool,string> check)
    {
        string pdf=Path.Combine(folder,"rename-pdf.sqlite");var sidecar=new MultimodalStore(pdf);
        var old=new IndexedDocument(Path.Combine(folder,"old.pdf"),"Old title",folder,123,100,RevisionEpoch:3);
        var renamed=old with{Path=Path.Combine(folder,"new.pdf"),Title="New title",RevisionEpoch=4};
        Seed(pdf,old);var proof=sidecar.PrepareSourceProof(old,default);
        for(int page=1;page<=2;page++)sidecar.PublishPdfPage(State(old,page==2?"complete":"partial"),page,2,
            [new("visual-"+page,"pdf_visual",page,null,null,Vector()),new("old-text-"+page,"pdf_text",page,null,null,Vector()),new("old-ocr-"+page,"pdf_ocr",page,null,null,Vector())],()=>true,"processor",proof);
        sidecar.Cache("old-text-1","media",Vector());
        check(Move(pdf,old,renamed),"verified PDF rename commits metadata and selective invalidation");
        check(!sidecar.IsCurrent(renamed,"media","processor")&&sidecar.PdfProgress(renamed,"media","processor")==new PdfTextProgress(0,2),"changed title reopens semantic pages instead of accepting old-title vectors");
        check(sidecar.State().Units==2&&Count(pdf,"SELECT count(*) FROM media_units WHERE json_extract(payload,'$.Channel') IN ('pdf_text','pdf_ocr')")==0,"rename removes native-text and OCR vector links while retaining both visual pages");
        check(sidecar.CachedPublished("visual-2","media",renamed) is not null&&sidecar.Cached("old-text-1","media") is not null,"published visual reuse survives global cache eviction and old exact input cache remains reusable");
        for(int page=1;page<=2;page++)sidecar.PublishPdfPage(State(renamed,page==2?"complete":"partial"),page,2,
            [new("visual-"+page,"pdf_visual",page,null,null,Vector()),new("new-text-"+page,"pdf_text",page,null,null,Vector())],()=>true,"processor");
        check(sidecar.IsCurrent(renamed,"media","processor")&&sidecar.State().Units==4,"renamed PDF returns current only after new-title pages publish without duplicate visuals");
        check(!Move(pdf,old,renamed)&&sidecar.PdfProgress(renamed,"media","processor").Completed==2,"move replay cannot reset already rebuilt pages");
        var moved=renamed with{Path=Path.Combine(folder,"elsewhere.pdf"),RevisionEpoch=5};
        check(Move(pdf,renamed,moved)&&sidecar.IsCurrent(moved,"media","processor")&&sidecar.State().Units==4,"directory move with identical title preserves all published PDF vectors and coverage");
        var again=moved with{Path=Path.Combine(folder,"again.pdf"),Title="Another title",RevisionEpoch=6};int calls=0;
        check(!Move(pdf,moved,again,()=>++calls==1)&&sidecar.IsCurrent(moved,"media","processor")&&sidecar.State().Units==4,"revision loss rolls back title invalidation and locator movement together");

        string pendingDatabase=Path.Combine(folder,"pending-move.sqlite");var pendingStore=new MultimodalStore(pendingDatabase);Seed(pendingDatabase,old);
        pendingStore.PublishPdfPage(State(old),1,1,[new("visual","pdf_visual",1,null,null,Vector())],()=>true,"processor",pendingStore.PrepareSourceProof(old,default),ocrPending:"Partial");
        check(Move(pendingDatabase,old,renamed)&&pendingStore.PendingPdfOcr(renamed,"media","processor")?.Page==1,"verified move carries OCR retry into the destination epoch with the visual page");
        check(pendingStore.PendingPdfOcr(old,"media","processor") is null&&!pendingStore.IsCurrent(renamed,"media","processor"),"relocated OCR retry cannot leave an obsolete-path receipt or falsely complete the destination");
        string transcripts=Path.Combine(folder,"transcript-move.sqlite");var speech=new TranscriptStore(transcripts);
        var audio=old with{Path=Path.Combine(folder,"old.wav")};var newAudio=audio with{Path=Path.Combine(folder,"new.wav"),Title="Moved audio",RevisionEpoch=4};
        Seed(transcripts,audio);
        // Obtain the public immutable proof through a persisted synthetic proof.
        string proofDb=Path.Combine(folder,"speech-proof.sqlite");var proofStore=new MultimodalStore(proofDb);Seed(proofDb,audio);var audioProof=proofStore.PrepareSourceProof(audio,default);
        var text=new MediaText("hola mundo",[new("audio_asr",0,10,StartSeconds:12,EndSeconds:14)]);
        calls=0;bool rejected=false;
        using(var db=Open(transcripts)){using var c=db.CreateCommand();c.CommandText="DELETE FROM derived_source_proof";c.ExecuteNonQuery();}
        try{speech.Put(audio,"speech-es",12,14,text,()=>++calls==1,audioProof);}catch(SemanticSourceChangedException){rejected=true;}
        check(rejected&&!speech.Contains(audio,"speech-es",12)&&Count(transcripts,"SELECT count(*) FROM derived_source_proof")==0,"transcript row FTS and proof roll back on source loss");
        rejected=false;try{speech.Put(audio with{RevisionEpoch=9},"speech-es",12,14,text,()=>true,audioProof);}catch(InvalidOperationException){rejected=true;}
        check(rejected&&Count(transcripts,"SELECT count(*) FROM transcript_window")==0,"ASR source proof cannot cross a replacement epoch");
        speech.Put(audio with{RevisionEpoch=2},"stale",0,1,text,()=>true);
        speech.Put(audio,"speech-es",12,14,text,()=>true,audioProof);speech.Put(audio,"speech-en",12,14,text,()=>true,audioProof);
        check(TranscriptMove(transcripts,audio,newAudio),"verified transcript relocation commits independently of the multimedia sidecar");
        check(speech.Contains(newAudio,"speech-es",12)&&speech.Contains(newAudio,"speech-en",12)&&!speech.Contains(newAudio,"stale",0),"ASR relocation preserves profiles and time windows without adopting historical revisions");
        var hits=speech.Search("hola",path=>path==newAudio.Path?newAudio:null,default);
        check(hits.Count==1&&hits[0].Title==newAudio.Title&&hits[0].Media?.StartSeconds==12,"relocated FTS returns the new path/title with unchanged temporal evidence");
        check(!TranscriptMove(transcripts,audio,newAudio)&&Count(transcripts,"SELECT count(*) FROM transcript_window")==3,"transcript relocation replay does not duplicate evidence or move stale history");
        var legacyAudio=audio with{Path=Path.Combine(folder,"legacy-audio.wav")};var movedLegacy=legacyAudio with{Path=Path.Combine(folder,"moved-legacy.wav")};
        Seed(proofDb,legacyAudio);var legacyProof=proofStore.PrepareSourceProof(legacyAudio,default);speech.Put(legacyAudio,"speech-legacy",0,1,text,()=>true,legacyProof);
        using(var db=Open(transcripts)){using var c=db.CreateCommand();c.CommandText="UPDATE transcript_window SET validated_origin=0 WHERE profile='speech-legacy'";c.ExecuteNonQuery();}
        check(!TranscriptMove(transcripts,legacyAudio,movedLegacy),"a full-source proof cannot retroactively authorize relocation of an unknown-origin legacy transcript");
        speech.Put(legacyAudio,"speech-verified",1,2,text,()=>true,legacyProof);
        check(!TranscriptMove(transcripts,legacyAudio,movedLegacy)&&speech.Contains(legacyAudio,"speech-verified",1),"mixed legacy and verified transcripts cannot be partially moved and falsely report complete ASR reuse");

        var third=newAudio with{Path=Path.Combine(folder,"third.wav"),RevisionEpoch=5};calls=0;
        check(!TranscriptMove(transcripts,newAudio,third,()=>++calls==1)&&speech.Contains(newAudio,"speech-es",12)&&!speech.Contains(third,"speech-es",12),"source loss rolls back transcript signatures paths and proof together");
        speech.Put(third,"unrelated",0,1,text,()=>true);
        check(!TranscriptMove(transcripts,newAudio,third)&&speech.Contains(newAudio,"speech-es",12),"existing destination transcript prevents destructive merging");
        string legacy=Path.Combine(folder,"legacy-speech.sqlite");var unproven=new TranscriptStore(legacy);unproven.Put(audio,"speech-es",12,14,text,()=>true);
        check(!TranscriptMove(legacy,audio,newAudio),"legacy transcript without publication proof cannot be silently certified for reuse");

        foreach(bool asr in new[]{false,true})
        {
            string media=Path.Combine(folder,"timeline-move-"+asr+".sqlite");var timeline=new MultimodalStore(media);Seed(media,audio);var bound=timeline.PrepareSourceProof(audio,default);
            string processor="timeline|"+(asr?"whisper-window-v1|fixture":"asr-off");
            timeline.PublishTimeline(State(audio),0,30,30,[new("sound","audio_native",null,0,30,Vector())],()=>true,processor,bound);
            check(Move(media,audio,newAudio,resetSpeech:true),"verified timeline move publishes with ASR="+asr);
            check(timeline.IsCurrent(newAudio,"media",timelineProcessor:processor)==!asr,"unverified ASR rewinds coverage while ASR-off media stays current");
            if(asr)
            {
                check(timeline.CachedPublished("sound","media",newAudio) is not null,"ASR rewind retains raw published vectors for inference reuse");
                timeline.PublishTimeline(State(newAudio),0,30,30,[new("sound","audio_native",null,0,30,Vector())],()=>true,processor);
                check(timeline.State().Units==1&&timeline.IsCurrent(newAudio,"media",timelineProcessor:processor),"re-examined ASR interval replaces links instead of duplicating timestamps");
            }
        }
    }
}
