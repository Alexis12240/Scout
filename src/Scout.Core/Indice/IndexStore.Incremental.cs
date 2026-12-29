using Microsoft.Data.Sqlite;

namespace Scout.Core;

/// <param name="Unlisted">A folder that holds entries the catalog has never seen: only a sweep finds what is inside them.</param>
public sealed record CatalogPathReceipt(string Path, bool Confirmed, bool Changed = false, bool Unlisted = false);

public sealed partial class IndexStore
{
    DurableWorkGraph? workGraph;

    public DurableWorkGraph WorkGraph
        => LazyInitializer.EnsureInitialized(ref workGraph, () => new DurableWorkGraph(WorkGraphPath))!;

    public async Task<IReadOnlyList<CatalogPathReceipt>> UpdateVerifiedPathsAsync(
        IReadOnlyList<string> paths,
        IReadOnlyList<string> roots,
        CancellationToken token = default,
        IReadOnlySet<string>? contentChanges = null)
    {
        if (paths.Count > 512)
        {
            throw new ArgumentOutOfRangeException(nameof(paths));
        }
        var captured = paths.Select(NormalizePath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var selected = roots.Select(NormalizePath).OrderByDescending(r => r.Length).ToArray();
        if (captured.Length == 0)
        {
            return Array.Empty<CatalogPathReceipt>();
        }
        var changedContent = contentChanges?.Select(NormalizePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var old = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var existed = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        // Capture prior observation state in one connection before metadata updates run.
        await Task.Run(() =>
        {
            using var preDb = Open();
            foreach (var path in captured)
            {
                token.ThrowIfCancellationRequested();
                old[path] = IsObservedPathCurrent(preDb, path) || IsObservedFolderCurrent(preDb, path);
                existed[path] = CatalogPathExists(preDb, path) || FolderCatalogPathExists(preDb, path);
            }
        }, token).ConfigureAwait(false);

        await UpdateMetadataPathsAsync(captured, selected, false, token).ConfigureAwait(false);

        return await Task.Run<IReadOnlyList<CatalogPathReceipt>>(async () =>
        {
            var results = new List<CatalogPathReceipt>(captured.Length);
            var invalidated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string source = "metadata-receipts/" + Guid.NewGuid().ToString("N");
            foreach (var page in captured.Chunk(128))
            {
                using var turn = await DomainWorkTurn.EnterAsync(WorkGraph, WorkDispatchRoute.Metadata, source, "catalog.receipts", token, BackendWorkKind.Catalog).ConfigureAwait(false);
                using var db = Open();

                if (changedContent is not null)
                {
                    var toInvalidate = new List<string>();
                    foreach (var path in page.Where(changedContent.Contains))
                    {
                        token.ThrowIfCancellationRequested();
                        var root = selected.FirstOrDefault(r => Inside(path, r));
                        if (!old.GetValueOrDefault(path) || root is null || Excluded(path, root))
                        {
                            continue;
                        }
                        if (!AccessPolicy(root).Check(path, out var live).Allowed || !IsObservedPathCurrent(db, path, live))
                        {
                            continue;
                        }
                        toInvalidate.Add(path);
                    }
                    if (toInvalidate.Count > 0)
                    {
                        await writer.WaitAsync(token).ConfigureAwait(false);
                        try
                        {
                            using var tx = db.BeginTransaction();
                            using var invalidateCommand = db.CreateCommand();
                            invalidateCommand.Transaction = tx;
                            invalidateCommand.CommandText = "UPDATE files SET content_epoch=content_epoch+1,body='',body_stamp=-1,body_version=0 WHERE path=$p AND body_stamp=stamp";
                            var pParam = invalidateCommand.Parameters.Add("$p", SqliteType.Text);
                            foreach (var path in toInvalidate)
                            {
                                pParam.Value = path;
                                if (invalidateCommand.ExecuteNonQuery() > 0)
                                {
                                    invalidated.Add(path);
                                }
                            }
                            tx.Commit();
                        }
                        finally
                        {
                            writer.Release();
                        }
                    }
                }

                using var verifyFileCommand = db.CreateCommand();
                verifyFileCommand.CommandText = """
                    SELECT f.stamp,f.bytes,i.native_id,i.created,v.native_serial
                    FROM files f
                    LEFT JOIN catalog_location l ON l.path=f.path
                    LEFT JOIN catalog_instance i ON i.id=l.file_id
                    LEFT JOIN catalog_volume v ON v.id=i.volume_id
                    WHERE f.path=$p AND f.root=$r AND f.stamp=$s AND f.bytes=$b
                    """;
                var vfPath = verifyFileCommand.Parameters.Add("$p", SqliteType.Text);
                var vfRoot = verifyFileCommand.Parameters.Add("$r", SqliteType.Text);
                var vfStamp = verifyFileCommand.Parameters.Add("$s", SqliteType.Integer);
                var vfBytes = verifyFileCommand.Parameters.Add("$b", SqliteType.Integer);

                using var missingCheckCommand = db.CreateCommand();
                missingCheckCommand.CommandText = $"SELECT EXISTS(SELECT 1 FROM files WHERE {CatalogPathRange.Predicate("path")}) OR EXISTS(SELECT 1 FROM catalog_folders WHERE {CatalogPathRange.Predicate("path")})";
                var missPath = missingCheckCommand.Parameters.Add("$range_path", SqliteType.Text);
                var missFrom = missingCheckCommand.Parameters.Add("$range_from", SqliteType.Text);
                var missTo = missingCheckCommand.Parameters.Add("$range_to", SqliteType.Text);

                foreach (var path in page)
                {
                    token.ThrowIfCancellationRequested();
                    var root = selected.FirstOrDefault(r => Inside(path, r));
                    bool confirmed = false, unlisted = false;
                    try
                    {
                        if (root is not null)
                        {
                            if (Excluded(path, root))
                            {
                                confirmed = true;
                            }
                            else if (File.Exists(path) && (File.GetAttributes(path) & (FileAttributes.Hidden | FileAttributes.ReparsePoint)) == 0 && AccessPolicy(root).Check(path, out var live).Allowed)
                            {
                                long stamp;
                                long bytes;
                                if (live is not null)
                                {
                                    stamp = live.Stamp;
                                    bytes = live.Bytes;
                                }
                                else
                                {
                                    var info = new FileInfo(path);
                                    if (!info.Exists)
                                    {
                                        stamp = -1;
                                        bytes = -1;
                                    }
                                    else
                                    {
                                        stamp = info.LastWriteTimeUtc.Ticks;
                                        bytes = info.Length;
                                    }
                                }
                                if (stamp >= 0)
                                {
                                    vfPath.Value = path;
                                    vfRoot.Value = root;
                                    vfStamp.Value = stamp;
                                    vfBytes.Value = bytes;
                                    using var r = verifyFileCommand.ExecuteReader();
                                    confirmed = r.Read() && (r.IsDBNull(2) || (live is not null && live.NativeId == r.GetString(2) && live.Created == r.GetInt64(3) && live.Volume == r.GetString(4)));
                                }
                            }
                            else if (File.Exists(path) && (File.GetAttributes(path) & (FileAttributes.Hidden | FileAttributes.ReparsePoint)) != 0)
                            {
                                // Hidden/reparse files (Office lock files, atomic-save temps) are
                                // never cataloged; the event is exact once no row describes them.
                                using var hiddenCommand = db.CreateCommand();
                                hiddenCommand.CommandText = "SELECT 1 FROM files WHERE path=$p";
                                hiddenCommand.Parameters.AddWithValue("$p", path);
                                confirmed = hiddenCommand.ExecuteScalar() is null;
                            }
                            else if (Directory.Exists(path))
                            {
                                if ((File.GetAttributes(path) & (FileAttributes.Hidden | FileAttributes.ReparsePoint)) == 0)
                                {
                                    var receipt = IsObservedFolderCurrent(db, path) ? CompareFolder(db, path, root, token) : FolderReceipt.Pending;
                                    // One the catalog did not know a moment ago may still be filling
                                    // up: it is compared again before it is taken as known.
                                    bool familiar = existed.GetValueOrDefault(path);
                                    confirmed = receipt == FolderReceipt.Settled && familiar;
                                    // A file missing from a known folder has an event of its own on its way.
                                    unlisted = receipt == FolderReceipt.Unlisted || receipt == FolderReceipt.MissingFile && !familiar;
                                }
                            }
                            else if (Directory.Exists(root) && ConfirmedMissing(path, root))
                            {
                                var (from, to) = CatalogPathRange.Bounds(path);
                                missPath.Value = path;
                                missFrom.Value = from;
                                missTo.Value = to;
                                confirmed = Convert.ToInt64(missingCheckCommand.ExecuteScalar()) == 0;
                            }
                        }
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        confirmed = false;
                    }
                    bool folderPublished = !old.GetValueOrDefault(path) && IsObservedFolderCurrent(db, path);
                    // A directory name is publishable immediately, but its event remains
                    // unconfirmed until the catalog holds what is inside it.
                    results.Add(new(path, confirmed, root is not null && !Excluded(path, root) && (folderPublished || confirmed && (invalidated.Contains(path) || !old.GetValueOrDefault(path) && (File.Exists(path) || existed.GetValueOrDefault(path)))), unlisted));
                }
            }
            // New and changed files jump the extraction backlog.
            QueueExtractionPriority(results.Where(r => r.Changed && r.Confirmed && File.Exists(r.Path)).Select(r => r.Path).ToArray());
            return results;
        }, token).ConfigureAwait(false);
    }

    bool IsObservedPathCurrent(SqliteConnection db, string path)
        => IsObservedPathCurrent(db, path, null);

    bool IsObservedPathCurrent(SqliteConnection db, string path, FileIdentity? observed)
    {
        try
        {
            var actual = observed ?? FileIdentity.Read(path);
            long stamp;
            long bytes;
            if (actual is not null)
            {
                stamp = actual.Stamp;
                bytes = actual.Bytes;
            }
            else
            {
                var info = new FileInfo(path);
                if (!info.Exists)
                {
                    return false;
                }
                stamp = info.LastWriteTimeUtc.Ticks;
                bytes = info.Length;
            }
            using var c = db.CreateCommand();
            c.CommandText = "SELECT f.stamp,f.bytes,i.native_id,i.created,v.native_serial FROM files f LEFT JOIN catalog_location l ON l.path=f.path LEFT JOIN catalog_instance i ON i.id=l.file_id LEFT JOIN catalog_volume v ON v.id=i.volume_id WHERE f.path=$p";
            c.Parameters.AddWithValue("$p", path);
            using var r = c.ExecuteReader();
            if (!r.Read() || stamp != r.GetInt64(0) || bytes != r.GetInt64(1))
            {
                return false;
            }
            return r.IsDBNull(2) || (actual is not null && actual.NativeId == r.GetString(2) && actual.Created == r.GetInt64(3) && actual.Volume == r.GetString(4));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    bool IsObservedFolderCurrent(SqliteConnection db, string path)
    {
        if (!foldersAvailable)
        {
            return false;
        }
        using var c = db.CreateCommand();
        c.CommandText = "SELECT root,stamp FROM catalog_folders WHERE path=$p";
        c.Parameters.AddWithValue("$p", path);
        using var row = c.ExecuteReader();
        return row.Read() && CanAccessDirectory(path, row.GetString(0)) && Directory.GetLastWriteTimeUtc(path).Ticks == row.GetInt64(1);
    }

    static bool CatalogPathExists(SqliteConnection db, string path)
    {
        using var c = db.CreateCommand();
        c.CommandText = "SELECT 1 FROM files WHERE path=$path";
        c.Parameters.AddWithValue("$path", path);
        return c.ExecuteScalar() is not null;
    }

    bool FolderCatalogPathExists(SqliteConnection db, string path)
    {
        if (!foldersAvailable)
        {
            return false;
        }
        using var c = db.CreateCommand();
        c.CommandText = "SELECT 1 FROM catalog_folders WHERE path=$p";
        c.Parameters.AddWithValue("$p", path);
        return c.ExecuteScalar() is not null;
    }
    static readonly TimeSpan DefaultExtractionTurnBudget = TimeSpan.FromSeconds(1);
    const int DefaultExtractionTurnMaxFiles = 64;
    const int ExtractionPageSize = 64;
    const int MaxExtractorCapacity = 32;
    const int MaxRevisionChangedRetriesPerTurn = 2;
    const int MaxRecordedSkipsPerScan = 4096;

    sealed record BlockedExtractionSkip(long Stamp, long Bytes, int Epoch, int ExpectedVersion, string Reason, long RetryUntilMs = 0);
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, BlockedExtractionSkip> blockedExtractionSkips = new(StringComparer.OrdinalIgnoreCase);
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> reportedExtractionSkips = new(StringComparer.OrdinalIgnoreCase);

    void ResetExtractionSkipTracking()
    {
        blockedExtractionSkips.Clear();
        reportedExtractionSkips.Clear();
    }

    bool IsBlockedSkipActive(string path, long stamp, long bytes, int epoch, int expectedVersion, long nowMs, out BlockedExtractionSkip? active)
    {
        if (blockedExtractionSkips.TryGetValue(path, out var skip)
            && skip.Stamp == stamp
            && skip.Bytes == bytes
            && skip.Epoch == epoch
            && skip.ExpectedVersion == expectedVersion)
        {
            if (skip.RetryUntilMs > 0 && nowMs >= skip.RetryUntilMs)
            {
                blockedExtractionSkips.TryRemove(new KeyValuePair<string, BlockedExtractionSkip>(path, skip));
                active = null;
                return false;
            }
            active = skip;
            return true;
        }
        if (MediaFormats.IsAudioVideo(path) && TranscriptionWaits?.Invoke() == true)
        {
            active = new BlockedExtractionSkip(stamp, bytes, epoch, expectedVersion, "transcription_waits", nowMs + 60_000);
            return true;
        }
        if (Changing.ShouldWait(path, stamp))
        {
            active = new BlockedExtractionSkip(stamp, bytes, epoch, expectedVersion, "still_changing", nowMs + 60_000);
            return true;
        }
        active = null;
        return false;
    }

    /// <summary>Tells that audio and video must wait to be transcribed (the computer runs from its
    /// battery). They stay findable by name and pending, and are read later.</summary>
    public Func<bool>? TranscriptionWaits { get; set; }

    /// <summary>Files that another program keeps rewriting wait their turn instead of being read over and over.</summary>
    public ChangingFiles Changing { get; init; } = new();

    void RecordTerminalSkip(string path, string transition, string reason, long stamp, long bytes, int epoch, int expectedVersion, bool writeScanIssue, long retryUntilMs = 0)
    {
        if (blockedExtractionSkips.Count >= MaxRecordedSkipsPerScan)
        {
            blockedExtractionSkips.Clear();
        }
        blockedExtractionSkips[path] = new BlockedExtractionSkip(stamp, bytes, epoch, expectedVersion, reason, retryUntilMs);

        if (reportedExtractionSkips.Count >= MaxRecordedSkipsPerScan)
        {
            reportedExtractionSkips.Clear();
        }
        string dedupeKey = path + "|" + transition + "|" + reason;
        if (reportedExtractionSkips.TryAdd(dedupeKey, 0))
        {
            if (writeScanIssue)
            {
                ScanIssue(path, "extracción", reason);
            }
            RecordExtractionDiagnostic(transition, reason);
        }
    }

    /// <summary>One maintenance turn of content extraction: files that just
    /// changed first (newest first), then the path-ordered backlog. Each turn
    /// reads files until a short time budget is spent (at least one file), so a
    /// new download becomes searchable in seconds instead of waiting its
    /// alphabetical turn behind the backlog one tick at a time.</summary>
    public async Task<bool> ContinueExtractionAsync(CancellationToken token=default)=>
        await ContinueExtractionAsync(DefaultExtractionTurnBudget,DefaultExtractionTurnMaxFiles,token).ConfigureAwait(false)>0;
    /// <returns>Files attempted. A file whose extraction fails still advances
    /// the queue, so one unreadable file never stalls the rest behind backoff.</returns>
    public async Task<int> ContinueExtractionAsync(TimeSpan budget,int maxFiles,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        if(maxFiles<=0||readOnly)return 0;
        if(File.Exists(WorkGraphPath)&&WorkGraph.RearmRecoverableDeadLetters(DurableWorkGraph.CurrentBuildStamp,token)>0)
        {
            ResetExtractionSkipTracking();
        }
        long turnNowMs=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var reader=ContentReader.Capture();
        using var db=Open();RegisterAccess(db);using var c=db.CreateCommand();
        RegisterExpectedVersionFunction(db,reader);
        c.CommandText="SELECT count(*) FROM sqlite_master WHERE name IN ('incremental_extraction_cursor','extraction_priority','extraction_priority_queued')";
        if(Convert.ToInt32(c.ExecuteScalar())<3)
        {
            await writer.WaitAsync(token).ConfigureAwait(false);
            try{c.CommandText="CREATE TABLE IF NOT EXISTS incremental_extraction_cursor(id INTEGER PRIMARY KEY CHECK(id=1),path TEXT NOT NULL);"+ExtractionPrioritySchema;c.ExecuteNonQuery();}
            finally{writer.Release();}
        }
        // Stale: the stored body is older than the file or than the reader version. Access
        // opens a file handle; SQLite evaluates that call before the version test on every
        // row, so a scan with nothing stale opened every cataloged file (28,019 handles per
        // pass on a real profile, the extraction loop's constant CPU). Access is therefore
        // checked in C#, only for stale candidates.
        const string Stale=StaleExtractionSql;
        const string Pending=Stale+" AND scout_access(f.path,f.root)=1";
        const int Page=ExtractionPageSize;
        int terminalSkips=0;
        // First accessible row of a page of stale candidates; Last is the page's last path.
        ((string Path,bool Repair)? Found,string? Last,int Count,int CachedBlocked) Accessible()
        {
            (string Path,bool Repair)? found=null;string? last=null;int count=0,cachedBlocked=0;
            using(token.Register(c.Cancel))using(var row=c.ExecuteReader())
                while(row.Read())
                {
                    count++;last=row.GetString(0);
                    string root=row.GetString(2);
                    long stamp=row.GetInt64(3);long bytes=row.GetInt64(4);int epoch=row.GetInt32(5);int expectedVersion=row.GetInt32(6);
                    if(found is null)
                    {
                        if(IsBlockedSkipActive(last,stamp,bytes,epoch,expectedVersion,turnNowMs,out _))
                        {
                            cachedBlocked++;
                            continue;
                        }
                        if(CanAccessPath(last,root)){found=(last,row.GetBoolean(1));break;}
                        string reason=Excluded(last,root)?"excluded":AccessPolicy(root).Check(last).Reason;
                        RecordTerminalSkip(last,"access_denied",reason,stamp,bytes,epoch,expectedVersion,writeScanIssue:reason!="excluded");
                        terminalSkips++;
                    }
                }
            return(found,last,count,cachedBlocked);
        }
        string? pendingScanCursor = null;
        int visitedSinceCursorFlush = 0;
        void FlushScanCursor()
        {
            if (pendingScanCursor is null) return;
            c.Parameters.Clear(); c.Parameters.AddWithValue("$p", pendingScanCursor);
            writer.Wait(token);
            try
            {
                c.CommandText = "INSERT INTO incremental_extraction_cursor VALUES(1,$p) ON CONFLICT(id) DO UPDATE SET path=excluded.path";
                c.ExecuteNonQuery();
            }
            finally { writer.Release(); }
            pendingScanCursor = null;
            visitedSinceCursorFlush = 0;
        }
        (string Path,bool Repair)? Next(out bool priority)
        {
            priority=true;
            c.Parameters.Clear();
            c.CommandText=$"SELECT f.path,f.body_stamp=f.stamp AND f.body_has_text=1,f.root,f.stamp,f.bytes,f.content_epoch,{ExpectedVersionSql} FROM extraction_priority p CROSS JOIN files f ON f.path=p.path LEFT JOIN catalog_extraction e ON e.path=f.path WHERE {Stale} ORDER BY p.queued DESC LIMIT {Page}";
            var queuedPage=Accessible();
            if(queuedPage.Found is {} queued)return queued;
            // Every queued file is current, gone or not accessible: prune only obsolete entries so concurrent queues survive.
            if(queuedPage.Count==0||queuedPage.CachedBlocked<queuedPage.Count)
            {
                c.CommandText="SELECT EXISTS(SELECT 1 FROM extraction_priority)";
                if(Convert.ToInt64(c.ExecuteScalar())!=0)
                {
                    writer.Wait(token);
                    try
                    {
                        c.CommandText=$"DELETE FROM extraction_priority WHERE NOT EXISTS(SELECT 1 FROM files f LEFT JOIN catalog_extraction e ON e.path=f.path WHERE f.path=extraction_priority.path AND ({Pending}))";
                        c.ExecuteNonQuery();
                    }
                    finally{writer.Release();}
                }
            }
            priority=false;
            string after;
            if(pendingScanCursor is not null) after=pendingScanCursor;
            else { c.CommandText="SELECT path FROM incremental_extraction_cursor WHERE id=1"; after=c.ExecuteScalar() as string??""; }
            for(int attempt=0;attempt<2;attempt++)
            {
                while(true)
                {
                    token.ThrowIfCancellationRequested();
                    c.CommandText=$"SELECT f.path,f.body_stamp=f.stamp AND f.body_has_text=1,f.root,f.stamp,f.bytes,f.content_epoch,{ExpectedVersionSql} FROM files f LEFT JOIN catalog_extraction e ON e.path=f.path WHERE {Stale} AND f.path COLLATE NOCASE>$after COLLATE NOCASE ORDER BY f.path COLLATE NOCASE LIMIT {Page}";
                    c.Parameters.Clear();c.Parameters.AddWithValue("$after",after);
                    var page=Accessible();
                    if(page.Found is {} next)return next;
                    if(page.Count<Page)break;
                    after=page.Last!;
                }
                after="";
            }
            return null;
        }
        void Consume(string? path,bool priority)
        {
            if(priority)
            {
                writer.Wait(token);
                try
                {
                    c.Parameters.Clear();c.Parameters.AddWithValue("$p",path??"");
                    c.CommandText="DELETE FROM extraction_priority WHERE path=$p";
                    c.ExecuteNonQuery();
                }
                finally{writer.Release();}
                return;
            }
            if(path is null)
            {
                pendingScanCursor = null;
                visitedSinceCursorFlush = 0;
                c.CommandText="SELECT EXISTS(SELECT 1 FROM incremental_extraction_cursor WHERE id=1 AND path!='')";
                if(Convert.ToInt64(c.ExecuteScalar())==0)return;
                writer.Wait(token);
                try
                {
                    c.Parameters.Clear();c.Parameters.AddWithValue("$p","");
                    c.CommandText="INSERT INTO incremental_extraction_cursor VALUES(1,$p) ON CONFLICT(id) DO UPDATE SET path=excluded.path";
                    c.ExecuteNonQuery();
                }
                finally{writer.Release();}
                return;
            }
            pendingScanCursor = path;
            visitedSinceCursorFlush++;
            if (visitedSinceCursorFlush >= 16) FlushScanCursor();
        }
        // Files that are skipped, deferred by the work graph or already current are not
        // attempts, but they still spend the turn: the budget counts every visit.
        var watch=System.Diagnostics.Stopwatch.StartNew();int attempted=0,visited=0;ExtractionCoordinator? extractor=null;
        var finished=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var revisionRetries=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, List<WorkGraphExtractNode>>? cachedWorkNodes = null;
        Dictionary<string, List<WorkGraphExtractNode>> GetWorkNodes() => cachedWorkNodes ??= ReadWorkGraphExtractStates();
        Exception? turnFailure=null;
        try
        {
            while(attempted<maxFiles&&(visited==0||watch.Elapsed<budget))
            {
                token.ThrowIfCancellationRequested();
                int waveLimit = budget < TimeSpan.FromMilliseconds(200)
                    ? 1
                    : Math.Min(maxFiles - attempted, Math.Clamp(ResourceGovernor.Process.Policy.BackgroundParallelism, 1, 4));
                var wave = new List<(string Path, bool Priority, ExtractionRevision Revision)>(waveLimit);
                while (wave.Count < waveLimit && (visited == 0 || watch.Elapsed < budget))
                {
                    token.ThrowIfCancellationRequested();
                    (string Path, bool Repair)? next; bool priority;
                    try { next = Next(out priority); }
                    catch (SqliteException) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
                    if (next is not { } candidate) { if (wave.Count == 0) Consume(null, false); break; }
                    if (finished.Contains(candidate.Path) || wave.Any(w => string.Equals(w.Path, candidate.Path, StringComparison.OrdinalIgnoreCase))) break;
                    // Transcribing loads a model of 1.5 GB for each file: never two in the same wave.
                    if (MediaFormats.IsAudioVideo(candidate.Path) && wave.Any(w => MediaFormats.IsAudioVideo(w.Path))) break;
                    Consume(candidate.Path, priority); visited++;
                    var revision = CaptureExtractionRevision(candidate.Path, reader.Version(candidate.Path), candidate.Repair);
                    if (revision is null || (!revision.Repair && revision.BodyStamp == revision.Document.Stamp && revision.Document.ContentVersion == revision.RequestedVersion))
                    {
                        finished.Add(candidate.Path);
                        continue;
                    }
                    Changing.ReadStarted(candidate.Path, revision.Document.Stamp);
                    wave.Add((candidate.Path, priority, revision));
                }
                if (wave.Count == 0) break;

                extractor ??= new ExtractionCoordinator(this, reader, capacity: Math.Clamp(maxFiles, 1, MaxExtractorCapacity));
                var tasks = new Task<ExtractionCommitResult>[wave.Count];
                for (int w = 0; w < wave.Count; w++)
                {
                    tasks[w] = extractor.ExtractAsync(wave[w].Revision, token);
                }

                // The files of a wave are read at once. One that fails must not hide what
                // happened to the others: every result is kept, then the failure surfaces.
                System.Runtime.ExceptionServices.ExceptionDispatchInfo? waveFailure = null;
                for (int w = 0; w < wave.Count; w++)
                {
                    var (candPath, candPriority, revision) = wave[w];
                    try
                    {
                        var result = await tasks[w].ConfigureAwait(false);
                        if (result.State == ExtractionCommitState.RevisionChanged)
                        {
                            int count = revisionRetries.GetValueOrDefault(candPath) + 1;
                            revisionRetries[candPath] = count;
                            if (count >= MaxRevisionChangedRetriesPerTurn) { finished.Add(candPath); attempted++; }
                            continue;
                        }
                        finished.Add(candPath);
                        if (result.State == ExtractionCommitState.RepairFailed)
                        {
                            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                            cachedWorkNodes = null;
                            var workNodes = GetWorkNodes();
                            long retryUntilMs = TryFindActiveWorkGraphBlock(workNodes, candPath, revision.Document.Stamp, revision.Document.Bytes, revision.Document.RevisionEpoch, revision.RequestedVersion, nowMs, out var failedNode)
                                ? (failedNode!.State == "dead_letter" ? 0 : failedNode.RetryAtMs)
                                : checked(nowMs + (long)TimeSpan.FromMinutes(30).TotalMilliseconds);
                            string reason = string.IsNullOrEmpty(result.Reason) ? "repair_failed" : result.Reason;
                            RecordTerminalSkip(candPath, "repair_failed", reason, revision.Document.Stamp, revision.Document.Bytes, revision.Document.RevisionEpoch, revision.RequestedVersion, writeScanIssue: true, retryUntilMs: retryUntilMs);
                            terminalSkips++;
                        }
                        else if (result.State == ExtractionCommitState.RetainedRepair)
                        {
                            string reason = string.IsNullOrEmpty(result.Reason) ? "no_text" : result.Reason;
                            RecordExtractionDiagnostic("retained_repair", reason);
                            terminalSkips++;
                        }
                        else if (result.State == ExtractionCommitState.AccessDenied)
                        {
                            string reason = string.IsNullOrEmpty(result.Reason) ? "access_denied" : result.Reason;
                            RecordTerminalSkip(candPath, "access_denied", reason, revision.Document.Stamp, revision.Document.Bytes, revision.Document.RevisionEpoch, revision.RequestedVersion, writeScanIssue: true);
                            terminalSkips++;
                        }
                        else if (result.State == ExtractionCommitState.Deferred && result.Reason == "durable-work-not-admitted")
                        {
                            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                            var workNodes = GetWorkNodes();
                            if (TryFindActiveWorkGraphBlock(workNodes, candPath, revision.Document.Stamp, revision.Document.Bytes, revision.Document.RevisionEpoch, revision.RequestedVersion, nowMs, out var node))
                            {
                                if (node!.State == "dead_letter")
                                {
                                    string reason = string.IsNullOrEmpty(node.Error) ? "dead_letter" : node.Error;
                                    RecordTerminalSkip(candPath, "blocked_dead_letter", reason, revision.Document.Stamp, revision.Document.Bytes, revision.Document.RevisionEpoch, revision.RequestedVersion, writeScanIssue: true, retryUntilMs: 0);
                                    terminalSkips++;
                                }
                                else if (node.State == "retry" && node.RetryAtMs > nowMs)
                                {
                                    string reason = string.IsNullOrEmpty(node.Error) ? "retry_backoff" : node.Error;
                                    RecordTerminalSkip(candPath, "deferred_backoff", reason, revision.Document.Stamp, revision.Document.Bytes, revision.Document.RevisionEpoch, revision.RequestedVersion, writeScanIssue: false, retryUntilMs: node.RetryAtMs);
                                    terminalSkips++;
                                }
                            }
                        }
                        if (result.State is not (ExtractionCommitState.Deferred or ExtractionCommitState.AlreadyCurrent)) { attempted++; WorkThroughputMetrics.ObserveExtractedFile(DatabasePath); }
                    }
                    catch (Exception error)
                    {
                        // A cancelled turn returns each of its fresh files to the front of the queue.
                        if (error is OperationCanceledException && candPriority) QueueExtractionPriority([candPath]);
                        waveFailure ??= System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error);
                    }
                }
                if (waveFailure is not null)
                {
                    token.ThrowIfCancellationRequested();
                    waveFailure.Throw();
                }
            }
        }
        catch(Exception ex) when(ex is not OperationCanceledException)
        {
            turnFailure=ex;
            RecordExtractionDiagnostic("turn_failed",null,ex,watch.ElapsedMilliseconds,attempted);
            throw;
        }
        finally
        {
            if(!token.IsCancellationRequested)
            {
                try { FlushScanCursor(); } catch (OperationCanceledException) { } catch (SqliteException) { }
            }
            if(extractor is not null)await extractor.DisposeAsync().ConfigureAwait(false);
            if(turnFailure is null&&(attempted>0||terminalSkips>0))
            {
                RecordExtractionDiagnostic("turn_completed",null,null,watch.ElapsedMilliseconds,attempted,retainedCount:terminalSkips>0?terminalSkips:null);
            }
        }
        return attempted;
    }
    // The queue is read newest first and is usually empty. With planner statistics of an empty
    // queue next to a large catalog SQLite chose to scan every file and probe the queue per row
    // (measured on a real catalog: 0.5 ms became 1.3 s per file), with or without this index.
    // The reader therefore fixes the queue as the outer loop (CROSS JOIN, SQLite's documented
    // join-order control); the index lets it walk the queue in queued order without a sort.
    const string ExtractionPrioritySchema="CREATE TABLE IF NOT EXISTS extraction_priority(path TEXT PRIMARY KEY COLLATE NOCASE,queued INTEGER NOT NULL);"+
        "CREATE INDEX IF NOT EXISTS extraction_priority_queued ON extraction_priority(queued);";
    /// <summary>Files confirmed new or changed by the change journal are read before the backlog.</summary>
    public void QueueExtractionPriority(IReadOnlyCollection<string> paths)
    {
        if(paths.Count==0||readOnly)return;
        writer.Wait();
        try
        {
            using var db=Open();using var tx=db.BeginTransaction();using var c=db.CreateCommand();c.Transaction=tx;
            c.CommandText=ExtractionPrioritySchema;c.ExecuteNonQuery();
            c.CommandText="INSERT INTO extraction_priority VALUES($p,$q) ON CONFLICT(path) DO UPDATE SET queued=excluded.queued";
            var p=c.Parameters.Add("$p",SqliteType.Text);var q=c.Parameters.Add("$q",SqliteType.Integer);
            foreach(string path in paths){p.Value=path;q.Value=DateTime.UtcNow.Ticks;c.ExecuteNonQuery();}
            tx.Commit();
        }
        finally{writer.Release();}
    }
    /// <summary>True while files queued by the change journal still wait to be read.</summary>
    public bool HasPriorityExtraction()
    {
        if(readOnly)return false;
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText=ExtractionPrioritySchema;c.ExecuteNonQuery();
        c.CommandText="SELECT EXISTS(SELECT 1 FROM extraction_priority)";
        return Convert.ToInt64(c.ExecuteScalar())!=0;
    }
}
