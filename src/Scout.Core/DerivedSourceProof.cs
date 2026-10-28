using Microsoft.Data.Sqlite;
namespace Scout.Core;

/// <summary>A full-source proof prepared outside checkpoint locks. Immutable and
/// revision-bound; only the proof reader can create it. Null means no move reuse.</summary>
public sealed class PreparedSourceProof
{
    internal PreparedSourceProof(IndexedDocument document, string hash)
    { Document = document; Hash = hash; }
    internal IndexedDocument Document { get; }
    internal string Hash { get; }
}

internal static class DerivedSourceProof
{
    internal static void Initialize(SqliteConnection db)
    {using var c=db.CreateCommand();c.CommandText="CREATE TABLE IF NOT EXISTS derived_source_proof(path TEXT COLLATE NOCASE PRIMARY KEY,stamp INTEGER,bytes INTEGER,hash TEXT)";c.ExecuteNonQuery();c.CommandText="PRAGMA table_info(derived_source_proof)";bool epoch=false;using(var r=c.ExecuteReader())while(r.Read())epoch|=r.GetString(1)=="epoch";if(!epoch){c.CommandText="ALTER TABLE derived_source_proof ADD COLUMN epoch INTEGER NOT NULL DEFAULT 0";c.ExecuteNonQuery();}DerivedRevision.Initialize(db);}
    internal static PreparedSourceProof? Prepare(SqliteConnection db,IndexedDocument doc,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var c=db.CreateCommand();c.CommandText="SELECT hash FROM derived_source_proof WHERE path=$p AND stamp=$s AND bytes=$b AND epoch=$epoch";c.Parameters.AddWithValue("$p",doc.Path);c.Parameters.AddWithValue("$s",doc.Stamp);c.Parameters.AddWithValue("$b",doc.Bytes);c.Parameters.AddWithValue("$epoch",doc.RevisionEpoch);
        using var cancellation=token.Register(c.Cancel);
        if(c.ExecuteScalar() is string saved && saved.Length==64 && saved.All(Uri.IsHexDigit))return new(doc,saved);
        try
        {
            var proof=ContentIdentity.Read(doc.Path,"derived-media-proof-v1",long.MaxValue,token,ContentIdentity.CheckpointDatabase(db.DataSource));
            token.ThrowIfCancellationRequested();
            return proof is null||proof.Identity.Stamp!=doc.Stamp||proof.Bytes!=doc.Bytes?null:new(doc,proof.Hash);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){ return null; }
    }
    // SQL only: never open/hash the original while a job fence or transaction is held.
    internal static void Persist(SqliteConnection db,SqliteTransaction tx,IndexedDocument doc,PreparedSourceProof? proof)
    {
        if(proof is null)return;
        var bound=proof.Document;
        if(!string.Equals(bound.Path,doc.Path,StringComparison.OrdinalIgnoreCase)||bound.Stamp!=doc.Stamp||bound.Bytes!=doc.Bytes||bound.RevisionEpoch!=doc.RevisionEpoch)
            throw new InvalidOperationException("La prueba de contenido pertenece a otra revisión.");
        using var c=db.CreateCommand();c.Transaction=tx;
        c.CommandText="INSERT INTO derived_source_proof(path,stamp,bytes,hash,epoch) VALUES($p,$s,$b,$hash,$epoch) ON CONFLICT(path) DO UPDATE SET stamp=excluded.stamp,bytes=excluded.bytes,hash=excluded.hash,epoch=excluded.epoch";
        c.Parameters.AddWithValue("$p",doc.Path);c.Parameters.AddWithValue("$s",doc.Stamp);c.Parameters.AddWithValue("$b",doc.Bytes);c.Parameters.AddWithValue("$epoch",doc.RevisionEpoch);c.Parameters.AddWithValue("$hash",proof.Hash);c.ExecuteNonQuery();
    }
    internal static bool Matches(SqliteConnection db,string old,IndexedDocument doc,CancellationToken token,bool completedOnly=false)
    {
        using var c=db.CreateCommand();c.CommandText="SELECT hash FROM derived_source_proof WHERE path=$p AND stamp=$s AND bytes=$b AND epoch=coalesce((SELECT epoch FROM derived_revision WHERE path=$p),0)";c.Parameters.AddWithValue("$p",old);c.Parameters.AddWithValue("$s",doc.Stamp);c.Parameters.AddWithValue("$b",doc.Bytes);if(c.ExecuteScalar() is not string hash)return false;
        try{return ContentIdentity.Read(doc.Path,"derived-media-proof-v1",long.MaxValue,token,ContentIdentity.CheckpointDatabase(db.DataSource),completedOnly)?.Hash==hash;}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return false;}
    }
}
