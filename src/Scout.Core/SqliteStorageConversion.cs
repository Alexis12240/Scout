using Microsoft.Data.Sqlite;

namespace Scout.Core;

public enum StorageConversionOutcome { Missing, AlreadyIncremental, Converted, SkippedDiskSpace, SkippedBusy }

public sealed record StorageConversionResult(string Path, StorageConversionOutcome Outcome, long BytesBefore, long BytesAfter, TimeSpan Elapsed);

/// <summary>
/// One-time conversion of an existing database to <c>auto_vacuum=INCREMENTAL</c>.
/// <para>Background compaction reclaims free pages only with <c>incremental_vacuum</c>, which
/// requires that mode, and SQLite can only switch an existing database to it with a full
/// <c>VACUUM</c>. Databases created before Scout set the mode therefore kept every freed page
/// forever (a real catalog held 1.95 GB free in 3 GB). After this conversion the bounded
/// background pass keeps them compact without ever running a full <c>VACUUM</c> again.</para>
/// <para>The content is unchanged: only page layout moves. Rows referenced across tables
/// (full-text content rowids) live in tables with an explicit INTEGER PRIMARY KEY, which
/// <c>VACUUM</c> preserves. Readers keep working in WAL mode; writers of that database wait,
/// so the caller runs it before the database's background writers start.</para>
/// </summary>
public static class SqliteStorageConversion
{
    /// <summary>Free disk required beyond twice the live data: VACUUM builds a temporary copy
    /// and then writes it through the WAL.</summary>
    internal const long DiskMarginBytes = 256L * 1024 * 1024;

    public static StorageConversionResult Convert(string path, Func<string, long>? availableBytes = null, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        token.ThrowIfCancellationRequested();
        string fullPath = Path.GetFullPath(path);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        if (!File.Exists(fullPath)) return new(fullPath, StorageConversionOutcome.Missing, 0, 0, watch.Elapsed);
        long before = new FileInfo(fullPath).Length;
        StorageConversionResult Result(StorageConversionOutcome outcome) =>
            new(fullPath, outcome, before, File.Exists(fullPath) ? new FileInfo(fullPath).Length : 0, watch.Elapsed);
        var builder = new SqliteConnectionStringBuilder { DataSource = fullPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false, DefaultTimeout = 5 };
        using var db = new SqliteConnection(builder.ToString());
        db.Open();
        if (Pragma(db, "auto_vacuum") == 2) return Result(StorageConversionOutcome.AlreadyIncremental);
        long live = (Pragma(db, "page_count") - Pragma(db, "freelist_count")) * Pragma(db, "page_size");
        availableBytes ??= directory => new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace;
        if (availableBytes(Path.GetDirectoryName(fullPath)!) < 2 * live + DiskMarginBytes)
            return Result(StorageConversionOutcome.SkippedDiskSpace);
        try
        {
            using (var vacuum = db.CreateCommand())
            {
                // The mode takes effect through this VACUUM; a crash before it ends leaves
                // the database exactly as it was (VACUUM is transactional).
                vacuum.CommandText = "PRAGMA auto_vacuum=INCREMENTAL; VACUUM;";
                vacuum.CommandTimeout = 0;
                // Cancellation interrupts the VACUUM, which then rolls back untouched.
                using var registration = token.Register(vacuum.Cancel);
                vacuum.ExecuteNonQuery();
            }
            using var checkpoint = db.CreateCommand();
            // The rebuilt database went through the WAL; copy it back so the file shrinks now.
            checkpoint.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            checkpoint.ExecuteNonQuery();
        }
        catch (SqliteException error) when (error.SqliteErrorCode == 9 && token.IsCancellationRequested)
        {
            throw new OperationCanceledException(token);
        }
        catch (SqliteException error) when (error.SqliteErrorCode is 5 or 6)
        {
            // Another writer held the database: nothing changed, the next start retries.
            return Result(StorageConversionOutcome.SkippedBusy);
        }
        token.ThrowIfCancellationRequested();
        return Result(Pragma(db, "auto_vacuum") == 2 ? StorageConversionOutcome.Converted : StorageConversionOutcome.SkippedBusy);
    }

    /// <summary>Converts each existing database in order, reporting each result as it ends.</summary>
    public static IReadOnlyList<StorageConversionResult> ConvertAll(IEnumerable<string> paths, IProgress<StorageConversionResult>? progress = null, Func<string, long>? availableBytes = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var results = new List<StorageConversionResult>();
        foreach (string path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            var result = Convert(path, availableBytes, token);
            results.Add(result);
            progress?.Report(result);
        }
        return results;
    }

    /// <summary>True when the database exists and still needs the one-time conversion.</summary>
    public static bool Pending(string path)
    {
        if (!File.Exists(path)) return false;
        if (HeaderReportsIncrementalAutoVacuum(path)) return false;
        var builder = new SqliteConnectionStringBuilder { DataSource = Path.GetFullPath(path), Mode = SqliteOpenMode.ReadOnly, Pooling = false };
        using var db = new SqliteConnection(builder.ToString());
        db.Open();
        return Pragma(db, "auto_vacuum") != 2;
    }

    static bool HeaderReportsIncrementalAutoVacuum(string path)
    {
        try
        {
            Span<byte> header = stackalloc byte[100];
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 128);
            int read = 0;
            while (read < header.Length)
            {
                int n = stream.Read(header[read..]);
                if (n == 0) return false;
                read += n;
            }
            if (!header[..16].SequenceEqual("SQLite format 3\0"u8)) return false;
            // SQLite file format header: bytes 52..55 = largest root b-tree page (>0 when auto_vacuum enabled),
            // bytes 64..67 = incremental-vacuum mode (!=0 for INCREMENTAL vs 0 for FULL).
            uint largestRoot = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header.Slice(52, 4));
            uint incremental = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header.Slice(64, 4));
            return largestRoot > 0 && incremental != 0;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    static long Pragma(SqliteConnection db, string name)
    {
        using var c = db.CreateCommand();
        c.CommandText = "PRAGMA " + name;
        return System.Convert.ToInt64(c.ExecuteScalar());
    }
}
