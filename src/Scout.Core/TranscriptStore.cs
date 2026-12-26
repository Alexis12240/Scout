using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Scout.Core;

/// <summary>Revision-bound ASR windows; each window and its FTS rows commit together.</summary>
public sealed partial class TranscriptStore
{
    [GeneratedRegex(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex QueryTermRegex();

    readonly string connection;
    public CoordinatorHealthSupervisor Health { get; }

    public TranscriptStore(string path)
        : this(path, false, null)
    {
    }

    public TranscriptStore(string path, bool readOnly)
        : this(path, readOnly, null)
    {
    }

    public TranscriptStore(string path, CoordinatorHealthSupervisor? health)
        : this(path, false, health)
    {
    }

    /// <summary>Opens the transcript store. Read-only mode skips schema DDL, triggers,
    /// and legacy table_info probes so interactive searches avoid write/schema locks.</summary>
    public TranscriptStore(string path, bool readOnly, CoordinatorHealthSupervisor? health)
    {
        Health = health ?? new();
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

        if (Path.GetDirectoryName(Path.GetFullPath(path)) is string directory)
        {
            Directory.CreateDirectory(directory);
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
            CREATE TABLE IF NOT EXISTS transcript_window(id INTEGER PRIMARY KEY,path TEXT NOT NULL COLLATE NOCASE,
              signature TEXT NOT NULL,profile TEXT NOT NULL,start REAL NOT NULL,end REAL NOT NULL,text TEXT NOT NULL,evidence TEXT NOT NULL,
              UNIQUE(path,signature,profile,start));
            CREATE VIRTUAL TABLE IF NOT EXISTS transcript_fts USING fts5(text,content='transcript_window',content_rowid='id',tokenize='unicode61 remove_diacritics 2');
            CREATE TRIGGER IF NOT EXISTS transcript_ai AFTER INSERT ON transcript_window BEGIN INSERT INTO transcript_fts(rowid,text) VALUES(new.id,new.text);END;
            CREATE TRIGGER IF NOT EXISTS transcript_ad AFTER DELETE ON transcript_window BEGIN INSERT INTO transcript_fts(transcript_fts,rowid,text) VALUES('delete',old.id,old.text);END;
            """;
        c.ExecuteNonQuery();
        DerivedSourceProof.Initialize(db);
        InitializeLegacy(db);
    }
    SqliteConnection Open() { var db = new SqliteConnection(connection); db.Open(); SqlitePlannerStatistics.RefreshDue(db); return db; }
    static bool HasTranscriptSchema(SqliteConnection db)
    {
        using var check = db.CreateCommand();
        check.CommandText = "SELECT count(*) FROM sqlite_master WHERE name IN ('transcript_window','transcript_fts')";
        return Convert.ToInt32(check.ExecuteScalar()) == 2;
    }
    internal static string Signature(IndexedDocument doc) => $"{doc.Stamp}:{doc.Bytes}:{doc.RevisionEpoch}";
    public bool Contains(IndexedDocument doc, string profile, double start)
    {
        using var db = Open(); if (!HasTranscriptSchema(db)) return false; using var c = db.CreateCommand(); c.CommandText = "SELECT count(*) FROM transcript_window WHERE path=$p AND signature=$s AND profile=$profile AND start=$start AND validated_origin=1";
        Bind(c, doc, profile); c.Parameters.AddWithValue("$start", start); return Convert.ToInt32(c.ExecuteScalar()) != 0;
    }
    static void Bind(SqliteCommand command, IndexedDocument doc, string profile)
    { command.Parameters.AddWithValue("$p", doc.Path); command.Parameters.AddWithValue("$s", Signature(doc)); command.Parameters.AddWithValue("$profile", profile); }
    public void Put(IndexedDocument doc, string profile, double start, double end, MediaText text, Func<bool> current,PreparedSourceProof? proof=null)
        =>DerivedPersistenceHealth.Run(Health,ScoutComponent.PersistenceTranscript,()=>PutCore(doc,profile,start,end,text,current,proof));
    void PutCore(IndexedDocument doc, string profile, double start, double end, MediaText text, Func<bool> current,PreparedSourceProof? proof)
    {
        if (!current()) throw new SemanticSourceChangedException("Audio modificado antes de guardar su transcripción.");
        using var db = Open(); using var tx = db.BeginTransaction(); using var c = db.CreateCommand();
        DerivedSourceProof.Persist(db,tx,doc,proof);
        c.Transaction=tx;
        c.CommandText = "INSERT OR IGNORE INTO transcript_legacy_archive SELECT id,path,signature,profile,start,end,text,evidence FROM transcript_window WHERE path=$p AND signature=$s AND profile=$profile AND start=$start AND validated_origin=0";
        Bind(c, doc, profile); c.Parameters.AddWithValue("$start", start); c.Parameters.AddWithValue("$end", end); c.Parameters.AddWithValue("$text", text.Text); c.Parameters.AddWithValue("$evidence", JsonSerializer.Serialize(text.Evidence)); c.ExecuteNonQuery();
        c.CommandText="INSERT INTO transcript_window(path,signature,profile,start,end,text,evidence,validated_origin) VALUES($p,$s,$profile,$start,$end,$text,$evidence,1) ON CONFLICT(path,signature,profile,start) DO UPDATE SET end=excluded.end,text=excluded.text,evidence=excluded.evidence,validated_origin=1 WHERE transcript_window.validated_origin=0";c.ExecuteNonQuery();
        if (!current()) throw new SemanticSourceChangedException("Audio modificado durante publicación.");DerivedRevision.Mark(db,tx,doc.Path,doc.RevisionEpoch); tx.Commit();
    }
    public List<Hit> Search(string query, Func<string, IndexedDocument?> eligible, CancellationToken token, int limit = 100)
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

        string normalizedQuery = Ranking.Normalize(query);
        var terms = new List<string>();
        foreach (var match in QueryTermRegex().EnumerateMatches(normalizedQuery.AsSpan()))
        {
            terms.Add(normalizedQuery.Substring(match.Index, match.Length));
        }

        using var db = Open();
        if (!HasTranscriptSchema(db))
        {
            return [];
        }
        using var c = db.CreateCommand();
        c.CommandText = """
            SELECT w.path,w.signature,w.text,w.evidence FROM transcript_fts
            JOIN transcript_window w ON w.id=transcript_fts.rowid WHERE transcript_fts MATCH $q
            ORDER BY bm25(transcript_fts),w.path,w.start
            """;
        c.Parameters.Add("$q", SqliteType.Text);
        using var cancel = token.Register(c.Cancel);
        var hits = new List<Hit>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rejected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void ReadExpression(string expr)
        {
            c.Parameters["$q"].Value = expr;
            using var rows = c.ExecuteReader();
            while (hits.Count < limit && rows.Read())
            {
                token.ThrowIfCancellationRequested();
                string path = rows.GetString(0);
                if (seen.Contains(path) || rejected.Contains(path))
                {
                    continue;
                }

                var doc = eligible(path);
                if (doc is null || rows.GetString(1) != Signature(doc))
                {
                    rejected.Add(path);
                    continue;
                }

                var evidence = JsonSerializer.Deserialize<MediaEvidence[]>(rows.GetString(3)) ?? [];
                string text = rows.GetString(2);
                // Select the first segment with the highest lexical term match count once per candidate.
                var match = SelectBestEvidence(evidence, text, terms);
                if (match is null)
                {
                    continue;
                }

                seen.Add(path);
                hits.Add(new(doc.Title, path, Path.GetFileName(doc.Root), text.Substring(match.StartUtf16, match.LengthUtf16), HitKinds.File)
                {
                    Media = match,
                    StampUtcTicks = doc.Stamp
                });
            }
        }

        ReadExpression(fts);
        if (hits.Count == 0 && ContentCandidateFusion.BuildRelaxedFtsOrQuery(fts) is { } relaxed)
        {
            ReadExpression(relaxed);
        }
        return hits;
    }

    static MediaEvidence? SelectBestEvidence(MediaEvidence[] evidence, string text, List<string> terms)
    {
        if (terms.Count == 0)
        {
            for (int i = 0; i < evidence.Length; i++)
            {
                var item = evidence[i];
                if (item.StartUtf16 >= 0 && item.LengthUtf16 >= 0 && item.StartUtf16 + item.LengthUtf16 <= text.Length)
                {
                    return item;
                }
            }
            return null;
        }

        MediaEvidence? best = null;
        int bestScore = -1;
        for (int i = 0; i < evidence.Length; i++)
        {
            var item = evidence[i];
            if (item.StartUtf16 < 0 || item.LengthUtf16 < 0 || item.StartUtf16 + item.LengthUtf16 > text.Length)
            {
                continue;
            }

            string normalizedSegment = Ranking.Normalize(text.Substring(item.StartUtf16, item.LengthUtf16));
            int score = 0;
            for (int t = 0; t < terms.Count; t++)
            {
                if (normalizedSegment.Contains(terms[t], StringComparison.Ordinal))
                {
                    score++;
                }
            }

            if (score > bestScore)
            {
                bestScore = score;
                best = item;
                if (bestScore == terms.Count)
                {
                    break;
                }
            }
        }
        return best;
    }
}
