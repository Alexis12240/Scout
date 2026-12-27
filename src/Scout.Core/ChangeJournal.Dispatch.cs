using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace Scout.Core;

public sealed partial class ChangeJournal
{
    /// <summary>Fresh events have a reserved share; a durable keyset cursor rotates
    /// through the backlog. Selection never acknowledges events or coverage gaps.</summary>
    public async Task<ChangeSnapshot> IncrementalSnapshotAsync(int limit,IReadOnlyList<string> selectedRoots,CancellationToken token=default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit,2);ArgumentOutOfRangeException.ThrowIfGreaterThan(limit,512);
        ArgumentNullException.ThrowIfNull(selectedRoots);
        var roots=selectedRoots.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(r=>r,StringComparer.OrdinalIgnoreCase).ToArray();
        if(roots.Length>256)throw new ArgumentOutOfRangeException(nameof(selectedRoots));
        string scope=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(roots.Select(r=>r.ToUpperInvariant())))));
        await FlushAsync().ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        string quietKey=$"next|{limit}|{scope}";
        if(Quiet(quietKey) is { } unchanged)return unchanged;
        return await ExecuteWriteAsync(() =>
        {
            long version=Interlocked.Read(ref writeVersion);
            using var db=Open();using var tx=db.BeginTransaction();using var c=db.CreateCommand();c.Transaction=tx;
            using var cancellation=token.Register(c.Cancel);
            c.CommandText="SELECT generation FROM change_clock";long generation=Convert.ToInt64(c.ExecuteScalar());
            c.CommandText="SELECT generation FROM change_dispatch_cursor WHERE scope=$scope";c.Parameters.AddWithValue("$scope",scope);long after=Convert.ToInt64(c.ExecuteScalar()??0L);
            c.Parameters.Clear();c.Parameters.AddWithValue("$roots",JsonSerializer.Serialize(roots));c.Parameters.AddWithValue("$take",Math.Max(1,limit/4));c.Parameters.AddWithValue("$after",after);
            var events=new List<ChangeEvent>(limit);var selected=new HashSet<(string Root,string Path)>();
            const string columns="SELECT e.root,e.path,e.generation,EXISTS(SELECT 1 FROM change_content_events ce WHERE ce.root=e.root AND ce.path=e.path AND ce.generation=e.generation)";
            const string selection=columns+" FROM change_events e INDEXED BY change_event_generation WHERE e.root COLLATE NOCASE IN (SELECT value FROM json_each($roots))";
            void Read(string sql,out long last,out int count)
            {
                last=after;count=0;c.CommandText=sql;using var rows=c.ExecuteReader();
                while(rows.Read())
                {
                    token.ThrowIfCancellationRequested();last=rows.GetInt64(2);count++;
                    var item=new ChangeEvent(rows.GetString(0),rows.GetString(1),last){ContentChanged=rows.GetBoolean(3)};
                    if(selected.Add((item.Root.ToUpperInvariant(),item.Path.ToUpperInvariant())))events.Add(item);
                }
            }
            // Each selected source gets recent capacity: a noisy Work root must
            // not crowd a fresh Downloads event out of the entire recent share.
            int recentBudget=Math.Max(limit/4,Math.Min(roots.Length,limit/2));
            c.Parameters.AddWithValue("$root","");
            for(int i=0;i<roots.Length&&i<recentBudget;i++)
            {
                c.Parameters["$root"].Value=roots[i];
                c.Parameters["$take"].Value=recentBudget/roots.Length+(i<recentBudget%roots.Length?1:0);
                Read(columns+" FROM change_events e INDEXED BY change_event_root_generation WHERE e.root=$root ORDER BY e.generation DESC LIMIT $take",out _,out _);
            }
            int rotating=limit-events.Count;c.Parameters["$take"].Value=rotating;
            Read(selection+" AND e.generation>$after ORDER BY e.generation LIMIT $take",out long cursor,out int traversed);
            if(traversed<rotating)
            {
                c.Parameters["$take"].Value=rotating-traversed;
                Read(selection+" AND e.generation<=$after ORDER BY e.generation LIMIT $take",out long wrapped,out int wrapCount);
                if(wrapCount>0)cursor=wrapped;
            }
            // Rewriting the same position would sync the disk on every pass over a quiet journal.
            if(cursor!=after){c.CommandText="INSERT INTO change_dispatch_cursor VALUES($scope,$cursor) ON CONFLICT(scope) DO UPDATE SET generation=excluded.generation";c.Parameters.AddWithValue("$scope",scope);c.Parameters.AddWithValue("$cursor",cursor);c.ExecuteNonQuery();}
            c.CommandText="SELECT EXISTS(SELECT 1 FROM change_events e WHERE e.root COLLATE NOCASE IN (SELECT value FROM json_each($roots)) LIMIT 1 OFFSET $limit)";c.Parameters.AddWithValue("$limit",events.Count);bool truncated=Convert.ToInt64(c.ExecuteScalar())!=0;
            c.CommandText="SELECT g.root,g.reason,g.generation,coalesce(i.generation,0),coalesce(i.revision_domain_changed,0) FROM change_gaps g LEFT JOIN change_integrity_gaps i ON i.root=g.root WHERE g.root COLLATE NOCASE IN (SELECT value FROM json_each($roots)) ORDER BY g.root";
            var gaps=new List<ChangeGap>();using(var rows=c.ExecuteReader())while(rows.Read())gaps.Add(new(rows.GetString(0),rows.GetString(1),rows.GetInt64(2)){IntegrityGeneration=rows.GetInt64(3),RevisionDomainChanged=rows.GetInt64(4)!=0});
            c.CommandText="SELECT identity FROM change_identity WHERE id=1";string identity=(string)c.ExecuteScalar()!;
            c.CommandText="SELECT DISTINCT root FROM change_content_events WHERE root COLLATE NOCASE IN (SELECT value FROM json_each($roots))";var changedRoots=new List<string>();using(var rows=c.ExecuteReader())while(rows.Read())changedRoots.Add(rows.GetString(0));
            token.ThrowIfCancellationRequested();tx.Commit();
            return KeepQuiet(quietKey,version,new ChangeSnapshot(generation,events,gaps){Truncated=truncated,JournalIdentity=identity,ContentChangedRoots=changedRoots});
        },token).ConfigureAwait(false);
    }
}
