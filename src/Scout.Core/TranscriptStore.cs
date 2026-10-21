using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace Scout.Core;

/// <summary>Revision-bound ASR windows; each window and its FTS rows commit together.</summary>
public sealed class TranscriptStore
{
    readonly string connection;
    public TranscriptStore(string path)
    {
        connection = new SqliteConnectionStringBuilder { DataSource = path, DefaultTimeout = 10 }.ToString();
        using var db = Open(); using var c = db.CreateCommand(); c.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS transcript_window(id INTEGER PRIMARY KEY,path TEXT NOT NULL COLLATE NOCASE,
              signature TEXT NOT NULL,profile TEXT NOT NULL,start REAL NOT NULL,end REAL NOT NULL,text TEXT NOT NULL,evidence TEXT NOT NULL,
              UNIQUE(path,signature,profile,start));
            CREATE VIRTUAL TABLE IF NOT EXISTS transcript_fts USING fts5(text,content='transcript_window',content_rowid='id');
            CREATE TRIGGER IF NOT EXISTS transcript_ai AFTER INSERT ON transcript_window BEGIN INSERT INTO transcript_fts(rowid,text) VALUES(new.id,new.text);END;
            CREATE TRIGGER IF NOT EXISTS transcript_ad AFTER DELETE ON transcript_window BEGIN INSERT INTO transcript_fts(transcript_fts,rowid,text) VALUES('delete',old.id,old.text);END;
            """; c.ExecuteNonQuery();
    }
    SqliteConnection Open() { var db = new SqliteConnection(connection); db.Open(); return db; }
    static string Signature(IndexedDocument doc) => $"{doc.Stamp}:{doc.Bytes}:{doc.RevisionEpoch}";
    public bool Contains(IndexedDocument doc, string profile, double start)
    {
        using var db = Open(); using var c = db.CreateCommand(); c.CommandText = "SELECT count(*) FROM transcript_window WHERE path=$p AND signature=$s AND profile=$profile AND start=$start";
        Bind(c, doc, profile); c.Parameters.AddWithValue("$start", start); return Convert.ToInt32(c.ExecuteScalar()) != 0;
    }
    static void Bind(SqliteCommand command, IndexedDocument doc, string profile)
    { command.Parameters.AddWithValue("$p", doc.Path); command.Parameters.AddWithValue("$s", Signature(doc)); command.Parameters.AddWithValue("$profile", profile); }
    public void Put(IndexedDocument doc, string profile, double start, double end, MediaText text, Func<bool> current)
    {
        if (!current()) throw new SemanticSourceChangedException("Audio modificado antes de guardar su transcripción.");
        using var db = Open(); using var tx = db.BeginTransaction(); using var c = db.CreateCommand();
        c.CommandText = "INSERT OR IGNORE INTO transcript_window(path,signature,profile,start,end,text,evidence) VALUES($p,$s,$profile,$start,$end,$text,$evidence)";
        Bind(c, doc, profile); c.Parameters.AddWithValue("$start", start); c.Parameters.AddWithValue("$end", end); c.Parameters.AddWithValue("$text", text.Text); c.Parameters.AddWithValue("$evidence", JsonSerializer.Serialize(text.Evidence)); c.ExecuteNonQuery();
        if (!current()) throw new SemanticSourceChangedException("Audio modificado durante publicación."); tx.Commit();
    }
    public List<Hit> Search(string query, Func<string, IndexedDocument?> eligible, CancellationToken token)
    {
        string? fts = Queries.ToDocumentFts(query); if (fts is null) return [];
        using var db = Open(); using var c = db.CreateCommand(); c.CommandText = """
            SELECT w.path,w.signature,w.text,w.evidence FROM transcript_fts
            JOIN transcript_window w ON w.id=transcript_fts.rowid WHERE transcript_fts MATCH $q
            ORDER BY bm25(transcript_fts),w.path,w.start
            """; c.Parameters.AddWithValue("$q", fts); using var cancel = token.Register(c.Cancel); using var rows = c.ExecuteReader();
        var hits = new List<Hit>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (hits.Count < 100 && rows.Read())
        {
            token.ThrowIfCancellationRequested(); string path = rows.GetString(0); if (seen.Contains(path)) continue;
            var doc = eligible(path); if (doc is null || rows.GetString(1) != Signature(doc)) continue;
            var evidence = JsonSerializer.Deserialize<MediaEvidence[]>(rows.GetString(3)) ?? [];
            // Select a segment using lexical terms, retaining its verified time offsets.
            string text = rows.GetString(2); var terms = System.Text.RegularExpressions.Regex.Matches(Ranking.Normalize(query), @"[\p{L}\p{N}]+").Select(m => m.Value).ToArray();
            var match = evidence.Where(e => e.StartUtf16 >= 0 && e.LengthUtf16 >= 0 && e.StartUtf16 + e.LengthUtf16 <= text.Length)
                .OrderByDescending(e => terms.Count(t => Ranking.Normalize(text.Substring(e.StartUtf16, e.LengthUtf16)).Contains(t, StringComparison.Ordinal))).FirstOrDefault();
            if (match is null) continue;
            seen.Add(path); hits.Add(new(doc.Title, path, Path.GetFileName(doc.Root), text.Substring(match.StartUtf16, match.LengthUtf16), "Archivo") { Media = match });
        }
        return hits;
    }
}
