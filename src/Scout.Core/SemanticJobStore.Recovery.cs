namespace Scout.Core;

public sealed partial class SemanticJobStore
{
    /// <summary>Repairs an existing queue receipt from caller-verified materialized
    /// output for exactly this revision/profile. Does not create work, encode data,
    /// count invented progress or steal a live job. Replay after a crash is safe.
    /// The predicate must check both source revision/access and actual output.</summary>
    public bool ReconcilePublished(IndexedDocument document,string profile,Func<bool> published,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(document);ArgumentException.ThrowIfNullOrWhiteSpace(profile);ArgumentNullException.ThrowIfNull(published);
        token.ThrowIfCancellationRequested();
        string revision=Revision(document),key=JobKey(document,profile,revision);
        lock(gate)
        {
            using var db=Open();
            // Inspect job existence/state before invoking the caller's multi-store
            // predicate, so missing or active jobs skip redundant index/vector reads.
            string state;
            long until;
            using(var probe=db.CreateCommand())
            {
                probe.CommandText="SELECT state,until_ms FROM semantic_job WHERE key=$k AND revision=$r AND profile=$p";
                probe.Parameters.AddWithValue("$k",key);probe.Parameters.AddWithValue("$r",revision);probe.Parameters.AddWithValue("$p",profile);
                using var row=probe.ExecuteReader();
                if(!row.Read())return false;
                state=row.GetString(0);until=row.GetInt64(1);
            }
            if(state=="running"&&until>Now)return false;
            if(state is not ("pending" or "retry_wait" or "running" or "committed"))return false;
            token.ThrowIfCancellationRequested();
            if(!published())return false;
            if(state=="committed")return true;

            using var tx=db.BeginTransaction();
            using(var read=db.CreateCommand())
            {
                read.Transaction=tx;
                read.CommandText="SELECT state,until_ms FROM semantic_job WHERE key=$k AND revision=$r AND profile=$p";
                read.Parameters.AddWithValue("$k",key);read.Parameters.AddWithValue("$r",revision);read.Parameters.AddWithValue("$p",profile);
                using var row=read.ExecuteReader();
                if(!row.Read())return false;
                state=row.GetString(0);until=row.GetInt64(1);
            }
            if(state=="running"&&until>Now)return false;
            if(state is not ("pending" or "retry_wait" or "running" or "committed"))return false;
            token.ThrowIfCancellationRequested();
            if(!published())return false;
            if(state=="committed"){tx.Commit();return true;}
            Exec(db,"""
                UPDATE semantic_job SET state='committed',owner=NULL,token=NULL,until_ms=0,retry_ms=0,error=NULL,updated_ms=$n
                WHERE key=$k AND revision=$r;
                """,("$n",Now),("$k",key),("$r",revision));
            EnsureStages(db,key);
            Exec(db,"UPDATE semantic_work_stage SET state='completed',error=NULL,updated_ms=$n WHERE job_key=$k",("$n",Now),("$k",key));
            token.ThrowIfCancellationRequested();
            if(!published())return false;
            tx.Commit();return true;
        }
    }
}
