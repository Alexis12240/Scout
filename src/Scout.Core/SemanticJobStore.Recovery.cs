using Microsoft.Data.Sqlite;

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

    /// <summary>Boundedly retires older pending, retry_wait, or expired running jobs when a
    /// newer revision exists for the same (path, profile). Safe to run periodically alongside
    /// active workers; never retires a live lease or crosses profiles.</summary>
    public int RetireSupersededPending(int batchLimit = 2000, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchLimit, 1);
        token.ThrowIfCancellationRequested();
        long nowMs = Now;
        List<string> keys;
        using var db = Open();
        using (var find = db.CreateCommand())
        {
            find.CommandText = """
                SELECT old.key
                FROM semantic_job old
                WHERE (old.state IN ('pending', 'retry_wait') OR (old.state = 'running' AND old.until_ms <= $n))
                  AND EXISTS (
                    SELECT 1 FROM semantic_job newer
                    WHERE newer.path COLLATE NOCASE = old.path COLLATE NOCASE
                      AND newer.profile = old.profile
                      AND newer.key <> old.key
                      AND newer.state IN ('pending', 'retry_wait', 'running', 'committed', 'empty')
                      AND (
                          newer.created_ms > old.created_ms
                          OR (newer.created_ms = old.created_ms AND newer.rowid > old.rowid)
                      )
                  )
                LIMIT $limit
                """;
            find.Parameters.AddWithValue("$n", nowMs);
            find.Parameters.AddWithValue("$limit", batchLimit);
            using var reg = token.Register(find.Cancel);
            using var rows = find.ExecuteReader();
            keys = new List<string>();
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                keys.Add(rows.GetString(0));
            }
        }
        if (keys.Count == 0)
        {
            return 0;
        }
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            long applyMs = Now;
            using var tx = db.BeginTransaction(deferred: false);
            using var retireJob = db.CreateCommand();
            retireJob.Transaction = tx;
            retireJob.CommandText = """
                UPDATE semantic_job
                SET state = 'superseded',
                    error = 'superseded_revision',
                    owner = NULL,
                    token = NULL,
                    until_ms = 0,
                    retry_ms = 0,
                    updated_ms = $n
                WHERE key = $k
                  AND (state IN ('pending', 'retry_wait') OR (state = 'running' AND until_ms <= $n))
                  AND EXISTS (
                    SELECT 1 FROM semantic_job newer
                    WHERE newer.path COLLATE NOCASE = semantic_job.path COLLATE NOCASE
                      AND newer.profile = semantic_job.profile
                      AND newer.key <> semantic_job.key
                      AND newer.state IN ('pending', 'retry_wait', 'running', 'committed', 'empty')
                      AND (
                          newer.created_ms > semantic_job.created_ms
                          OR (newer.created_ms = semantic_job.created_ms AND newer.rowid > semantic_job.rowid)
                      )
                  )
                """;
            var keyParam = retireJob.Parameters.Add("$k", SqliteType.Text);
            retireJob.Parameters.AddWithValue("$n", applyMs);

            using var retireStage = db.CreateCommand();
            retireStage.Transaction = tx;
            retireStage.CommandText = """
                UPDATE semantic_work_stage
                SET state = 'superseded', error = 'superseded_revision', updated_ms = $n
                WHERE job_key = $k AND state NOT IN ('completed', 'skipped')
                """;
            var stageKeyParam = retireStage.Parameters.Add("$k", SqliteType.Text);
            retireStage.Parameters.AddWithValue("$n", applyMs);

            int retired = 0;
            foreach (string key in keys)
            {
                token.ThrowIfCancellationRequested();
                keyParam.Value = key;
                if (retireJob.ExecuteNonQuery() == 1)
                {
                    retired++;
                    stageKeyParam.Value = key;
                    retireStage.ExecuteNonQuery();
                }
            }
            tx.Commit();
            return retired;
        }
    }

    /// <summary>Boundedly retires pending, retry_wait, or expired running jobs that belong to
    /// historical profiles outside <paramref name="activeProfiles"/>. Never touches committed
    /// jobs, live running leases, or any vector database.</summary>
    public int RetireInactiveProfilePending(IReadOnlyList<string> activeProfiles, int batchLimit = 2000, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(activeProfiles);
        ArgumentOutOfRangeException.ThrowIfLessThan(batchLimit, 1);
        token.ThrowIfCancellationRequested();
        var exact = activeProfiles
            .Where(static p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (exact.Length == 0)
        {
            return 0;
        }

        string placeholders = string.Join(", ", Enumerable.Range(0, exact.Length).Select(static i => $"$p{i}"));
        long nowMs = Now;
        List<string> keys;
        using var db = Open();
        using (var find = db.CreateCommand())
        {
            find.CommandText = $"""
                SELECT key
                FROM semantic_job
                WHERE profile NOT IN ({placeholders})
                  AND (state IN ('pending', 'retry_wait') OR (state = 'running' AND until_ms <= $n))
                LIMIT $limit
                """;
            find.Parameters.AddWithValue("$n", nowMs);
            find.Parameters.AddWithValue("$limit", batchLimit);
            for (int i = 0; i < exact.Length; i++)
            {
                find.Parameters.AddWithValue($"$p{i}", exact[i]);
            }
            using var reg = token.Register(find.Cancel);
            using var rows = find.ExecuteReader();
            keys = new List<string>();
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                keys.Add(rows.GetString(0));
            }
        }
        if (keys.Count == 0)
        {
            return 0;
        }
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            long applyMs = Now;
            using var tx = db.BeginTransaction(deferred: false);
            using var retireJob = db.CreateCommand();
            retireJob.Transaction = tx;
            retireJob.CommandText = $"""
                UPDATE semantic_job
                SET state = 'superseded',
                    error = 'superseded_profile',
                    owner = NULL,
                    token = NULL,
                    until_ms = 0,
                    retry_ms = 0,
                    updated_ms = $n
                WHERE key = $k
                  AND profile NOT IN ({placeholders})
                  AND (state IN ('pending', 'retry_wait') OR (state = 'running' AND until_ms <= $n))
                """;
            var keyParam = retireJob.Parameters.Add("$k", SqliteType.Text);
            retireJob.Parameters.AddWithValue("$n", applyMs);
            for (int i = 0; i < exact.Length; i++)
            {
                retireJob.Parameters.AddWithValue($"$p{i}", exact[i]);
            }

            using var retireStage = db.CreateCommand();
            retireStage.Transaction = tx;
            retireStage.CommandText = """
                UPDATE semantic_work_stage
                SET state = 'superseded', error = 'superseded_profile', updated_ms = $n
                WHERE job_key = $k AND state NOT IN ('completed', 'skipped')
                """;
            var stageKeyParam = retireStage.Parameters.Add("$k", SqliteType.Text);
            retireStage.Parameters.AddWithValue("$n", applyMs);

            int retired = 0;
            foreach (string key in keys)
            {
                token.ThrowIfCancellationRequested();
                keyParam.Value = key;
                if (retireJob.ExecuteNonQuery() == 1)
                {
                    retired++;
                    stageKeyParam.Value = key;
                    retireStage.ExecuteNonQuery();
                }
            }
            tx.Commit();
            return retired;
        }
    }
}
