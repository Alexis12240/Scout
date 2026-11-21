using Microsoft.Data.Sqlite;
using System.Text.RegularExpressions;
namespace Scout.Core;
public sealed partial class IndexStore
{
    [GeneratedRegex(@"^\.[\p{L}\p{N}]{1,12}$", RegexOptions.CultureInvariant)]
    private static partial Regex ExtensionQueryRegex();

    sealed record CachedPdfTextStore(string Path, PdfPageTextStore Store);
    sealed record CachedTranscriptStore(string Path, TranscriptStore Store);

    readonly string connectionString;
    readonly bool readOnly;
    CachedPdfTextStore? cachedPdfTextStore;
    CachedTranscriptStore? cachedTranscriptStore;
    public CoordinatorHealthSupervisor Health {get;}
    public string WorkGraphPath {get;}
    public string PdfTextPath {get;private set;}="";
    public string IssueReportPath {get;private set;}="";
    int scanExcluded;
    public int ScanExcluded=>Volatile.Read(ref scanExcluded);
    public string DiscoveryReport {get;private set;}="Win32";
    void ScanIssue(string path,string phase,string reason)
    {
        // The report is local, belongs to this catalog, and records actual failures.
        try{File.AppendAllText(IssueReportPath,System.Text.Json.JsonSerializer.Serialize(new{time=DateTimeOffset.Now,path,phase,reason})+Environment.NewLine);}catch(IOException){}catch(UnauthorizedAccessException){}
    }
    readonly SemaphoreSlim writer = new(1);
    public void ConfigureAccess(IEnumerable<string> roots,IEnumerable<string>? exclusions=null)
    {
        var configured=roots.Select(System.IO.Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        IReadOnlyList<string>? excluded=exclusions?.ToArray();
        // One publication: a concurrent check sees the old pair or the new pair, never a mix.
        PublishAccess(current=>new(configured,excluded??current.Exclusions));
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
            tx.Commit();return removed;
        }
        finally{writer.Release();}
    },token);
    public IndexStore(string database):this(database,false){}
    public IndexStore(string database,bool readOnly):this(database,readOnly,null){}
    public IndexStore(string database,bool readOnly,CoordinatorHealthSupervisor? health):this(database,readOnly,health,null){}
    public IndexStore(string database,bool readOnly,CoordinatorHealthSupervisor? health,IContentRevisionObserver? revisionObserver)
    {
        this.readOnly=readOnly;Health=health??new();this.revisionObserver=revisionObserver;
        WorkGraphPath=System.IO.Path.GetFullPath(database)+".work-graph.sqlite";
        PdfTextPath=System.IO.Path.GetFullPath(database)+".pdf-pages.sqlite";
        IssueReportPath=System.IO.Path.GetFullPath(database)+".issues.jsonl";
        if(!readOnly)Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(database))!);
        connectionString = new SqliteConnectionStringBuilder { DataSource = database, ForeignKeys = true, DefaultTimeout = 10, Mode=readOnly?SqliteOpenMode.ReadOnly:SqliteOpenMode.ReadWriteCreate }.ToString();
        if(readOnly){using var existing=Open();foldersAvailable=HasFolderSchema(existing);return;}
        using var db=Open();
        MigrateSchema(db);
    }
    SqliteConnection Open() { var db = new SqliteConnection(connectionString); db.Open(); return db; }
    public IReadOnlyList<CatalogEntry> CatalogEntries()
    {
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText="SELECT l.path,l.file_id,l.revision_id,i.provider,l.availability FROM catalog_location l JOIN catalog_instance i ON i.id=l.file_id ORDER BY l.path";
        var result=new List<CatalogEntry>();using var r=c.ExecuteReader();
        while(r.Read())result.Add(new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4)));return result;
    }
    public Task<ContentIdentityResult> VerifyContentAsync(string path,string securityScope,long maxBytes,CancellationToken token=default)
        =>VerifyContentAsync(path,securityScope,maxBytes,token,false);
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
            writer.Wait(token);
            try
            {
                using var db=Open();using var tx=db.BeginTransaction();using var c=db.CreateCommand();c.Transaction=tx;
                c.CommandText="SELECT l.revision_id FROM catalog_location l JOIN catalog_instance i ON i.id=l.file_id JOIN catalog_volume v ON v.id=i.volume_id JOIN catalog_revision r ON r.id=l.revision_id WHERE l.path=$p AND l.availability='available' AND v.native_serial=$serial AND i.native_id=$native AND i.created=$created AND r.stamp=$stamp AND r.bytes=$bytes AND EXISTS(SELECT 1 FROM files f WHERE f.path=l.path AND f.content_epoch=$epoch)";
                c.Parameters.AddWithValue("$p",path);c.Parameters.AddWithValue("$serial",verified.Identity.Volume);c.Parameters.AddWithValue("$native",verified.Identity.NativeId);c.Parameters.AddWithValue("$created",verified.Identity.Created);c.Parameters.AddWithValue("$stamp",verified.Identity.Stamp);c.Parameters.AddWithValue("$bytes",verified.Bytes);c.Parameters.AddWithValue("$epoch",capturedEpoch);
                var revision=c.ExecuteScalar() as string;
                if(revision is null)return new ContentIdentityResult("revision_changed",null,verified.Bytes);
                c.Parameters.Clear();c.CommandText="SELECT c.id FROM catalog_revision_content rc JOIN catalog_content c ON c.id=rc.content_id WHERE rc.revision_id=$r AND c.security_scope=$scope AND c.id!=$id LIMIT 1";
                c.Parameters.AddWithValue("$r",revision);c.Parameters.AddWithValue("$scope",securityScope);c.Parameters.AddWithValue("$id",verified.Key);
                if(c.ExecuteScalar() is not null)
                {
                    var replacement=Guid.NewGuid().ToString("N");
                    c.Parameters.Clear();c.CommandText="""
                        INSERT OR IGNORE INTO catalog_body_history SELECT $r,f.path,f.body,f.body_version,f.content_epoch,$now FROM files f JOIN catalog_location l ON l.path=f.path WHERE l.revision_id=$r;
                        INSERT INTO catalog_revision SELECT $new,file_id,stamp,bytes,$now,'verified_changed' FROM catalog_revision WHERE id=$r;
                        UPDATE files SET body='',body_stamp=-1,content_epoch=content_epoch+1 WHERE path IN (SELECT path FROM catalog_location WHERE revision_id=$r);
                        DELETE FROM catalog_extraction WHERE path IN (SELECT path FROM catalog_location WHERE revision_id=$r);
                        UPDATE catalog_location SET revision_id=$new WHERE revision_id=$r;
                        """;
                    c.Parameters.AddWithValue("$r",revision);c.Parameters.AddWithValue("$new",replacement);c.Parameters.AddWithValue("$now",DateTime.UtcNow.Ticks);c.ExecuteNonQuery();revision=replacement;
                }
                c.Parameters.Clear();c.CommandText="INSERT OR IGNORE INTO catalog_content VALUES($id,$scope,'SHA-256',$hash,$bytes); INSERT OR IGNORE INTO catalog_revision_content VALUES($revision,$id)";
                c.Parameters.AddWithValue("$id",verified.Key);c.Parameters.AddWithValue("$scope",securityScope);c.Parameters.AddWithValue("$hash",verified.Hash);c.Parameters.AddWithValue("$bytes",verified.Bytes);c.Parameters.AddWithValue("$revision",revision);
                token.ThrowIfCancellationRequested();c.ExecuteNonQuery();tx.Commit();return new ContentIdentityResult("verified",verified.Key,verified.Bytes);
            }
            finally{writer.Release();}
        },token);
    public int Count() { using var db = Open(); using var c = db.CreateCommand(); c.CommandText = "SELECT count(*) FROM files"; return Convert.ToInt32(c.ExecuteScalar()); }
    public List<Hit> Search(string text, string? root = null, CancellationToken token = default)
    {
        if(System.Text.RegularExpressions.Regex.IsMatch(text.Trim(),@"^\.[\p{L}\p{N}]{1,12}$"))return SearchExtension(text.Trim(),root,token);
        var query = Queries.ToFts(text);
        if (query is null) return [];
        using var db = Open(); RegisterAccess(db); using var c = db.CreateCommand();
        db.CreateFunction<string,int>("scout_library",path=>FileResultRules.IsLibrary(path)?1:0);
        c.CommandText = """
            SELECT f.name,f.path,f.root,snippet(search,2,'[',']',' … ',32)
            FROM search JOIN files f ON f.id=search.rowid
            WHERE search MATCH $q AND ($root IS NULL OR f.root=$root)
            ORDER BY scout_library(f.path),bm25(search,8.0,2.0,1.0),f.path
            """;
        // Preserve name/path prefix discovery, while very short content terms must
        // match a complete token instead of flooding results with library symbols.
        c.Parameters.AddWithValue("$q", Queries.ToHybridFts(text)); c.Parameters.AddWithValue("$root", (object?)root ?? DBNull.Value);
        token.ThrowIfCancellationRequested(); using var registration=token.Register(c.Cancel);
        using var r = c.ExecuteReader(); var result = new List<Hit>();
        while (result.Count<80&&r.Read()) {token.ThrowIfCancellationRequested(); if(!CanAccessPath(r.GetString(1),r.GetString(2)))continue; result.Add(new(r.GetString(0), r.GetString(1), System.IO.Path.GetFileName(r.GetString(2)), r.GetString(3), HitKinds.File));}
        return result;
    }
    public List<Hit> SearchNames(string text,string? root=null,CancellationToken token=default,SearchQuery? filter=null,int limit=100)
    {
        token.ThrowIfCancellationRequested();
        string trimmed=text.Trim();
        if(trimmed.Length==0&&filter?.HasFilters==true)return SearchExtension("",root,token,filter,limit);
        if(ExtensionQueryRegex().IsMatch(trimmed))return SearchExtension(trimmed,root,token,filter,limit);
        var query=Queries.ToFts(text);if(query is null)return [];
        string normalizedQuery=Ranking.Normalize(trimmed);
        using var db=Open();RegisterStructuredFilter(db,filter);
        db.CreateFunction<string,int>("scout_name_score",title=>DocumentNameRanking.Score(title,normalizedQuery));
        var hits=new List<Hit>();var repeated=new List<Hit>();var families=new HashSet<string>(StringComparer.Ordinal);var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using(var c=db.CreateCommand())
        {
            // Name matches precede path-only matches. Query them separately so a
            // common parent-directory token does not force scoring the full subtree
            // before the first eligible name can be returned.
            c.CommandText="SELECT f.name,f.path,f.root FROM search JOIN files f ON f.id=search.rowid WHERE search MATCH $q AND ($root IS NULL OR f.root=$root) AND scout_filter(f.path,f.stamp,f.bytes)=1 ORDER BY scout_name_score(f.name) DESC,f.name COLLATE NOCASE,f.path";
            c.Parameters.AddWithValue("$q","");c.Parameters.AddWithValue("$root",(object?)root??DBNull.Value);
            using var registration=token.Register(c.Cancel);
            void Read(string expression)
            {
                c.Parameters["$q"].Value=expression;using var rows=c.ExecuteReader();
                while(hits.Count<limit&&rows.Read())
                {
                    token.ThrowIfCancellationRequested();string path=rows.GetString(1);
                    if(!seen.Add(path)||filter?.Matches(path)==false||!CanAccessPath(path,rows.GetString(2)))continue;
                    var hit=new Hit(rows.GetString(0),path,System.IO.Path.GetFileName(rows.GetString(2)),"",HitKinds.File);
                    if(DocumentNameRanking.Exact(hit.Title,normalizedQuery)||families.Add(DocumentNameRanking.Family(hit.Title)))hits.Add(hit);
                    else if(repeated.Count<limit)repeated.Add(hit);
                }
            }
            Read("name : ("+query+")");
            if(hits.Count<limit)Read("{name path} : ("+query+")");
        }
        hits.AddRange(repeated.Take(limit-hits.Count));return MergeFolderNames(db,hits,text,root,token,filter,limit,normalizedQuery,query);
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
        void Read(string fts, bool exact)
        {
            using var command = db.CreateCommand();
            // Stream ranked candidates, then check access until the eligible
            // budget is full. A SQL LIMIT before ACL would starve valid results;
            // a filesystem UDF in WHERE checks every matching row before sort.
            command.CommandText = """
                SELECT f.name,f.path,f.root,f.id
                FROM search JOIN files f ON f.id=search.rowid
                WHERE f.body_stamp=f.stamp AND search MATCH $query AND ($root IS NULL OR f.root=$root) AND scout_filter(f.path,f.stamp,f.bytes)=1
                ORDER BY bm25(search,0.0,0.0,1.0),f.path
                """;
            command.Parameters.AddWithValue("$query", fts);
            command.Parameters.AddWithValue("$root", (object?)root ?? DBNull.Value);
            using var snippet = db.CreateCommand();
            snippet.CommandText = "SELECT snippet(search,2,'[',']',' … ',40) FROM search WHERE rowid=$id AND search MATCH $query";
            snippet.Parameters.AddWithValue("$query", fts);
            snippet.Parameters.AddWithValue("$id", 0L);
            token.ThrowIfCancellationRequested();
            using var cancel = token.Register(command.Cancel);
            using var reader = command.ExecuteReader();
            // Reserve recall for distinct names before filling the channel with
            // copies of one document. Fusion cannot diversify candidates which
            // were discarded before it saw them. Keep repeated paths eligible.
            int budget = limit - hits.Count;
            var families = hits.Select(h => DocumentNameRanking.Family(h.Title)).ToHashSet(StringComparer.Ordinal);
            var selected = new List<(string Name, string Path, string Root, long Id)>();
            var repeated = new List<(string Name, string Path, string Root, long Id)>();
            while (selected.Count < budget && reader.Read())
            {
                token.ThrowIfCancellationRequested();
                var path = reader.GetString(1);
                var candidateRoot = reader.GetString(2);
                if (filter?.Matches(path) == false || !seen.Add(path) || !CanAccessPath(path, candidateRoot))
                {
                    continue;
                }

                var row = (Name: reader.GetString(0), Path: path, Root: candidateRoot, Id: reader.GetInt64(3));
                if (families.Add(DocumentNameRanking.Family(row.Name)))
                {
                    selected.Add(row);
                }
                else if (repeated.Count < budget)
                {
                    repeated.Add(row);
                }
            }
            selected.AddRange(repeated.Take(budget - selected.Count));
            if (selected.Count > 0)
            {
                using var cancelSnippet = token.Register(snippet.Cancel);
                foreach (var row in selected)
                {
                    token.ThrowIfCancellationRequested();
                    // Generating snippets before sorting forces SQLite to decode
                    // bodies for losing rows. Only admitted candidates need text.
                    snippet.Parameters["$id"].Value = row.Id;
                    var preview = snippet.ExecuteScalar() as string ?? "";
                    hits.Add(new(row.Name, row.Path, System.IO.Path.GetFileName(row.Root), preview, HitKinds.File)
                    {
                        PhraseMatch = exact,
                        Media = CanHaveContentMediaEvidence(row.Path) ? ReadContentMediaEvidence(db, row.Id, text, token) : null
                    });
                }
            }
        }
        if (phrase is not null)
        {
            Read(phrase, true);
        }

        // Each source gets its own admission budget. Body matches must not
        // consume the page channel before cross-source ranking sees its head.
        var pages = GetReadOnlyPdfTextStore() is { } pdfStore
            ? pdfStore.Search(text, root, d => filter?.Matches(d) != false && IsMediaCurrent(db, d), token, limit)
            : new List<Hit>();
        string transcriptPath = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(WorkGraphPath)!, "transcripts.sqlite");
        if (GetReadOnlyTranscriptStore(transcriptPath) is { } transcriptStore)
        {
            using var lookup = db.CreateCommand();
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
            pages = ContentCandidateFusion.Merge(pages, speech, limit);
        }

        var initial = ContentCandidateFusion.Merge(hits, pages.Where(h => h.PhraseMatch).ToArray(), limit);
        if (initial.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            phraseReady?.Invoke(initial);
        }
        if (hits.Count < limit)
        {
            Read("body : (" + query + ")", false);
        }
        return ContentCandidateFusion.Merge(hits, pages, limit);
    }
    List<Hit> SearchExtension(string extension,string? root,CancellationToken token,SearchQuery? filter=null,int limit=100)
    {
        token.ThrowIfCancellationRequested();
        using var db=Open();RegisterAccess(db);RegisterStructuredFilter(db,filter);using var command=db.CreateCommand();
        // Prefix matching uses the extension index, and only the final extension:
        // report.pdf.backup must not appear for .pd. Old databases are migrated once.
        command.CommandText="SELECT name,path,root FROM files WHERE extension LIKE $ext AND ($root IS NULL OR root=$root) AND scout_filter(path,stamp,bytes)=1 ORDER BY CASE WHEN extension=$exact THEN 0 ELSE 1 END,name,path";
        command.Parameters.AddWithValue("$ext",extension.ToLowerInvariant()+"%");command.Parameters.AddWithValue("$exact",extension.ToLowerInvariant());command.Parameters.AddWithValue("$root",(object?)root??DBNull.Value);
        using var registration=token.Register(command.Cancel);
        var hits=new List<Hit>();using var reader=command.ExecuteReader();
        while(hits.Count<limit&&reader.Read()){token.ThrowIfCancellationRequested();if(filter?.Matches(reader.GetString(1))==false||!CanAccessPath(reader.GetString(1),reader.GetString(2)))continue;hits.Add(new(reader.GetString(0),reader.GetString(1),System.IO.Path.GetFileName(reader.GetString(2)),"",HitKinds.File));}return hits;
    }
    public List<IndexedDocument> Documents()=>ReadDocuments(textOnly:true);
    // Metadata membership is independent of extraction readiness. It preserves old
    // reusable vectors while a changed document is waiting for its replacement body.
    public List<IndexedDocument> CatalogDocuments()=>ReadDocuments(textOnly:false);
    List<IndexedDocument> ReadDocuments(bool textOnly)
    {
        using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT path,name,root,stamp,bytes,body_chars,body_version,content_epoch FROM files"+(textOnly?" WHERE body_has_text=1":"")+" ORDER BY root,name";
        var result=new List<IndexedDocument>();using var r=c.ExecuteReader();while(r.Read())result.Add(new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetInt64(3),r.GetInt64(4),r.GetInt32(5),r.GetInt32(6),r.GetInt32(7)));return result;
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
    public (int Names,int ContentReady,int Pending) State()
    {
        using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT count(*),coalesce(sum(CASE WHEN body_stamp=stamp THEN 1 ELSE 0 END),0),coalesce(sum(CASE WHEN body_stamp!=stamp THEN 1 ELSE 0 END),0) FROM files";
        using var r=c.ExecuteReader();r.Read();return(r.GetInt32(0),r.GetInt32(1),r.GetInt32(2));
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
    static bool Inside(string path,string directory)=>path.Equals(directory,StringComparison.OrdinalIgnoreCase)||path.StartsWith(directory.TrimEnd(System.IO.Path.DirectorySeparatorChar,System.IO.Path.AltDirectorySeparatorChar)+System.IO.Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    // Used by filesystem events. It never opens document content and never waits for the
    // extraction/model queues: a just-saved video, binary or PDF is searchable by name first.
    public Task UpdatePathsAsync(IEnumerable<string> paths,IEnumerable<string> selectedRoots,CancellationToken token=default)
        =>UpdateMetadataPathsAsync(paths,selectedRoots,true,token);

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
            var graph=new DurableWorkGraph(WorkGraphPath);string source="metadata/"+Guid.NewGuid().ToString("N");
            var pending=new Stack<IEnumerator<string>>();pending.Push(((IEnumerable<string>)captured).GetEnumerator());
            var visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                while(pending.Count>0)
                {
                    using var turn=await DomainWorkTurn.EnterAsync(graph,WorkDispatchRoute.Metadata,source,"catalog.metadata",token,BackendWorkKind.Catalog).ConfigureAwait(false);
                    accessRoots=roots;using var db=Open();var quantum=System.Diagnostics.Stopwatch.StartNew();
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
                                WriteMetadata(db,path,root,info.LastWriteTimeUtc.Ticks,info.Length,token);
                            }
                            else if(Directory.Exists(path))
                            {
                                if((File.GetAttributes(path)&(FileAttributes.Hidden|FileAttributes.ReparsePoint))!=0)continue;
                                WriteFolderMetadata(db,path,root,token);
                                if(!descend)continue;
                                // Keep only one live enumerator per depth, rather than
                                // enqueueing an entire directory before yielding.
                                pending.Push(Directory.EnumerateFileSystemEntries(path).GetEnumerator());
                            }
                            else
                            {
                                if(!Directory.Exists(root)||!ConfirmedMissing(path))continue;
                                // Single-path incremental verification (descend=false) does not descend into
                                // a renamed directory's new path yet; leave non-empty subtrees intact and
                                // unconfirmed so reconciliation can relocate identities and bodies safely.
                                if(!descend&&HasIndexedDescendants(db,null,path))continue;
                                writer.Wait(token);
                                try
                                {
                                    using var tx=db.BeginTransaction();
                                    if(!descend&&HasIndexedDescendants(db,tx,path))continue;
                                    FileCatalog.MarkMissing(db,tx,path);
                                    using var c=db.CreateCommand();
                                    c.Transaction=tx;
                                    // Index ranges; see CatalogPathRange for the equivalence.
                                    c.CommandText=$"DELETE FROM files WHERE {CatalogPathRange.Predicate("path")}; DELETE FROM catalog_folders WHERE {CatalogPathRange.Predicate("path")}";
                                    CatalogPathRange.Bind(c,path);
                                    c.ExecuteNonQuery();
                                    tx.Commit();
                                }
                                finally{writer.Release();}
                            }
                        }
                        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){ /* Durable event/reconciliation retains unverifiable paths. */ }
                    }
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
    static bool ConfirmedMissing(string path)
    {
        string normalized = CatalogPathRange.Normalize(path);
        var parent = System.IO.Path.GetDirectoryName(normalized);
        if (parent is null)
        {
            return false;
        }
        try
        {
            return !Directory.GetFileSystemEntries(parent)
                .Any(p => CatalogPathRange.Normalize(p).Equals(normalized, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
    public Task IndexAsync(IEnumerable<string> selectedRoots,IProgress<IndexProgress>? progress,CancellationToken token)
        =>IndexAsync(selectedRoots,progress,token,true);
    public Task IndexMetadataAsync(IEnumerable<string> selectedRoots,IProgress<IndexProgress>? progress,CancellationToken token)
        =>IndexAsync(selectedRoots,progress,token,false);
    Task IndexAsync(IEnumerable<string> selectedRoots,IProgress<IndexProgress>? progress,CancellationToken token,bool extractContent)
        =>Task.Run(()=>
        {
            try{Index(selectedRoots.Select(System.IO.Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),progress,token,extractContent);}
            catch(SqliteException) when(token.IsCancellationRequested){throw new OperationCanceledException(token);}
        },token);
    void Index(string[] roots,IProgress<IndexProgress>? progress,CancellationToken token,bool extractContent)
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
        accessRoots=roots;Interlocked.Exchange(ref scanExcluded,0);
        try{File.WriteAllText(IssueReportPath,"");}catch(IOException){}catch(UnauthorizedAccessException){}
        using var db=Open();int scanned=0,updated=0,errors=0,metadataErrors=0;
        int knownTotal=Count();var extractedThisSweep=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var extractionBatch=new List<string>(100);
        // Sweep metadata writes are grouped; see MetadataBatch for the invariants.
        // A row that fails again on replay counts as a metadata error, which
        // defers pruning exactly like a failed per-file write.
        using var batch=new MetadataBatch(this,token,
            committed:changed=>updated+=changed,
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
        void BatchFile(string path,string root,FileInfo info)
        {
            var observation=ObserveMetadata(batch.Connection,batch.Transaction,path,root,info.LastWriteTimeUtc.Ticks,info.Length);
            if(observation is not null)batch.Add(observation);
        }
        void BatchFolder(string path,string root)
        {
            var observation=ObserveFolderMetadata(batch.Connection,batch.Transaction,path,root);
            if(observation is not null)batch.Add(observation);
        }
        void ExtractAvailable(int limit)
        {
        // Extraction reads committed rows and takes the writer itself.
        batch.Flush();
        // Production discovery only publishes names/identities. The existing
        // resumable extraction maintenance lane consumes pending bodies separately.
        if(!extractContent)return;
        db.CreateFunction<string,string,string,int,int>("scout_expected_version",(path,profile,coverage,hasText)=>
            System.IO.Path.GetExtension(path).Equals(".pdf",StringComparison.OrdinalIgnoreCase)&&hasText!=0&&coverage!="Empty"&&
            (string.IsNullOrEmpty(profile)||profile.StartsWith("pdf-geometric",StringComparison.Ordinal))?1:extractor.Reader.Version(path));
        if(roots.Length==0)return;
        string after="";int remaining=limit>0?limit:int.MaxValue;
        while(remaining>0)
        {
        int pageLimit=Math.Min(128,remaining);
        var pending=new List<(string Path,long Stamp,long Bytes,bool Repair,int Epoch)>();
        using(var c=db.CreateCommand())
        {
            c.CommandText="SELECT f.path,f.stamp,f.bytes,f.root,f.body_stamp=f.stamp AND f.body_has_text=1,f.content_epoch FROM files f LEFT JOIN catalog_extraction e ON e.path=f.path WHERE (f.body_stamp!=f.stamp OR f.body_version!=scout_expected_version(f.path,coalesce(e.profile,''),coalesce(e.coverage,''),f.body_has_text=1)) AND NOT EXISTS(SELECT 1 FROM catalog_repair_attempt a WHERE a.path=f.path AND a.stamp=f.stamp AND a.bytes=f.bytes AND a.epoch=f.content_epoch AND a.version=scout_expected_version(f.path,coalesce(e.profile,''),coalesce(e.coverage,''),f.body_has_text=1))";
            if(limit>0)
            {
                if(extractionBatch.Count==0)return;
                var names=extractionBatch.Select((path,i)=>{string name="$batch"+i;c.Parameters.AddWithValue(name,path);return name;});
                c.CommandText+=" AND f.path IN ("+string.Join(",",names)+")";
            }
            var rootParameters=roots.Select((root,i)=>{string parameter="$root"+i;c.Parameters.AddWithValue(parameter,root);return parameter;});
            c.CommandText+=" AND f.root COLLATE NOCASE IN ("+string.Join(",",rootParameters)+") AND f.path > $after COLLATE NOCASE ORDER BY f.path COLLATE NOCASE LIMIT $take";
            c.Parameters.AddWithValue("$after",after);c.Parameters.AddWithValue("$take",pageLimit);
            token.ThrowIfCancellationRequested();using var cancel=token.Register(c.Cancel);
            using var rows=c.ExecuteReader();
            while(rows.Read())
            {token.ThrowIfCancellationRequested();if(roots.Contains(rows.GetString(3),StringComparer.OrdinalIgnoreCase))pending.Add((rows.GetString(0),rows.GetInt64(1),rows.GetInt64(2),rows.GetBoolean(4),rows.GetInt32(5)));}
        }
        if(pending.Count==0)break;
        bool lastPage=pending.Count<pageLimit;
        after=pending[^1].Path;
        pending=pending.Where(item=>!extractedThisSweep.Contains(item.Path)).ToList();
        int extracted=0;
        foreach(var item in pending)
        {
            token.ThrowIfCancellationRequested();
            extracted++;extractedThisSweep.Add(item.Path);
            try
            {
                var revision=CaptureExtractionRevision(item.Path,extractor.Reader.Version(item.Path),item.Repair);
                if(revision is null||revision.Document.Stamp!=item.Stamp||revision.Document.Bytes!=item.Bytes||revision.Document.RevisionEpoch!=item.Epoch)continue;
                // Release discovery before the independently admitted parser; a
                // one-unit background budget must never acquire itself twice.
                scanAdmission?.Dispose();scanAdmission=null;
                try
                {
                    var result=extractor.ExtractAsync(revision,token).GetAwaiter().GetResult();
                    if(result.State==ExtractionCommitState.RepairFailed){errors++;ScanIssue(item.Path,"extracción",result.Reason);}
                }
                finally{scanAdmission=DomainWorkTurn.EnterAsync(extractor.WorkGraph,WorkDispatchRoute.Catalog,discoverySource,"catalog.discovery",token,BackendWorkKind.Discovery).GetAwaiter().GetResult();}

            }
            catch(Exception ex) when(ex is not OperationCanceledException){errors++;ScanIssue(item.Path,"extracción",ex.Message);}
            finally{if(extracted%25==0||extracted==pending.Count)progress?.Report(new(scanned,updated,errors,$"{(limit>0?IndexPhases.UpdatingBatchContent:IndexPhases.UpdatingContent)} · {extracted:N0}/{pending.Count:N0}",extracted,pending.Count,!lastPage));}
        }
        remaining-=pending.Count;
        if(lastPage)break;
        }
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
            if(knownTotal==0||MftDiscovery.NeedsContinuation(root,WorkGraphPath+".mft.sqlite"))
            {
                var seeds=MftDiscovery.Seed(root,token,out var discovery,WorkGraphPath+".mft.sqlite");DiscoveryReport=discovery;
                foreach(var path in seeds)
                {
                    RotateDiscovery();token.ThrowIfCancellationRequested();
                    if(Excluded(path,root)||roots.Any(other=>!other.Equals(root,StringComparison.OrdinalIgnoreCase)&&Inside(path,other)))continue;
                    try
                    {
                        var info=new FileInfo(path);
                        if((info.Attributes&(FileAttributes.Hidden|FileAttributes.ReparsePoint))!=0)continue;
                        if((info.Attributes&FileAttributes.Directory)!=0)BatchFolder(path,root);
                        else BatchFile(path,root,info);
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
                var entries=EnumerateCatalogEntries(directory,token,ex=>{failed.Add(directory);errors++;metadataErrors++;ScanIssue(directory,"enumeración",ex.Message);});
                foreach(var path in entries)
                {
                    RotateDiscovery();token.ThrowIfCancellationRequested();
                    try
                    {
                        if(Excluded(path,root)){Interlocked.Increment(ref scanExcluded);continue;}var info=new FileInfo(path);var attributes=File.GetAttributes(path);
                        if((attributes&(FileAttributes.Hidden|FileAttributes.ReparsePoint))!=0){Interlocked.Increment(ref scanExcluded);continue;}
                        if((attributes&FileAttributes.Directory)!=0){directories.Push(path);continue;}
                        seen.Add(path);scanned++;extractionBatch.Add(path);
                        BatchFile(path,root,info);
                    }
                    catch(Exception ex) when(ex is not OperationCanceledException){seen.Add(path);errors++;metadataErrors++;ScanIssue(path,"metadatos",ex.Message);}
                    if(scanned%100==0)
                    {
                        // Commit bounded content batches before the discovery sweep ends.
                        // The model consumer reads only committed, current body snapshots.
                        ExtractAvailable(25);extractionBatch.Clear();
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
                writer.Wait(token);
                try
                {
                    using var tx=db.BeginTransaction();
                    foreach(var path in stalePage)
                    {
                        token.ThrowIfCancellationRequested();
                        if(File.Exists(path)&&!Excluded(path,root))continue;
                        FileCatalog.MarkMissing(db,tx,path);
                        using var c=db.CreateCommand();c.Transaction=tx;c.CommandText="DELETE FROM files WHERE path=$p";c.Parameters.AddWithValue("$p",path);c.ExecuteNonQuery();
                    }
                    // An offline root cannot prove deletion, including a volume lost
                    // between enumeration and this page's confirmation.
                    if(!Directory.Exists(root)){rootLost=true;break;}
                    token.ThrowIfCancellationRequested();tx.Commit();
                }
                finally{writer.Release();}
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
        // Discovery is complete; drain content not handled by the bounded early batches.
        progress?.Report(new(scanned,updated,errors,IndexPhases.NamesAvailable));
        ExtractAvailable(0);
        token.ThrowIfCancellationRequested();
        writer.Wait(token);
        try
        {
            using var c=db.CreateCommand();c.CommandText="SELECT DISTINCT root FROM files";
            var removed=new List<string>();using(var rows=c.ExecuteReader())while(rows.Read())if(!roots.Contains(rows.GetString(0),StringComparer.OrdinalIgnoreCase))removed.Add(rows.GetString(0));
            foreach(var root in removed){using var delete=db.CreateCommand();delete.CommandText="DELETE FROM files WHERE root=$r";delete.Parameters.AddWithValue("$r",root);delete.ExecuteNonQuery();}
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
