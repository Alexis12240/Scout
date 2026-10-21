using Microsoft.Data.Sqlite;
namespace Scout.Core;

public static class DerivedMediaRelocation
{
    public static int Relocate(IndexStore index,string mediaDatabase,CancellationToken token=default)
    {
        var moves=index.SemanticMoves(token);if(moves.Count==0)return 0;
        var live=index.MediaDocuments().ToDictionary(d=>d.Path,StringComparer.OrdinalIgnoreCase);int relocated=0;
        foreach(var move in moves.GroupBy(m=>m.NewPath,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()==1).Select(g=>g.Single()))
        {
            token.ThrowIfCancellationRequested();if(live.ContainsKey(move.OldPath)||!live.TryGetValue(move.NewPath,out var doc))continue;
            bool Current()=>index.IsMoveCurrent(move,doc,media:true);
            if(!Current())continue;
            if(Move(index.PdfTextPath,"pdf_sources",["pdf_pages","pdf_page_ocr","derived_source_proof","derived_revision"],move.OldPath,doc,Current,token))relocated++;
            if(Move(mediaDatabase,"media_documents",["media_units","pdf_progress","media_timeline","derived_source_proof","derived_revision"],move.OldPath,doc,Current,token))relocated++;
        }
        return relocated;
    }
    static bool Move(string database,string parent,string[] children,string old,IndexedDocument doc,Func<bool> current,CancellationToken token)
    {
        if(!File.Exists(database))return false;
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=database,Pooling=false}.ToString());db.Open();
        DerivedSourceProof.Initialize(db);if(!DerivedSourceProof.Matches(db,old,doc,token))return false;using var tx=db.BeginTransaction();
        using var c=db.CreateCommand();c.Transaction=tx;c.Parameters.AddWithValue("$old",old);c.Parameters.AddWithValue("$new",doc.Path);c.Parameters.AddWithValue("$stamp",doc.Stamp);c.Parameters.AddWithValue("$bytes",doc.Bytes);
        c.CommandText=$"SELECT 1 FROM {parent} WHERE path=$old AND stamp=$stamp AND bytes=$bytes AND NOT EXISTS(SELECT 1 FROM {parent} WHERE path=$new)";if(c.ExecuteScalar() is null)return false;
        if(!current())return false;
        foreach(string table in children)
        {
            token.ThrowIfCancellationRequested();c.CommandText="SELECT 1 FROM sqlite_master WHERE type='table' AND name=$table";c.Parameters.AddWithValue("$table",table);bool exists=c.ExecuteScalar() is not null;c.Parameters.RemoveAt("$table");if(!exists)continue;
            c.CommandText=$"UPDATE {table} SET path=$new WHERE path=$old";c.ExecuteNonQuery();
        }
        c.CommandText="UPDATE derived_revision SET epoch=$epoch WHERE path=$new;UPDATE derived_source_proof SET epoch=$epoch WHERE path=$new";c.Parameters.AddWithValue("$epoch",doc.RevisionEpoch);c.ExecuteNonQuery();
        c.CommandText=$"UPDATE {parent} SET path=$new,title=$title,root=$root WHERE path=$old";c.Parameters.AddWithValue("$title",doc.Title);c.Parameters.AddWithValue("$root",doc.Root);c.ExecuteNonQuery();
        token.ThrowIfCancellationRequested();if(!current())return false;tx.Commit();return true;
    }
}
