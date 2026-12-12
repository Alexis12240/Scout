using Microsoft.Data.Sqlite;
using System.Text.Json;
namespace Scout.Core;

public enum MaterializationState { Unsupported, Obsolete, Present, Missing }
public sealed record MaterializationEvidence(MaterializationState State,string Stage);
public interface IWorkRecoveryStore
{
    MaterializationEvidence Inspect(WorkBinding binding,CancellationToken token);
    bool IsCurrent(WorkBinding binding);
}
public sealed record WorkRecoveryResult(int Inspected,int Repaired,int Reopened,int Deferred,bool SweepComplete);

/// <summary>Bounded recovery sweep with a durable per-profile cursor. Inspection is
/// outside graph transactions; publication still requires a current fenced claim.
/// No outer admission is held while claiming a stage's actual reservation.</summary>
public sealed class WorkRecoveryCoordinator(DurableWorkGraph graph)
{
    public WorkRecoveryResult Run(string profile,IWorkRecoveryStore store,WorkBudget budget,int limit=128,CancellationToken token=default)
        =>RunCore(profile,store,budget,limit,token,false);
    public WorkRecoveryResult RunFamily(string family,IWorkRecoveryStore store,WorkBudget budget,int limit=128,CancellationToken token=default)
        =>RunCore(family,store,budget,limit,token,true);
    WorkRecoveryResult RunCore(string selector,IWorkRecoveryStore store,WorkBudget budget,int limit,CancellationToken token,bool family)
    {
        ArgumentNullException.ThrowIfNull(store);
        var page=graph.RecoveryPage(selector,limit,token,family);
        int repaired=0,reopened=0,deferred=0,sinceCursorSave=0;
        string? lastCompleted=null;
        try
        {
            foreach(var binding in page)
            {
                token.ThrowIfCancellationRequested();
                var evidence=store.Inspect(binding,token);
                if(evidence.State is MaterializationState.Present or MaterializationState.Missing)
                {
                    var result=graph.RecoverMaterialization(binding.Source,evidence.Stage,evidence.State==MaterializationState.Present,
                        ()=>store.IsCurrent(binding),budget,token);
                    if(result==1)repaired++;else if(result==2)reopened++;else deferred++;
                }
                // Batch durable cursor advancement (every 32 items or completion) because
                // every graph recovery step is idempotent; crash replays at most 31 items.
                lastCompleted=binding.Source;
                if(++sinceCursorSave>=32)
                {
                    graph.SaveRecoveryCursor(selector,lastCompleted,family);
                    lastCompleted=null;
                    sinceCursorSave=0;
                }
            }
        }
        finally
        {
            if(lastCompleted is not null)graph.SaveRecoveryCursor(selector,lastCompleted,family);
        }
        bool complete=page.Count<limit;
        if(complete)graph.SaveRecoveryCursor(selector,"",family);
        return new(page.Count,repaired,reopened,deferred,complete);
    }
}

public sealed partial class DurableWorkGraph
{
    void InitializeRecovery(SqliteConnection db)
    {
        Execute(db,"CREATE TABLE IF NOT EXISTS work_recovery_cursor(profile TEXT PRIMARY KEY,source TEXT NOT NULL); CREATE TABLE IF NOT EXISTS work_recovery_family_cursor(profile TEXT PRIMARY KEY,source TEXT NOT NULL); CREATE INDEX IF NOT EXISTS work_node_source_stage ON work_node(source,stage); CREATE INDEX IF NOT EXISTS work_source_profile_source ON work_source(profile,source)");
    }
    internal IReadOnlyList<WorkBinding> RecoveryPage(string profile,int limit,CancellationToken token,bool family=false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);if(limit<1||limit>1024)throw new ArgumentOutOfRangeException(nameof(limit));
        token.ThrowIfCancellationRequested();
        using var db=Open();using var c=db.CreateCommand();
        string cursor=family?"work_recovery_family_cursor":"work_recovery_cursor";
        string selector=family?"EXISTS(SELECT 1 FROM work_node n JOIN work_schedule w ON w.node=n.id WHERE n.source=s.source AND w.family=$profile)":"s.profile=$profile";
        c.CommandText=$"SELECT s.source,s.path,s.title,s.root,s.stamp,s.bytes,s.epoch,s.document,s.profile,s.content_version,s.characters FROM work_source s WHERE {selector} AND s.source>coalesce((SELECT source FROM {cursor} WHERE profile=$profile),'') ORDER BY s.source LIMIT $limit";
        c.Parameters.AddWithValue("$profile",profile);c.Parameters.AddWithValue("$limit",limit);using var cancellation=token.Register(c.Cancel);using var r=c.ExecuteReader();var result=new List<WorkBinding>();
        while(r.Read()){token.ThrowIfCancellationRequested();var doc=ReadBoundDocument(r,1,2,3,4,5,6,7,9,10);result.Add(new(r.GetString(0),doc,r.GetString(8)));}
        return result;
    }
    internal void SaveRecoveryCursor(string profile,string source,bool family=false)
    {
        using var db=Open();string table=family?"work_recovery_family_cursor":"work_recovery_cursor";Execute(db,$"INSERT INTO {table} VALUES($p,$s) ON CONFLICT(profile) DO UPDATE SET source=excluded.source",("$p",profile),("$s",source));
    }
    // 0=deferred/no change, 1=receipts recovered, 2=missing output reopened.
    public int RecoverMaterialization(string source,string stage,bool present,Func<bool> current,WorkBudget budget,CancellationToken token=default)
    {
        if(stage is not ("embedding" or "media" or "extract"))throw new ArgumentException("Etapa materializada no soportada.",nameof(stage));
        token.ThrowIfCancellationRequested();if(!current())return 0;
        string id=source+"/"+stage;
        for(int attempt=0;;attempt++)
        {
            try
            {
                if(!present)return TryInvalidateMaterialization(id)?2:0;
                bool repaired=false;
                foreach(string node in new[]{id,source+"/publish"})
                {
                    token.ThrowIfCancellationRequested();if(Completed(node))continue;
                    var claim=ClaimScheduled(node,budget,token);if(claim is null)continue;
                    try{Complete(claim,"recovered-materialization",current);repaired=true;}
                    catch{try{Yield(claim,"recovery-interrupted",TimeSpan.Zero);}catch(SemanticSourceChangedException){}throw;}
                }
                return repaired?1:0;
            }
            catch(Exception error)when(attempt<3&&IsTransientBusy(error))
            {
                token.ThrowIfCancellationRequested();
                Thread.Sleep(50*(attempt+1));
            }
        }
    }

    public int RecoverMaterializedBatch(IReadOnlyList<string> sources, string stage, CancellationToken token = default)
    {
        if (stage is not ("embedding" or "media" or "extract")) throw new ArgumentException("Etapa materializada no soportada.", nameof(stage));
        if (sources.Count == 0) return 0;
        token.ThrowIfCancellationRequested();
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                int repaired = 0;
                long now = Now;
                var touched = new List<string>();
                using var db = Open();
                using var tx = db.BeginTransaction(deferred: false);
                using var outbox = db.CreateCommand();
                outbox.Transaction = tx;
                outbox.CommandText = "INSERT INTO work_outbox VALUES($id,'recovered-materialization',$now) ON CONFLICT(node) DO UPDATE SET receipt=excluded.receipt,confirmed=excluded.confirmed";
                var outId = outbox.Parameters.Add("$id", SqliteType.Text);
                outbox.Parameters.AddWithValue("$now", now);
                outbox.Prepare();

                using var recover = db.CreateCommand();
                recover.Transaction = tx;
                recover.CommandText = """
                    UPDATE work_node
                    SET state='completed',owner=NULL,lease_until=0,error=NULL,updated_ms=$now
                    WHERE id=$id AND attempts<$maxAttempts
                      AND ((state IN ('ready','retry') AND retry_at<=$now) OR (state='running' AND lease_until<$now))
                      AND NOT EXISTS(
                        SELECT 1 FROM work_edge e LEFT JOIN work_node d ON d.id=e.dependency
                        WHERE e.node=$id AND (d.state IS NULL OR d.state!='completed'))
                    """;
                var recId = recover.Parameters.Add("$id", SqliteType.Text);
                recover.Parameters.AddWithValue("$now", now);
                recover.Parameters.AddWithValue("$maxAttempts", MaxFailedAttempts);
                recover.Prepare();

                foreach (string source in sources)
                {
                    if (string.IsNullOrEmpty(source)) continue;
                    token.ThrowIfCancellationRequested();
                    bool sourceRepaired = false;
                    foreach (string nodeId in new[] { source + "/" + stage, source + "/publish" })
                    {
                        recId.Value = nodeId;
                        if (recover.ExecuteNonQuery() > 0)
                        {
                            outId.Value = nodeId;
                            outbox.ExecuteNonQuery();
                            touched.Add(nodeId);
                            sourceRepaired = true;
                        }
                    }
                    if (sourceRepaired) repaired++;
                }
                tx.Commit();
                foreach (string id in touched) Changes.Touch(id);
                if (touched.Count > 0) MaybeRunPeriodicMaintenance();
                return repaired;
            }
            catch (Exception error) when (attempt < 3 && IsTransientBusy(error))
            {
                token.ThrowIfCancellationRequested();
                Thread.Sleep(50 * (attempt + 1));
            }
        }
    }
    public bool TryInvalidateMaterialization(string id)
    {
        using var db=Open();using var tx=db.BeginTransaction();
        using var c=db.CreateCommand();c.CommandText="WITH RECURSIVE affected(id) AS (SELECT $id UNION SELECT e.node FROM work_edge e JOIN affected a ON e.dependency=a.id) SELECT count(*) FROM work_node WHERE id IN affected AND state='running' AND lease_until>=$now";
        c.Parameters.AddWithValue("$id",id);c.Parameters.AddWithValue("$now",Now);if(Convert.ToInt32(c.ExecuteScalar())>0)return false;
        int changed=Execute(db,"""
            WITH RECURSIVE affected(id) AS (SELECT $id UNION SELECT e.node FROM work_edge e JOIN affected a ON e.dependency=a.id)
            UPDATE work_node SET state='ready',owner=NULL,retry_at=0,attempts=0 WHERE id IN affected AND state='completed';
            """,("$id",id));
        if(changed>0)
        {
            Execute(db,"""
                WITH RECURSIVE affected(id) AS (SELECT $id UNION SELECT e.node FROM work_edge e JOIN affected a ON e.dependency=a.id)
                UPDATE work_schedule SET queued_at=$now WHERE node IN affected;
                WITH RECURSIVE affected(id) AS (SELECT $id UNION SELECT e.node FROM work_edge e JOIN affected a ON e.dependency=a.id)
                DELETE FROM work_outbox WHERE node IN affected;
                """,("$id",id),("$now",Now));
        }
        tx.Commit();if(changed>0)Changes.Touch(id);return changed>0;
    }
}
