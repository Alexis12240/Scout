using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Scout.Core;

/// <summary>Opt-in local query preferences, separate from diagnostics/telemetry.
/// This store never discovers a result or grants access. Call only after opening
/// a selected file successfully, then rerank an already eligible bounded list.
/// Forgetting is logical deletion, not secure erasure of SQLite/WAL or backups.</summary>
public sealed class QueryAffinityStore
{
    readonly string connection;
    readonly TimeProvider clock;
    readonly int capacity;
    readonly TimeSpan retention;
    const int PerQueryLimit=8;
    public QueryAffinityStore(string path,TimeProvider? clock=null,int capacity=2048,TimeSpan? retention=null)
    {
        if(capacity is <1 or >4096)throw new ArgumentOutOfRangeException(nameof(capacity));
        this.retention=retention??TimeSpan.FromDays(90);
        if(this.retention<TimeSpan.FromHours(1)||this.retention>TimeSpan.FromDays(365))throw new ArgumentOutOfRangeException(nameof(retention));
        this.capacity=capacity;this.clock=clock??TimeProvider.System;
        path=Path.GetFullPath(path);Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        connection=new SqliteConnectionStringBuilder{DataSource=path,Pooling=false,DefaultTimeout=2}.ToString();
        using var db=Open();using var c=db.CreateCommand();c.CommandText="""
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS query_affinity(
              scope TEXT NOT NULL,query TEXT NOT NULL,path TEXT COLLATE NOCASE NOT NULL,root TEXT NOT NULL,
              file_id TEXT NOT NULL,revision_id TEXT NOT NULL,stamp INTEGER NOT NULL,bytes INTEGER NOT NULL,epoch INTEGER NOT NULL,
              strength REAL NOT NULL,last_used INTEGER NOT NULL,
              PRIMARY KEY(scope,query,path));
            CREATE INDEX IF NOT EXISTS query_affinity_retention ON query_affinity(last_used);
            """;c.ExecuteNonQuery();Prune();
    }
    SqliteConnection Open(){var db=new SqliteConnection(connection);try{db.Open();return db;}catch{db.Dispose();throw;}}
    long Now=>clock.GetUtcNow().ToUnixTimeSeconds();
    long Cutoff=>clock.GetUtcNow().Subtract(retention).ToUnixTimeSeconds();
    static string? NormalizeQuery(string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        if(query.Length>256||query.Any(c=>char.IsControl(c)&&!char.IsWhiteSpace(c)))return null;
        var value=Regex.Replace(query.Normalize(NormalizationForm.FormKC).Trim(),@"\s+"," ").ToUpperInvariant();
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
    static bool Same(SqliteDataReader r,AffinityTarget d)
        =>StringComparer.OrdinalIgnoreCase.Equals(r.GetString(0),d.Root)&&r.GetString(1)==d.FileId&&r.GetString(2)==d.RevisionId
          &&r.GetInt64(3)==d.Stamp&&r.GetInt64(4)==d.Bytes&&r.GetInt32(5)==d.Epoch;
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
        var positions=eligibleHits.Select((hit,i)=>(hit.Path,i)).GroupBy(x=>x.Path,StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g=>g.Key,g=>g.First().i,StringComparer.OrdinalIgnoreCase);
        var weights=new Dictionary<string,double>(StringComparer.OrdinalIgnoreCase);long now=Now;
        using(var db=Open())
        using(var c=db.CreateCommand())
        {
            c.CommandText="SELECT root,file_id,revision_id,stamp,bytes,epoch,strength,last_used,path FROM query_affinity WHERE scope=$scope AND query=$query AND last_used>=$cutoff ORDER BY strength DESC,last_used DESC,path COLLATE NOCASE LIMIT 8";
            c.Parameters.AddWithValue("$scope",scope);c.Parameters.AddWithValue("$query",normalized);c.Parameters.AddWithValue("$cutoff",Cutoff);
            using var cancelled=token.Register(c.Cancel);using var r=c.ExecuteReader();
            while(r.Read())
            {
                token.ThrowIfCancellationRequested();string path=r.GetString(8);
                if(!positions.ContainsKey(path)||index.CaptureAffinityTarget(path,token) is not {} target||!Same(r,target))continue;
                double weight=Decay(r.GetDouble(6),r.GetInt64(7),now);if(weight>=.5)weights[path]=weight;
            }
        }
        var result=eligibleHits.ToList();
        var protectedPaths=eligibleHits.Where(h=>Strong(h,query)).Select(h=>h.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var promoted=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Work in original order so affinity ties keep the existing retrieval rank.
        foreach(var hit in eligibleHits)
        {
            if(!promoted.Add(hit.Path)||protectedPaths.Contains(hit.Path)||!weights.TryGetValue(hit.Path,out double weight))continue;
            int at=result.FindIndex(h=>StringComparer.OrdinalIgnoreCase.Equals(h.Path,hit.Path));int steps=weight>=2.5?2:1;
            while(at>0&&steps-->0&&!protectedPaths.Contains(result[at-1].Path))
            {
                var prior=result[at-1];
                // An equally/more preferred result preserves its source ordering.
                if(weights.GetValueOrDefault(prior.Path)>=weight)break;
                (result[at-1],result[at])=(result[at],result[at-1]);at--;
            }
        }
        return result;
    }
    static bool Strong(Hit hit,string query)
    {
        if(hit.PhraseMatch||DocumentNameRanking.Exact(hit.Title,query))return true;
        var terms=Regex.Matches(Ranking.Normalize(query),@"[\p{L}\p{N}_]+").Select(m=>m.Value).Distinct(StringComparer.Ordinal).ToArray();
        if(terms.Length<2)return false;
        var evidence=Regex.Matches(Ranking.Normalize(hit.Preview),@"[\p{L}\p{N}_]+").Select(m=>m.Value).ToHashSet(StringComparer.Ordinal);
        return terms.All(evidence.Contains);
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
    internal AffinityTarget? CaptureAffinityTarget(string path,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(string.IsNullOrWhiteSpace(path)||path.Length>32767)return null;
        var docs=CatalogMetadataForPaths([path],token:token);if(docs.Count!=1||!IsMediaCurrent(docs[0]))return null;
        var doc=docs[0];using var db=Open();using var c=db.CreateCommand();using var cancel=token.Register(c.Cancel);
        c.CommandText="""
            SELECT l.file_id,l.revision_id FROM catalog_location l JOIN files f ON f.path=l.path
            WHERE l.path=$path AND l.availability='available' AND f.root=$root AND f.stamp=$stamp AND f.bytes=$bytes AND f.content_epoch=$epoch
            """;
        c.Parameters.AddWithValue("$path",doc.Path);c.Parameters.AddWithValue("$root",doc.Root);c.Parameters.AddWithValue("$stamp",doc.Stamp);
        c.Parameters.AddWithValue("$bytes",doc.Bytes);c.Parameters.AddWithValue("$epoch",doc.RevisionEpoch);using var r=c.ExecuteReader();
        return r.Read()?new(doc.Path,doc.Root,r.GetString(0),r.GetString(1),doc.Stamp,doc.Bytes,doc.RevisionEpoch):null;
    }
}
