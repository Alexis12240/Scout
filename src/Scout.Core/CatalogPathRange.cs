using Microsoft.Data.Sqlite;

namespace Scout.Core;

// A catalogue path and all of its descendants, as an index-usable predicate on
// a column declared COLLATE NOCASE.
//
// It replaces `path=$p OR substr(path,1,length($prefix))=$prefix COLLATE NOCASE`,
// which SQLite can only evaluate by scanning the whole table. The two are equal:
// NOCASE compares UTF-8 bytes after folding ASCII A-Z only (every other byte is
// compared as is), so "starts with P under NOCASE" is a byte-prefix test in the
// folded space. P ends with the directory separator ('\' or '/'), which is not
// a letter; replacing it by the next byte (']' or '0', also not letters) gives
// U, and in the folded space the strings that start with P are exactly the
// strings in [P, U). substr/length count characters, but P is valid UTF-8, so
// "the first length(P) characters equal P" is the same as "the bytes start with
// P". The equivalence is exercised against the old predicate in
// tests/Scout.CatalogStore.Checks (RangeChecks), including non-ASCII case pairs
// that NOCASE does not fold.
internal static class CatalogPathRange
{
    internal static string Predicate(string column)
        => $"({column}=$range_path OR ({column}>=$range_from AND {column}<$range_to))";

    internal static void Bind(SqliteCommand command, string path)
    {
        string normalized = Normalize(path);
        var (from, to) = Bounds(normalized);
        command.Parameters.AddWithValue("$range_path", normalized);
        command.Parameters.AddWithValue("$range_from", from);
        command.Parameters.AddWithValue("$range_to", to);
    }

    internal static (string From, string To) Bounds(string path)
    {
        string normalized = Normalize(path);
        char separator = System.IO.Path.DirectorySeparatorChar;
        if (normalized.Length > 0
            && (normalized[^1] == separator || normalized[^1] == System.IO.Path.AltDirectorySeparatorChar))
        {
            char tail = normalized[^1];
            return (normalized, normalized[..^1] + (char)(tail + 1));
        }
        return (normalized + separator, normalized + (char)(separator + 1));
    }

    internal static string Normalize(string path)
    {
        string current = path;
        while (true)
        {
            string trimmed = System.IO.Path.TrimEndingDirectorySeparator(current);
            if (trimmed.Length == current.Length)
            {
                return current;
            }
            current = trimmed;
        }
    }
}
