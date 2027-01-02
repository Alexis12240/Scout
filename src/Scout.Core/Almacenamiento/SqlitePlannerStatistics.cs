using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Data.Sqlite;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Scout.Scheduling.Checks")]

namespace Scout.Core;

/// <summary>Keeps sqlite_stat1 fresh for every Scout database. SQLite chooses indexes from
/// those statistics; without them it guesses row counts and can scan a large table instead
/// of seeking a selective index. The documented remedy is PRAGMA optimize with a bounded
/// analysis_limit, rerun as tables grow: it only re-analyzes tables whose size changed
/// materially, so it is cheap when statistics are fresh.
/// <para>Stores call <see cref="RefreshDue"/> whenever they open a read-write connection.
/// At most once a minute per database the refresh runs on that same connection: a second
/// connection would hold the file open behind the store's back (and race a caller that
/// moves or deletes it). A writer held elsewhere is waited for at most one second; a busy
/// database is retried at the next interval.</para></summary>
internal static class SqlitePlannerStatistics
{
    internal const string OptimizeSql = "PRAGMA analysis_limit=400; PRAGMA optimize=0x10002;";
    static readonly long Interval = Stopwatch.Frequency * 60;
    static readonly ConcurrentDictionary<string, long> last = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Refreshes <paramref name="db"/>'s statistics when a refresh is due.
    /// Read-only and in-memory connections are ignored.</summary>
    internal static void RefreshDue(SqliteConnection db)
    {
        string? path = DatabaseOf(db);
        if (path is null) return;
        long now = Stopwatch.GetTimestamp();
        long previous = last.GetOrAdd(path, 0);
        if (previous != 0 && now - previous < Interval) return;
        if (!last.TryUpdate(path, now, previous)) return;
        if (!Refresh(db, 1)) last.TryUpdate(path, previous, now);
    }

    /// <summary>Refreshes statistics on <paramref name="db"/> now. Returns false when the
    /// database stayed busy for <paramref name="busySeconds"/>.</summary>
    internal static bool Refresh(SqliteConnection db, int busySeconds)
    {
        using var command = db.CreateCommand();
        command.CommandText = OptimizeSql;
        command.CommandTimeout = busySeconds;
        try { command.ExecuteNonQuery(); }
        catch (SqliteException error) when (error.SqliteErrorCode is 5 or 6 or 8) { return false; }
        if (DatabaseOf(db) is { } path) last[path] = Stopwatch.GetTimestamp();
        return true;
    }

    /// <summary>Forgets the last refresh time so the next open refreshes again.</summary>
    internal static void Forget(string path) => last.TryRemove(Path.GetFullPath(path), out _);

    static string? DatabaseOf(SqliteConnection db)
    {
        var builder = new SqliteConnectionStringBuilder(db.ConnectionString);
        if (builder.Mode is SqliteOpenMode.ReadOnly or SqliteOpenMode.Memory) return null;
        string source = builder.DataSource;
        if (string.IsNullOrEmpty(source) || source == ":memory:" || source.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return null;
        return Path.GetFullPath(source);
    }
}
