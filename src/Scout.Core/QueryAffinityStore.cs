using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Scout.QueryAffinity.Checks")]

namespace Scout.Core;

/// <summary>Opt-in local query preferences, separate from diagnostics/telemetry.
/// This store never discovers a result or grants access. Call only after opening
/// a selected file successfully, then rerank an already eligible bounded list.
/// Forgetting is logical deletion, not secure erasure of SQLite/WAL or backups.</summary>
public sealed partial class QueryAffinityStore
{
    readonly string connection;
    readonly TimeProvider clock;
    readonly int capacity;
    readonly TimeSpan retention;
    const int PerQueryLimit=8;

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"[\p{L}\p{N}_]+", RegexOptions.CultureInvariant)]
    private static partial Regex WordRegex();

    public QueryAffinityStore(string path,TimeProvider? clock=null,int capacity=2048,TimeSpan? retention=null)
    {
        if(capacity is <1 or >4096)throw new ArgumentOutOfRangeException(nameof(capacity));
        this.retention=retention??TimeSpan.FromDays(90);
        if(this.retention<TimeSpan.FromHours(1)||this.retention>TimeSpan.FromDays(365))throw new ArgumentOutOfRangeException(nameof(retention));
        this.capacity=capacity;this.clock=clock??TimeProvider.System;
        path=Path.GetFullPath(path);Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        connection=new SqliteConnectionStringBuilder{DataSource=path,Pooling=false,DefaultTimeout=2}.ToString();
        using var db=Open();DerivedRetention.EnableIncrementalAutoVacuumOnFreshDatabase(db);using var c=db.CreateCommand();
        c.CommandText="PRAGMA journal_mode;";
        if(!string.Equals(c.ExecuteScalar() as string,"wal",StringComparison.OrdinalIgnoreCase))
        {c.CommandText="PRAGMA journal_mode=WAL;";c.ExecuteNonQuery();}
        c.CommandText="""
            CREATE TABLE IF NOT EXISTS query_affinity(
              scope TEXT NOT NULL,query TEXT NOT NULL,path TEXT COLLATE NOCASE NOT NULL,root TEXT NOT NULL,
              file_id TEXT NOT NULL,revision_id TEXT NOT NULL,stamp INTEGER NOT NULL,bytes INTEGER NOT NULL,epoch INTEGER NOT NULL,
              strength REAL NOT NULL,last_used INTEGER NOT NULL,
              PRIMARY KEY(scope,query,path));
            CREATE INDEX IF NOT EXISTS query_affinity_retention ON query_affinity(last_used);
            """;c.ExecuteNonQuery();Prune();
    }
    SqliteConnection Open()
    {
        var db = new SqliteConnection(connection);
        try
        {
            db.Open();
            // Every QueryAffinityStore connection is read-write; NORMAL avoids fsync stalls under WAL.
            using var pragma = db.CreateCommand();
            pragma.CommandText = "PRAGMA synchronous=NORMAL;";
            pragma.ExecuteNonQuery();
            SqlitePlannerStatistics.RefreshDue(db);
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }
    long Now=>clock.GetUtcNow().ToUnixTimeSeconds();
    long Cutoff=>clock.GetUtcNow().Subtract(retention).ToUnixTimeSeconds();
    static string? NormalizeQuery(string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        if(query.Length>256||query.Any(c=>char.IsControl(c)&&!char.IsWhiteSpace(c)))return null;
        var value = WhitespaceRegex().Replace(query.Normalize(NormalizationForm.FormKC).Trim(), " ").ToUpperInvariant();
        return value.Length is >0 and <=256?value:null;
    }
    static string? Scope(IndexStore index)
    {
        var identity=index.MetadataGeneration();
        return identity.Revision<0||string.IsNullOrEmpty(identity.Identity)?null:
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new[]{"scout-query-affinity-v1",index.DatabasePath,identity.Identity}))));
    }
    /// <summary>False means no learning took place. No content/model is opened.
    /// The caller must supply the outcome of the actual open, not the click.</summary>
    public bool RecordSelection(string query,IndexStore index,string path,bool openedSuccessfully,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(index);token.ThrowIfCancellationRequested();
        if(!openedSuccessfully||NormalizeQuery(query) is not {} normalized)return false;
        var target=index.CaptureAffinityTarget(path,token);var scope=Scope(index);
        if(target is null||scope is null)return false;
        long now=Now;
        using var db=Open();using var tx=db.BeginTransaction();using var c=db.CreateCommand();c.Transaction=tx;
        using var cancelled=token.Register(c.Cancel);
        c.Parameters.AddWithValue("$scope",scope);c.Parameters.AddWithValue("$query",normalized);c.Parameters.AddWithValue("$path",target.Path);
        c.CommandText="SELECT root,file_id,revision_id,stamp,bytes,epoch,strength,last_used FROM query_affinity WHERE scope=$scope AND query=$query AND path=$path";
        double strength=1;
        using(var r=c.ExecuteReader())
            if(r.Read()&&Same(r,target))strength=Math.Min(8,Decay(r.GetDouble(6),r.GetInt64(7),now)+1);
        // Recheck the captured revision immediately before committing its preference.
        // A later race cannot authorize a result: every read checks the binding again.
        if(index.CaptureAffinityTarget(path,token)!=target)return false;
        c.CommandText="""
            INSERT INTO query_affinity VALUES($scope,$query,$path,$root,$file,$revision,$stamp,$bytes,$epoch,$strength,$used)
            ON CONFLICT(scope,query,path) DO UPDATE SET root=excluded.root,file_id=excluded.file_id,revision_id=excluded.revision_id,
              stamp=excluded.stamp,bytes=excluded.bytes,epoch=excluded.epoch,strength=excluded.strength,last_used=excluded.last_used;
            """;
        c.Parameters.AddWithValue("$root",target.Root);c.Parameters.AddWithValue("$file",target.FileId);c.Parameters.AddWithValue("$revision",target.RevisionId);
        c.Parameters.AddWithValue("$stamp",target.Stamp);c.Parameters.AddWithValue("$bytes",target.Bytes);c.Parameters.AddWithValue("$epoch",target.Epoch);
        c.Parameters.AddWithValue("$strength",strength);c.Parameters.AddWithValue("$used",now);c.ExecuteNonQuery();
        c.CommandText="DELETE FROM query_affinity WHERE scope=$scope AND query=$query AND path NOT IN (SELECT path FROM query_affinity WHERE scope=$scope AND query=$query ORDER BY last_used DESC,strength DESC,path COLLATE NOCASE LIMIT 8)";c.ExecuteNonQuery();
        Prune(db,tx,token);token.ThrowIfCancellationRequested();tx.Commit();return true;
    }
    static bool Same(SqliteDataReader r, AffinityTarget d)
        => StringComparer.OrdinalIgnoreCase.Equals(r.GetString(0), d.Root)
            && r.GetString(1) == d.FileId
            && r.GetString(2) == d.RevisionId
            && r.GetInt64(3) == d.Stamp
            && r.GetInt64(4) == d.Bytes
            && r.GetInt32(5) == d.Epoch;

    static bool Same(string root, string fileId, string revisionId, long stamp, long bytes, int epoch, AffinityTarget d)
        => StringComparer.OrdinalIgnoreCase.Equals(root, d.Root)
            && fileId == d.FileId
            && revisionId == d.RevisionId
            && stamp == d.Stamp
            && bytes == d.Bytes
            && epoch == d.Epoch;

    static double Decay(double strength,long then,long now)
        =>double.IsFinite(strength)&&strength>0?Math.Min(8,strength)*Math.Pow(.5,Math.Max(0,(double)now-then)/TimeSpan.FromDays(14).TotalSeconds):0;
    /// <summary>Only small adjacent promotions, within weak evidence. Exact name,
    /// verified phrase and complete query coverage are immovable barriers. No
    /// path can enter this method's output unless present in eligibleHits.</summary>
    public IReadOnlyList<Hit> Reorder(string query,IndexStore index,IReadOnlyList<Hit> eligibleHits,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(index);ArgumentNullException.ThrowIfNull(eligibleHits);
        if(eligibleHits.Count>HybridSearch.MaximumResults)throw new ArgumentOutOfRangeException(nameof(eligibleHits));
        token.ThrowIfCancellationRequested();
        if(eligibleHits.Count<2||NormalizeQuery(query) is not {} normalized||Scope(index) is not {} scope)return eligibleHits.ToArray();
        HashSet<string>? eligiblePaths = null;
        List<(string Path, string Root, string FileId, string RevisionId, long Stamp, long Bytes, int Epoch, double Strength, long LastUsed)>? candidates = null;
        long now = Now;
        using (var db = Open())
        using (var c = db.CreateCommand())
        {
            c.CommandText = "SELECT root,file_id,revision_id,stamp,bytes,epoch,strength,last_used,path FROM query_affinity WHERE scope=$scope AND query=$query AND last_used>=$cutoff ORDER BY strength DESC,last_used DESC,path COLLATE NOCASE LIMIT 8";
            c.Parameters.AddWithValue("$scope", scope);
            c.Parameters.AddWithValue("$query", normalized);
            c.Parameters.AddWithValue("$cutoff", Cutoff);
            using var cancelled = token.Register(c.Cancel);
            using var r = c.ExecuteReader();
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                if (eligiblePaths is null)
                {
                    eligiblePaths = new HashSet<string>(eligibleHits.Count, StringComparer.OrdinalIgnoreCase);
                    foreach (var hit in eligibleHits)
                    {
                        eligiblePaths.Add(hit.Path);
                    }
                }
                string path = r.GetString(8);
                if (!eligiblePaths.Contains(path))
                {
                    continue;
                }
                candidates ??= new(PerQueryLimit);
                candidates.Add((path, r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt64(3), r.GetInt64(4), r.GetInt32(5), r.GetDouble(6), r.GetInt64(7)));
            }
        }
        if (candidates is null || candidates.Count == 0)
        {
            return eligibleHits.ToArray();
        }
        var weights = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        // Resolve up to 8 affinity bindings in one IndexStore connection before comparing revisions.
        var targets = index.CaptureAffinityTargets(candidates.Select(x => x.Path).ToArray(), token);
        foreach (var item in candidates)
        {
            if (!targets.TryGetValue(item.Path, out var target)
                || !Same(item.Root, item.FileId, item.RevisionId, item.Stamp, item.Bytes, item.Epoch, target))
            {
                continue;
            }

            double weight = Decay(item.Strength, item.LastUsed, now);
            if (weight >= .5)
            {
                weights[item.Path] = weight;
            }
        }
        if (weights.Count == 0)
        {
            return eligibleHits.ToArray();
        }

        var queryTerms = ExtractTerms(query);
        var result = eligibleHits.ToList();
        var protectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hit in eligibleHits)
        {
            if (Strong(hit, query, queryTerms))
            {
                protectedPaths.Add(hit.Path);
            }
        }
        var promoted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Work in original order so affinity ties keep the existing retrieval rank.
        foreach (var hit in eligibleHits)
        {
            if (!promoted.Add(hit.Path) || protectedPaths.Contains(hit.Path) || !weights.TryGetValue(hit.Path, out double weight)) continue;
            int at = result.FindIndex(h => StringComparer.OrdinalIgnoreCase.Equals(h.Path, hit.Path)); int steps = weight >= 2.5 ? 2 : 1;
            while (at > 0 && steps-- > 0 && !protectedPaths.Contains(result[at - 1].Path))
            {
                var prior = result[at - 1];
                // An equally/more preferred result preserves its source ordering.
                if (weights.GetValueOrDefault(prior.Path) >= weight) break;
                (result[at - 1], result[at]) = (result[at], result[at - 1]); at--;
            }
        }
        return result;
    }

    static HashSet<string> ExtractTerms(string text)
    {
        string normalizedText = Ranking.Normalize(text);
        var terms = new HashSet<string>(StringComparer.Ordinal);
        foreach (var match in WordRegex().EnumerateMatches(normalizedText.AsSpan()))
        {
            terms.Add(normalizedText.Substring(match.Index, match.Length));
        }
        return terms;
    }

    static bool Strong(Hit hit, string query, HashSet<string> queryTerms)
    {
        if (hit.PhraseMatch || DocumentNameRanking.Exact(hit.Title, query))
        {
            return true;
        }

        if (queryTerms.Count < 2)
        {
            return false;
        }

        var evidence = ExtractTerms(hit.Preview);
        foreach (var term in queryTerms)
        {
            if (!evidence.Contains(term))
            {
                return false;
            }
        }
        return true;
    }
    public int ForgetQuery(string query,IndexStore index,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(index);token.ThrowIfCancellationRequested();
        if(NormalizeQuery(query) is not {} normalized||Scope(index) is not {} scope)return 0;
        using var db=Open();using var c=db.CreateCommand();using var cancel=token.Register(c.Cancel);
        c.CommandText="DELETE FROM query_affinity WHERE scope=$scope AND query=$query";c.Parameters.AddWithValue("$scope",scope);c.Parameters.AddWithValue("$query",normalized);return c.ExecuteNonQuery();
    }
    public int Clear(CancellationToken token=default)
    {token.ThrowIfCancellationRequested();using var db=Open();using var c=db.CreateCommand();using var cancel=token.Register(c.Cancel);c.CommandText="DELETE FROM query_affinity";return c.ExecuteNonQuery();}
    public int Prune(CancellationToken token=default)
    {using var db=Open();using var tx=db.BeginTransaction();int count=Prune(db,tx,token);tx.Commit();return count;}
    int Prune(SqliteConnection db,SqliteTransaction tx,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();using var c=db.CreateCommand();c.Transaction=tx;using var cancel=token.Register(c.Cancel);
        c.CommandText="DELETE FROM query_affinity WHERE last_used<$cutoff";c.Parameters.AddWithValue("$cutoff",Cutoff);int removed=c.ExecuteNonQuery();
        c.CommandText="DELETE FROM query_affinity WHERE rowid IN (SELECT rowid FROM query_affinity ORDER BY last_used DESC,scope,query,path COLLATE NOCASE LIMIT -1 OFFSET $capacity)";
        c.Parameters.AddWithValue("$capacity",capacity);return removed+c.ExecuteNonQuery();
    }
    public int Count
    {get{using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT count(*) FROM query_affinity";return Convert.ToInt32(c.ExecuteScalar(),CultureInfo.InvariantCulture);}}
}

internal sealed record AffinityTarget(string Path,string Root,string FileId,string RevisionId,long Stamp,long Bytes,int Epoch);
public sealed partial class IndexStore
{
    internal AffinityTarget? CaptureAffinityTarget(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(path) || path.Length > 32767)
        {
            return null;
        }

        return CaptureAffinityTargets([path], token).GetValueOrDefault(path);
    }

    internal Dictionary<string, AffinityTarget> CaptureAffinityTargets(IReadOnlyList<string> paths, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(paths);
        token.ThrowIfCancellationRequested();
        var results = new Dictionary<string, AffinityTarget>(StringComparer.OrdinalIgnoreCase);
        if (paths.Count == 0)
        {
            return results;
        }

        var validPaths = new List<string>(paths.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            if (!string.IsNullOrWhiteSpace(path) && path.Length <= 32767 && seen.Add(path))
            {
                validPaths.Add(path);
            }
        }
        if (validPaths.Count == 0)
        {
            return results;
        }

        // Resolve catalog location, volume/instance identity, and revision epoch in one SQLite connection.
        using var db = Open();
        using var c = db.CreateCommand();
        using var cancel = token.Register(c.Cancel);
        c.CommandText = """
            SELECT f.path,f.root,f.stamp,f.bytes,f.content_epoch,
                   l.file_id,l.revision_id,
                   i.native_id,i.created,v.native_serial
            FROM files f
            JOIN catalog_location l ON l.path=f.path
            LEFT JOIN catalog_instance i ON i.id=l.file_id
            LEFT JOIN catalog_volume v ON v.id=i.volume_id
            WHERE f.path IN (SELECT value FROM json_each($paths))
              AND l.availability='available'
            """;
        c.Parameters.AddWithValue("$paths", JsonSerializer.Serialize(validPaths));
        using var r = c.ExecuteReader();
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            string docPath = r.GetString(0);
            string root = r.GetString(1);
            if (!CanAccessPath(docPath, root))
            {
                continue;
            }

            long stamp = r.GetInt64(2);
            long bytes = r.GetInt64(3);
            int epoch = r.GetInt32(4);
            string fileId = r.GetString(5);
            string revisionId = r.GetString(6);
            string? nativeId = r.IsDBNull(7) ? null : r.GetString(7);
            long created = nativeId is null ? 0 : r.GetInt64(8);
            string? nativeSerial = nativeId is null || r.IsDBNull(9) ? null : r.GetString(9);
            if (!IsObservedFileCurrent(docPath, stamp, bytes, nativeId, created, nativeSerial))
            {
                continue;
            }

            results[docPath] = new(docPath, root, fileId, revisionId, stamp, bytes, epoch);
        }
        return results;
    }
}
