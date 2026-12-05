using Microsoft.Data.Sqlite;
using System.Text.Json;
namespace Scout.Core;

public sealed record PdfPageOcr(string Text,IReadOnlyList<MediaEvidence> Evidence,string Contract)
{
    public ExtractionCoverage? Coverage {get;init;}
    public string? Reason {get;init;}
}
public sealed partial class PdfPageTextStore
{
    static void InitializeOcr(SqliteConnection db)
    {
        using var c=db.CreateCommand();c.CommandText="PRAGMA table_info(pdf_pages)";bool column=false;
        using(var r=c.ExecuteReader())while(r.Read())column|=r.GetString(1)=="needs_ocr";
        if(!column){c.CommandText="ALTER TABLE pdf_pages ADD COLUMN needs_ocr INTEGER NOT NULL DEFAULT 1";c.ExecuteNonQuery();}
        c.CommandText="""
        CREATE TABLE IF NOT EXISTS pdf_page_ocr(id INTEGER PRIMARY KEY,path TEXT COLLATE NOCASE,page INTEGER,stamp INTEGER,bytes INTEGER,contract TEXT,text TEXT,evidence TEXT,UNIQUE(path,page));
        CREATE VIRTUAL TABLE IF NOT EXISTS pdf_ocr_fts USING fts5(text,content='pdf_page_ocr',content_rowid='id',tokenize='unicode61 remove_diacritics 2');
        CREATE TRIGGER IF NOT EXISTS pdf_ocr_ai AFTER INSERT ON pdf_page_ocr BEGIN INSERT INTO pdf_ocr_fts(rowid,text) VALUES(new.id,new.text); END;
        CREATE TRIGGER IF NOT EXISTS pdf_ocr_ad AFTER DELETE ON pdf_page_ocr BEGIN INSERT INTO pdf_ocr_fts(pdf_ocr_fts,rowid,text) VALUES('delete',old.id,old.text); END;
        CREATE TRIGGER IF NOT EXISTS pdf_ocr_au AFTER UPDATE OF text ON pdf_page_ocr BEGIN INSERT INTO pdf_ocr_fts(pdf_ocr_fts,rowid,text) VALUES('delete',old.id,old.text);INSERT INTO pdf_ocr_fts(rowid,text) VALUES(new.id,new.text); END;
        """;c.ExecuteNonQuery();
        c.CommandText="PRAGMA table_info(pdf_page_ocr)";var columns=new HashSet<string>();using(var r=c.ExecuteReader())while(r.Read())columns.Add(r.GetString(1));
        if(!columns.Contains("coverage")){c.CommandText="ALTER TABLE pdf_page_ocr ADD COLUMN coverage TEXT";c.ExecuteNonQuery();}
        if(!columns.Contains("reason")){c.CommandText="ALTER TABLE pdf_page_ocr ADD COLUMN reason TEXT";c.ExecuteNonQuery();}
        c.CommandText="CREATE TABLE IF NOT EXISTS pdf_legacy_ocr_archive(path TEXT,page INTEGER,stamp INTEGER,bytes INTEGER,contract TEXT,text TEXT,evidence TEXT,epoch INTEGER,coverage TEXT,reason TEXT,PRIMARY KEY(path,page,stamp,bytes,contract,epoch)); CREATE INDEX IF NOT EXISTS pdf_ocr_review ON pdf_page_ocr(path,contract,page) WHERE coverage IS NULL OR coverage NOT IN ('Complete','Empty')";c.ExecuteNonQuery();
    }
    public PdfPageOcr? ReadOcr(IndexedDocument doc,int page,string contract)
    {
        using var db=Open();if(!HasTables(db,"pdf_page_ocr","derived_revision")||!DerivedRevision.Matches(db,doc))return null;using var c=db.CreateCommand();c.CommandText="SELECT text,evidence,coverage,reason FROM pdf_page_ocr WHERE path=$p AND page=$page AND stamp=$s AND bytes=$b AND contract=$c";
        Bind(c,doc);c.Parameters.AddWithValue("$page",page);c.Parameters.AddWithValue("$c",contract);using var r=c.ExecuteReader();
        if(!r.Read())return null;
        return new(r.GetString(0),JsonSerializer.Deserialize<MediaEvidence[]>(r.GetString(1))??[],contract)
        {Coverage=!r.IsDBNull(2)&&Enum.TryParse<ExtractionCoverage>(r.GetString(2),out var coverage)?coverage:null,Reason=r.IsDBNull(3)?null:r.GetString(3)};
    }
    public void SaveOcr(IndexedDocument doc,int page,PdfPageOcr ocr,Func<bool> current)
    {
        bool Region(MediaRegion? r)=>r is not null&&double.IsFinite(r.X)&&double.IsFinite(r.Y)&&double.IsFinite(r.Width)&&double.IsFinite(r.Height)&&r.X>=0&&r.Y>=0&&r.Width>=0&&r.Height>=0&&r.BitmapWidth>0&&r.BitmapHeight>0&&r.X+r.Width<=r.BitmapWidth+1&&r.Y+r.Height<=r.BitmapHeight+1;
        if(page<1||ocr.Text.Length>ContentReader.MaxTextChars||ocr.Evidence.Any(e=>e.Page!=page||!Region(e.Region)||e.StartUtf16<0||e.LengthUtf16<0||e.StartUtf16>ocr.Text.Length-e.LengthUtf16))throw new InvalidDataException("Evidencia OCR inválida.");
        if(!current())throw new IOException("PDF cambiado antes de guardar OCR.");using var db=Open();using var tx=db.BeginTransaction();if(!DerivedRevision.Matches(db,doc,tx))throw new IOException("Revisión PDF reemplazada antes del OCR.");using var c=db.CreateCommand();c.Transaction=tx;
        c.CommandText="INSERT OR IGNORE INTO pdf_legacy_ocr_archive SELECT path,page,stamp,bytes,contract,text,evidence,$epoch,coverage,reason FROM pdf_page_ocr WHERE path=$p AND page=$page AND coverage IS NULL";
        c.Parameters.AddWithValue("$p",doc.Path);c.Parameters.AddWithValue("$page",page);c.Parameters.AddWithValue("$epoch",doc.RevisionEpoch);c.ExecuteNonQuery();c.Parameters.Clear();
        c.CommandText="INSERT INTO pdf_page_ocr(path,page,stamp,bytes,contract,text,evidence,coverage,reason) VALUES($p,$page,$s,$b,$c,$text,$e,$coverage,$reason) ON CONFLICT(path,page) DO UPDATE SET stamp=excluded.stamp,bytes=excluded.bytes,contract=excluded.contract,text=excluded.text,evidence=excluded.evidence,coverage=excluded.coverage,reason=excluded.reason";
        Bind(c,doc);c.Parameters.AddWithValue("$page",page);c.Parameters.AddWithValue("$c",ocr.Contract);c.Parameters.AddWithValue("$text",ocr.Text);c.Parameters.AddWithValue("$e",JsonSerializer.Serialize(ocr.Evidence));c.Parameters.AddWithValue("$coverage",(object?)ocr.Coverage?.ToString()??DBNull.Value);c.Parameters.AddWithValue("$reason",(object?)(ocr.Reason is {Length:>512} reason?reason[..512]:ocr.Reason)??DBNull.Value);c.ExecuteNonQuery();if(!current())throw new IOException("PDF cambiado al confirmar OCR.");tx.Commit();
    }
    /// <summary>Streams OCR candidates in BM25 rank order and materializes snippets
    /// and region evidence only for the admitted &lt;= limit winners.</summary>
    internal void SearchOcr(
        SqliteConnection db,
        string query,
        string fts,
        string? root,
        Func<IndexedDocument, bool> current,
        HashSet<string> seen,
        HashSet<string> rejected,
        List<Hit> hits,
        int limit,
        CancellationToken token)
    {
        int budget = limit - hits.Count;
        if (budget <= 0 || !HasTables(db, "pdf_ocr_fts", "pdf_page_ocr", "pdf_sources", "derived_revision"))
        {
            return;
        }

        using var c = db.CreateCommand();
        c.CommandText = """
            SELECT o.id, s.path, s.title, s.root, s.stamp, s.bytes, o.page, coalesce(d.epoch, 0)
            FROM pdf_ocr_fts
            JOIN pdf_page_ocr o ON o.id = pdf_ocr_fts.rowid
            JOIN pdf_sources s ON s.path = o.path AND s.stamp = o.stamp AND s.bytes = o.bytes
            LEFT JOIN derived_revision d ON d.path = s.path
            WHERE pdf_ocr_fts MATCH $q AND ($r IS NULL OR s.root = $r)
            ORDER BY bm25(pdf_ocr_fts)
            """;
        c.Parameters.AddWithValue("$q", fts);
        c.Parameters.AddWithValue("$r", (object?)root ?? DBNull.Value);

        var selected = new List<(long RowId, string Title, string Path, string Root, int Page)>();
        using (var cancel = token.Register(c.Cancel))
        using (var r = c.ExecuteReader())
        {
            while (selected.Count < budget && r.Read())
            {
                token.ThrowIfCancellationRequested();
                string path = r.GetString(1);
                if (seen.Contains(path) || rejected.Contains(path))
                {
                    continue;
                }

                var d = new IndexedDocument(
                    path,
                    r.GetString(2),
                    r.GetString(3),
                    r.GetInt64(4),
                    r.GetInt64(5),
                    RevisionEpoch: r.GetInt32(7));
                if (!current(d))
                {
                    rejected.Add(path);
                    continue;
                }

                seen.Add(path);
                selected.Add((r.GetInt64(0), d.Title, path, d.Root, r.GetInt32(6)));
            }
        }

        if (selected.Count == 0)
        {
            return;
        }

        var terms = Ranking.Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        using var detail = db.CreateCommand();
        detail.CommandText = """
            SELECT snippet(pdf_ocr_fts, 0, '[', ']', ' … ', 40), o.evidence, o.text
            FROM pdf_ocr_fts
            JOIN pdf_page_ocr o ON o.id = pdf_ocr_fts.rowid
            WHERE pdf_ocr_fts.rowid = $id AND pdf_ocr_fts MATCH $q
            """;
        detail.Parameters.Add("$id", SqliteType.Integer);
        detail.Parameters.AddWithValue("$q", fts);
        using var cancelDetail = token.Register(detail.Cancel);

        foreach (var row in selected)
        {
            token.ThrowIfCancellationRequested();
            detail.Parameters["$id"].Value = row.RowId;
            using var dr = detail.ExecuteReader();
            if (!dr.Read())
            {
                continue;
            }

            var evidence = JsonSerializer.Deserialize<MediaEvidence[]>(dr.GetString(1)) ?? [];
            string body = dr.GetString(2);
            MediaEvidence? exact = null;
            foreach (var item in evidence)
            {
                if (item.LengthUtf16 <= 0 || item.StartUtf16 < 0 || item.StartUtf16 > body.Length - item.LengthUtf16)
                {
                    continue;
                }

                string normalized = Ranking.Normalize(body.Substring(item.StartUtf16, item.LengthUtf16));
                bool matches = false;
                for (int i = 0; i < terms.Length; i++)
                {
                    if (normalized.StartsWith(terms[i], StringComparison.Ordinal))
                    {
                        matches = true;
                        break;
                    }
                }
                if (matches)
                {
                    exact = item;
                    break;
                }
            }

            hits.Add(new(row.Title, row.Path, Path.GetFileName(row.Root), dr.GetString(0), HitKinds.File)
            {
                Media = exact ?? new("pdf_ocr", 0, 0, row.Page)
            });
        }
    }
}
