using Microsoft.Data.Sqlite;

namespace Scout.Core;

/// <summary>Preview text for the rows a full-text search admitted. One statement serves them all: asking row by row made
/// SQLite expand a short prefix ("co", "con") over the whole index again for every row, seconds for a page of results.</summary>
static class FtsSnippets
{
    /// <param name="table">Full-text table, a constant of the caller.</param>
    internal static Dictionary<long, string> Read(SqliteConnection db, string table, int column, string expression,
        IReadOnlyCollection<long> rows, CancellationToken token)
    {
        var previews = new Dictionary<long, string>(rows.Count);
        if (rows.Count == 0)
        {
            return previews;
        }

        using var command = db.CreateCommand();
        // The range bounds the walk. The unary plus keeps the set as a filter over that single walk;
        // as an index constraint it would start one full-text search per row again.
        command.CommandText = $"""
            SELECT rowid,snippet({table},{column},'[',']',' … ',40) FROM {table}
            WHERE {table} MATCH $query AND rowid>=$first AND rowid<=$last AND +rowid IN (SELECT value FROM json_each($rows))
            """;
        command.Parameters.AddWithValue("$query", expression);
        command.Parameters.AddWithValue("$first", rows.Min());
        command.Parameters.AddWithValue("$last", rows.Max());
        command.Parameters.AddWithValue("$rows", "[" + string.Join(',', rows) + "]");
        token.ThrowIfCancellationRequested();
        using var cancel = token.Register(command.Cancel);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            previews[reader.GetInt64(0)] = reader.IsDBNull(1) ? "" : reader.GetString(1);
        }
        return previews;
    }
}
