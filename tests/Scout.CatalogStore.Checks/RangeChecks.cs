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
            string canonical = CatalogPathRange.Normalize(path);
            string prefix = canonical.Length > 0
                && (canonical[^1] == separator || canonical[^1] == Path.AltDirectorySeparatorChar)
                ? canonical
                : canonical + separator;
            var legacy = Select(db, $"SELECT id FROM t WHERE {Legacy} ORDER BY id", c =>
            {
                c.Parameters.AddWithValue("$p", canonical);
                c.Parameters.AddWithValue("$prefix", prefix);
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
        TrailingSeparatorAndRootChecks(check);
        UnchangedLookupSeeksIndex(check);
        return Task.CompletedTask;
    }

    static void TrailingSeparatorAndRootChecks(Action<bool, string> check)
    {
        char sep = Path.DirectorySeparatorChar;
        using var db = new SqliteConnection("Data Source=:memory:");
        db.Open();
        using (var c = db.CreateCommand())
        {
            c.CommandText = "CREATE TABLE t(id INTEGER PRIMARY KEY, path TEXT NOT NULL UNIQUE COLLATE NOCASE)";
            c.ExecuteNonQuery();
        }
        string[] seeded = OperatingSystem.IsWindows()
            ? [
                @"C:\",
                @"C:\top.txt",
                @"C:\Root",
                @"C:\Root\Sub",
                @"C:\Root\Sub\item.txt",
                @"C:\Root\Sub\deep\leaf.txt",
                @"C:\Root\Sub2",
                @"C:\Root\Sub2\other.txt",
                @"C:\Root\Sub_x",
                @"C:\Root\Sub[",
                @"C:\Root\Sub]",
                @"C:",
                @"C:relative.txt",
                @"C:[outside",
                @"C:]outside",
                @"D:\top.txt",
                @"\\server\share",
                @"\\server\share\item.txt",
                @"\\server\share\sub\leaf.txt",
                @"\\server\share2\other.txt"
            ]
            : [
                "/",
                "/top.txt",
                "/Root",
                "/Root/Sub",
                "/Root/Sub/item.txt",
                "/Root/Sub/deep/leaf.txt",
                "/Root/Sub2",
                "/Root/Sub2/other.txt",
                "/Root/Sub_x",
                "/Root/Sub0",
                "0/outside.txt"
            ];
        using (var tx = db.BeginTransaction())
        using (var insert = db.CreateCommand())
        {
            insert.Transaction = tx;
            insert.CommandText = "INSERT INTO t(path) VALUES($p)";
            var parameter = insert.Parameters.Add("$p", SqliteType.Text);
            foreach (var p in seeded)
            {
                parameter.Value = p;
                insert.ExecuteNonQuery();
            }
            tx.Commit();
        }

        List<string> Query(string path)
        {
            using var c = db.CreateCommand();
            c.CommandText = $"SELECT path FROM t WHERE {CatalogPathRange.Predicate("path")} ORDER BY id";
            CatalogPathRange.Bind(c, path);
            var matched = new List<string>();
            using var reader = c.ExecuteReader();
            while (reader.Read()) matched.Add(reader.GetString(0));
            return matched;
        }

        string sub = OperatingSystem.IsWindows() ? @"C:\Root\Sub" : "/Root/Sub";
        string[] expectedSub = [sub, sub + sep + "item.txt", sub + sep + "deep" + sep + "leaf.txt"];
        var canonicalBounds = CatalogPathRange.Bounds(sub);
        var trailingBounds = CatalogPathRange.Bounds(sub + sep);
        var doubleTrailingBounds = CatalogPathRange.Bounds(sub + sep + sep);
        check(trailingBounds == canonicalBounds && doubleTrailingBounds == canonicalBounds,
            "Range: trailing separators normalize to the same bounds as the canonical path");
        check(Query(sub + sep).SequenceEqual(expectedSub)
            && Query(sub + sep + sep).SequenceEqual(expectedSub)
            && Query(sub + Path.AltDirectorySeparatorChar).SequenceEqual(expectedSub),
            "Range: trailing separators match the directory and its descendants without matching siblings");

        check(CatalogPathRange.Normalize("/") == "/" && CatalogPathRange.Bounds("/") == ("/", "0"),
            "Range: POSIX root preserves trailing slash and emits [/, 0) bounds");

        if (OperatingSystem.IsWindows())
        {
            check(CatalogPathRange.Normalize(@"C:\") == @"C:\"
                && CatalogPathRange.Normalize(@"C:\\") == @"C:\"
                && CatalogPathRange.Bounds(@"C:\") == (@"C:\", @"C:]"),
                "Range: Windows drive root preserves C:\\ and emits [C:\\, C:]) bounds");
            var driveHits = Query(@"C:\");
            check(driveHits.Contains(@"C:\")
                && driveHits.Contains(@"C:\top.txt")
                && driveHits.Contains(@"C:\Root\Sub\item.txt")
                && !driveHits.Contains(@"C:")
                && !driveHits.Contains(@"C:relative.txt")
                && !driveHits.Contains(@"C:[outside")
                && !driveHits.Contains(@"C:]outside")
                && !driveHits.Contains(@"D:\top.txt"),
                "Range: Windows drive-root query selects all C:\\ descendants and excludes non-root siblings and other drives");

            var uncBoundsTrailing = CatalogPathRange.Bounds(@"\\server\share\");
            var uncBoundsPlain = CatalogPathRange.Bounds(@"\\server\share");
            check(uncBoundsTrailing == (@"\\server\share\", @"\\server\share]") && uncBoundsPlain == uncBoundsTrailing,
                "Range: UNC share root bounds match with or without a trailing backslash");
            var uncHits = Query(@"\\server\share\");
            check(uncHits.Contains(@"\\server\share\item.txt")
                && uncHits.Contains(@"\\server\share\sub\leaf.txt")
                && !uncHits.Contains(@"\\server\share2\other.txt"),
                "Range: UNC share root query selects share descendants without matching sibling shares");
        }
        else
        {
            var rootHits = Query("/");
            check(rootHits.Contains("/")
                && rootHits.Contains("/top.txt")
                && rootHits.Contains("/Root/Sub/item.txt")
                && !rootHits.Contains("0/outside.txt"),
                "Range: POSIX root query selects all / descendants and excludes outside paths");
        }
    }

    // The sweep's per-file unchanged lookup must seek the path index of files
    // instead of scanning the table once per observed file.
    static void UnchangedLookupSeeksIndex(Action<bool, string> check)
    {
        using var fixture = new Fixture();
        _ = new IndexStore(fixture.Database);
        using var db = fixture.Raw();
        using var plan = db.CreateCommand();
        plan.CommandText = "EXPLAIN QUERY PLAN " + IndexStore.UnchangedMetadataSql;
        foreach (var name in new[] { "$p", "$name", "$r" }) plan.Parameters.AddWithValue(name, "x");
        foreach (var name in new[] { "$s", "$b" }) plan.Parameters.AddWithValue(name, 0L);
        var details = new List<string>();
        using (var reader = plan.ExecuteReader()) while (reader.Read()) details.Add(reader.GetString(3));
        check(details.Count > 0 && details.All(d => !d.StartsWith("SCAN", StringComparison.Ordinal)),
            "Range: the sweep's unchanged lookup seeks indexes (" + string.Join(" | ", details) + ")");
        // A new catalogue has no statistics: seeking the root there reads every location per file.
        check(details.Any(d => d.StartsWith("SEARCH l ", StringComparison.Ordinal) && d.Contains("(path=?)", StringComparison.Ordinal)),
            "Range: the sweep's unchanged lookup reaches the location by its path, also without statistics");
        // Evidence for the report: the historical form without the NOCASE term.
        plan.CommandText = "EXPLAIN QUERY PLAN " + IndexStore.UnchangedMetadataSql.Replace("f.path=$p AND f.path=$p COLLATE BINARY", "f.path=$p COLLATE BINARY");
        var legacy = new List<string>();
        using (var reader = plan.ExecuteReader()) while (reader.Read()) legacy.Add(reader.GetString(3));
        Console.WriteLine("MEASURE historical unchanged lookup plan: " + string.Join(" | ", legacy));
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
