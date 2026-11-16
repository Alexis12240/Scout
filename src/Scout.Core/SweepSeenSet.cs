using Microsoft.Data.Sqlite;

namespace Scout.Core;

// Paths visited by one root's discovery sweep, used afterwards to decide which
// catalogue rows were not seen and may be pruned.
//
// Membership is exactly that of HashSet<string>(StringComparer.OrdinalIgnoreCase),
// which the sweep used before. Small sweeps stay in that set. Once a sweep passes
// SpillThreshold paths, the set moves to a private temporary SQLite database
// (an empty Data Source: on disk, deleted when closed, cached in a bounded page
// cache), so managed memory no longer grows with the size of the root.
//
// The spilled table is keyed by StringComparer.OrdinalIgnoreCase.GetHashCode.
// Equal strings under that comparer always share the hash, so a lookup by hash
// followed by an exact OrdinalIgnoreCase comparison of the candidates gives the
// same answer as the HashSet. The hash is randomized per process, which is fine:
// the database lives only for the duration of this sweep.
sealed class SweepSeenSet : IDisposable
{
    // About 3-4 MB of managed strings for typical path lengths. Checks lower it
    // to exercise the spilled representation on small trees.
    internal static int DefaultSpillThreshold = 16384;
    const int InsertsPerTransaction = 4096;

    readonly int spillThreshold;
    HashSet<string>? memory = new(StringComparer.OrdinalIgnoreCase);
    SqliteConnection? spill;
    SqliteTransaction? pendingInserts;
    SqliteCommand? insert, lookup;
    int insertsInTransaction;

    public SweepSeenSet() : this(DefaultSpillThreshold) { }

    public SweepSeenSet(int spillThreshold) => this.spillThreshold = spillThreshold;

    public bool Spilled => spill is not null;

    public void Add(string path)
    {
        if (memory is not null)
        {
            memory.Add(path);
            if (memory.Count > spillThreshold) Spill();
            return;
        }
        Insert(path);
    }

    public bool Contains(string path)
    {
        if (memory is not null) return memory.Contains(path);
        CommitInserts();
        lookup!.Parameters["$hash"].Value = StringComparer.OrdinalIgnoreCase.GetHashCode(path);
        using var rows = lookup.ExecuteReader();
        while (rows.Read())
            if (string.Equals(rows.GetString(0), path, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    void Spill()
    {
        // Pooling is disabled so that closing the connection deletes the file
        // and no pragma or table leaks into a pooled catalogue connection.
        spill = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = "", Pooling = false }.ToString());
        spill.Open();
        using (var setup = spill.CreateCommand())
        {
            // A sweep-local scratch store: nothing needs to survive a crash.
            setup.CommandText = """
                PRAGMA journal_mode=OFF;
                PRAGMA synchronous=OFF;
                CREATE TABLE seen(hash INTEGER NOT NULL, path TEXT NOT NULL);
                CREATE INDEX seen_hash ON seen(hash);
                """;
            setup.ExecuteNonQuery();
        }
        insert = spill.CreateCommand();
        insert.CommandText = "INSERT INTO seen(hash,path) VALUES($hash,$path)";
        insert.Parameters.Add("$hash", SqliteType.Integer);
        insert.Parameters.Add("$path", SqliteType.Text);
        lookup = spill.CreateCommand();
        lookup.CommandText = "SELECT path FROM seen WHERE hash=$hash";
        lookup.Parameters.Add("$hash", SqliteType.Integer);
        var moved = memory!;
        memory = null;
        foreach (var path in moved) Insert(path);
    }

    void Insert(string path)
    {
        if (pendingInserts is null)
        {
            pendingInserts = spill!.BeginTransaction();
            insert!.Transaction = pendingInserts;
            insertsInTransaction = 0;
        }
        insert!.Parameters["$hash"].Value = StringComparer.OrdinalIgnoreCase.GetHashCode(path);
        insert.Parameters["$path"].Value = path;
        insert.ExecuteNonQuery();
        if (++insertsInTransaction >= InsertsPerTransaction) CommitInserts();
    }

    void CommitInserts()
    {
        if (pendingInserts is null) return;
        pendingInserts.Commit();
        pendingInserts.Dispose();
        pendingInserts = null;
        insert!.Transaction = null;
    }

    public void Dispose()
    {
        pendingInserts?.Dispose();
        insert?.Dispose();
        lookup?.Dispose();
        spill?.Dispose();
        memory = null;
    }
}
