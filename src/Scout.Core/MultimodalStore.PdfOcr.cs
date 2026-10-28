using Microsoft.Data.Sqlite;
namespace Scout.Core;

public sealed record PdfOcrPending(int Page,DateTimeOffset RetryAt,string Reason);
public sealed partial class MultimodalStore
{
    internal static void InitializePdfOcrPending(SqliteConnection db)
    {
        using var c=db.CreateCommand();c.CommandText="""
            CREATE TABLE IF NOT EXISTS pdf_ocr_pending(path TEXT COLLATE NOCASE,page INTEGER,stamp INTEGER,bytes INTEGER,epoch INTEGER,
              profile TEXT,processor TEXT,reason TEXT,retry_ms INTEGER,PRIMARY KEY(path,page));
            """;c.ExecuteNonQuery();
    }
    public PdfOcrPending? PendingPdfOcr(IndexedDocument doc,string profile,string processor)
    {
        using var db=Open();if(!DerivedRevision.Matches(db,doc))return null;using var c=db.CreateCommand();
        c.CommandText="SELECT page,retry_ms,reason FROM pdf_ocr_pending WHERE path=$p AND stamp=$s AND bytes=$b AND epoch=$e AND profile=$f AND processor=$c ORDER BY retry_ms,page LIMIT 1";
        c.Parameters.AddWithValue("$p",doc.Path);c.Parameters.AddWithValue("$s",doc.Stamp);c.Parameters.AddWithValue("$b",doc.Bytes);c.Parameters.AddWithValue("$e",doc.RevisionEpoch);c.Parameters.AddWithValue("$f",profile);c.Parameters.AddWithValue("$c",processor);
        using var r=c.ExecuteReader();return r.Read()?new(r.GetInt32(0),DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(1)),r.GetString(2)):null;
    }
    static void SavePdfOcrPending(SqliteConnection db,SqliteTransaction tx,MediaDocumentState d,int page,string processor,string? reason,DateTimeOffset? retryAt)
    {
        using var c=db.CreateCommand();c.Transaction=tx;c.Parameters.AddWithValue("$p",d.Path);c.Parameters.AddWithValue("$page",page);
        if(reason is null)c.CommandText="DELETE FROM pdf_ocr_pending WHERE path=$p AND page=$page";
        else
        {
            c.CommandText="INSERT OR REPLACE INTO pdf_ocr_pending VALUES($p,$page,$s,$b,$e,$f,$c,$reason,$retry)";
            c.Parameters.AddWithValue("$s",d.Stamp);c.Parameters.AddWithValue("$b",d.Bytes);c.Parameters.AddWithValue("$e",d.RevisionEpoch);c.Parameters.AddWithValue("$f",d.Profile);c.Parameters.AddWithValue("$c",processor);c.Parameters.AddWithValue("$reason",reason.Length>512?reason[..512]:reason);c.Parameters.AddWithValue("$retry",(retryAt??DateTimeOffset.UtcNow.AddMinutes(30)).ToUnixTimeMilliseconds());
        }
        c.ExecuteNonQuery();
    }
}
