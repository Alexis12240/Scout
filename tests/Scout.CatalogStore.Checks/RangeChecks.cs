using Microsoft.Data.Sqlite;
using Scout.Core;

// CatalogPathRange must select exactly the rows of the historical substr
// predicate, and must be answered from the NOCASE path index.
static class RangeChecks
{
    const string Legacy = "(path=$p OR substr(path,1,length($prefix))=$prefix COLLATE NOCASE)";

    public static Task RunAsync(Action<bool, string> check)
    {
        using var db = new SqliteConnection("Data Source=:memory:");
        db.Open();
        using (var c = db.CreateCommand())
        {
            c.CommandText = "CREATE TABLE t(id INTEGER PRIMARY KEY, path TEXT NOT NULL UNIQUE COLLATE NOCASE)";
            c.ExecuteNonQuery();
        }
        char separator = Path.DirectorySeparatorChar;
        // Neighbours of the separator and of its successor, ASCII case pairs,
        // non-ASCII case pairs NOCASE does not fold, surrogate pairs.
        string[] alphabet = ["a", "A", "b", "B", "z", "Z", separator.ToString(), ((char)(separator + 1)).ToString(), ((char)(separator - 1)).ToString(),
            "[", "]", "^", "_", "/", "0", "é", "É", "ä", "Ä", "ß", "ẞ", "İ", "ı", "😀", "\u00a0", " ", "."];
        var random = new Random(20261116);
        string Next(int min, int max)
        {
            int length = random.Next(min, max + 1);
            var text = new System.Text.StringBuilder("C:");
            text.Append(separator);
            for (int i = 0; i < length; i++) text.Append(alphabet[random.Next(alphabet.Length)]);
            return text.ToString();
        }
        var rows = new HashSet<string>(StringComparer.Ordinal);
        using (var tx = db.BeginTransaction())
        using (var insert = db.CreateCommand())
        {
            insert.Transaction = tx;
            insert.CommandText = "INSERT OR IGNORE INTO t(path) VALUES($p)";
            var parameter = insert.Parameters.Add("$p", SqliteType.Text);
            while (rows.Count < 6000)
            {
                string path = Next(1, 7);
                if (!rows.Add(path)) continue;
                parameter.Value = path;
                insert.ExecuteNonQuery();
            }
            tx.Commit();
        }
        var queries = rows.Take(400).Concat(Enumerable.Range(0, 400).Select(_ => Next(1, 3))).ToArray();
        int compared = 0, matched = 0;
        foreach (var path in queries)
        {
            var legacy = Select(db, $"SELECT id FROM t WHERE {Legacy} ORDER BY id", c =>
            {
                c.Parameters.AddWithValue("$p", path);
                c.Parameters.AddWithValue("$prefix", path + separator);
            });
            var ranged = Select(db, $"SELECT id FROM t WHERE {CatalogPathRange.Predicate("path")} ORDER BY id", c => CatalogPathRange.Bind(c, path));
            if (!legacy.SequenceEqual(ranged)) throw new Exception($"FAIL range predicate differs for {path}: {legacy.Count} vs {ranged.Count}");
            compared++;
            matched += legacy.Count;
        }
        check(compared == queries.Length && matched > queries.Length,
            $"Range: index range equals the substr predicate for {compared} paths over {rows.Count} rows ({matched} matches)");

        using (var plan = db.CreateCommand())
        {
            plan.CommandText = $"EXPLAIN QUERY PLAN SELECT id FROM t WHERE {CatalogPathRange.Predicate("path")}";
            CatalogPathRange.Bind(plan, "C:\\a");
            var details = new List<string>();
            using (var reader = plan.ExecuteReader()) while (reader.Read()) details.Add(reader.GetString(3));
            check(details.Count > 0 && details.All(d => !d.StartsWith("SCAN", StringComparison.Ordinal)),
                "Range: the predicate is answered from the path index (" + string.Join(" | ", details) + ")");
        }
        return Task.CompletedTask;
    }

    static List<long> Select(SqliteConnection db, string sql, Action<SqliteCommand> bind)
    {
        using var c = db.CreateCommand();
        c.CommandText = sql;
        bind(c);
        var ids = new List<long>();
        using var reader = c.ExecuteReader();
        while (reader.Read()) ids.Add(reader.GetInt64(0));
        return ids;
    }
}
