namespace Scout.Core;

public sealed record SemanticStageSnapshot(string Id,string Parent,string Stage,string? Dependency,string State,int Checkpoint,string? Error);

public sealed partial class SemanticJobStore
{
    // A source revision is validated before processing. Only the full atomic
    // publication makes the last stage complete. These rows describe replayable
    // progress; they never assert a transaction across two SQLite databases.
    void EnsureStages(Microsoft.Data.Sqlite.SqliteConnection db,string key)
    {
        Exec(db,"""
            INSERT OR IGNORE INTO semantic_work_stage
              SELECT key,'validate',NULL,CASE WHEN state='committed' THEN 'completed' WHEN state='empty' THEN 'skipped' ELSE 'pending' END,0,NULL,$n FROM semantic_job WHERE key=$k;
            INSERT OR IGNORE INTO semantic_work_stage
              SELECT key,'process','validate',CASE WHEN state='committed' THEN 'completed' WHEN state='empty' THEN 'skipped' ELSE 'pending' END,checkpoint,NULL,$n FROM semantic_job WHERE key=$k;
            INSERT OR IGNORE INTO semantic_work_stage
              SELECT key,'publish','process',CASE WHEN state='committed' THEN 'completed' WHEN state='empty' THEN 'skipped' ELSE 'pending' END,CASE WHEN state='committed' THEN checkpoint ELSE 0 END,NULL,$n FROM semantic_job WHERE key=$k;
            """,("$k",key),("$n",Now));
    }
    void ResetStages(Microsoft.Data.Sqlite.SqliteConnection db,string key)=>
        Exec(db,"UPDATE semantic_work_stage SET state='pending',error=NULL,updated_ms=$n WHERE job_key=$k",("$k",key),("$n",Now));
    void BeginStageSave(Microsoft.Data.Sqlite.SqliteConnection db,SemanticJobLease lease,int completed,bool commit)
    {
        using var tx=db.BeginTransaction();EnsureStages(db,lease.Key);
        Exec(db,"UPDATE semantic_work_stage SET state='completed',error=NULL,updated_ms=$n WHERE job_key=$k AND stage='validate'",("$k",lease.Key),("$n",Now));
        Exec(db,"UPDATE semantic_work_stage SET state=$s,error=NULL,updated_ms=$n WHERE job_key=$k AND stage='process'",("$k",lease.Key),("$s",commit?"completed":"running"),("$n",Now));
        if(commit)Exec(db,"UPDATE semantic_work_stage SET state='running',error=NULL,updated_ms=$n WHERE job_key=$k AND stage='publish'",("$k",lease.Key),("$n",Now));
        tx.Commit();
    }
    void CompleteStageSave(Microsoft.Data.Sqlite.SqliteConnection db,SemanticJobLease lease,int completed,bool commit)
    {
        Exec(db,"UPDATE semantic_work_stage SET checkpoint=MAX(checkpoint,$c),updated_ms=$n WHERE job_key=$k AND stage='process'",("$k",lease.Key),("$c",completed),("$n",Now));
        if(commit)Exec(db,"UPDATE semantic_work_stage SET state='completed',checkpoint=$c,error=NULL,updated_ms=$n WHERE job_key=$k AND stage='publish'",("$k",lease.Key),("$c",completed),("$n",Now));
    }
    public IReadOnlyList<SemanticStageSnapshot> Stages(string key)
    {
        lock(gate)
        {
            using var db=Open();using var c=db.CreateCommand();
            c.CommandText="SELECT stage,dependency,state,checkpoint,error FROM semantic_work_stage WHERE job_key=$k ORDER BY CASE stage WHEN 'validate' THEN 0 WHEN 'process' THEN 1 ELSE 2 END";
            c.Parameters.AddWithValue("$k",key);using var rows=c.ExecuteReader();var stages=new List<SemanticStageSnapshot>();
            while(rows.Read())stages.Add(new(key+"/"+rows.GetString(0),key,rows.GetString(0),rows.IsDBNull(1)?null:key+"/"+rows.GetString(1),rows.GetString(2),rows.GetInt32(3),rows.IsDBNull(4)?null:rows.GetString(4)));
            return stages;
        }
    }
}
