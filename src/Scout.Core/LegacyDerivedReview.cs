using Microsoft.Data.Sqlite;
namespace Scout.Core;

/// <summary>Schedules review of old derived coverage, never manufactures a source
/// proof from today's file. Called inside the owning catalog/media quantum.</summary>
public static class LegacyDerivedReview
{
    public static int Review(IndexStore catalog,MultimodalStore sidecar,IndexedDocument doc,string profile,MediaOptions options,Func<bool> current,CancellationToken token=default)
        =>Review(catalog,sidecar,doc,profile,options,current,pdfPages:null,transcriptWindows:null,token);

    // Allows page-level planners to reuse opened store helpers instead of
    // re-running schema and FTS initialization for every file in a 128-doc page.
    internal static int Review(IndexStore catalog,MultimodalStore sidecar,IndexedDocument doc,string profile,MediaOptions options,Func<bool> current,
        PdfPageTextStore? pdfPages,TranscriptStore? transcriptWindows,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        if(!current())
        {
            return 0;
        }
        if(Path.GetExtension(doc.Path).Equals(".pdf",StringComparison.OrdinalIgnoreCase)
            &&options.PdfSelectiveOcrEnabled
            &&(pdfPages is not null||File.Exists(catalog.PdfTextPath)))
        {
            return ReviewPdf(pdfPages??new PdfPageTextStore(catalog.PdfTextPath),sidecar,doc,profile,PdfMediaProcessor.Contract(options),current,token);
        }
        var speech=MediaTimelineProcessor.SpeechContract(options);
        if(speech is not null&&MediaFormats.IsAudioVideo(doc.Path))
        {
            if(transcriptWindows is null)
            {
                string mediaDir=Path.GetDirectoryName(Path.GetFullPath(sidecar.DatabasePath))!;
                string legacySpeech=Path.Combine(mediaDir,ScoutStoragePaths.LegacyTranscriptsFileName);
                string transcripts=ScoutStoragePaths.IsConsolidatedMediaPath(sidecar.DatabasePath)&&!File.Exists(legacySpeech)
                    ? Path.GetFullPath(sidecar.DatabasePath)
                    : legacySpeech;
                if(!File.Exists(transcripts))
                {
                    return 0;
                }
                transcriptWindows=new TranscriptStore(transcripts,catalog.Health);
            }
            if(transcriptWindows.NeedsLegacyReview(doc,speech))
            {
                return sidecar.RequestLegacyAsrReview(doc,profile,MediaTimelineProcessor.Contract(options),current,token)?1:0;
            }
        }
        return 0;
    }
    public static int ReviewPdf(PdfPageTextStore pages,MultimodalStore sidecar,IndexedDocument doc,string profile,string processor,Func<bool> current,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();if(string.IsNullOrEmpty(processor)||!current())return 0;
        int frontier=sidecar.PdfProgress(doc,profile,processor).Completed;if(frontier==0)return 0;
        int after=sidecar.LastPendingOcrPage(doc,profile,processor);
        var pending=pages.LegacyOcrPages(doc,processor,frontier,128,token,after);
        if(pending.Count==0&&after>0)pending=pages.LegacyOcrPages(doc,processor,frontier,128,token);
        return sidecar.RequestLegacyOcrReview(doc,profile,processor,pending,current,token);
    }
}
public sealed partial class PdfPageTextStore
{
    public IReadOnlyList<int> LegacyOcrPages(IndexedDocument doc,string contract,int frontier,int limit=128,CancellationToken token=default,int afterPage=0)
    {
        if(limit is <1 or >128)throw new ArgumentOutOfRangeException(nameof(limit));
        token.ThrowIfCancellationRequested();using var db=Open();if(!DerivedRevision.Matches(db,doc))return [];
        using var c=db.CreateCommand();c.CommandText="""
            SELECT o.page FROM pdf_page_ocr o JOIN pdf_pages p ON p.path=o.path AND p.page=o.page
            JOIN pdf_sources s ON s.path=o.path AND s.stamp=o.stamp AND s.bytes=o.bytes
            WHERE o.path=$p AND o.stamp=$s AND o.bytes=$b AND o.contract=$c AND o.page<=$frontier AND o.page>$after
              AND p.needs_ocr=1 AND (o.coverage IS NULL OR o.coverage NOT IN ('Complete','Empty'))
            ORDER BY o.page LIMIT $limit
            """;
        Bind(c,doc);c.Parameters.AddWithValue("$c",contract);c.Parameters.AddWithValue("$frontier",frontier);c.Parameters.AddWithValue("$limit",limit);c.Parameters.AddWithValue("$after",afterPage);
        using var cancel=token.Register(c.Cancel);using var rows=c.ExecuteReader();var result=new List<int>();while(rows.Read()){token.ThrowIfCancellationRequested();result.Add(rows.GetInt32(0));}return result;
    }
}
public sealed partial class MultimodalStore
{
    public string DatabasePath=>new SqliteConnectionStringBuilder(connection).DataSource;
    internal int LastPendingOcrPage(IndexedDocument doc,string profile,string processor)
    {
        using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT coalesce(max(page),0) FROM pdf_ocr_pending WHERE path=$p AND stamp=$s AND bytes=$b AND epoch=$e AND profile=$f AND processor=$c";
        c.Parameters.AddWithValue("$p",doc.Path);c.Parameters.AddWithValue("$s",doc.Stamp);c.Parameters.AddWithValue("$b",doc.Bytes);c.Parameters.AddWithValue("$e",doc.RevisionEpoch);c.Parameters.AddWithValue("$f",profile);c.Parameters.AddWithValue("$c",processor);return Convert.ToInt32(c.ExecuteScalar());
    }
    public int RequestLegacyOcrReview(IndexedDocument doc,string profile,string processor,IReadOnlyList<int> pages,Func<bool> current,CancellationToken token=default)
    {
        if(pages.Count>128||pages.Any(p=>p<1))throw new ArgumentOutOfRangeException(nameof(pages));
        token.ThrowIfCancellationRequested();if(pages.Count==0||!current())return 0;
        using var db=Open();using var tx=db.BeginTransaction();if(!DerivedRevision.Matches(db,doc,tx))return 0;
        using var c=db.CreateCommand();c.Transaction=tx;c.CommandText="SELECT p.completed FROM pdf_progress p JOIN media_documents d ON d.path=p.path AND d.stamp=p.stamp AND d.bytes=p.bytes AND d.profile=p.profile WHERE p.path=$p AND p.stamp=$s AND p.bytes=$b AND p.profile=$f AND p.processor=$c";
        c.Parameters.AddWithValue("$p",doc.Path);c.Parameters.AddWithValue("$s",doc.Stamp);c.Parameters.AddWithValue("$b",doc.Bytes);c.Parameters.AddWithValue("$f",profile);c.Parameters.AddWithValue("$c",processor);
        if(c.ExecuteScalar() is not long frontier)return 0;
        c.CommandText="INSERT INTO pdf_ocr_pending VALUES($p,$page,$s,$b,$e,$f,$c,'legacy-ocr-coverage-unverified',0) ON CONFLICT(path,page) DO UPDATE SET stamp=excluded.stamp,bytes=excluded.bytes,epoch=excluded.epoch,profile=excluded.profile,processor=excluded.processor,reason=excluded.reason,retry_ms=0 WHERE pdf_ocr_pending.stamp!=excluded.stamp OR pdf_ocr_pending.bytes!=excluded.bytes OR pdf_ocr_pending.epoch!=excluded.epoch OR pdf_ocr_pending.profile!=excluded.profile OR pdf_ocr_pending.processor!=excluded.processor";c.Parameters.AddWithValue("$e",doc.RevisionEpoch);c.Parameters.Add("$page",SqliteType.Integer);int added=0;
        foreach(int page in pages.Distinct()){token.ThrowIfCancellationRequested();if(page>frontier)continue;c.Parameters["$page"].Value=page;added+=c.ExecuteNonQuery();}
        token.ThrowIfCancellationRequested();if(!current())return 0;tx.Commit();return added;
    }
    public bool RequestLegacyAsrReview(IndexedDocument doc,string profile,string processor,Func<bool> current,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();if(!current())return false;using var db=Open();using var tx=db.BeginTransaction();if(!DerivedRevision.Matches(db,doc,tx))return false;
        using var c=db.CreateCommand();c.Transaction=tx;c.CommandText="UPDATE media_timeline SET completed=0,legacy_asr_review=1 WHERE path=$p AND stamp=$s AND bytes=$b AND profile=$f AND processor=$c AND legacy_asr_review=0 AND completed>0";
        c.Parameters.AddWithValue("$p",doc.Path);c.Parameters.AddWithValue("$s",doc.Stamp);c.Parameters.AddWithValue("$b",doc.Bytes);c.Parameters.AddWithValue("$f",profile);c.Parameters.AddWithValue("$c",processor);bool changed=c.ExecuteNonQuery()>0;
        token.ThrowIfCancellationRequested();if(!current())return false;tx.Commit();return changed;
    }
}
