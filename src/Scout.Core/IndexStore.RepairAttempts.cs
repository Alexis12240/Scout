using Microsoft.Data.Sqlite;
namespace Scout.Core;

public sealed record ExtractionProgressState(
    int Names,
    int ContentReady,
    int Pending,
    int Retained,
    int Blocked);

public sealed record ExtractionPendingItem(
    string Path,
    string Classification,
    string Reason,
    long Stamp,
    long BodyStamp,
    int BodyVersion,
    int ExpectedVersion,
    int ContentEpoch,
    string Availability);

public sealed partial class IndexStore
{
    internal const int MaxLiveAccessProbeCount = 64;

    internal const string ExpectedVersionSql =
        "scout_expected_version(f.path,coalesce(e.profile,''),coalesce(e.coverage,''),f.body_has_text)";

    internal const string CurrentRepairAttemptExistsSql =
        "EXISTS(SELECT 1 FROM catalog_repair_attempt a WHERE a.path=f.path AND a.stamp=f.stamp AND a.bytes=f.bytes AND a.epoch=f.content_epoch AND a.version=" + ExpectedVersionSql + ")";

    internal const string StaleExtractionSql =
        "(f.body_stamp!=f.stamp OR f.body_version!=" + ExpectedVersionSql + ") AND NOT " + CurrentRepairAttemptExistsSql;

    static void RegisterExpectedVersionFunction(SqliteConnection db, ContentReaderSnapshot reader)
        => db.CreateFunction<string, string, string, int, int>("scout_expected_version", (path, profile, coverage, hasText) =>
            ContentReader.PdfReaderVersionIsFinal(path, profile, coverage, hasText != 0) ? 1 : reader.Version(path));

    static void InitializeRepairAttempts(SqliteConnection db, SqliteTransaction tx)
    {
        using var c = db.CreateCommand();
        c.Transaction = tx;
        c.CommandText = "CREATE TABLE IF NOT EXISTS catalog_repair_attempt(path TEXT COLLATE NOCASE PRIMARY KEY,stamp INTEGER NOT NULL,bytes INTEGER NOT NULL,epoch INTEGER NOT NULL,version INTEGER NOT NULL,reason TEXT NOT NULL)";
        c.ExecuteNonQuery();
    }

    void RetainEmptyRepair(SqliteConnection db, string path, long stamp, long bytes, int epoch, int version, string reason)
    {
        using var c = db.CreateCommand();
        c.CommandText = "INSERT INTO catalog_repair_attempt SELECT path,stamp,bytes,content_epoch,$v,$reason FROM files WHERE path=$p AND stamp=$s AND bytes=$b AND content_epoch=$e ON CONFLICT(path) DO UPDATE SET stamp=excluded.stamp,bytes=excluded.bytes,epoch=excluded.epoch,version=excluded.version,reason=excluded.reason";
        c.Parameters.AddWithValue("$p", path);
        c.Parameters.AddWithValue("$s", stamp);
        c.Parameters.AddWithValue("$b", bytes);
        c.Parameters.AddWithValue("$e", epoch);
        c.Parameters.AddWithValue("$v", version);
        c.Parameters.AddWithValue("$reason", reason);
        c.ExecuteNonQuery();
    }

    public int RetainedRepairCount()
    {
        var reader = ContentReader.Capture();
        using var db = Open();
        RegisterExpectedVersionFunction(db, reader);
        using var c = db.CreateCommand();
        c.CommandText = $"""
            SELECT count(*)
            FROM catalog_repair_attempt a
            JOIN files f ON f.path = a.path
            LEFT JOIN catalog_extraction e ON e.path = f.path
            WHERE a.stamp = f.stamp
              AND a.bytes = f.bytes
              AND a.epoch = f.content_epoch
              AND a.version = {ExpectedVersionSql}
            """;
        return Convert.ToInt32(c.ExecuteScalar());
    }

    public ExtractionProgressState StateDetails()
    {
        var reader = ContentReader.Capture();
        using var db = Open();

        var repairs = new Dictionary<string, (long Stamp, long Bytes, int Epoch, int Version)>(StringComparer.OrdinalIgnoreCase);
        using (var rc = db.CreateCommand())
        {
            rc.CommandText = "SELECT path, stamp, bytes, epoch, version FROM catalog_repair_attempt";
            using var rr = rc.ExecuteReader();
            while (rr.Read())
            {
                repairs[rr.GetString(0)] = (rr.GetInt64(1), rr.GetInt64(2), rr.GetInt32(3), rr.GetInt32(4));
            }
        }

        var unavailablePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var lc = db.CreateCommand())
        {
            // Covered by catalog_move_page(availability, path, ...); skips all 'available' rows.
            lc.CommandText = "SELECT path FROM catalog_location WHERE availability < 'available' OR availability > 'available'";
            using var lr = lc.ExecuteReader();
            while (lr.Read())
            {
                unavailablePaths.Add(lr.GetString(0));
            }
        }

        int names = 0;
        int contentReady = 0;
        int retained = 0;
        int unavailableBlocked = 0;
        var candidates = new List<(string Path, string Root, long Stamp, long Bytes, int Epoch, int ExpectedVersion)>();
        SqliteCommand? pdfExtractionLookup = null;
        try
        {
            int ExpectedVersionFor(string path, int hasText)
            {
                int version = reader.Version(path);
                if (version != 1 && Path.GetExtension(path.AsSpan()).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                {
                    if (pdfExtractionLookup is null)
                    {
                        pdfExtractionLookup = db.CreateCommand();
                        pdfExtractionLookup.CommandText = "SELECT profile, coverage FROM catalog_extraction WHERE path = $p";
                        pdfExtractionLookup.Parameters.Add("$p", SqliteType.Text);
                        pdfExtractionLookup.Prepare();
                    }
                    pdfExtractionLookup.Parameters["$p"].Value = path;
                    using var er = pdfExtractionLookup.ExecuteReader();
                    string profile = "", coverage = "";
                    if (er.Read()) { profile = er.GetString(0); coverage = er.GetString(1); }
                    if (ContentReader.PdfReaderVersionIsFinal(path, profile, coverage, hasText != 0))
                    {
                        return 1;
                    }
                }
                return version;
            }

            // Covered by files_extraction_state without touching inline body text in files.
            using var c = db.CreateCommand();
            c.CommandText = "SELECT path, root, stamp, bytes, content_epoch, body_stamp, body_version, body_has_text FROM files";
            using var r = c.ExecuteReader();
            while (r.Read())
            {
                names++;
                string path = r.GetString(0);
                string root = r.GetString(1);
                long stamp = r.GetInt64(2);
                long bytes = r.GetInt64(3);
                int epoch = r.GetInt32(4);
                long bodyStamp = r.GetInt64(5);
                int bodyVersion = r.GetInt32(6);
                int hasText = r.GetInt32(7);

                if (bodyStamp == stamp)
                {
                    contentReady++;
                }

                bool hasRepair = repairs.TryGetValue(path, out var repair)
                    && repair.Stamp == stamp
                    && repair.Bytes == bytes
                    && repair.Epoch == epoch;

                if (hasRepair)
                {
                    int expected = ExpectedVersionFor(path, hasText);
                    if (repair.Version == expected)
                    {
                        retained++;
                        continue;
                    }
                    if (bodyStamp == stamp && bodyVersion == expected)
                    {
                        continue;
                    }
                    if (unavailablePaths.Contains(path))
                    {
                        unavailableBlocked++;
                    }
                    else
                    {
                        candidates.Add((path, root, stamp, bytes, epoch, expected));
                    }
                    continue;
                }

                if (bodyStamp != stamp)
                {
                    if (unavailablePaths.Contains(path))
                    {
                        unavailableBlocked++;
                    }
                    else
                    {
                        candidates.Add((path, root, stamp, bytes, epoch, ExpectedVersionFor(path, hasText)));
                    }
                    continue;
                }

                int expectedVersion = ExpectedVersionFor(path, hasText);
                if (bodyVersion != expectedVersion)
                {
                    if (unavailablePaths.Contains(path))
                    {
                        unavailableBlocked++;
                    }
                    else
                    {
                        candidates.Add((path, root, stamp, bytes, epoch, expectedVersion));
                    }
                }
            }
        }
        finally
        {
            pdfExtractionLookup?.Dispose();
        }

        int candidateCount = candidates.Count;
        if (candidateCount == 0)
        {
            return new ExtractionProgressState(names, contentReady, 0, retained, unavailableBlocked);
        }

        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var workNodes = ReadWorkGraphExtractStates();
        bool needCandidateScan = candidateCount <= MaxLiveAccessProbeCount
            || workNodes.Values.Any(list => list.Any(v => IsActiveWorkGraphBlock(v, nowMs)))
            || !blockedExtractionSkips.IsEmpty;
        if (!needCandidateScan)
        {
            return new ExtractionProgressState(names, contentReady, candidateCount, retained, unavailableBlocked);
        }

        int actionablePending = 0;
        int candidateBlocked = 0;
        foreach (var candidate in candidates)
        {
            if (TryFindActiveWorkGraphBlock(workNodes, candidate.Path, candidate.Stamp, candidate.Bytes, candidate.Epoch, candidate.ExpectedVersion, nowMs, out _))
            {
                candidateBlocked++;
                continue;
            }

            if (IsBlockedSkipActive(candidate.Path, candidate.Stamp, candidate.Bytes, candidate.Epoch, candidate.ExpectedVersion, nowMs, out _))
            {
                candidateBlocked++;
                continue;
            }

            if (candidateCount <= MaxLiveAccessProbeCount)
            {
                if (!CanAccessPath(candidate.Path, candidate.Root))
                {
                    candidateBlocked++;
                }
                else
                {
                    actionablePending++;
                }
            }
            else
            {
                actionablePending++;
            }
        }

        return new ExtractionProgressState(names, contentReady, actionablePending, retained, unavailableBlocked + candidateBlocked);
    }

    public IReadOnlyList<ExtractionPendingItem> PendingExtractionDetails(int limit = 256)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        var reader = ContentReader.Capture();
        using var db = Open();
        RegisterExpectedVersionFunction(db, reader);
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var workNodes = ReadWorkGraphExtractStates();
        var items = new List<ExtractionPendingItem>();

        using var c = db.CreateCommand();
        c.CommandText = $"""
            SELECT
                f.path,
                f.root,
                f.stamp,
                f.bytes,
                f.body_stamp,
                f.body_version,
                {ExpectedVersionSql} AS expected_version,
                f.content_epoch,
                coalesce(l.availability, 'missing_location') AS availability,
                CASE WHEN {CurrentRepairAttemptExistsSql} THEN 1 ELSE 0 END AS is_retained,
                coalesce(a.reason, '') AS repair_reason
            FROM files f
            LEFT JOIN catalog_extraction e ON e.path = f.path
            LEFT JOIN catalog_location l ON l.path = f.path
            LEFT JOIN catalog_repair_attempt a ON a.path = f.path
            WHERE f.body_stamp != f.stamp
               OR f.body_version != {ExpectedVersionSql}
               OR {CurrentRepairAttemptExistsSql}
            ORDER BY is_retained DESC, CASE WHEN l.availability = 'available' THEN 1 ELSE 0 END ASC, f.path COLLATE NOCASE
            LIMIT $limit
            """;
        c.Parameters.AddWithValue("$limit", limit);
        using var r = c.ExecuteReader();
        while (r.Read())
        {
            string path = r.GetString(0);
            string root = r.GetString(1);
            long stamp = r.GetInt64(2);
            long bytes = r.GetInt64(3);
            long bodyStamp = r.GetInt64(4);
            int bodyVersion = r.GetInt32(5);
            int expectedVersion = r.GetInt32(6);
            int epoch = r.GetInt32(7);
            string availability = r.GetString(8);
            bool isRetained = r.GetInt32(9) != 0;
            string repairReason = r.GetString(10);

            string classification;
            string reason;
            if (isRetained)
            {
                classification = "RetainedRepair";
                reason = string.IsNullOrEmpty(repairReason) ? "no_text" : repairReason;
            }
            else if (availability != "available" && availability != "missing_location")
            {
                classification = "Unavailable";
                reason = availability;
            }
            else if (Excluded(path, root))
            {
                classification = "Excluded";
                reason = "excluded";
            }
            else if (AccessPolicy(root).Check(path) is { Allowed: false } denied)
            {
                classification = "AccessDenied";
                reason = denied.Reason;
            }
            else if (TryFindActiveWorkGraphBlock(workNodes, path, stamp, bytes, epoch, expectedVersion, nowMs, out var node))
            {
                classification = node!.State == "dead_letter" ? "DeadLetter" : "RetryBackoff";
                reason = string.IsNullOrEmpty(node.Error) ? node.State : node.Error;
            }
            else if (IsBlockedSkipActive(path, stamp, bytes, epoch, expectedVersion, nowMs, out var skip))
            {
                classification = skip!.RetryUntilMs > 0 ? "RetryBackoff" : "Blocked";
                reason = skip.Reason;
            }
            else if (bodyStamp != stamp)
            {
                classification = "PendingExtraction";
                reason = "body_stamp_mismatch";
            }
            else
            {
                classification = "PendingVersionUpgrade";
                reason = $"version_mismatch:{bodyVersion}->{expectedVersion}";
            }

            items.Add(new ExtractionPendingItem(
                path,
                classification,
                reason,
                stamp,
                bodyStamp,
                bodyVersion,
                expectedVersion,
                epoch,
                availability));
        }

        return items;
    }

    sealed record WorkGraphExtractNode(long Stamp, long Bytes, int Epoch, string State, string Error, long RetryAtMs, int? Version);

    static bool IsActiveWorkGraphBlock(WorkGraphExtractNode node, long nowMs)
        => node.State == "dead_letter" || (node.State == "retry" && node.RetryAtMs > nowMs);

    static int? TryParseExtractProfileVersion(string profile)
    {
        const string prefix = "extraction-v1|[";
        if (!profile.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }
        ReadOnlySpan<char> span = profile.AsSpan(prefix.Length);
        int end = span.IndexOfAny(',', ']');
        if (end <= 0)
        {
            return null;
        }
        return int.TryParse(span[..end], System.Globalization.CultureInfo.InvariantCulture, out int version) ? version : null;
    }

    static bool TryFindActiveWorkGraphBlock(
        Dictionary<string, List<WorkGraphExtractNode>> workNodes,
        string path,
        long stamp,
        long bytes,
        int epoch,
        int expectedVersion,
        long nowMs,
        out WorkGraphExtractNode? matched)
    {
        matched = null;
        if (!workNodes.TryGetValue(path, out var nodes))
        {
            return false;
        }
        WorkGraphExtractNode? bestRetry = null;
        foreach (var node in nodes)
        {
            if (node.Stamp != stamp || node.Bytes != bytes || node.Epoch != epoch)
            {
                continue;
            }
            if (node.Version is int v && v != expectedVersion)
            {
                continue;
            }
            if (node.State == "dead_letter")
            {
                matched = node;
                return true;
            }
            if (node.State == "retry" && node.RetryAtMs > nowMs
                && (bestRetry is null || node.RetryAtMs > bestRetry.RetryAtMs))
            {
                bestRetry = node;
            }
        }
        if (bestRetry is not null)
        {
            matched = bestRetry;
            return true;
        }
        return false;
    }

    Dictionary<string, List<WorkGraphExtractNode>> ReadWorkGraphExtractStates()
    {
        var result = new Dictionary<string, List<WorkGraphExtractNode>>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(WorkGraphPath))
        {
            return result;
        }
        try
        {
            var conn = new SqliteConnectionStringBuilder
            {
                DataSource = WorkGraphPath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
                DefaultTimeout = 5
            }.ToString();
            using var db = new SqliteConnection(conn);
            db.Open();
            using var c = db.CreateCommand();
            c.CommandText = """
                SELECT s.path, s.stamp, s.bytes, s.epoch, n.state, coalesce(n.error, ''), n.retry_at, coalesce(s.profile, '')
                FROM work_node n
                JOIN work_source s ON s.source = n.source
                WHERE n.stage = 'extract' AND n.state IN ('dead_letter', 'retry')
                """;
            using var r = c.ExecuteReader();
            while (r.Read())
            {
                string path = r.GetString(0);
                if (!result.TryGetValue(path, out var list))
                {
                    list = [];
                    result[path] = list;
                }
                list.Add(new WorkGraphExtractNode(
                    r.GetInt64(1),
                    r.GetInt64(2),
                    r.GetInt32(3),
                    r.GetString(4),
                    r.GetString(5),
                    r.GetInt64(6),
                    TryParseExtractProfileVersion(r.GetString(7))));
            }
        }
        catch (SqliteException)
        {
        }
        catch (IOException)
        {
        }
        return result;
    }
}
