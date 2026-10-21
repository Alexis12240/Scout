using Microsoft.Data.Sqlite;
namespace Scout.Core;
internal static class DerivedSourceProof
{
    internal static void Initialize(SqliteConnection db)
    {using var c=db.CreateCommand();c.CommandText="CREATE TABLE IF NOT EXISTS derived_source_proof(path TEXT COLLATE NOCASE PRIMARY KEY,stamp INTEGER,bytes INTEGER,hash TEXT)";c.ExecuteNonQuery();c.CommandText="PRAGMA table_info(derived_source_proof)";bool epoch=false;using(var r=c.ExecuteReader())while(r.Read())epoch|=r.GetString(1)=="epoch";if(!epoch){c.CommandText="ALTER TABLE derived_source_proof ADD COLUMN epoch INTEGER NOT NULL DEFAULT 0";c.ExecuteNonQuery();}DerivedRevision.Initialize(db);}
    internal static void Capture(SqliteConnection db,IndexedDocument doc)
    {
        using var c=db.CreateCommand();c.CommandText="SELECT 1 FROM derived_source_proof WHERE path=$p AND stamp=$s AND bytes=$b AND epoch=$epoch";c.Parameters.AddWithValue("$p",doc.Path);c.Parameters.AddWithValue("$s",doc.Stamp);c.Parameters.AddWithValue("$b",doc.Bytes);c.Parameters.AddWithValue("$epoch",doc.RevisionEpoch);if(c.ExecuteScalar() is not null)return;
        try
        {
            var proof=ContentIdentity.Read(doc.Path,"derived-media-proof-v1",2L*1024*1024*1024,default);if(proof is null||proof.Identity.Stamp!=doc.Stamp||proof.Bytes!=doc.Bytes)return;
            c.CommandText="INSERT INTO derived_source_proof(path,stamp,bytes,hash,epoch) VALUES($p,$s,$b,$hash,$epoch) ON CONFLICT(path) DO UPDATE SET stamp=excluded.stamp,bytes=excluded.bytes,hash=excluded.hash,epoch=excluded.epoch";c.Parameters.AddWithValue("$hash",proof.Hash);c.ExecuteNonQuery();
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){ /* No proof means no move reuse; indexing itself may remain usable. */ }
    }
    internal static bool Matches(SqliteConnection db,string old,IndexedDocument doc,CancellationToken token)
    {
        using var c=db.CreateCommand();c.CommandText="SELECT hash FROM derived_source_proof WHERE path=$p AND stamp=$s AND bytes=$b AND epoch=coalesce((SELECT epoch FROM derived_revision WHERE path=$p),0)";c.Parameters.AddWithValue("$p",old);c.Parameters.AddWithValue("$s",doc.Stamp);c.Parameters.AddWithValue("$b",doc.Bytes);if(c.ExecuteScalar() is not string hash)return false;
        try{return ContentIdentity.Read(doc.Path,"derived-media-proof-v1",2L*1024*1024*1024,token)?.Hash==hash;}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return false;}
    }
}
