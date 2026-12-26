using Microsoft.Data.Sqlite;
using System.Text.Json;
namespace Scout.Core;

public sealed record PdfTextPage(int Page,string Text,bool NeedsOcr=false);
public sealed record PdfTextBatch(int TotalPages,IReadOnlyList<PdfTextPage> Pages);
public sealed record PdfTextProgress(int Completed,int Total);

// Page bodies are independent rows: neither a document-sized string nor a full
// FTS rewrite is required to continue after the former document character limit.
public sealed partial class PdfPageTextStore
{
    readonly string connection;
    public PdfPageTextStore(string path, bool readOnly = false)
    {
        if (!readOnly)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        }

        // Read-only mode skips directory creation, WAL PRAGMA, and schema DDL/table_info,
        // while Pooling=false ensures read handles close immediately so callers can
        // switch journal modes or delete temp files without SQLITE_BUSY on Windows.
        connection = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false,
            DefaultTimeout = 10,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate
        }.ToString();
        if (readOnly)
        {
            return;
        }

        using var db = Open();
        DerivedRetention.EnableIncrementalAutoVacuumOnFreshDatabase(db);
        using var c = db.CreateCommand();
        c.CommandText = "PRAGMA journal_mode;";
        if (!string.Equals(c.ExecuteScalar() as string, "wal", StringComparison.OrdinalIgnoreCase))
        {
            c.CommandText = "PRAGMA journal_mode=WAL;";
            c.ExecuteNonQuery();
        }
        c.CommandText = """
        CREATE TABLE IF NOT EXISTS pdf_sources(path TEXT COLLATE NOCASE PRIMARY KEY,title TEXT,root TEXT,stamp INTEGER,bytes INTEGER,total INTEGER,completed INTEGER,error TEXT,retry_ms INTEGER DEFAULT 0);
        CREATE TABLE IF NOT EXISTS pdf_text_continuation(id INTEGER PRIMARY KEY CHECK(id=1),path TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS pdf_pages(id INTEGER PRIMARY KEY,path TEXT COLLATE NOCASE,page INTEGER,body TEXT,UNIQUE(path,page));
        CREATE VIRTUAL TABLE IF NOT EXISTS pdf_fts USING fts5(body,content='pdf_pages',content_rowid='id',tokenize='unicode61 remove_diacritics 2');
        CREATE TRIGGER IF NOT EXISTS pdf_pages_ai AFTER INSERT ON pdf_pages BEGIN INSERT INTO pdf_fts(rowid,body) VALUES(new.id,new.body); END;
        CREATE TRIGGER IF NOT EXISTS pdf_pages_ad AFTER DELETE ON pdf_pages BEGIN INSERT INTO pdf_fts(pdf_fts,rowid,body) VALUES('delete',old.id,old.body); END;
        CREATE TRIGGER IF NOT EXISTS pdf_pages_au AFTER UPDATE OF body ON pdf_pages BEGIN INSERT INTO pdf_fts(pdf_fts,rowid,body) VALUES('delete',old.id,old.body); INSERT INTO pdf_fts(rowid,body) VALUES(new.id,new.body); END;
        """;
        c.ExecuteNonQuery();
        InitializeOcr(db);
        DerivedSourceProof.Initialize(db);
    }
    SqliteConnection Open(){var db=new SqliteConnection(connection);db.Open();SqlitePlannerStatistics.RefreshDue(db);return db;}
    public PdfTextProgress Progress(IndexedDocument doc)
    {
        using var db=Open();if(!DerivedRevision.Matches(db,doc))return new(0,0);using var c=db.CreateCommand();c.CommandText="SELECT completed,total FROM pdf_sources WHERE path=$p AND stamp=$s AND bytes=$b";
        Bind(c,doc);using var r=c.ExecuteReader();return r.Read()?new(r.GetInt32(0),r.GetInt32(1)):new(0,0);
    }
    static void Bind(SqliteCommand c,IndexedDocument d){c.Parameters.AddWithValue("$p",d.Path);c.Parameters.AddWithValue("$s",d.Stamp);c.Parameters.AddWithValue("$b",d.Bytes);}
    public IndexedDocument? Next(IReadOnlyList<IndexedDocument> documents,bool preferUnseen=true)
    {
        using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT s.path,s.stamp,s.bytes,total,completed,retry_ms,coalesce(d.epoch,0) FROM pdf_sources s LEFT JOIN derived_revision d ON d.path=s.path WHERE s.path IN (SELECT value FROM json_each($paths))";c.Parameters.AddWithValue("$paths",JsonSerializer.Serialize(documents.Select(d=>d.Path)));
        var states=new Dictionary<string,(long Stamp,long Bytes,int Total,int Done,long Retry,long Epoch)>(StringComparer.OrdinalIgnoreCase);
        using(var r=c.ExecuteReader())while(r.Read())states[r.GetString(0)]=(r.GetInt64(1),r.GetInt64(2),r.GetInt32(3),r.GetInt32(4),r.GetInt64(5),r.GetInt64(6));
        // New documents get a first batch before continuing an already sampled one.
        var eligible=documents.Where(d=>d.Bytes>0&&d.Bytes<=2L*1024*1024*1024).Where(d=>!states.TryGetValue(d.Path,out var s)||s.Stamp!=d.Stamp||s.Bytes!=d.Bytes||s.Epoch!=d.RevisionEpoch||((s.Total==0||s.Done<s.Total)&&s.Retry<=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))
          ;
        return preferUnseen?eligible.OrderBy(d=>states.TryGetValue(d.Path,out var s)&&s.Stamp==d.Stamp&&s.Bytes==d.Bytes&&s.Epoch==d.RevisionEpoch?s.Done:0).FirstOrDefault():eligible.FirstOrDefault();
    }
    /// <summary>Call outside job/checkpoint locks; a full read is cancellable.
    /// The returned proof is persisted atomically with a successful publication.</summary>
    public PreparedSourceProof? PrepareSourceProof(IndexedDocument document,CancellationToken token)
    {using var db=Open();return DerivedSourceProof.Prepare(db,document,token);}
    public void Commit(IndexedDocument doc,int expected,PdfTextBatch batch,Func<bool> current,PreparedSourceProof? proof=null)
    {
        if(batch.TotalPages<1||batch.Pages.Count==0||batch.Pages.Any((p)=>p.Page<1||p.Page>batch.TotalPages)||!batch.Pages.Select(p=>p.Page).SequenceEqual(Enumerable.Range(expected+1,batch.Pages.Count)))throw new InvalidDataException("Lote de páginas PDF incompleto o fuera de orden.");
        if(!current())throw new IOException("El PDF cambió antes de guardar texto.");
        using var db=Open();using var tx=db.BeginTransaction();DerivedSourceProof.Persist(db,tx,doc,proof);using var c=db.CreateCommand();c.Transaction=tx;
        c.CommandText="SELECT stamp,bytes,completed,total FROM pdf_sources WHERE path=$p";c.Parameters.AddWithValue("$p",doc.Path);
        bool same=false;int old=0,oldTotal=0;using(var r=c.ExecuteReader())if(r.Read()){same=r.GetInt64(0)==doc.Stamp&&r.GetInt64(1)==doc.Bytes;old=r.GetInt32(2);oldTotal=r.GetInt32(3);}
        same&=DerivedRevision.Matches(db,doc,tx);
        if((same?old:0)!=expected)throw new InvalidOperationException("Checkpoint de texto PDF reemplazado.");
        if(same&&oldTotal>0&&oldTotal!=batch.TotalPages)throw new InvalidDataException("El total de páginas PDF cambió sin cambiar su revisión.");
        if(!same){c.CommandText="DELETE FROM pdf_pages WHERE path=$p; DELETE FROM pdf_page_ocr WHERE path=$p";c.ExecuteNonQuery();}
        c.CommandText="INSERT INTO pdf_sources VALUES($p,$t,$r,$s,$b,$total,$done,NULL,0) ON CONFLICT(path) DO UPDATE SET title=excluded.title,root=excluded.root,stamp=excluded.stamp,bytes=excluded.bytes,total=excluded.total,completed=excluded.completed,error=NULL,retry_ms=0";
        c.Parameters.Clear();Bind(c,doc);c.Parameters.AddWithValue("$t",doc.Title);c.Parameters.AddWithValue("$r",doc.Root);c.Parameters.AddWithValue("$total",batch.TotalPages);c.Parameters.AddWithValue("$done",expected+batch.Pages.Count);c.ExecuteNonQuery();
        foreach(var page in batch.Pages){c.CommandText="INSERT INTO pdf_pages(path,page,body,needs_ocr) VALUES($p,$page,$body,$ocr)";c.Parameters.Clear();c.Parameters.AddWithValue("$p",doc.Path);c.Parameters.AddWithValue("$page",page.Page);c.Parameters.AddWithValue("$body",page.Text);c.Parameters.AddWithValue("$ocr",page.NeedsOcr?1:0);c.ExecuteNonQuery();}
        if(!current())throw new IOException("El PDF cambió al confirmar páginas.");DerivedRevision.Mark(db,tx,doc.Path,doc.RevisionEpoch);tx.Commit();
    }
    public void Fail(IndexedDocument doc,string reason)
    {
        using var db=Open();using var tx=db.BeginTransaction();using var c=db.CreateCommand();c.Transaction=tx;
        if(!DerivedRevision.Matches(db,doc,tx)){c.CommandText="DELETE FROM pdf_pages WHERE path=$p;DELETE FROM pdf_page_ocr WHERE path=$p;DELETE FROM pdf_sources WHERE path=$p";c.Parameters.AddWithValue("$p",doc.Path);c.ExecuteNonQuery();c.Parameters.Clear();}
        c.CommandText="DELETE FROM pdf_pages WHERE path=$p AND EXISTS(SELECT 1 FROM pdf_sources WHERE path=$p AND (stamp!=$s OR bytes!=$b))";Bind(c,doc);c.ExecuteNonQuery();c.Parameters.Clear();
        c.CommandText="INSERT INTO pdf_sources VALUES($p,$t,$r,$s,$b,0,0,$e,$retry) ON CONFLICT(path) DO UPDATE SET total=CASE WHEN stamp=$s AND bytes=$b THEN total ELSE 0 END,completed=CASE WHEN stamp=$s AND bytes=$b THEN completed ELSE 0 END,stamp=$s,bytes=$b,error=$e,retry_ms=$retry";
        Bind(c,doc);c.Parameters.AddWithValue("$t",doc.Title);c.Parameters.AddWithValue("$r",doc.Root);c.Parameters.AddWithValue("$e",reason);c.Parameters.AddWithValue("$retry",DateTimeOffset.UtcNow.AddMinutes(30).ToUnixTimeMilliseconds());c.ExecuteNonQuery();DerivedRevision.Mark(db,tx,doc.Path,doc.RevisionEpoch);tx.Commit();
    }
    static bool HasTables(SqliteConnection db, params string[] names)
    {
        using var check = db.CreateCommand();
        var placeholders = new string[names.Length];
        for (int i = 0; i < names.Length; i++)
        {
            placeholders[i] = "$t" + i;
            check.Parameters.AddWithValue(placeholders[i], names[i]);
        }
        check.CommandText = $"SELECT count(*) FROM sqlite_master WHERE name IN ({string.Join(",", placeholders)})";
        return Convert.ToInt32(check.ExecuteScalar()) == names.Length;
    }

    public (long Pages,long Total,long Pending,long Unknown) State()
    {
        using var db=Open();if(!HasTables(db,"pdf_sources"))return(0,0,0,0);using var c=db.CreateCommand();c.CommandText="SELECT coalesce(sum(completed),0),coalesce(sum(total),0),coalesce(sum(total=0 OR completed<total),0),coalesce(sum(total=0),0) FROM pdf_sources";
        using var r=c.ExecuteReader();r.Read();return(r.GetInt64(0),r.GetInt64(1),r.GetInt64(2),r.GetInt64(3));
    }
    public PdfTextBatch Read(IndexedDocument doc,int first,int count)
    {
        using var db=Open();if(!HasTables(db,"pdf_pages","pdf_sources","derived_revision")||!DerivedRevision.Matches(db,doc))return new(0,[]);using var c=db.CreateCommand();c.CommandText="SELECT p.page,p.body,s.total,p.needs_ocr FROM pdf_pages p JOIN pdf_sources s ON s.path=p.path WHERE p.path=$p AND s.stamp=$s AND s.bytes=$b AND p.page>=$first AND p.page<$end ORDER BY p.page";
        Bind(c,doc);c.Parameters.AddWithValue("$first",first);c.Parameters.AddWithValue("$end",first+count);var pages=new List<PdfTextPage>();int total=0;
        using var r=c.ExecuteReader();while(r.Read()){pages.Add(new(r.GetInt32(0),r.GetString(1),r.GetInt32(3)!=0));total=r.GetInt32(2);}return new(total,pages);
    }
    /// <summary>Searches page text and OCR in BM25 order, deferring FTS snippet
    /// generation until &lt;= limit unique, admitted candidates are selected.</summary>
    public List<Hit> Search(string query, string? root, Func<IndexedDocument, bool> current, CancellationToken token, int limit = 100)
    {
        if (limit <= 0)
        {
            return [];
        }

        string? fts = Queries.ToDocumentFts(query);
        if (fts is null)
        {
            return [];
        }

        using var db = Open();
        var hits = new List<Hit>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rejected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (HasTables(db, "pdf_fts", "pdf_pages", "pdf_sources", "derived_revision"))
        {
            using var c = db.CreateCommand();
            c.CommandText = """
                SELECT p.id, s.path, s.title, s.root, s.stamp, s.bytes, p.page, coalesce(d.epoch, 0)
                FROM pdf_fts
                JOIN pdf_pages p ON p.id = pdf_fts.rowid
                JOIN pdf_sources s ON s.path = p.path
                LEFT JOIN derived_revision d ON d.path = s.path
                WHERE pdf_fts MATCH $q AND ($r IS NULL OR s.root = $r)
                ORDER BY bm25(pdf_fts), s.path, p.page
                """;
            c.Parameters.Add("$q", SqliteType.Text);
            c.Parameters.AddWithValue("$r", (object?)root ?? DBNull.Value);

            using var snippet = db.CreateCommand();
            snippet.CommandText = "SELECT snippet(pdf_fts, 0, '[', ']', ' … ', 40) FROM pdf_fts WHERE rowid = $id AND pdf_fts MATCH $q";
            snippet.Parameters.Add("$id", SqliteType.Integer);
            snippet.Parameters.Add("$q", SqliteType.Text);

            using var cancel = token.Register(c.Cancel);
            using var cancelSnippet = token.Register(snippet.Cancel);

            void Read(string expression, bool phrase)
            {
                int budget = limit - hits.Count;
                if (budget <= 0)
                {
                    return;
                }

                c.Parameters["$q"].Value = expression;
                var selected = new List<(long PageId, string Title, string Path, string Root, int Page, long Stamp)>();
                using (var rows = c.ExecuteReader())
                {
                    while (selected.Count < budget && rows.Read())
                    {
                        token.ThrowIfCancellationRequested();
                        string path = rows.GetString(1);
                        if (seen.Contains(path) || rejected.Contains(path))
                        {
                            continue;
                        }

                        var doc = new IndexedDocument(
                            path,
                            rows.GetString(2),
                            rows.GetString(3),
                            rows.GetInt64(4),
                            rows.GetInt64(5),
                            RevisionEpoch: rows.GetInt32(7));
                        if (!current(doc))
                        {
                            rejected.Add(path);
                            continue;
                        }

                        seen.Add(path);
                        selected.Add((rows.GetInt64(0), doc.Title, path, doc.Root, rows.GetInt32(6), doc.Stamp));
                    }
                }

                if (selected.Count == 0)
                {
                    return;
                }

                snippet.Parameters["$q"].Value = expression;
                foreach (var row in selected)
                {
                    token.ThrowIfCancellationRequested();
                    snippet.Parameters["$id"].Value = row.PageId;
                    string preview = snippet.ExecuteScalar() as string ?? "";
                    hits.Add(new(row.Title, row.Path, Path.GetFileName(row.Root), preview, HitKinds.File)
                    {
                        PhraseMatch = phrase,
                        Media = new("pdf_text", 0, 0, row.Page),
                        StampUtcTicks = row.Stamp
                    });
                }
            }

            if (ContentCandidateFusion.PhraseQuery(query) is { } exact)
            {
                Read(exact, true);
            }
            if (hits.Count < limit)
            {
                Read(fts, false);
            }
            if (hits.Count == 0 && ContentCandidateFusion.BuildRelaxedFtsOrQuery(fts) is { } relaxed)
            {
                Read(relaxed, false);
            }
        }
        if (hits.Count < limit)
        {
            SearchOcr(db, query, fts, root, current, seen, rejected, hits, limit, token);
        }
        return hits;
    }
}
