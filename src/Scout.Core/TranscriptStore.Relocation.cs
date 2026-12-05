using Microsoft.Data.Sqlite;
namespace Scout.Core;

public sealed partial class TranscriptStore
{
    internal static bool Relocate(string database,string old,IndexedDocument document,Func<bool> current,CancellationToken token,bool completedOnly=false)
    {
        token.ThrowIfCancellationRequested();if(!File.Exists(database)||!current())return false;
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=database,Pooling=false,DefaultTimeout=10}.ToString());db.Open();
        using(var exists=db.CreateCommand())
        {
            exists.CommandText="SELECT 1 FROM sqlite_master WHERE type='table' AND name='transcript_window'";
            if(exists.ExecuteScalar() is null)return false;
        }
        DerivedSourceProof.Initialize(db);InitializeLegacy(db);
        // Cheap preconditions before hashing the original; RelocateVerified re-checks them.
        using(var c=db.CreateCommand())
        {
            c.CommandText="SELECT 1 FROM transcript_window WHERE path=$old AND NOT EXISTS(SELECT 1 FROM transcript_window WHERE path=$new) LIMIT 1";
            c.Parameters.AddWithValue("$old",old);c.Parameters.AddWithValue("$new",document.Path);
            if(c.ExecuteScalar() is null)return false;
        }
        if(!DerivedSourceProof.Matches(db,old,document,token,completedOnly))return false;
        return RelocateVerified(db,old,document,current,token);
    }
    // Only a full-source proof admits production calls to this persistence boundary.
    static bool RelocateVerified(SqliteConnection db,string old,IndexedDocument doc,Func<bool> current,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();using var tx=db.BeginTransaction();using var c=db.CreateCommand();c.Transaction=tx;
        c.Parameters.AddWithValue("$old",old);c.Parameters.AddWithValue("$new",doc.Path);
        c.Parameters.AddWithValue("$stamp",doc.Stamp);c.Parameters.AddWithValue("$bytes",doc.Bytes);
        c.CommandText="""
            SELECT p.epoch FROM derived_source_proof p
            WHERE p.path=$old AND p.stamp=$stamp AND p.bytes=$bytes
              AND p.epoch=coalesce((SELECT epoch FROM derived_revision WHERE path=$old),0)
              AND NOT EXISTS(SELECT 1 FROM transcript_window WHERE path=$new);
            """;
        if(c.ExecuteScalar() is not long oldEpoch||oldEpoch<0||oldEpoch>int.MaxValue)return false;
        c.Parameters.AddWithValue("$previous",Signature(doc with{RevisionEpoch=(int)oldEpoch}));
        c.Parameters.AddWithValue("$signature",Signature(doc));c.Parameters.AddWithValue("$epoch",doc.RevisionEpoch);
        c.CommandText="SELECT 1 FROM transcript_window WHERE path=$old AND signature=$previous AND validated_origin=0 LIMIT 1";
        if(c.ExecuteScalar() is not null)return false;
        if(!current())return false;
        c.CommandText="UPDATE transcript_window SET path=$new,signature=$signature WHERE path=$old AND signature=$previous AND validated_origin=1";
        if(c.ExecuteNonQuery()==0)return false;
        // Destination has no live transcript_window rows; remove any orphaned proof at $new before moving $old.
        c.CommandText="DELETE FROM derived_source_proof WHERE path=$new;UPDATE derived_source_proof SET path=$new,epoch=$epoch WHERE path=$old;DELETE FROM derived_revision WHERE path=$old";c.ExecuteNonQuery();
        DerivedRevision.Mark(db,tx,doc.Path,doc.RevisionEpoch);
        token.ThrowIfCancellationRequested();if(!current())return false;tx.Commit();return true;
    }
}
