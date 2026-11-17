using Microsoft.Data.Sqlite;

namespace Scout.Core;

public sealed partial class SemanticStore
{
    // Pending vectors are not searchable. Each relocated row needs its actual
    // prepared input, not an inferred title or an ordinal alone.
    int TryRelocatePending(IndexStore index,SemanticMove move,IndexedDocument doc,string profile,int dimension,CancellationToken token,out bool retry)
    {
        retry=false;
        using var db=Open();using var tx=db.BeginTransaction();
        SqliteCommand Command(string sql)
        {
            var c=db.CreateCommand();c.Transaction=tx;c.CommandText=sql;
            c.Parameters.AddWithValue("$old",move.OldPath);c.Parameters.AddWithValue("$new",doc.Path);
            c.Parameters.AddWithValue("$profile",profile);c.Parameters.AddWithValue("$signature",Signature(doc));return c;
        }
        using(var c=Command("SELECT 1 FROM semantic_documents WHERE path=$new UNION ALL SELECT 1 FROM semantic_pending WHERE path=$new"))
            if(c.ExecuteScalar() is not null)return 0;
        if(doc.Characters>ContentReader.MaxTextChars)return 0;
        if(!index.IsMoveCurrent(move,doc)){retry=true;return 0;}
        var body=index.DocumentBodySnapshot(doc);if(body is null){retry=true;return 0;}
        if(body.Length>ContentReader.MaxTextChars)return 0;
        var chunks=SemanticDocumentProcessor.SelectChunks(doc.Path,profile,body);
        string? sourceSignature=null,inputTitle=null;int count=0;
        using(var c=Command("""
            SELECT p.signature,p.ordinal,p.vector,i.input_title,i.text
            FROM semantic_pending p LEFT JOIN semantic_pending_input i
              ON i.path=p.path AND i.signature=p.signature AND i.profile=p.profile AND i.ordinal=p.ordinal
            WHERE p.path=$old AND p.profile=$profile ORDER BY p.signature,p.ordinal
            """))
        using(var rows=c.ExecuteReader())while(rows.Read())
        {
            token.ThrowIfCancellationRequested();
            if(rows.IsDBNull(3)||rows.IsDBNull(4))return 0;
            var signature=rows.GetString(0);int ordinal=rows.GetInt32(1);
            var title=rows.GetString(3);
            if(sourceSignature is not null&&sourceSignature!=signature||inputTitle is not null&&inputTitle!=title)return 0;
            sourceSignature=signature;inputTitle=title;
            if(ordinal<0||ordinal>=chunks.Count||!StringComparer.Ordinal.Equals(rows.GetString(4),chunks[ordinal]))return 0;
            var bytes=(byte[])rows.GetValue(2);if(bytes.Length!=(long)dimension*sizeof(float))return 0;
            var vector=new float[dimension];Buffer.BlockCopy(bytes,0,vector,0,bytes.Length);
            try{_ = SemanticMath.Normalize(vector,dimension);}catch(ArgumentException){return 0;}
            count++;
        }
        if(count==0)return 0;
        if(!index.IsMoveCurrent(move,doc)){retry=true;return 0;}
        token.ThrowIfCancellationRequested();
        using(var c=Command("""
            INSERT INTO semantic_pending(path,signature,profile,ordinal,vector)
              SELECT $new,$signature,profile,ordinal,vector FROM semantic_pending WHERE path=$old AND profile=$profile;
            INSERT INTO semantic_pending_input(path,signature,profile,ordinal,input_title,text)
              SELECT $new,$signature,profile,ordinal,input_title,text FROM semantic_pending_input WHERE path=$old AND profile=$profile;
            DELETE FROM semantic_pending WHERE path=$old AND profile=$profile;
            """))c.ExecuteNonQuery();
        token.ThrowIfCancellationRequested();
        if(!index.IsMoveCurrent(move,doc)){retry=true;return 0;}
        tx.Commit();return count;
    }
}
