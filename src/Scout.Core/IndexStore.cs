using Microsoft.Data.Sqlite;
using System.Text.RegularExpressions;
namespace Scout.Core;
public sealed partial class IndexStore
{
    [GeneratedRegex(@"^\.[\p{L}\p{N}_+\-#]{1,32}(?:\.[\p{L}\p{N}_+\-#]{1,16})*$", RegexOptions.CultureInvariant)]
    private static partial Regex ExtensionQueryRegex();

    sealed record CachedPdfTextStore(string Path, PdfPageTextStore Store);
    sealed record CachedTranscriptStore(string Path, TranscriptStore Store);

    readonly string connectionString;
    readonly bool readOnly;
    readonly NameIndexCache nameIndexCache = new();
    long catalogMetadataRevision;
    CachedPdfTextStore? cachedPdfTextStore;
    CachedTranscriptStore? cachedTranscriptStore;
    public void ClearMemoryCaches()
    {
        nameIndexCache.Clear();
        Volatile.Write(ref cachedPdfTextStore, null);
        Volatile.Write(ref cachedTranscriptStore, null);
        Volatile.Write(ref cachedSemanticEligibility, null);
    }
    internal void InvalidateNameIndex() => Interlocked.Increment(ref catalogMetadataRevision);
    internal long NameIndexFullRebuildCount => nameIndexCache.FullRebuildCount;
    internal long NameIndexIncrementalPatchCount => nameIndexCache.IncrementalPatchCount;
    public bool IsReadOnly => readOnly;
    public CoordinatorHealthSupervisor Health {get;}
    public string WorkGraphPath {get;}
    public string MftCachePath {get;}
    public string ChangeJournalPath {get;}
    public string ContentHashesPath {get;}
    public string SemanticJobsPath {get;}
    public string PdfTextPath {get;private set;}="";
    public string MediaDatabasePath {get;}
    public string ResolveTranscriptPath()
    {
        string directory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(DatabasePath))!;
        string media = System.IO.Path.Combine(directory, ScoutStoragePaths.MediaFileName);
        string legacy = System.IO.Path.Combine(directory, ScoutStoragePaths.LegacyTranscriptsFileName);
        if (ScoutStoragePaths.IsConsolidatedCatalogPath(DatabasePath) || (File.Exists(media) && !File.Exists(legacy)))
            return media;
        return legacy;
    }
    internal const long MaxIssueReportBytes = 256 * 1024;
    public string IssueReportPath {get;private set;}="";
    readonly object issueReportGate = new();
    int scanExcluded;
    public int ScanExcluded=>Volatile.Read(ref scanExcluded);
    public string DiscoveryReport {get;private set;}="Win32";
    void ScanIssue(string path,string phase,string reason)
    {
        // The report is local, belongs to this catalog, and records actual failures.
        try
        {
            lock(issueReportGate)
            {
                var line=System.Text.Json.JsonSerializer.Serialize(new{time=DateTimeOffset.Now,path,phase,reason})+Environment.NewLine;
                var current=new FileInfo(IssueReportPath);
                if(current.Exists&&current.Length+System.Text.Encoding.UTF8.GetByteCount(line)>MaxIssueReportBytes)
                {
                    File.Move(IssueReportPath,IssueReportPath+".previous",overwrite:true);
                }
                File.AppendAllText(IssueReportPath,line);
            }
        }
        catch(IOException){}catch(UnauthorizedAccessException){}
    }
    string? DiagnosticDirectory => readOnly ? null : System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(DatabasePath));
    void RecordExtractionDiagnostic(string transition,string? reasonCode=null,Exception? error=null,long? elapsedMs=null,int? processedCount=null,int? pendingCount=null,int? retainedCount=null,int? blockedCount=null)
    {
        if(readOnly||DiagnosticDirectory is not {Length:>0} directory)return;
        var entry=DiagnosticEventLog.Create("extraction","IndexStore",transition,reasonCode,error,elapsedMs,processedCount,pendingCount,retainedCount,blockedCount);
        _=DiagnosticEventLog.Record(entry,()=>directory);
    }
    readonly SemaphoreSlim writer = new(1);
    public void ConfigureAccess(IEnumerable<string> roots,IEnumerable<string>? exclusions=null)
    {
        var configured=roots.Select(System.IO.Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        IReadOnlyList<string>? excluded=exclusions?.ToArray();
        // One publication: a concurrent check sees the old pair or the new pair, never a mix.
        PublishAccess(current=>new(configured,excluded??current.Exclusions));
        ResetExtractionSkipTracking();
    }
    public bool CanAccessPath(string path)
    {
        using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT root FROM files WHERE path=$p";c.Parameters.AddWithValue("$p",path);
        return c.ExecuteScalar() is string root&&CanAccessPath(path,root);
    }
    bool CanAccessPath(string path,string root)
        =>!Excluded(path,root)&&AccessPolicy(root).IsAllowed(path);
    bool IsObservedPathCurrent(string path)
    {
        try
        {
            var actual=FileIdentity.Read(path);var info=new FileInfo(path);
            using var db=Open();using var c=db.CreateCommand();
            c.CommandText="SELECT f.stamp,f.bytes,i.native_id,i.created,v.native_serial FROM files f LEFT JOIN catalog_location l ON l.path=f.path LEFT JOIN catalog_instance i ON i.id=l.file_id LEFT JOIN catalog_volume v ON v.id=i.volume_id WHERE f.path=$p";c.Parameters.AddWithValue("$p",path);
            using var r=c.ExecuteReader();if(!r.Read()||!info.Exists||info.LastWriteTimeUtc.Ticks!=r.GetInt64(0)||info.Length!=r.GetInt64(1))return false;
            return r.IsDBNull(2)||(actual is not null&&actual.NativeId==r.GetString(2)&&actual.Created==r.GetInt64(3)&&actual.Volume==r.GetString(4));
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return false;}
    }
    void RegisterAccess(SqliteConnection db)=>db.CreateFunction<string,string,int>("scout_access",(path,root)=>CanAccessPath(path,root)?1:0);
    public Task<IReadOnlyList<string>> RemoveExcludedDerivativesAsync(CancellationToken token=default)=>Task.Run<IReadOnlyList<string>>(()=>
    {
        using var db=Open();var removed=new List<string>();
        using(var c=db.CreateCommand())
        {
            c.CommandText="SELECT path,root FROM files";using var r=c.ExecuteReader();
            while(r.Read())
            {
                token.ThrowIfCancellationRequested();var path=r.GetString(0);var root=r.GetString(1);
                // Only explicit configuration removes derivatives. Offline/ACL failure
                // is not a deletion policy and must preserve resumable work.
                if(Excluded(path,root)||(accessRoots is not null&&!accessRoots.Any(r=>Inside(path,r))))removed.Add(path);
            }
        }
        writer.Wait(token);try
        {
            using var tx=db.BeginTransaction();foreach(var path in removed)
            {
                token.ThrowIfCancellationRequested();using var c=db.CreateCommand();c.Transaction=tx;
                c.CommandText="DELETE FROM files WHERE path=$p; DELETE FROM catalog_extraction WHERE path=$p; DELETE FROM catalog_body_history WHERE path=$p; DELETE FROM catalog_repair_attempt WHERE path=$p; UPDATE catalog_location SET availability='excluded' WHERE path=$p";
                c.Parameters.AddWithValue("$p",path);c.ExecuteNonQuery();
            }
            tx.Commit();InvalidateNameIndex();return removed;
        }
        finally{writer.Release();}
    },token);
    public IndexStore(string database):this(database,false){}
    public IndexStore(string database,bool readOnly):this(database,readOnly,null){}
    public IndexStore(string database,bool readOnly,CoordinatorHealthSupervisor? health):this(database,readOnly,health,null){}
    public IndexStore(string database,bool readOnly,CoordinatorHealthSupervisor? health,IContentRevisionObserver? revisionObserver)
    {
        this.readOnly=readOnly;Health=health??new();this.revisionObserver=revisionObserver;
        string fullDatabase=System.IO.Path.GetFullPath(database);
        string directory=System.IO.Path.GetDirectoryName(fullDatabase)!;
        bool consolidated=ScoutStoragePaths.IsConsolidatedCatalogPath(fullDatabase);
        WorkGraphPath=fullDatabase;
        MftCachePath=fullDatabase;
        ChangeJournalPath=fullDatabase;
        ContentHashesPath=fullDatabase;
        SemanticJobsPath=fullDatabase;
        PdfTextPath=consolidated
            ? System.IO.Path.Combine(directory,ScoutStoragePaths.MediaFileName)
            : fullDatabase+ScoutStoragePaths.LegacyPdfPagesSuffix;
        MediaDatabasePath=consolidated
            ? System.IO.Path.Combine(directory,ScoutStoragePaths.MediaFileName)
            : System.IO.Path.Combine(directory,ScoutStoragePaths.LegacySemanticMultimodalFileName);
        IssueReportPath=fullDatabase+".issues.jsonl";
        if(!readOnly)Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(database))!);
        connectionString = new SqliteConnectionStringBuilder { DataSource = database, ForeignKeys = true, DefaultTimeout = 10, Mode=readOnly?SqliteOpenMode.ReadOnly:SqliteOpenMode.ReadWriteCreate }.ToString();
        if(readOnly){using var existing=Open();foldersAvailable=HasFolderSchema(existing);return;}
        using var db=Open();
        MigrateSchema(db);
    }
    SqliteConnection Open()
    {
        var db = new SqliteConnection(connectionString);
        db.Open();
        using (var pragma = db.CreateCommand())
        {
            pragma.CommandText = "PRAGMA mmap_size=67108864; PRAGMA temp_store=MEMORY;";
            pragma.ExecuteNonQuery();
        }
        SqlitePlannerStatistics.RefreshDue(db);
        return db;
    }
    public IReadOnlyList<CatalogEntry> CatalogEntries()
    {
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText="SELECT l.path,l.file_id,l.revision_id,i.provider,l.availability FROM catalog_location l JOIN catalog_instance i ON i.id=l.file_id ORDER BY l.path";
        var result=new List<CatalogEntry>();using var r=c.ExecuteReader();
        while(r.Read())result.Add(new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4)));return result;
    }
    public Task<ContentIdentityResult> VerifyContentAsync(string path,string securityScope,long maxBytes,CancellationToken token=default)
        =>VerifyContentAsync(path,securityScope,maxBytes,token,false);

    internal (ContentIdentityResult Result, string? ReplacementRevisionId, int UpdatedEpoch, long UpdatedBodyStamp) TryCommitPrecomputedContentForExtraction(
        IndexedDocument doc, ContentIdentity.Verified verified, string securityScope, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(securityScope)) throw new ArgumentException("A security scope is required.", nameof(securityScope));
        token.ThrowIfCancellationRequested();
        if (VerifiedContent(doc, securityScope) is { } existing && string.Equals(existing, verified.Key, StringComparison.Ordinal))
        {
            return (new ContentIdentityResult("verified", existing, doc.Bytes), null, doc.RevisionEpoch, 0);
        }
        return CommitVerifiedContentCore(doc.Path, securityScope, doc.RevisionEpoch, verified, token);
    }

    internal Task<(ContentIdentityResult Result, string? ReplacementRevisionId, int UpdatedEpoch, long UpdatedBodyStamp)> VerifyContentForExtractionAsync(
        IndexedDocument doc, FileStream openSource, string securityScope, long maxBytes, long currentBodyStamp, CancellationToken token = default)
        => Task.Run(async () =>
        {
            if (string.IsNullOrWhiteSpace(securityScope)) throw new ArgumentException("A security scope is required.", nameof(securityScope));
            if (maxBytes < 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));
            token.ThrowIfCancellationRequested();
            if (VerifiedContent(doc, securityScope) is { } existing)
            {
                return (new ContentIdentityResult("verified", existing, doc.Bytes), (string?)null, doc.RevisionEpoch, currentBodyStamp);
            }
            ContentIdentity.Verified? verified = null;
            try { verified = ContentIdentity.ReadFromOpenStream(openSource, securityScope, maxBytes, token); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (new ContentIdentityResult("unavailable"), (string?)null, doc.RevisionEpoch, currentBodyStamp); }
            if (verified is not null)
            {
                return CommitVerifiedContentCore(doc.Path, securityScope, doc.RevisionEpoch, verified, token);
            }
            var fallback = await VerifyContentAsync(doc.Path, securityScope, maxBytes, token, false).ConfigureAwait(false);
            return (fallback, (string?)null, doc.RevisionEpoch, currentBodyStamp);
        }, token);
    Task<ContentIdentityResult> VerifyContentAsync(string path,string securityScope,long maxBytes,CancellationToken token,bool completedOnly)
        =>Task.Run(()=>
        {
            if(string.IsNullOrWhiteSpace(securityScope))throw new ArgumentException("A security scope is required.",nameof(securityScope));
            if(maxBytes<0)throw new ArgumentOutOfRangeException(nameof(maxBytes));
            token.ThrowIfCancellationRequested();
            if(!CanAccessPath(path))return new ContentIdentityResult("access_denied");
            long capturedEpoch;
            using(var observed=Open())using(var command=observed.CreateCommand())
            {command.CommandText="SELECT content_epoch FROM files WHERE path=$p";command.Parameters.AddWithValue("$p",path);if(command.ExecuteScalar() is not long epoch)return new ContentIdentityResult("revision_changed");capturedEpoch=epoch;}
            ContentIdentity.Verified? verified;
            try{verified=ContentIdentity.Read(path,securityScope,maxBytes,token,ContentIdentity.CheckpointDatabase(new SqliteConnectionStringBuilder(connectionString).DataSource),completedOnly);}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return new ContentIdentityResult("unavailable");}
            if(verified is null)return new ContentIdentityResult("unverified_or_budget");
            return CommitVerifiedContent(path,securityScope,capturedEpoch,verified,token);
        },token);
    ContentIdentityResult CommitVerifiedContent(string path, string securityScope, long capturedEpoch, ContentIdentity.Verified verified, CancellationToken token)
        => CommitVerifiedContentCore(path, securityScope, capturedEpoch, verified, token).Result;

    (ContentIdentityResult Result, string? ReplacementRevisionId, int UpdatedEpoch, long UpdatedBodyStamp) CommitVerifiedContentCore(
        string path, string securityScope, long capturedEpoch, ContentIdentity.Verified verified, CancellationToken token)
    {
        writer.Wait(token);
        try
        {
            using var db=Open();using var tx=db.BeginTransaction();using var c=db.CreateCommand();c.Transaction=tx;
            c.CommandText="SELECT l.revision_id FROM catalog_location l JOIN catalog_instance i ON i.id=l.file_id JOIN catalog_volume v ON v.id=i.volume_id JOIN catalog_revision r ON r.id=l.revision_id WHERE l.path=$p AND l.availability='available' AND v.native_serial=$serial AND i.native_id=$native AND i.created=$created AND r.stamp=$stamp AND r.bytes=$bytes AND EXISTS(SELECT 1 FROM files f WHERE f.path=l.path AND f.content_epoch=$epoch)";
            c.Parameters.AddWithValue("$p",path);c.Parameters.AddWithValue("$serial",verified.Identity.Volume);c.Parameters.AddWithValue("$native",verified.Identity.NativeId);c.Parameters.AddWithValue("$created",verified.Identity.Created);c.Parameters.AddWithValue("$stamp",verified.Identity.Stamp);c.Parameters.AddWithValue("$bytes",verified.Bytes);c.Parameters.AddWithValue("$epoch",capturedEpoch);
            var revision=c.ExecuteScalar() as string;
            if(revision is null)return (new ContentIdentityResult("revision_changed",null,verified.Bytes),null,checked((int)capturedEpoch),-1);
            c.Parameters.Clear();c.CommandText="SELECT c.id FROM catalog_revision_content rc JOIN catalog_content c ON c.id=rc.content_id WHERE rc.revision_id=$r AND c.security_scope=$scope AND c.id!=$id LIMIT 1";
            c.Parameters.AddWithValue("$r",revision);c.Parameters.AddWithValue("$scope",securityScope);c.Parameters.AddWithValue("$id",verified.Key);
            string? replacementRevisionId = null;
            int updatedEpoch = checked((int)capturedEpoch);
            long updatedBodyStamp = 0;
            if(c.ExecuteScalar() is not null)
            {
                var replacement=Guid.NewGuid().ToString("N");
                c.Parameters.Clear();c.CommandText="""
                    INSERT OR IGNORE INTO catalog_body_history SELECT $r,f.path,f.body,f.body_version,f.content_epoch,$now FROM files f JOIN catalog_location l ON l.path=f.path WHERE l.revision_id=$r;
                    INSERT INTO catalog_revision SELECT $new,file_id,stamp,bytes,$now,'verified_changed' FROM catalog_revision WHERE id=$r;
                    UPDATE files SET body='',body_stamp=-1,content_epoch=content_epoch+1 WHERE path IN (SELECT path FROM catalog_location WHERE revision_id=$r);
                    DELETE FROM catalog_extraction WHERE path IN (SELECT path FROM catalog_location WHERE revision_id=$r);
                    UPDATE catalog_location SET revision_id=$new WHERE revision_id=$r;
                    SELECT content_epoch FROM files WHERE path=$p;
                    """;
                c.Parameters.AddWithValue("$r",revision);c.Parameters.AddWithValue("$new",replacement);c.Parameters.AddWithValue("$now",DateTime.UtcNow.Ticks);c.Parameters.AddWithValue("$p",path);
                updatedEpoch = Convert.ToInt32(c.ExecuteScalar());
                revision=replacement;
                replacementRevisionId = replacement;
                updatedBodyStamp = -1;
            }
            c.Parameters.Clear();c.CommandText="INSERT OR IGNORE INTO catalog_content VALUES($id,$scope,'SHA-256',$hash,$bytes); INSERT OR IGNORE INTO catalog_revision_content VALUES($revision,$id)";
            c.Parameters.AddWithValue("$id",verified.Key);c.Parameters.AddWithValue("$scope",securityScope);c.Parameters.AddWithValue("$hash",verified.Hash);c.Parameters.AddWithValue("$bytes",verified.Bytes);c.Parameters.AddWithValue("$revision",revision);
            token.ThrowIfCancellationRequested();c.ExecuteNonQuery();tx.Commit();
            return (new ContentIdentityResult("verified",verified.Key,verified.Bytes), replacementRevisionId, updatedEpoch, updatedBodyStamp);
        }
        finally{writer.Release();}
    }
    public int Count() { using var db = Open(); using var c = db.CreateCommand(); c.CommandText = "SELECT count(*) FROM files"; return Convert.ToInt32(c.ExecuteScalar()); }
    public List<Hit> SearchNames(string text,string? root=null,CancellationToken token=default,SearchQuery? filter=null,int limit=100)
    {
        token.ThrowIfCancellationRequested();
        string trimmed=text.Trim();
        if(trimmed.Length==0&&filter?.HasFilters==true)return SearchExtension("",root,token,filter,limit);
        if(ExtensionQueryRegex().IsMatch(trimmed))return SearchExtension(trimmed,root,token,filter,limit);
        var query=Queries.ToFts(text);if(query is null)return [];
        var queryTokens=NameIndexCache.ParseQueryTokens(query);if(queryTokens is null)return [];
        string normalizedQuery=Ranking.Normalize(trimmed);
        using var db=Open();
        var snapshot=nameIndexCache.EnsureCurrent(db,DatabasePath,readOnly,Interlocked.Read(ref catalogMetadataRevision),token);
        var entries=snapshot.Entries;
        var hits=new List<Hit>();
        var repeated=new List<Hit>();
        var families=new HashSet<string>(StringComparer.Ordinal);
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if(limit>0&&entries.Length>0)
        {
            // Unified single-pass scan over NameIndexCache: avoids scanning entries twice,
            // repeating root/filter checks, and hashing every path into 'seen' during Pass 2.
            // For large catalogs (>= 8,192 files), partition across cores with thread-local buffers.
            var pass1=new List<(NameIndexCache.NameEntry Entry,int Score)>();
            var pass2=new List<(NameIndexCache.NameEntry Entry,int Score)>();
            bool singleNonPhraseToken = queryTokens.Count == 1 && !queryTokens[0].IsPhrase;
            if (entries.Length >= 8192)
            {
                const int ChunkSize = 2048;
                int chunkCount = (entries.Length + ChunkSize - 1) / ChunkSize;
                var mergeGate = new object();
                Parallel.For(
                    0,
                    chunkCount,
                    new ParallelOptions { CancellationToken = token },
                    () => (P1: new List<(NameIndexCache.NameEntry Entry, int Score)>(), P2: new List<(NameIndexCache.NameEntry Entry, int Score)>()),
                    (chunkIdx, _, local) =>
                    {
                        int start = chunkIdx * ChunkSize;
                        int end = Math.Min(entries.Length, start + ChunkSize);
                        for (int i = start; i < end; i++)
                        {
                            if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                            ref readonly var entry = ref entries[i];
                            if (root is not null && !StringComparer.Ordinal.Equals(root, entry.Root)) continue;
                            if (filter is not null && !filter.Matches(entry.Path, entry.Stamp, entry.Bytes)) continue;
                            if (NameIndexCache.MatchesAllTokens(entry.NormalizedName, queryTokens))
                            {
                                local.P1.Add((entry, DocumentNameRanking.Score(entry.Name, normalizedQuery)));
                            }
                            else if (entry.NormalizedDirectory.Length > 0)
                            {
                                bool dirMatch = singleNonPhraseToken
                                    ? NameIndexCache.MatchesAllTokens(entry.NormalizedDirectory, queryTokens)
                                    : NameIndexCache.MatchesNameOrDirectory(entry.NormalizedName, entry.NormalizedDirectory, queryTokens);
                                if (dirMatch)
                                {
                                    local.P2.Add((entry, DocumentNameRanking.Score(entry.Name, normalizedQuery)));
                                }
                            }
                        }
                        return local;
                    },
                    local =>
                    {
                        if (local.P1.Count == 0 && local.P2.Count == 0) return;
                        lock (mergeGate)
                        {
                            if (local.P1.Count > 0) pass1.AddRange(local.P1);
                            if (local.P2.Count > 0) pass2.AddRange(local.P2);
                        }
                    });
            }
            else
            {
                for(int i=0;i<entries.Length;i++)
                {
                    if((i&255)==0)token.ThrowIfCancellationRequested();
                    ref readonly var entry=ref entries[i];
                    if(root is not null&&!StringComparer.Ordinal.Equals(root,entry.Root))continue;
                    if(filter is not null&&!filter.Matches(entry.Path,entry.Stamp,entry.Bytes))continue;
                    if(NameIndexCache.MatchesAllTokens(entry.NormalizedName,queryTokens))
                    {
                        pass1.Add((entry,DocumentNameRanking.Score(entry.Name,normalizedQuery)));
                    }
                    else if(entry.NormalizedDirectory.Length>0)
                    {
                        bool dirMatch = singleNonPhraseToken
                            ? NameIndexCache.MatchesAllTokens(entry.NormalizedDirectory, queryTokens)
                            : NameIndexCache.MatchesNameOrDirectory(entry.NormalizedName, entry.NormalizedDirectory, queryTokens);
                        if(dirMatch)
                        {
                            pass2.Add((entry,DocumentNameRanking.Score(entry.Name,normalizedQuery)));
                        }
                    }
                }
            }
            pass1.Sort(static (a,b)=>
            {
                int cmp=b.Score.CompareTo(a.Score);
                if(cmp!=0)return cmp;
                cmp=NameIndexCache.CompareAsciiNoCase(a.Entry.Name,b.Entry.Name);
                return cmp!=0?cmp:StringComparer.Ordinal.Compare(a.Entry.Path,b.Entry.Path);
            });
            static void AdmitRanked(
                List<(NameIndexCache.NameEntry Entry, int Score)> ranked,
                string normalizedQuery,
                int limit,
                HashSet<string> seen,
                HashSet<string> families,
                List<Hit> hits,
                List<Hit> repeated,
                Func<string, string, bool> canAccess,
                CancellationToken token)
            {
                for (int i = 0; i < ranked.Count && hits.Count < limit; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var entry = ranked[i].Entry;
                    bool isExact = DocumentNameRanking.Exact(entry.Name, normalizedQuery);
                    string family = DocumentNameRanking.Family(entry.Name);
                    if (!isExact && hits.Count + repeated.Count >= limit && families.Contains(family))
                    {
                        continue;
                    }
                    if (!seen.Add(entry.Path) || !canAccess(entry.Path, entry.Root))
                    {
                        continue;
                    }
                    var hit = new Hit(entry.Name, entry.Path, System.IO.Path.GetFileName(entry.Root), "", HitKinds.File)
                    {
                        StampUtcTicks = entry.Stamp
                    };
                    if (isExact || families.Add(family)) hits.Add(hit);
                    else if (repeated.Count < limit) repeated.Add(hit);
                }
            }

            // What programs leave on the disk goes last, or it fills the places of what the person keeps.
            bool askedFor=FileUse.AskedFor(trimmed);
            var programs1=askedFor?[]:TakeProgramFiles(pass1,trimmed);
            var programs2=askedFor?[]:TakeProgramFiles(pass2,trimmed);
            AdmitRanked(pass1, normalizedQuery, limit, seen, families, hits, repeated, CanAccessPath, token);

            if(hits.Count<limit&&pass2.Count>0)
            {
                pass2.Sort(static (a,b)=>
                {
                    int cmp=b.Score.CompareTo(a.Score);
                    if(cmp!=0)return cmp;
                    cmp=NameIndexCache.CompareAsciiNoCase(a.Entry.Name,b.Entry.Name);
                    return cmp!=0?cmp:StringComparer.Ordinal.Compare(a.Entry.Path,b.Entry.Path);
                });
                AdmitRanked(pass2, normalizedQuery, limit, seen, families, hits, repeated, CanAccessPath, token);
            }
            if(hits.Count+repeated.Count<limit)
            {
                AdmitRanked(programs1, normalizedQuery, limit, seen, families, hits, repeated, CanAccessPath, token);
                programs2.Sort(static (a,b)=>
                {
                    int cmp=b.Score.CompareTo(a.Score);
                    return cmp!=0?cmp:StringComparer.Ordinal.Compare(a.Entry.Path,b.Entry.Path);
                });
                AdmitRanked(programs2, normalizedQuery, limit, seen, families, hits, repeated, CanAccessPath, token);
            }
            // Pass 3 (zero-hit typo recovery): only runs when normal exact/prefix passes found nothing
            // and at least one query token has >= 5 characters, adding 0 ns overhead to normal searches.
            if (hits.Count == 0 && repeated.Count == 0 && queryTokens.Count > 0)
            {
                var typoTokens = new List<string>(queryTokens.Count);
                bool hasEligibleTypoToken = false;
                for (int t = 0; t < queryTokens.Count; t++)
                {
                    if (!queryTokens[t].IsPhrase && queryTokens[t].SinglePrefix.Length > 0)
                    {
                        typoTokens.Add(queryTokens[t].SinglePrefix);
                        if (queryTokens[t].SinglePrefix.Length >= Ranking.MinTypoTermLength)
                        {
                            hasEligibleTypoToken = true;
                        }
                    }
                }
                if (hasEligibleTypoToken && typoTokens.Count == queryTokens.Count)
                {
                    var pass3 = new List<(NameIndexCache.NameEntry Entry, int Score)>();
                    for (int i = 0; i < entries.Length; i++)
                    {
                        if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                        ref readonly var entry = ref entries[i];
                        if (seen.Contains(entry.Path)) continue;
                        if (root is not null && !StringComparer.Ordinal.Equals(root, entry.Root)) continue;
                        if (filter is not null && !filter.Matches(entry.Path, entry.Stamp, entry.Bytes)) continue;
                        if (Ranking.MatchesAllTokensWithTypoTolerance(entry.NormalizedName, typoTokens))
                        {
                            pass3.Add((entry, 200 - Math.Min(entry.Name.Length, 100)));
                        }
                    }
                    if (pass3.Count > 0)
                    {
                        pass3.Sort(static (a, b) =>
                        {
                            int cmp = b.Score.CompareTo(a.Score);
                            if (cmp != 0) return cmp;
                            cmp = NameIndexCache.CompareAsciiNoCase(a.Entry.Name, b.Entry.Name);
                            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.Entry.Path, b.Entry.Path);
                        });
                        AdmitRanked(pass3, normalizedQuery, limit, seen, families, hits, repeated, CanAccessPath, token);
                    }
                }
                else if (queryTokens.Count == 1 && !queryTokens[0].IsPhrase && queryTokens[0].SinglePrefix.Length is >= 2 and <= 8)
                {
                    // Pass 3b (zero-hit Raycast/Spotlight-style acronym/camelCase-initials recovery, e.g. "cms" -> computeMotorSpeed.cs)
                    string qPrefix = queryTokens[0].SinglePrefix;
                    var pass3b = new List<(NameIndexCache.NameEntry Entry, int Score)>();
                    for (int i = 0; i < entries.Length; i++)
                    {
                        if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                        ref readonly var entry = ref entries[i];
                        if (seen.Contains(entry.Path)) continue;
                        if (root is not null && !StringComparer.Ordinal.Equals(root, entry.Root)) continue;
                        if (filter is not null && !filter.Matches(entry.Path, entry.Stamp, entry.Bytes)) continue;
                        if (Ranking.MatchesInitialism(entry.Name, qPrefix))
                        {
                            pass3b.Add((entry, 180 - Math.Min(entry.Name.Length, 100)));
                        }
                    }
                    if (pass3b.Count > 0)
                    {
                        pass3b.Sort(static (a, b) =>
                        {
                            int cmp = b.Score.CompareTo(a.Score);
                            if (cmp != 0) return cmp;
                            cmp = NameIndexCache.CompareAsciiNoCase(a.Entry.Name, b.Entry.Name);
                            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.Entry.Path, b.Entry.Path);
                        });
                        AdmitRanked(pass3b, normalizedQuery, limit, seen, families, hits, repeated, CanAccessPath, token);
                    }
                }
            }
            hits.AddRange(repeated.Take(limit-hits.Count));
            // Zero-hit ambient-date fallback (e.g. "notas de ayer" when no file literally contains "ayer"):
            // retry name search with the topic sans ambient date phrase; HybridSearch boosts matching dates via SoftHints.
            if (hits.Count == 0
                && filter?.SoftHints.AmbientDateStrippedText is { Length: > 0 } ambientTopic
                && !string.Equals(ambientTopic, text, StringComparison.OrdinalIgnoreCase))
            {
                return SearchNames(ambientTopic, root, token, filter with { SoftHints = filter.SoftHints with { AmbientDateStrippedText = null } }, limit);
            }
            // Zero-hit bilingual ES/EN fallback for single-concept name queries (e.g. "factura" -> "invoice", "presupuesto" -> "budget").
            if (hits.Count == 0 && !inBilingualNameFallback && queryTokens.Count == 1 && !queryTokens[0].IsPhrase)
            {
                var synonyms = SearchQuery.BilingualSynonyms(queryTokens[0].SinglePrefix);
                if (synonyms.Count > 0)
                {
                    inBilingualNameFallback = true;
                    try
                    {
                        for (int s = 0; s < synonyms.Count && hits.Count == 0; s++)
                        {
                            var synHits = SearchNames(synonyms[s], root, token, filter, limit);
                            if (synHits.Count > 0)
                            {
                                return synHits;
                            }
                        }
                    }
                    finally
                    {
                        inBilingualNameFallback = false;
                    }
                }
            }
        }

        if(foldersAvailable)
        {
            RegisterStructuredFilter(db,filter);
            db.CreateFunction<string,int>("scout_name_score",title=>DocumentNameRanking.Score(title,normalizedQuery));
        }
        return MergeFolderNames(db,hits,text,root,token,filter,limit,normalizedQuery,query);
    }
    PdfPageTextStore? GetReadOnlyPdfTextStore()
    {
        string path = PdfTextPath;
        if (!File.Exists(path))
        {
            return null;
        }

        var cached = Volatile.Read(ref cachedPdfTextStore);
        if (cached is not null && string.Equals(cached.Path, path, StringComparison.OrdinalIgnoreCase))
        {
            return cached.Store;
        }

        var created = new CachedPdfTextStore(path, new PdfPageTextStore(path, readOnly: true));
        Volatile.Write(ref cachedPdfTextStore, created);
        return created.Store;
    }

    TranscriptStore? GetReadOnlyTranscriptStore(string transcriptPath)
    {
        if (!File.Exists(transcriptPath))
        {
            return null;
        }

        var cached = Volatile.Read(ref cachedTranscriptStore);
        if (cached is not null && string.Equals(cached.Path, transcriptPath, StringComparison.OrdinalIgnoreCase))
        {
            return cached.Store;
        }

        var created = new CachedTranscriptStore(transcriptPath, new TranscriptStore(transcriptPath, readOnly: true));
        Volatile.Write(ref cachedTranscriptStore, created);
        return created.Store;
    }

    [ThreadStatic] static bool inBilingualNameFallback;
    internal static bool IsExtensionQuery(string text) => ExtensionQueryRegex().IsMatch(text.Trim());

    static bool CanHaveContentMediaEvidence(string path) =>
        MediaFormats.IsImage(path)
        || MediaFormats.IsAudioVideo(path)
        || System.IO.Path.GetExtension(path.AsSpan()).Equals(".pdf", StringComparison.OrdinalIgnoreCase);

    // Content is its own ranked retrieval source. A name/path hit must not
    // consume the document budget before the content source gets a chance.
    public List<Hit> SearchContent(string text, string? root = null, CancellationToken token = default, Action<IReadOnlyList<Hit>>? phraseReady = null, SearchQuery? filter = null, int limit = 100)
    {
        string trimmed = text.Trim();
        if (ExtensionQueryRegex().IsMatch(trimmed))
        {
            return SearchExtension(trimmed, root, token, filter, limit);
        }

        var query = Queries.ToDocumentFts(text);
        if (query is null)
        {
            return [];
        }

        using var db = Open();
        RegisterStructuredFilter(db, filter);
        var hits = new List<Hit>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Search the complete phrase first (including stopwords). Broad token
        // recall remains a second source within this channel. No path/category
        // penalty and no arbitrary restriction on code or library documents.
        var phraseQuery = ContentCandidateFusion.PhraseQuery(text);
        var phrase = phraseQuery is null ? null : "body : " + phraseQuery;
        // A log or a data file full of words must not use up the places of the person's own documents, not even the ones
        // that a wider search would find: those files wait here until every search is done.
        var programs = new List<(string Fts, bool Exact, (string Name, string Path, string Root, long Id, long Stamp) Row)>();
        void Publish(string fts, bool exact, List<(string Name, string Path, string Root, long Id, long Stamp)> selected)
        {
            if (selected.Count == 0)
            {
                return;
            }
            // Generating snippets before sorting forces SQLite to decode
            // bodies for losing rows. Only admitted candidates need text.
            var previews = FtsSnippets.Read(db, "search", 2, fts, selected.Select(row => row.Id).ToArray(), token);
            foreach (var row in selected)
            {
                token.ThrowIfCancellationRequested();
                var preview = previews.GetValueOrDefault(row.Id, "");
                string? excerpt = null;
                var place = CanHaveContentMediaEvidence(row.Path) ? ReadContentMediaEvidence(db, row.Id, text, token, exact, out excerpt) : null;
                hits.Add(new(row.Name, row.Path, System.IO.Path.GetFileName(row.Root), string.IsNullOrEmpty(excerpt) ? preview : excerpt, HitKinds.File)
                {
                    PhraseMatch = exact,
                    Media = place,
                    StampUtcTicks = row.Stamp
                });
            }
        }
        void Read(string fts, bool exact)
        {
            using var command = db.CreateCommand();
            // Stream ranked candidates, then check access until the eligible
            // budget is full. A SQL LIMIT before ACL would starve valid results;
            // a filesystem UDF in WHERE checks every matching row before sort.
            command.CommandText = """
                SELECT f.name,f.path,f.root,f.id,f.stamp
                FROM search JOIN files f ON f.id=search.rowid
                WHERE f.body_stamp=f.stamp AND search MATCH $query AND ($root IS NULL OR f.root=$root) AND scout_filter(f.path,f.stamp,f.bytes)=1
                ORDER BY bm25(search,0.0,0.0,1.0),f.path
                """;
            command.Parameters.AddWithValue("$query", fts);
            command.Parameters.AddWithValue("$root", (object?)root ?? DBNull.Value);
            token.ThrowIfCancellationRequested();
            using var cancel = token.Register(command.Cancel);
            using var reader = command.ExecuteReader();
            // Reserve recall for distinct names before filling the channel with
            // copies of one document. Fusion cannot diversify candidates which
            // were discarded before it saw them. Keep repeated paths eligible.
            int budget = limit - hits.Count;
            var families = hits.Select(h => DocumentNameRanking.Family(h.Title)).ToHashSet(StringComparer.Ordinal);
            var selected = new List<(string Name, string Path, string Root, long Id, long Stamp)>();
            var repeated = new List<(string Name, string Path, string Root, long Id, long Stamp)>();
            bool askedFor = FileUse.AskedFor(trimmed);
            while (selected.Count < budget && reader.Read())
            {
                token.ThrowIfCancellationRequested();
                var path = reader.GetString(1);
                var candidateRoot = reader.GetString(2);
                if (filter?.Matches(path) == false || !seen.Add(path) || !CanAccessPath(path, candidateRoot))
                {
                    continue;
                }

                var row = (Name: reader.GetString(0), Path: path, Root: candidateRoot, Id: reader.GetInt64(3), Stamp: reader.GetInt64(4));
                if (FileUse.GoesLast(row.Name, row.Path, row.Root, trimmed, askedFor))
                {
                    if (programs.Count < limit)
                    {
                        programs.Add((fts, exact, row));
                    }
                }
                else if (families.Add(DocumentNameRanking.Family(row.Name)))
                {
                    selected.Add(row);
                }
                else if (repeated.Count < budget)
                {
                    repeated.Add(row);
                }
            }
            selected.AddRange(repeated.Take(budget - selected.Count));
            Publish(fts, exact, selected);
        }
        // Each source gets its own admission budget. When PDF/transcript sidecars exist on disk,
        // scan media.sqlite in parallel with catalog.sqlite phrase retrieval using an independent
        // pooled catalog connection so SQLite WAL readers overlap without sharing a connection.
        var pdfStore = GetReadOnlyPdfTextStore();
        string transcriptPath = ResolveTranscriptPath();
        var transcriptStore = GetReadOnlyTranscriptStore(transcriptPath);

        Task<List<Hit>>? mediaTask = (pdfStore is not null || transcriptStore is not null)
            ? Task.Run(() =>
            {
                using var mediaDb = Open();
                var localPages = pdfStore is not null
                    ? pdfStore.Search(text, root, d => filter?.Matches(d) != false && IsMediaCurrent(mediaDb, d), token, limit)
                    : new List<Hit>();
                if (transcriptStore is not null)
                {
                    using var lookup = mediaDb.CreateCommand();
                    lookup.CommandText = """
                        SELECT f.name, f.root, f.stamp, f.bytes, f.content_epoch, i.native_id, i.created, v.native_serial
                        FROM files f
                        LEFT JOIN catalog_location l ON l.path = f.path
                        LEFT JOIN catalog_instance i ON i.id = l.file_id
                        LEFT JOIN catalog_volume v ON v.id = i.volume_id
                        WHERE f.path = $path AND ($root IS NULL OR f.root = $root)
                        """;
                    lookup.Parameters.Add("$path", SqliteType.Text);
                    lookup.Parameters.AddWithValue("$root", (object?)root ?? DBNull.Value);
                    IndexedDocument? EligibleSpeech(string path)
                    {
                        if (filter?.Matches(path) == false)
                        {
                            return null;
                        }

                        lookup.Parameters["$path"].Value = path;
                        using var row = lookup.ExecuteReader();
                        if (!row.Read())
                        {
                            return null;
                        }

                        string docRoot = row.GetString(1);
                        if (!CanAccessPath(path, docRoot))
                        {
                            return null;
                        }

                        long stamp = row.GetInt64(2);
                        long bytes = row.GetInt64(3);
                        var document = new IndexedDocument(path, row.GetString(0), docRoot, stamp, bytes, RevisionEpoch: row.GetInt32(4));
                        if (filter?.Matches(document) == false)
                        {
                            return null;
                        }

                        string? nativeId = row.IsDBNull(5) ? null : row.GetString(5);
                        long created = nativeId is null ? 0 : row.GetInt64(6);
                        string? nativeSerial = nativeId is null || row.IsDBNull(7) ? null : row.GetString(7);
                        return IsObservedFileCurrent(path, stamp, bytes, nativeId, created, nativeSerial) ? document : null;
                    }
                    var speech = transcriptStore.Search(text, EligibleSpeech, token, limit);
                    localPages = ContentCandidateFusion.Merge(localPages, speech, limit);
                }
                return localPages;
            }, token)
            : null;

        if (phrase is not null)
        {
            Read(phrase, true);
        }

        var pages = mediaTask is not null ? mediaTask.GetAwaiter().GetResult() : new List<Hit>();

        var initial = ContentCandidateFusion.Merge(hits, pages.Where(h => h.PhraseMatch).ToArray(), limit);
        if (initial.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            phraseReady?.Invoke(initial);
        }
        if (hits.Count < limit && Queries.ToWholeWordFts(text) is { } whole)
        {
            Read("body : (" + whole + ")", false);
        }
        if (hits.Count < limit)
        {
            Read("body : (" + query + ")", false);
        }
        // Relaxed BM25 coverage fallback for long natural queries (>= 3 terms) when strict AND returned 0 hits.
        if (hits.Count == 0 && programs.Count == 0 && pages.Count == 0 && limit > 0)
        {
            string? relaxed = ContentCandidateFusion.BuildRelaxedFtsOrQuery(query);
            if (relaxed is not null)
            {
                Read("body : (" + relaxed + ")", false);
            }
        }
        foreach (var group in programs.Take(Math.Max(0, limit - hits.Count)).GroupBy(p => (p.Fts, p.Exact)).ToArray())
        {
            Publish(group.Key.Fts, group.Key.Exact, group.Select(p => p.Row).ToList());
        }
        return ContentCandidateFusion.Merge(hits, pages, limit);
    }
    List<Hit> SearchExtension(string extension,string? root,CancellationToken token,SearchQuery? filter=null,int limit=100)
    {
        token.ThrowIfCancellationRequested();
        if(limit<=0)return [];
        string extLower=extension.ToLowerInvariant();
        bool compoundExtension=extLower.Length>1&&extLower.IndexOf('.',1)>0;
        using var db=Open();
        var snapshot=nameIndexCache.EnsureCurrent(db,DatabasePath,readOnly,Interlocked.Read(ref catalogMetadataRevision),token);
        var entries=snapshot.Entries;
        var matches=new List<(int Index,bool Exact)>();
        for(int i=0;i<entries.Length;i++)
        {
            if((i&255)==0)token.ThrowIfCancellationRequested();
            ref readonly var entry=ref entries[i];
            bool exact;
            if(compoundExtension)
            {
                if(!entry.Name.EndsWith(extLower,StringComparison.OrdinalIgnoreCase))continue;
                exact=true;
            }
            else
            {
                if(!entry.Extension.StartsWith(extLower,StringComparison.Ordinal))continue;
                exact=string.Equals(entry.Extension,extLower,StringComparison.Ordinal);
            }
            if(root is not null&&!StringComparer.Ordinal.Equals(root,entry.Root))continue;
            if(filter is not null&&!filter.Matches(entry.Path,entry.Stamp,entry.Bytes))continue;
            matches.Add((i,exact));
        }
        bool sortNewestFirst=extLower.Length==0&&filter is not null&&(filter.HasDateFilters||filter.RecentOnly);
        matches.Sort((a,b)=>
        {
            int cmp=b.Exact.CompareTo(a.Exact);
            if(cmp!=0)return cmp;
            ref readonly var ea=ref entries[a.Index];
            ref readonly var eb=ref entries[b.Index];
            if(sortNewestFirst)
            {
                cmp=eb.Stamp.CompareTo(ea.Stamp);
                if(cmp!=0)return cmp;
            }
            cmp=StringComparer.Ordinal.Compare(ea.Name,eb.Name);
            return cmp!=0?cmp:StringComparer.Ordinal.Compare(ea.Path,eb.Path);
        });
        var hits=new List<Hit>(Math.Min(limit,matches.Count));
        for(int i=0;i<matches.Count&&hits.Count<limit;i++)
        {
            token.ThrowIfCancellationRequested();
            ref readonly var entry=ref entries[matches[i].Index];
            if(!CanAccessPath(entry.Path,entry.Root))continue;
            hits.Add(new(entry.Name,entry.Path,System.IO.Path.GetFileName(entry.Root),"",HitKinds.File));
        }
        return hits;
    }
    public List<IndexedDocument> Documents()
    {
        using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT path,name,root,stamp,bytes,body_chars,body_version,content_epoch FROM files WHERE body_has_text=1 ORDER BY root,name";
        var result=new List<IndexedDocument>();using var r=c.ExecuteReader();while(r.Read())result.Add(new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetInt64(3),r.GetInt64(4),r.GetInt32(5),r.GetInt32(6),r.GetInt32(7)));return result;
    }
    public (int TotalTextDocuments,IndexedDocument[] InScope) ReadScopeDocuments(bool documentsOnly,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText="SELECT path,name,root,stamp,bytes,body_chars,body_version,content_epoch FROM files WHERE body_has_text=1";
        using var cancel=token.Register(c.Cancel);
        var inScope=new List<IndexedDocument>();
        int total=0;
        using var r=c.ExecuteReader();
        while(r.Read())
        {
            token.ThrowIfCancellationRequested();
            total++;
            string path=r.GetString(0);
            if(!SemanticScopePolicy.Contains(path,documentsOnly))continue;
            inScope.Add(new(path,r.GetString(1),r.GetString(2),r.GetInt64(3),r.GetInt64(4),r.GetInt32(5),r.GetInt32(6),r.GetInt32(7)));
        }
        return (total,inScope.ToArray());
    }
    public string DocumentBody(string path)
    {if(!CanAccessPath(path)||!IsObservedPathCurrent(path))return "";using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT body FROM files WHERE path=$p";c.Parameters.AddWithValue("$p",path);return c.ExecuteScalar() as string??"";}
    public string? DocumentBodySnapshot(IndexedDocument document)
    {
        if(!CanAccessPath(document.Path)||!IsObservedPathCurrent(document.Path))return null;
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText="SELECT body FROM files WHERE path=$p AND stamp=$s AND bytes=$b AND body_stamp=stamp AND body_version=$v AND content_epoch=$epoch";
        c.Parameters.AddWithValue("$p",document.Path);c.Parameters.AddWithValue("$s",document.Stamp);c.Parameters.AddWithValue("$b",document.Bytes);c.Parameters.AddWithValue("$v",document.ContentVersion);c.Parameters.AddWithValue("$epoch",document.RevisionEpoch);return c.ExecuteScalar() as string;
    }
    /// <summary>Verifies access policy, stored body revision, and physical file
    /// identity in a single SQLite query.</summary>
    public bool IsCurrent(IndexedDocument document)
    {
        using var db = Open();
        using var c = db.CreateCommand();
        c.CommandText = """
            SELECT f.root, f.stamp, f.bytes, f.body_stamp, f.body_version, f.content_epoch, i.native_id, i.created, v.native_serial
            FROM files f
            LEFT JOIN catalog_location l ON l.path = f.path
            LEFT JOIN catalog_instance i ON i.id = l.file_id
            LEFT JOIN catalog_volume v ON v.id = i.volume_id
            WHERE f.path = $p
            """;
        c.Parameters.AddWithValue("$p", document.Path);
        using var r = c.ExecuteReader();
        if (!r.Read())
        {
            return false;
        }

        string root = r.GetString(0);
        if (!CanAccessPath(document.Path, root))
        {
            return false;
        }

        long stamp = r.GetInt64(1);
        long bytes = r.GetInt64(2);
        if (stamp != document.Stamp
            || bytes != document.Bytes
            || r.GetInt64(3) != stamp
            || r.GetInt64(4) != document.ContentVersion
            || r.GetInt64(5) != document.RevisionEpoch)
        {
            return false;
        }

        string? nativeId = r.IsDBNull(6) ? null : r.GetString(6);
        long created = nativeId is null ? 0 : r.GetInt64(7);
        string? nativeSerial = nativeId is null || r.IsDBNull(8) ? null : r.GetString(8);
        return IsObservedFileCurrent(document.Path, stamp, bytes, nativeId, created, nativeSerial);
    }

    internal Dictionary<string, string?> LoadCurrentBodiesBatch(IReadOnlyList<IndexedDocument> docs, IReadOnlyDictionary<string, string>? knownBodies, CancellationToken token)
    {
        var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (docs.Count == 0) return result;
        var byPath = new Dictionary<string, IndexedDocument>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in docs) byPath[d.Path] = d;
        using var db = Open();
        using var c = db.CreateCommand();
        c.CommandText = """
            SELECT f.path, f.root, f.stamp, f.bytes, f.body_stamp, f.body_version, f.content_epoch, i.native_id, i.created, v.native_serial, f.body
            FROM files f
            LEFT JOIN catalog_location l ON l.path = f.path
            LEFT JOIN catalog_instance i ON i.id = l.file_id
            LEFT JOIN catalog_volume v ON v.id = i.volume_id
            WHERE f.path COLLATE NOCASE IN (SELECT value FROM json_each($paths))
            """;
        c.Parameters.AddWithValue("$paths", System.Text.Json.JsonSerializer.Serialize(byPath.Keys));
        using var r = c.ExecuteReader();
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            string path = r.GetString(0), root = r.GetString(1);
            if (!byPath.TryGetValue(path, out var doc) || !CanAccessPath(path, root)) continue;
            long stamp = r.GetInt64(2), bytes = r.GetInt64(3);
            if (stamp != doc.Stamp || bytes != doc.Bytes || r.GetInt64(4) != stamp || r.GetInt64(5) != doc.ContentVersion || r.GetInt64(6) != doc.RevisionEpoch)
                continue;
            string? nativeId = r.IsDBNull(7) ? null : r.GetString(7);
            long created = nativeId is null ? 0 : r.GetInt64(8);
            string? nativeSerial = nativeId is null || r.IsDBNull(9) ? null : r.GetString(9);
            if (!IsObservedFileCurrent(doc.Path, stamp, bytes, nativeId, created, nativeSerial)) continue;
            string? body = knownBodies is not null && knownBodies.TryGetValue(doc.Path, out var known)
                ? known
                : (r.IsDBNull(10) ? null : r.GetString(10));
            result[doc.Path] = body;
        }
        return result;
    }

    internal HashSet<string> FilterCurrentBatch(IReadOnlyList<IndexedDocument> docs, CancellationToken token)
    {
        var current = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (docs.Count == 0) return current;
        var byPath = new Dictionary<string, IndexedDocument>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in docs) byPath[d.Path] = d;
        using var db = Open();
        using var c = db.CreateCommand();
        c.CommandText = """
            SELECT f.path, f.root, f.stamp, f.bytes, f.body_stamp, f.body_version, f.content_epoch, i.native_id, i.created, v.native_serial
            FROM files f
            LEFT JOIN catalog_location l ON l.path = f.path
            LEFT JOIN catalog_instance i ON i.id = l.file_id
            LEFT JOIN catalog_volume v ON v.id = i.volume_id
            WHERE f.path COLLATE NOCASE IN (SELECT value FROM json_each($paths))
            """;
        c.Parameters.AddWithValue("$paths", System.Text.Json.JsonSerializer.Serialize(byPath.Keys));
        using var r = c.ExecuteReader();
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            string path = r.GetString(0), root = r.GetString(1);
            if (!byPath.TryGetValue(path, out var doc) || !CanAccessPath(path, root)) continue;
            long stamp = r.GetInt64(2), bytes = r.GetInt64(3);
            if (stamp != doc.Stamp || bytes != doc.Bytes || r.GetInt64(4) != stamp || r.GetInt64(5) != doc.ContentVersion || r.GetInt64(6) != doc.RevisionEpoch)
                continue;
            string? nativeId = r.IsDBNull(7) ? null : r.GetString(7);
            long created = nativeId is null ? 0 : r.GetInt64(8);
            string? nativeSerial = nativeId is null || r.IsDBNull(9) ? null : r.GetString(9);
            if (IsObservedFileCurrent(doc.Path, stamp, bytes, nativeId, created, nativeSerial))
                current.Add(doc.Path);
        }
        return current;
    }
    public (int Names,int ContentReady,int Pending) State()
    {
        var details=StateDetails();
        return(details.Names,details.ContentReady,details.Pending);
    }
    static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    { ".git", ".vs", ".venv", "venv", "node_modules", "bin", "obj", "build", "dist", "__pycache__", "target", ".pio", ".next", "vendor", "Debug", "Release", "CMakeFiles", "packages", "site-packages", "__pypackages__" };
    static bool Sensitive(string name) => name.StartsWith('.') || name.EndsWith(".pem", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".key", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase)
        || name.Equals("credentials.json", StringComparison.OrdinalIgnoreCase);
    bool Excluded(string path,string root)
    {
        if(ExcludedFullPaths().Any(folder=>Inside(path,folder)))return true;
        var relative=System.IO.Path.GetRelativePath(root,path);
        if(relative==".")return false;
        return relative.Split(System.IO.Path.DirectorySeparatorChar,System.IO.Path.AltDirectorySeparatorChar)
            .Any(name=>SkippedDirectories.Contains(name)||Sensitive(name));
    }
    /// <summary>Whether discovery never catalogs <paramref name="path"/> below <paramref name="root"/>:
    /// the same built-in and configured exclusions the scan applies.</summary>
    public bool IsExcludedPath(string path,string root)=>Excluded(NormalizePath(path),NormalizePath(root));
    static bool Inside(string path,string directory)=>path.Equals(directory,StringComparison.OrdinalIgnoreCase)||path.StartsWith(directory.TrimEnd(System.IO.Path.DirectorySeparatorChar,System.IO.Path.AltDirectorySeparatorChar)+System.IO.Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    // Used by filesystem events. It never opens document content and never waits for the
    // extraction/model queues: a just-saved video, binary or PDF is searchable by name first.
    public Task UpdatePathsAsync(IEnumerable<string> paths,IEnumerable<string> selectedRoots,CancellationToken token=default)
        =>UpdateMetadataPathsAsync(paths,selectedRoots,true,token);

    static List<(NameIndexCache.NameEntry Entry, int Score)> TakeProgramFiles(List<(NameIndexCache.NameEntry Entry, int Score)> ranked, string query)
    {
        var taken = new List<(NameIndexCache.NameEntry Entry, int Score)>();
        int kept = 0;
        for (int i = 0; i < ranked.Count; i++)
        {
            var row = ranked[i];
            if (FileUse.GoesLast(row.Entry.Name, row.Entry.Path, row.Entry.Root, query, askedFor: false)) taken.Add(row);
            else ranked[kept++] = row;
        }
        ranked.RemoveRange(kept, ranked.Count - kept);
        return taken;
    }

    static string NormalizePath(string path)
        => CatalogPathRange.Normalize(System.IO.Path.GetFullPath(path));

    Task UpdateMetadataPathsAsync(IEnumerable<string> paths,IEnumerable<string> selectedRoots,bool descend,CancellationToken token,Action<string>? beforeUpdate=null)
    {
        // Capture caller-owned inputs before asynchronous admission. A watcher folder
        // receipt uses descend=false; its durable event awaits authoritative scan.
        token.ThrowIfCancellationRequested();
        var captured=paths.Select(NormalizePath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var roots=selectedRoots.Select(NormalizePath).OrderByDescending(r=>r.Length).ToArray();
        if(captured.Length==0)return Task.CompletedTask;
        return Task.Run(async()=>
        {
            var graph=WorkGraph;string source="metadata/"+Guid.NewGuid().ToString("N");
            var pending=new Stack<IEnumerator<string>>();pending.Push(((IEnumerable<string>)captured).GetEnumerator());
            var visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                while(pending.Count>0)
                {
                    using var turn=await DomainWorkTurn.EnterAsync(graph,WorkDispatchRoute.Metadata,source,"catalog.metadata",token,BackendWorkKind.Catalog).ConfigureAwait(false);
                    accessRoots=roots;
                    using var batch=new MetadataBatch(this,token,
                        committed:changed=>{if(changed>0)InvalidateNameIndex();},
                        failed:(_,_,_)=>{});
                    var quantum=System.Diagnostics.Stopwatch.StartNew();
                    for(int count=0;count<128&&pending.Count>0&&(count==0||quantum.ElapsedMilliseconds<50);count++)
                    {
                        token.ThrowIfCancellationRequested();string path;
                        try
                        {
                            if(!pending.Peek().MoveNext()){pending.Pop().Dispose();continue;}
                            path=pending.Peek().Current;
                        }
                        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException)
                        {pending.Pop().Dispose();continue;}
                        if(!visited.Add(path))continue;
                        beforeUpdate?.Invoke(path);
                        var root=roots.FirstOrDefault(r=>Inside(path,r));
                        if(root is null||Excluded(path,root))continue;
                        try
                        {
                            if(File.Exists(path))
                            {
                                var info=new FileInfo(path);if((info.Attributes&(FileAttributes.Hidden|FileAttributes.ReparsePoint))!=0)continue;
                                var observation=ObserveMetadata(batch.Connection,batch.Transaction,path,root,info.LastWriteTimeUtc.Ticks,info.Length);
                                if(observation is not null)batch.Add(observation);
                                else batch.FlushIfDue();
                            }
                            else if(Directory.Exists(path))
                            {
                                if((File.GetAttributes(path)&(FileAttributes.Hidden|FileAttributes.ReparsePoint))!=0)continue;
                                var observation=ObserveFolderMetadata(batch.Connection,batch.Transaction,path,root);
                                if(observation is not null)batch.Add(observation);
                                else batch.FlushIfDue();
                                if(!descend)continue;
                                // Keep only one live enumerator per depth, rather than
                                // enqueueing an entire directory before yielding.
                                pending.Push(Directory.EnumerateFileSystemEntries(path).GetEnumerator());
                            }
                            else
                            {
                                batch.Flush();
                                if(!Directory.Exists(root)||!ConfirmedMissing(path,root))continue;
                                // Single-path incremental verification (descend=false) does not descend into
                                // a renamed directory's new path yet; leave non-empty subtrees intact and
                                // unconfirmed so reconciliation can relocate identities and bodies safely.
                                if(!descend&&HasIndexedDescendants(batch.Connection,null,path))continue;
                                writer.Wait(token);
                                try
                                {
                                    using var tx=batch.Connection.BeginTransaction();
                                    if(!descend&&HasIndexedDescendants(batch.Connection,tx,path))continue;
                                    FileCatalog.MarkMissing(batch.Connection,tx,path);
                                    using var c=batch.Connection.CreateCommand();
                                    c.Transaction=tx;
                                    // Index ranges; see CatalogPathRange for the equivalence.
                                    c.CommandText=$"DELETE FROM files WHERE {CatalogPathRange.Predicate("path")}; DELETE FROM catalog_folders WHERE {CatalogPathRange.Predicate("path")}";
                                    CatalogPathRange.Bind(c,path);
                                    c.ExecuteNonQuery();
                                    tx.Commit();
                                    InvalidateNameIndex();
                                }
                                finally{writer.Release();}
                            }
                        }
                        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){ /* Durable event/reconciliation retains unverifiable paths. */ }
                    }
                    batch.Flush();
                }
            }
            catch(SqliteException)when(token.IsCancellationRequested){throw new OperationCanceledException(token);}
            finally{while(pending.TryPop(out var enumerator))enumerator.Dispose();}
        },token);
    }
    bool WriteMetadata(SqliteConnection db,string path,string root,long stamp,long bytes,CancellationToken token)
    {
        var observation=ObserveMetadata(db,null,path,root,stamp,bytes);
        if(observation is null)return false;
        writer.Wait(token);
        try
        {
            using var tx=db.BeginTransaction();
            var changed=ApplyMetadata(db,tx,observation);
            tx.Commit();
            if(changed)InvalidateNameIndex();
            return changed;
        }
        finally{writer.Release();}
    }

    // `f.path=$p COLLATE BINARY` alone cannot use the NOCASE path index, so every
    // observed file scanned the whole files table (quadratic sweeps). The NOCASE
    // equality is implied by the binary one and lets SQLite seek the index; the
    // binary test still decides, so the selected row is unchanged.
    internal const string UnchangedMetadataSql="""
        SELECT i.native_id,i.created,v.native_serial FROM files f
        JOIN catalog_location l ON l.path=f.path JOIN catalog_instance i ON i.id=l.file_id
        LEFT JOIN catalog_volume v ON v.id=i.volume_id
        WHERE f.path=$p AND f.path=$p COLLATE BINARY AND f.name=$name AND f.root=$r AND f.stamp=$s AND f.bytes=$b
          AND l.availability='available' AND l.root=$r
        """;

    // A file observation that differs from the catalogue and must be written.
    sealed record MetadataObservation(string Path,string Root,long Stamp,long Bytes,FileIdentity? Native);

    // Read-only half of a metadata write: access policy, native identity and the
    // unchanged check. Returns null when nothing must be written. The caller's
    // transaction is only needed when the connection already has one open.
    MetadataObservation? ObserveMetadata(SqliteConnection db,SqliteTransaction? tx,string path,string root,long stamp,long bytes)
    {
        if(Excluded(path,root)||!AccessPolicy(root).Check(path,out var native).Allowed)return null;
        if(native is not null&&(native.Stamp!=stamp||native.Bytes!=bytes))throw new IOException("File changed during metadata observation.");
        // Repeated reconciliations must not rewrite the entire identity catalogue.
        // The scan's seen set already accounts for unchanged locations.
        using(var unchanged=db.CreateCommand())
        {
            unchanged.Transaction=tx;
            unchanged.CommandText=UnchangedMetadataSql;
            unchanged.Parameters.AddWithValue("$p",path);unchanged.Parameters.AddWithValue("$name",System.IO.Path.GetFileName(path));
            unchanged.Parameters.AddWithValue("$r",root);unchanged.Parameters.AddWithValue("$s",stamp);unchanged.Parameters.AddWithValue("$b",bytes);
            using var row=unchanged.ExecuteReader();
            if(row.Read()&&(native is null?row.IsDBNull(0):!row.IsDBNull(0)&&row.GetString(0)==native.NativeId&&row.GetInt64(1)==native.Created&&row.GetString(2)==native.Volume))return null;
        }
        return new(path,root,stamp,bytes,native);
    }

    // Write half of a metadata observation. The caller holds the writer and owns
    // the transaction; the statements are exactly those of the per-file write.
    static bool ApplyMetadata(SqliteConnection db,SqliteTransaction tx,MetadataObservation observation)
    {
        var (path,root,stamp,bytes,native)=observation;
        using(var folder=db.CreateCommand())
        {
            folder.Transaction=tx;
            folder.CommandText="DELETE FROM catalog_folders WHERE path=$p";
            folder.Parameters.AddWithValue("$p",path);
            folder.ExecuteNonQuery();
        }
        var replaced=FileCatalog.Observe(db,tx,path,root,stamp,bytes,native);
        using var c=db.CreateCommand();
        c.Transaction=tx;
        c.CommandText="""
            INSERT INTO files(path,name,root,stamp,bytes,body,body_stamp,extension) VALUES($p,$n,$r,$s,$b,'',-1,$e)
            ON CONFLICT(path) DO UPDATE SET path=excluded.path,name=excluded.name,root=excluded.root,
                stamp=excluded.stamp,bytes=excluded.bytes,body='',body_stamp=-1,body_version=0,extension=excluded.extension,
                content_epoch=files.content_epoch+CASE WHEN $replaced=1 THEN 1 ELSE 0 END
            WHERE files.stamp!=excluded.stamp OR files.bytes!=excluded.bytes OR files.root!=excluded.root OR files.path!=excluded.path COLLATE BINARY OR files.name!=excluded.name OR $replaced=1
            """;
        c.Parameters.AddWithValue("$p",path);
        c.Parameters.AddWithValue("$n",System.IO.Path.GetFileName(path));
        c.Parameters.AddWithValue("$r",root);
        c.Parameters.AddWithValue("$s",stamp);
        c.Parameters.AddWithValue("$b",bytes);
        c.Parameters.AddWithValue("$e",System.IO.Path.GetExtension(path).ToLowerInvariant());
        c.Parameters.AddWithValue("$replaced",replaced?1:0);
        return c.ExecuteNonQuery()>0;
    }
    bool HasIndexedDescendants(SqliteConnection db, SqliteTransaction? tx, string path)
    {
        var (from, to) = CatalogPathRange.Bounds(path);
        using var c = db.CreateCommand();
        c.Transaction = tx;
        c.CommandText = foldersAvailable
            ? "SELECT EXISTS(SELECT 1 FROM files WHERE path>=$range_from AND path<$range_to) OR EXISTS(SELECT 1 FROM catalog_folders WHERE path>=$range_from AND path<$range_to)"
            : "SELECT EXISTS(SELECT 1 FROM files WHERE path>=$range_from AND path<$range_to)";
        c.Parameters.AddWithValue("$range_from", from);
        c.Parameters.AddWithValue("$range_to", to);
        return Convert.ToInt64(c.ExecuteScalar()) != 0;
    }
    /// <summary>True when <paramref name="path"/> provably no longer exists under a present
    /// <paramref name="root"/>: the nearest existing ancestor inside the root is listed and
    /// does not contain the next component of the path. A deleted tree (build output, a
    /// temporary folder) removes the path's own parent too; requiring that parent to exist
    /// reported every such deletion as unconfirmed, kept the stale rows and retried the
    /// event through a DirectoryNotFoundException each time. A missing root (a disconnected
    /// volume) and any unreadable ancestor still prove nothing.</summary>
    static bool ConfirmedMissing(string path, string root)
    {
        string normalized = CatalogPathRange.Normalize(path);
        string top = CatalogPathRange.Normalize(root);
        if (!Inside(normalized, top) || normalized.Equals(top, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        string child = normalized;
        for (var parent = System.IO.Path.GetDirectoryName(child); parent is not null; child = parent, parent = System.IO.Path.GetDirectoryName(child))
        {
            if (!Inside(parent, top))
            {
                return false;
            }
            try
            {
                return !Directory.EnumerateFileSystemEntries(parent)
                    .Any(p => CatalogPathRange.Normalize(p).Equals(child, StringComparison.OrdinalIgnoreCase));
            }
            catch (DirectoryNotFoundException) when (!parent.Equals(top, StringComparison.OrdinalIgnoreCase))
            {
                // The whole branch is gone; its nearest existing ancestor decides.
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
        return false;
    }
    public Task IndexMetadataAsync(IEnumerable<string> selectedRoots,IProgress<IndexProgress>? progress,CancellationToken token)
        =>Task.Run(()=>
        {
            try{Index(selectedRoots.Select(System.IO.Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),progress,token);}
            catch(SqliteException) when(token.IsCancellationRequested){throw new OperationCanceledException(token);}
        },token);
    void Index(string[] roots,IProgress<IndexProgress>? progress,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        DomainWorkTurn? scanAdmission=null;
        string discoverySource="catalog/"+Guid.NewGuid().ToString("N");
        int discoverySteps=0;
        long discoveryStarted=System.Diagnostics.Stopwatch.GetTimestamp();
        var extractor=new ExtractionCoordinator(this);
        try
        {
        scanAdmission=DomainWorkTurn.EnterAsync(extractor.WorkGraph,WorkDispatchRoute.Catalog,discoverySource,"catalog.discovery",token,BackendWorkKind.Discovery).GetAwaiter().GetResult();
        accessRoots=roots;Interlocked.Exchange(ref scanExcluded,0);ResetExtractionSkipTracking();
        try{lock(issueReportGate){File.WriteAllText(IssueReportPath,"");if(File.Exists(IssueReportPath+".previous"))File.Delete(IssueReportPath+".previous");}}catch(IOException){}catch(UnauthorizedAccessException){}
        using var db=Open();int scanned=0,updated=0,errors=0,metadataErrors=0;
        int knownTotal=Count();
        // Sweep metadata writes are grouped; see MetadataBatch for the invariants.
        // A row that fails again on replay counts as a metadata error, which
        // defers pruning exactly like a failed per-file write.
        using var batch=new MetadataBatch(this,token,
            committed:changed=>{updated+=changed;if(changed>0)InvalidateNameIndex();},
            failed:(path,phase,error)=>
            {
                errors++;
                metadataErrors++;
                ScanIssue(path,phase,error.Message);
            });
        void RotateDiscovery(bool force=false)
        {
            batch.FlushIfDue();
            if(!force&&++discoverySteps<100&&System.Diagnostics.Stopwatch.GetElapsedTime(discoveryStarted)<TimeSpan.FromMilliseconds(100))return;
            // Never wait for another domain's turn while holding the writer.
            batch.Flush();
            scanAdmission?.Dispose();scanAdmission=null;
            scanAdmission=DomainWorkTurn.EnterAsync(extractor.WorkGraph,WorkDispatchRoute.Catalog,discoverySource,"catalog.discovery",token,BackendWorkKind.Discovery).GetAwaiter().GetResult();
            discoverySteps=0;discoveryStarted=System.Diagnostics.Stopwatch.GetTimestamp();
        }
        // The read-only observation runs on the batch connection so it can share
        // an open batch transaction; only rows that must change are written.
        void BatchFile(string path,string root,long lastWriteUtcTicks,long length)
        {
            var observation=ObserveMetadata(batch.Connection,batch.Transaction,path,root,lastWriteUtcTicks,length);
            if(observation is not null)batch.Add(observation);
        }
        void BatchFolder(string path,string root)
        {
            var observation=ObserveFolderMetadata(batch.Connection,batch.Transaction,path,root);
            if(observation is not null)batch.Add(observation);
        }
        progress?.Report(new(0,0,0,IndexPhases.CheckingChanges,0,knownTotal,true));
        foreach(var root in roots)
        {
            batch.Flush();
            token.ThrowIfCancellationRequested();
            if(!Directory.Exists(root)){errors++;ScanIssue(root,"carpeta no disponible","La raíz no está disponible; se conserva su índice.");writer.Wait(token);try{FileCatalog.ScanState(db,root,"offline",1);}finally{writer.Release();}continue;}
            var rootErrors=metadataErrors;
            writer.Wait(token);try{FileCatalog.ScanState(db,root,"running",0);CompleteFolderScan(db,root,false);}finally{writer.Release();}
            // Same membership as a HashSet(OrdinalIgnoreCase), but a large root
            // spills to a private temporary database instead of growing the heap.
            using var seen=new SweepSeenSet();
            var failed=new List<string>();var directories=new Stack<string>();directories.Push(root);
            // Seed a new catalog or resume an unfinished scoped MFT cursor.
            // Hints never authorize deletion or bypass content access checks.
            if(knownTotal==0||MftDiscovery.NeedsContinuation(root,MftCachePath))
            {
                var seeds=MftDiscovery.Seed(root,token,out var discovery,MftCachePath);DiscoveryReport=discovery;
                foreach(var path in seeds)
                {
                    RotateDiscovery();token.ThrowIfCancellationRequested();
                    if(Excluded(path,root)||roots.Any(other=>!other.Equals(root,StringComparison.OrdinalIgnoreCase)&&Inside(path,other)))continue;
                    try
                    {
                        var info=new FileInfo(path);
                        if((info.Attributes&(FileAttributes.Hidden|FileAttributes.ReparsePoint))!=0)continue;
                        if((info.Attributes&FileAttributes.Directory)!=0)BatchFolder(path,root);
                        else BatchFile(path,root,info.LastWriteTimeUtc.Ticks,info.Length);
                    }
                    catch(Exception error) when(error is IOException or UnauthorizedAccessException){/* Win32 sweep retries; a seed cannot prove absence. */}
                }
                batch.Flush();
                if(seeds.Count>0)progress?.Report(new(scanned,updated,errors,IndexPhases.MftNamesAvailable,scanned,knownTotal,true));
            }
            while(directories.TryPop(out var directory))
            {
                RotateDiscovery();token.ThrowIfCancellationRequested();if(Excluded(directory,root)||(!directory.Equals(root,StringComparison.OrdinalIgnoreCase)&&roots.Contains(directory,StringComparer.OrdinalIgnoreCase)))continue;
                seen.Add(directory);
                // Existing scan counters describe files/content; directories
                // publish names without pretending they need extraction work.
                try{BatchFolder(directory,root);}
                catch(Exception ex)when(ex is not OperationCanceledException){errors++;metadataErrors++;ScanIssue(directory,"metadatos de carpeta",ex.Message);}
                var entries=EnumerateCatalogEntriesBatch(directory,token,ex=>{failed.Add(directory);errors++;metadataErrors++;ScanIssue(directory,"enumeración",ex.Message);});
                foreach(var entry in entries)
                {
                    RotateDiscovery();token.ThrowIfCancellationRequested();
                    try
                    {
                        if(Excluded(entry.Path,root)){Interlocked.Increment(ref scanExcluded);continue;}
                        if((entry.Attributes&(FileAttributes.Hidden|FileAttributes.ReparsePoint))!=0){Interlocked.Increment(ref scanExcluded);continue;}
                        if((entry.Attributes&FileAttributes.Directory)!=0){directories.Push(entry.Path);continue;}
                        seen.Add(entry.Path);scanned++;
                        BatchFile(entry.Path,root,entry.LastWriteTimeUtcTicks,entry.Bytes);
                    }
                    catch(Exception ex) when(ex is not OperationCanceledException){seen.Add(entry.Path);errors++;metadataErrors++;ScanIssue(entry.Path,"metadatos",ex.Message);}
                    if(scanned%100==0)
                    {
                        batch.Flush();
                        progress?.Report(new(scanned,updated,errors,IndexPhases.CheckingChanges,scanned,knownTotal,true));
                    }
                }
            }
            // Pending writes (and replay failures, which defer pruning) settle
            // before the completeness decision below.
            batch.Flush();
            // Losing a root during enumeration cannot prove deletion. Any incomplete
            // sweep defers pruning to a later complete sweep, preserving prior rows.
            if(!Directory.Exists(root)){writer.Wait(token);try{FileCatalog.ScanState(db,root,"offline",metadataErrors-rootErrors+1);}finally{writer.Release();}continue;}
            string pruneAfter="";bool rootLost=false;
            while(metadataErrors==rootErrors)
            {
                token.ThrowIfCancellationRequested();RotateDiscovery(force:true);
                if(!Directory.Exists(root)){rootLost=true;break;}
                var stalePage=new List<string>();int pageCount=0;
                using(var c=db.CreateCommand())
                {
                    c.CommandText="SELECT path FROM files WHERE root=$r AND path>$after COLLATE NOCASE ORDER BY path COLLATE NOCASE LIMIT 100";
                    c.Parameters.AddWithValue("$r",root);c.Parameters.AddWithValue("$after",pruneAfter);
                    using var cancellation=token.Register(c.Cancel);using var rows=c.ExecuteReader();
                    while(rows.Read())
                    {
                        token.ThrowIfCancellationRequested();pruneAfter=rows.GetString(0);pageCount++;
                        if(!seen.Contains(pruneAfter)&&!failed.Any(d=>Inside(pruneAfter,d)))stalePage.Add(pruneAfter);
                    }
                }
                if(pageCount==0)break;
                var confirmedDeletes=new List<string>(stalePage.Count);
                foreach(var path in stalePage)
                {
                    token.ThrowIfCancellationRequested();
                    if(!File.Exists(path)||Excluded(path,root))confirmedDeletes.Add(path);
                }
                if(!Directory.Exists(root)){rootLost=true;break;}
                if(confirmedDeletes.Count>0)
                {
                    writer.Wait(token);
                    try
                    {
                        using var tx=db.BeginTransaction();
                        foreach(var path in confirmedDeletes)
                        {
                            token.ThrowIfCancellationRequested();
                            FileCatalog.MarkMissing(db,tx,path);
                            using var c=db.CreateCommand();c.Transaction=tx;c.CommandText="DELETE FROM files WHERE path=$p";c.Parameters.AddWithValue("$p",path);c.ExecuteNonQuery();
                        }
                        // An offline root cannot prove deletion, including a volume lost
                        // between enumeration and this page's confirmation.
                        if(!Directory.Exists(root)){rootLost=true;break;}
                        token.ThrowIfCancellationRequested();tx.Commit();InvalidateNameIndex();
                    }
                    finally{writer.Release();}
                }
                if(pageCount<100)break;
            }
            if(rootLost)
            {
                errors++;metadataErrors++;
                writer.Wait(token);try{FileCatalog.ScanState(db,root,"offline",metadataErrors-rootErrors);}finally{writer.Release();}
                continue;
            }
            if(metadataErrors==rootErrors)PruneFolders(db,root,seen,token);
            if(!Directory.Exists(root)){errors++;metadataErrors++;}
            writer.Wait(token);try{FileCatalog.ScanState(db,root,metadataErrors==rootErrors?"complete":"incomplete",metadataErrors-rootErrors);CompleteFolderScan(db,root,metadataErrors==rootErrors);}finally{writer.Release();}
        }
        batch.Flush();
        progress?.Report(new(scanned,updated,errors,IndexPhases.NamesAvailable));
        token.ThrowIfCancellationRequested();
        writer.Wait(token);
        try
        {
            using var c=db.CreateCommand();c.CommandText="SELECT DISTINCT root FROM files";
            var removed=new List<string>();using(var rows=c.ExecuteReader())while(rows.Read())if(!roots.Contains(rows.GetString(0),StringComparer.OrdinalIgnoreCase))removed.Add(rows.GetString(0));
            foreach(var root in removed){using var delete=db.CreateCommand();delete.CommandText="DELETE FROM files WHERE root=$r";delete.Parameters.AddWithValue("$r",root);if(delete.ExecuteNonQuery()>0)InvalidateNameIndex();}
            using var folders=db.CreateCommand();folders.CommandText="SELECT DISTINCT root FROM catalog_folders";var staleRoots=new List<string>();using(var rows=folders.ExecuteReader())while(rows.Read())if(!roots.Contains(rows.GetString(0),StringComparer.OrdinalIgnoreCase))staleRoots.Add(rows.GetString(0));
            foreach(var root in staleRoots){using var delete=db.CreateCommand();delete.CommandText="DELETE FROM catalog_folders WHERE root=$r; DELETE FROM catalog_folder_coverage WHERE root=$r";delete.Parameters.AddWithValue("$r",root);delete.ExecuteNonQuery();}
        }
        finally{writer.Release();}
        // Audit a bounded family page even when no parser work was needed. This
        // recovers a crash after the atomic body commit but before its DAG receipt.
        scanAdmission?.Dispose();scanAdmission=null;
        using(var maintenance=DomainWorkTurn.EnterAsync(extractor.WorkGraph,WorkDispatchRoute.Maintenance,"extraction-recovery/"+discoverySource,"maintenance.extraction",token).GetAwaiter().GetResult())
            extractor.RecoverCommitted(token);
        progress?.Report(new(scanned,updated,errors,IndexPhases.Done));
        }
        finally{scanAdmission?.Dispose();extractor.DisposeAsync().AsTask().GetAwaiter().GetResult();}
    }
}
