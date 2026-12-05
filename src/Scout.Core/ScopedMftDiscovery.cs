using Microsoft.Data.Sqlite;
using System.Diagnostics;

namespace Scout.Core;

/// <summary>Persists scoped metadata and the next MFT cursor together. A new turn resumes,
/// rather than discarding a million volume records and starting again.</summary>
internal static class ScopedMftDiscovery
{
    public static IReadOnlyList<string> Seed(string root, INtfsChangeSource source, string cache, CancellationToken token, out string report)
    {
        string scope = Path.GetFullPath(root).TrimEnd('\\').ToUpperInvariant();
        string rootId = NtfsVolume.DirectoryId(root)?.ToString("X16") ?? throw new IOException("MFT root identity unavailable.");
        string journal = source.Query().Id.ToString("X16");
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = cache, DefaultTimeout = 10 }.ToString());
        db.Open();
        DerivedRetention.EnableIncrementalAutoVacuumOnFreshDatabase(db);
        // Scratch MFT enumeration cache: resumable via discovery_cursor, so NORMAL durability suffices.
        using (var mode = db.CreateCommand())
        {
            mode.CommandText = "PRAGMA journal_mode;";
            if (!string.Equals(mode.ExecuteScalar() as string, "wal", StringComparison.OrdinalIgnoreCase))
                Execute(db, "PRAGMA journal_mode=WAL;");
        }
        Execute(db, """
            PRAGMA synchronous=NORMAL;
            CREATE TABLE IF NOT EXISTS discovery_cursor(root TEXT PRIMARY KEY,volume TEXT,journal TEXT,root_id TEXT,next TEXT,complete INTEGER);
            CREATE TABLE IF NOT EXISTS discovery_record(root TEXT,file TEXT,parent TEXT,name TEXT,attrs INTEGER,PRIMARY KEY(root,file));
            CREATE INDEX IF NOT EXISTS discovery_parent ON discovery_record(root,parent);
            """);
        ulong next = 0;
        bool complete = false;
        bool reset = true;
        using (var read = db.CreateCommand())
        {
            read.CommandText = "SELECT volume,journal,root_id,next,complete FROM discovery_cursor WHERE root=$r";
            read.Parameters.AddWithValue("$r", scope);
            using var rows = read.ExecuteReader();
            if (rows.Read() && rows.GetString(0) == source.Key && rows.GetString(1) == journal && rows.GetString(2) == rootId)
            {
                next = Convert.ToUInt64(rows.GetString(3), 16);
                complete = rows.GetInt64(4) != 0;
                reset = false;
            }
        }
        if (reset)
        {
            using var transaction = db.BeginTransaction();
            Execute(db, transaction, "DELETE FROM discovery_record WHERE root=$r", ("$r", scope));
            Execute(db, transaction, "INSERT OR REPLACE INTO discovery_cursor VALUES($r,$v,$j,$id,'0000000000000000',0)", ("$r", scope), ("$v", source.Key), ("$j", journal), ("$id", rootId));
            transaction.Commit();
        }
        var watch = Stopwatch.StartNew();
        int pages = 0;
        if (!complete)
        {
            using var insertRecord = db.CreateCommand();
            insertRecord.CommandText = "INSERT OR REPLACE INTO discovery_record VALUES($r,$f,$p,$n,$a)";
            insertRecord.Parameters.AddWithValue("$r", scope);
            var fileParam = insertRecord.Parameters.Add("$f", SqliteType.Text);
            var parentParam = insertRecord.Parameters.Add("$p", SqliteType.Text);
            var nameParam = insertRecord.Parameters.Add("$n", SqliteType.Text);
            var attrsParam = insertRecord.Parameters.Add("$a", SqliteType.Integer);

            using var updateCursor = db.CreateCommand();
            updateCursor.CommandText = "UPDATE discovery_cursor SET next=$n,complete=$c WHERE root=$r";
            var nextParam = updateCursor.Parameters.Add("$n", SqliteType.Text);
            var completeParam = updateCursor.Parameters.Add("$c", SqliteType.Integer);
            updateCursor.Parameters.AddWithValue("$r", scope);

            while (!complete && watch.Elapsed.TotalMilliseconds < (ResourceGovernor.Process.Policy.DelayMilliseconds == 0 ? 1500 : 250) && pages++ < 64)
            {
                ResourceGovernor.Process.WaitAsync(token).GetAwaiter().GetResult();
                ResourceGovernor.Process.PaceIo(65536, false, token);
                var page = source.Enumerate(next, long.MaxValue);
                if (!page.End && page.Next <= next)
                {
                    throw new InvalidDataException("MFT cursor did not progress.");
                }
                using var transaction = db.BeginTransaction();
                insertRecord.Transaction = transaction;
                updateCursor.Transaction = transaction;
                foreach (var record in page.Records)
                {
                    fileParam.Value = record.File.ToString("X16");
                    parentParam.Value = record.Parent.ToString("X16");
                    nameParam.Value = record.Name;
                    attrsParam.Value = (long)record.Attributes;
                    insertRecord.ExecuteNonQuery();
                }
                next = page.Next;
                complete = page.End;
                nextParam.Value = next.ToString("X16");
                completeParam.Value = complete ? 1 : 0;
                updateCursor.ExecuteNonQuery();
                transaction.Commit();
            }
        }
        if (!complete)
        {
            // Partial quantum: avoid re-emitting the same partial tree before enumeration finishes.
            report = $"MFT por servicio: continuación guardada · cursor {next:X16}; Win32 reconcilia";
            return Array.Empty<string>();
        }
        var queue = new Queue<(string Id, string Path)>();
        queue.Enqueue((rootId, root));
        var visited = new HashSet<string>();
        var files = new List<string>();
        using var children = db.CreateCommand();
        children.CommandText = "SELECT file,name,attrs FROM discovery_record WHERE root=$r AND parent=$p AND file!=parent";
        children.Parameters.AddWithValue("$r", scope);
        var queryParentParam = children.Parameters.Add("$p", SqliteType.Text);
        children.Prepare();
        while (queue.TryDequeue(out var parent) && files.Count < 100_000)
        {
            token.ThrowIfCancellationRequested();
            if (!visited.Add(parent.Id))
            {
                continue;
            }
            queryParentParam.Value = parent.Id;
            using var rows = children.ExecuteReader();
            while (rows.Read() && files.Count < 100_000)
            {
                var attrs = (FileAttributes)rows.GetInt64(2);
                if ((attrs & (FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.Offline)) != 0)
                {
                    continue;
                }
                string path = Path.Combine(parent.Path, rows.GetString(1));
                if ((attrs & FileAttributes.Directory) != 0)
                {
                    queue.Enqueue((rows.GetString(0), path));
                }
                files.Add(path);
            }
        }
        report = $"MFT por servicio: exploración completada · cursor {next:X16} · {files.Count} candidatos; Win32 reconcilia";
        return files;
    }

    static void Execute(SqliteConnection db, string sql, params (string Key, object Value)[] parameters)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        foreach (var p in parameters)
        {
            command.Parameters.AddWithValue(p.Key, p.Value);
        }
        command.ExecuteNonQuery();
    }

    static void Execute(SqliteConnection db, SqliteTransaction transaction, string sql, params (string Key, object Value)[] parameters)
    {
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var p in parameters)
        {
            command.Parameters.AddWithValue(p.Key, p.Value);
        }
        command.ExecuteNonQuery();
    }
}
