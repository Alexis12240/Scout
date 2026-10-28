using Microsoft.Data.Sqlite;

namespace Scout.Core;

/// <summary>Remove document links only after an explicit scope/exclusion change.
/// Does not equate offline with deletion, vacuum databases, or erase shared caches.</summary>
public static class DerivedRetention
{
    public static int RemoveDocumentLinks(string database, IReadOnlyList<string> paths, CancellationToken token = default)
    {
        if(paths.Count==0 || !File.Exists(database))return 0;
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=database,Mode=SqliteOpenMode.ReadWrite}.ToString());
        db.Open();using var foreignKeys=db.CreateCommand();foreignKeys.CommandText="PRAGMA foreign_keys=ON";foreignKeys.ExecuteNonQuery();
        using var transaction=db.BeginTransaction();int removed=0;
        foreach(var table in new[]{"semantic_pending","semantic_documents","semantic_job","media_units","media_documents","pdf_progress","pdf_ocr_pending","media_timeline","pdf_page_ocr","pdf_pages","pdf_sources","derived_source_proof","derived_revision"})
        {
            using var exists=db.CreateCommand();exists.Transaction=transaction;exists.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND name=$table";exists.Parameters.AddWithValue("$table",table);
            if(Convert.ToInt64(exists.ExecuteScalar())==0)continue;
            // Table names above are fixed constants, never input or file content.
            using var command=db.CreateCommand();command.Transaction=transaction;command.CommandText=$"DELETE FROM {table} WHERE path=$path";command.Parameters.Add("$path",SqliteType.Text);
            foreach(var path in paths){token.ThrowIfCancellationRequested();command.Parameters["$path"].Value=path;removed+=command.ExecuteNonQuery();}
        }
        token.ThrowIfCancellationRequested();transaction.Commit();return removed;
    }
}
