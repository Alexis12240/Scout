using Microsoft.Data.Sqlite;
namespace Scout.Core;

/// <summary>Explicit test/platform boundary. Production uses the opened Windows
/// handle's identity, change time and USN; no timestamp-only fallback is trusted.</summary>
public interface IContentRevisionObserver {string? Observe(FileStream source);}
public sealed record IntegrityRecoveryProgress(bool Active,int Roots,long Checked,long Invalidated,long Preserved,int Pages);
public sealed partial class IndexStore
{
    readonly IContentRevisionObserver? revisionObserver;
    volatile IntegrityRecoveryProgress integrityProgress=new(false,0,0,0,0,0);
    public IntegrityRecoveryProgress IntegrityRecovery=>integrityProgress;
    static void InitializeIntegrityRecovery(SqliteConnection db,SqliteTransaction tx)
    {
        using var c=db.CreateCommand();c.Transaction=tx;c.CommandText="""
            CREATE TABLE IF NOT EXISTS catalog_source_revision(path TEXT PRIMARY KEY COLLATE NOCASE,stamp INTEGER,bytes INTEGER,epoch INTEGER,token TEXT);
            CREATE TABLE IF NOT EXISTS catalog_integrity_recovery(root TEXT PRIMARY KEY COLLATE NOCASE,journal TEXT NOT NULL,generation INTEGER NOT NULL,last_path TEXT NOT NULL,state TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS catalog_integrity_history(path TEXT COLLATE NOCASE,epoch INTEGER,stamp INTEGER,bytes INTEGER,body TEXT,body_version INTEGER,PRIMARY KEY(path,epoch));
            """;c.ExecuteNonQuery();
    }
    string? ObserveRevision(FileStream source)
    {
        if(revisionObserver is not null)return revisionObserver.Observe(source);
        if(!OperatingSystem.IsWindows())return null;
        var identity=FileIdentity.Read(source.SafeFileHandle);
        return identity is null?null:WindowsHashSource.Revision(source.SafeFileHandle,identity);
    }
    string? ObservePathRevision(string path)
    {
        try
        {
            if(!CanAccessPath(path))return null;
            if(revisionObserver is null){using var locked=WindowsHashSource.Open(path);return locked?.Revision();}
            if((File.GetAttributes(path)&(FileAttributes.Offline|FileAttributes.ReparsePoint|(FileAttributes)0x400000|(FileAttributes)0x40000))!=0)return null;
            using var source=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);return ObserveRevision(source);
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException){return null;}
    }
    void SaveObservedRevision(SqliteConnection db,SqliteTransaction tx,IndexedDocument doc,FileStream source)
    {
        var observed=ObserveRevision(source);using var c=db.CreateCommand();c.Transaction=tx;
        c.CommandText="INSERT INTO catalog_source_revision VALUES($p,$s,$b,$e,$t) ON CONFLICT(path) DO UPDATE SET stamp=excluded.stamp,bytes=excluded.bytes,epoch=excluded.epoch,token=excluded.token";
        c.Parameters.AddWithValue("$p",doc.Path);c.Parameters.AddWithValue("$s",doc.Stamp);c.Parameters.AddWithValue("$b",doc.Bytes);c.Parameters.AddWithValue("$e",doc.RevisionEpoch);c.Parameters.AddWithValue("$t",(object?)observed??DBNull.Value);c.ExecuteNonQuery();
    }
    sealed record RecoveryFile(string Path,long Stamp,long Bytes,int Epoch,string? Token);
    public async Task PrepareGapRecoveryAsync(ChangeSnapshot changes,IReadOnlyList<string> roots,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        var gaps=changes.Gaps.Where(g=>g.IntegrityGeneration>0).ToDictionary(g=>g.Root,g=>g.IntegrityGeneration,StringComparer.OrdinalIgnoreCase);
        foreach(string root in changes.ContentChangedRoots)gaps[root]=Math.Max(gaps.GetValueOrDefault(root),changes.Generation);
        var force=changes.Gaps.Where(g=>g.RevisionDomainChanged).Select(g=>g.Root).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selected=roots.Distinct(StringComparer.OrdinalIgnoreCase).Where(gaps.ContainsKey).ToArray();
        if(selected.Length==0)return;
        long examined=0,invalidated=0,preserved=0;int pages=0;
        var graph=new DurableWorkGraph(WorkGraphPath);string source="integrity-recovery/"+Guid.NewGuid().ToString("N");
        integrityProgress=new(true,selected.Length,0,0,0,0);
        try
        {
            foreach(string root in selected)
            {
                bool complete=false;
                while(!complete)
                {
                    using var turn=await DomainWorkTurn.EnterAsync(graph,WorkDispatchRoute.Maintenance,source,"maintenance.integrity",token,BackendWorkKind.Discovery).ConfigureAwait(false);
                    await Task.Run(()=>
                    {
                        token.ThrowIfCancellationRequested();string after="";
                        using(var db=Open())using(var c=db.CreateCommand())
                        {
                            c.CommandText="SELECT generation,last_path,state FROM catalog_integrity_recovery WHERE root=$r AND journal=$j";
                            c.Parameters.AddWithValue("$r",root);c.Parameters.AddWithValue("$j",changes.JournalIdentity);c.Parameters.AddWithValue("$g",gaps[root]);
                            using var row=c.ExecuteReader();if(row.Read()){if(row.GetInt64(0)>gaps[root]){complete=true;return;}if(row.GetInt64(0)==gaps[root]){after=row.GetString(1);if(row.GetString(2)=="complete"){complete=true;return;}}}
                        }
                        var batch=new List<RecoveryFile>();
                        using(var db=Open())using(var c=db.CreateCommand())
                        {
                            c.CommandText="""
                                SELECT f.path,f.stamp,f.bytes,f.content_epoch,CASE WHEN s.stamp=f.stamp AND s.bytes=f.bytes AND s.epoch=f.content_epoch THEN s.token END
                                FROM files f LEFT JOIN catalog_source_revision s ON s.path=f.path
                                WHERE f.root=$r AND f.path COLLATE NOCASE>$after COLLATE NOCASE ORDER BY f.path COLLATE NOCASE LIMIT 128
                                """;
                            c.Parameters.AddWithValue("$r",root);c.Parameters.AddWithValue("$after",after);using var rows=c.ExecuteReader();
                            while(rows.Read())batch.Add(new(rows.GetString(0),rows.GetInt64(1),rows.GetInt64(2),rows.GetInt32(3),rows.IsDBNull(4)?null:rows.GetString(4)));
                        }
                        // Only observe a revision when it can preserve existing content. Missing
                        // markers and changed journal domains require invalidation regardless
                        // of current metadata; opening those paths adds no safety.
                        // Metadata only. Never read or hash document bodies here.
                        var observations=batch.Select(file=>{token.ThrowIfCancellationRequested();return(File:file,Token:force.Contains(root)||file.Token is null?null:ObservePathRevision(file.Path));}).ToArray();
                        string hashes=ContentIdentity.CheckpointDatabase(new SqliteConnectionStringBuilder(connectionString).DataSource);
                        if(File.Exists(hashes))new ResumableFileHashStore(hashes).InvalidateRevisions(observations.Where(o=>force.Contains(root)||o.File.Token is null||o.File.Token!=o.Token).Select(o=>o.File.Path).ToArray(),token);
                        long batchExamined=0,batchInvalidated=0,batchPreserved=0;
                        writer.Wait(token);
                        try
                        {
                            using var db=Open();using var tx=db.BeginTransaction();using var c=db.CreateCommand();c.Transaction=tx;
                            // Recheck after metadata IO: another owner may have committed
                            // a newer generation or advanced this cursor while we waited.
                            c.CommandText="SELECT generation,last_path,state FROM catalog_integrity_recovery WHERE root=$r AND journal=$j";
                            c.Parameters.AddWithValue("$r",root);c.Parameters.AddWithValue("$j",changes.JournalIdentity);
                            using(var receipt=c.ExecuteReader())if(receipt.Read())
                            {
                                long generation=receipt.GetInt64(0);
                                if(generation>gaps[root]){complete=true;return;}
                                if(generation==gaps[root]&&(receipt.GetString(2)=="complete"||!string.Equals(receipt.GetString(1),after,StringComparison.OrdinalIgnoreCase)))
                                {complete=receipt.GetString(2)=="complete";return;}
                            }
                            foreach(var observed in observations)
                            {
                                token.ThrowIfCancellationRequested();var file=observed.File;batchExamined++;
                                if(!force.Contains(root)&&file.Token is not null&&file.Token==observed.Token){batchPreserved++;continue;}
                                c.Parameters.Clear();c.Parameters.AddWithValue("$p",file.Path);c.Parameters.AddWithValue("$s",file.Stamp);c.Parameters.AddWithValue("$b",file.Bytes);c.Parameters.AddWithValue("$e",file.Epoch);
                                c.CommandText="""
                                    INSERT OR IGNORE INTO catalog_integrity_history SELECT path,content_epoch,stamp,bytes,body,body_version FROM files WHERE path=$p AND stamp=$s AND bytes=$b AND content_epoch=$e;
                                    UPDATE files SET content_epoch=content_epoch+1,body='',body_stamp=-1,body_version=0 WHERE path=$p AND stamp=$s AND bytes=$b AND content_epoch=$e;
                                    """;c.ExecuteNonQuery();
                                c.CommandText="SELECT changes()";bool changed=Convert.ToInt64(c.ExecuteScalar())>0;
                                if(changed)
                                {
                                    batchInvalidated++;c.CommandText="DELETE FROM catalog_extraction WHERE path=$p;DELETE FROM catalog_source_revision WHERE path=$p;DELETE FROM catalog_revision_content WHERE revision_id IN (SELECT revision_id FROM catalog_location WHERE path=$p)";c.ExecuteNonQuery();
                                }
                            }
                            token.ThrowIfCancellationRequested();c.Parameters.Clear();c.CommandText="INSERT INTO catalog_integrity_recovery VALUES($r,$j,$g,$p,$s) ON CONFLICT(root) DO UPDATE SET journal=excluded.journal,generation=excluded.generation,last_path=excluded.last_path,state=excluded.state";
                            c.Parameters.AddWithValue("$r",root);c.Parameters.AddWithValue("$j",changes.JournalIdentity);c.Parameters.AddWithValue("$g",gaps[root]);c.Parameters.AddWithValue("$p",batch.Count==0?after:batch[^1].Path);c.Parameters.AddWithValue("$s",batch.Count<128?"complete":"running");c.ExecuteNonQuery();tx.Commit();complete=batch.Count<128;examined+=batchExamined;invalidated+=batchInvalidated;preserved+=batchPreserved;pages++;
                        }
                        finally{writer.Release();}
                        integrityProgress=new(true,selected.Length,examined,invalidated,preserved,pages);
                    },token).ConfigureAwait(false);
                }
            }
        }
        catch(SqliteException)when(token.IsCancellationRequested){throw new OperationCanceledException(token);}
        finally{integrityProgress=new(false,selected.Length,examined,invalidated,preserved,pages);}
    }
}
