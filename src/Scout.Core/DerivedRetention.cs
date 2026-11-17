using Microsoft.Data.Sqlite;

namespace Scout.Core;

/// <summary>Remove document links only after an explicit scope/exclusion change.
/// Does not equate offline with deletion, vacuum databases, or erase shared caches.</summary>
public static class DerivedRetention
{
    static readonly string[] DocumentLinkTables =
    [
        "semantic_pending", "semantic_documents", "semantic_job", "media_units", "media_documents",
        "pdf_progress", "pdf_ocr_pending", "media_timeline", "pdf_page_ocr", "pdf_pages",
        "pdf_sources", "derived_source_proof", "derived_revision"
    ];

    public static int RemoveDocumentLinks(string database, IReadOnlyList<string> paths, CancellationToken token = default)
    {
        if (paths.Count == 0 || !File.Exists(database))
            return 0;
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = database,
            Mode = SqliteOpenMode.ReadWrite,
            DefaultTimeout = 10
        }.ToString());
        db.Open();
        using (var pragma = db.CreateCommand())
        {
            pragma.CommandText = "PRAGMA foreign_keys=ON; PRAGMA synchronous=NORMAL;";
            pragma.ExecuteNonQuery();
        }
        using var transaction = db.BeginTransaction();
        var existingTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var tables = db.CreateCommand())
        {
            tables.Transaction = transaction;
            tables.CommandText = "SELECT name FROM sqlite_master WHERE type='table'";
            using var reader = tables.ExecuteReader();
            while (reader.Read())
                existingTables.Add(reader.GetString(0));
        }
        int removed = 0;
        foreach (var table in DocumentLinkTables)
        {
            if (!existingTables.Contains(table))
                continue;
            // Table names above are fixed constants, never input or file content.
            using var command = db.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"DELETE FROM {table} WHERE path=$path";
            command.Parameters.Add("$path", SqliteType.Text);
            foreach (var path in paths)
            {
                token.ThrowIfCancellationRequested();
                command.Parameters["$path"].Value = path;
                removed += command.ExecuteNonQuery();
            }
        }
        token.ThrowIfCancellationRequested();
        transaction.Commit();
        return removed;
    }
}
