using System.Diagnostics.CodeAnalysis;

namespace Scout.Core;

// A single query's catalog view. This is never an ACL cache: every candidate
// still opens a fresh permission handle and checks all current ancestors.
public sealed class SemanticEligibilitySnapshot
{
    internal sealed record Entry(IndexedDocument Document,string? NativeId,long Created,string? Volume);
    readonly Dictionary<string,Entry> entries;
    readonly ContentAccessPolicy policy;
    readonly Func<string,string,bool> excluded;
    public IReadOnlyList<IndexedDocument> Documents { get; }
    internal SemanticEligibilitySnapshot(IEnumerable<Entry> entries,ContentAccessPolicy policy,Func<string,string,bool> excluded)
    {
        this.entries=entries.ToDictionary(e=>e.Document.Path,StringComparer.OrdinalIgnoreCase);
        Documents=this.entries.Values.Select(e=>e.Document).ToArray();this.policy=policy;this.excluded=excluded;
    }
    internal SemanticEligibilitySnapshot(Dictionary<string,Entry> entries,IndexedDocument[] documents,ContentAccessPolicy policy,Func<string,string,bool> excluded)
    {
        this.entries=entries;
        Documents=documents;
        this.policy=policy;
        this.excluded=excluded;
    }
    public bool TryGetDocument(string path,[NotNullWhen(true)] out IndexedDocument? document)
    {
        if(entries.TryGetValue(path,out var entry))
        {
            document=entry.Document;
            return true;
        }
        document=null;
        return false;
    }
    // Call before a candidate is admitted to the bounded result set; the caller
    // revalidates final hits with IndexStore.IsCurrent to detect catalog writes
    // occurring since this snapshot (body version/epoch included).
    public bool CanAdmit(string path)
    {
        if(!entries.TryGetValue(path,out var entry))return false;
        var d=entry.Document;
        if(excluded(path,d.Root)||!policy.Check(path,out var actual).Allowed)return false;
        try
        {
            if(actual is not null)
                return actual.Stamp==d.Stamp&&actual.Bytes==d.Bytes&&(entry.NativeId is null||
                    actual.NativeId==entry.NativeId&&actual.Created==entry.Created&&actual.Volume==entry.Volume);
            var info=new FileInfo(path);
            return entry.NativeId is null&&info.Exists&&info.LastWriteTimeUtc.Ticks==d.Stamp&&info.Length==d.Bytes;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return false;}
    }
}

public sealed partial class IndexStore
{
    sealed record CachedSemanticEligibilityCatalog(
        string Identity,
        long Revision,
        long LocalMutation,
        string[]? AccessRootsRef,
        string[] Roots,
        Dictionary<string,SemanticEligibilitySnapshot.Entry> Entries,
        IndexedDocument[] Documents);

    readonly object semanticEligibilityGate = new();
    CachedSemanticEligibilityCatalog? cachedSemanticEligibility;
    const int MaxEligibilityPatchPaths = 512;
    long semanticEligibilityReads;
    /// <summary>How many times the whole catalog was read for this, not counting the ones that only reread what changed.</summary>
    internal long SemanticEligibilityReads => Interlocked.Read(ref semanticEligibilityReads);
    const string EligibilityColumns = """
        SELECT f.path,f.name,f.root,f.stamp,f.bytes,f.body_chars,f.body_version,f.content_epoch,
               i.native_id,i.created,v.native_serial
        FROM files f
        LEFT JOIN catalog_location l ON l.path=f.path
        LEFT JOIN catalog_instance i ON i.id=l.file_id
        LEFT JOIN catalog_volume v ON v.id=i.volume_id
        WHERE f.body_has_text=1 AND f.body_stamp=f.stamp
        """;
    // Every batch of file changes publishes the same roots again as another array.
    static bool SameRoots(string[]? a,string[]? b)=>ReferenceEquals(a,b)||a is not null&&b is not null&&a.AsSpan().SequenceEqual(b);
    static SemanticEligibilitySnapshot.Entry ReadEligible(Microsoft.Data.Sqlite.SqliteDataReader r)
        =>new(new IndexedDocument(r.GetString(0),r.GetString(1),r.GetString(2),r.GetInt64(3),r.GetInt64(4),r.GetInt32(5),r.GetInt32(6),r.GetInt32(7)),
            r.IsDBNull(8)?null:r.GetString(8),r.IsDBNull(9)?0:r.GetInt64(9),r.IsDBNull(10)?null:r.GetString(10));

    /// <summary>While Scout reads files the catalog changes every few seconds, and each search read all of it again.
    /// Its change log says which paths moved: only those are read. Null when the log cannot account for every change.</summary>
    CachedSemanticEligibilityCatalog? PatchSemanticEligibility(Microsoft.Data.Sqlite.SqliteConnection db,CachedSemanticEligibilityCatalog cached,long revision,long localMutation,CancellationToken token)
    {
        if(cached.AccessRootsRef is null||revision<=cached.Revision)return null;
        var changed=MetadataChangeLog.Paths(db,"catalog_metadata_generation","catalog_metadata_changes",cached.Identity,cached.Revision,revision,MaxEligibilityPatchPaths,replacedInPlace:true);
        if(changed is null)return null;
        using var c=db.CreateCommand();using var cancel=token.Register(c.Cancel);
        c.CommandText=EligibilityColumns+" AND f.path IN (SELECT value FROM json_each($paths))";
        c.Parameters.AddWithValue("$paths",System.Text.Json.JsonSerializer.Serialize(changed));
        // A search in progress still holds the previous catalog: it is copied, never edited.
        var entries=new Dictionary<string,SemanticEligibilitySnapshot.Entry>(cached.Entries,cached.Entries.Comparer);
        foreach(string path in changed)entries.Remove(path);
        using(var r=c.ExecuteReader())while(r.Read())
        {token.ThrowIfCancellationRequested();var entry=ReadEligible(r);entries[entry.Document.Path]=entry;}
        return cached with{Revision=revision,LocalMutation=localMutation,Entries=entries,Documents=entries.Values.Select(e=>e.Document).ToArray()};
    }

    public SemanticEligibilitySnapshot CreateSemanticEligibility(CancellationToken token=default)
    {
        using var db=Open();
        var (identity,revision)=NameIndexCache.ReadGeneration(db,DatabasePath,readOnly,token);
        long localMutation=Interlocked.Read(ref catalogMetadataRevision);
        var currentAccess=accessInputs;
        bool trackable=NameIndexCache.IsRevisionTrackedHit(identity);

        if(trackable)
        {
            var cached=Volatile.Read(ref cachedSemanticEligibility);
            if(cached is not null
                && cached.Revision==revision
                && cached.LocalMutation==localMutation
                && SameRoots(cached.AccessRootsRef,currentAccess.Roots)
                && string.Equals(cached.Identity,identity,StringComparison.Ordinal))
            {
                return new SemanticEligibilitySnapshot(
                    cached.Entries,
                    cached.Documents,
                    new ContentAccessPolicy(cached.Roots,currentAccess.Exclusions),
                    Excluded);
            }
        }

        lock(semanticEligibilityGate)
        {
            token.ThrowIfCancellationRequested();
            (identity,revision)=NameIndexCache.ReadGeneration(db,DatabasePath,readOnly,token);
            localMutation=Interlocked.Read(ref catalogMetadataRevision);
            currentAccess=accessInputs;
            trackable=NameIndexCache.IsRevisionTrackedHit(identity);

            if(trackable)
            {
                var cached=cachedSemanticEligibility;
                if(cached is not null
                    && cached.Revision==revision
                    && cached.LocalMutation==localMutation
                    && SameRoots(cached.AccessRootsRef,currentAccess.Roots)
                    && string.Equals(cached.Identity,identity,StringComparison.Ordinal))
                {
                    return new SemanticEligibilitySnapshot(
                        cached.Entries,
                        cached.Documents,
                        new ContentAccessPolicy(cached.Roots,currentAccess.Exclusions),
                        Excluded);
                }
                if(cached is not null&&SameRoots(cached.AccessRootsRef,currentAccess.Roots)
                    &&string.Equals(cached.Identity,identity,StringComparison.Ordinal)
                    &&PatchSemanticEligibility(db,cached,revision,localMutation,token) is {} patched)
                {
                    Volatile.Write(ref cachedSemanticEligibility,patched);
                    return new SemanticEligibilitySnapshot(patched.Entries,patched.Documents,new ContentAccessPolicy(patched.Roots,currentAccess.Exclusions),Excluded);
                }
            }

            Interlocked.Increment(ref semanticEligibilityReads);
            using var c=db.CreateCommand();
            c.CommandText=EligibilityColumns;
            using var cancel=token.Register(c.Cancel);
            var entriesDict=new Dictionary<string,SemanticEligibilitySnapshot.Entry>(StringComparer.OrdinalIgnoreCase);
            var docsList=new List<IndexedDocument>();
            HashSet<string>? discoveredRoots=currentAccess.Roots is null?new HashSet<string>(StringComparer.OrdinalIgnoreCase):null;
            using var r=c.ExecuteReader();
            while(r.Read())
            {
                token.ThrowIfCancellationRequested();
                var entry=ReadEligible(r);var document=entry.Document;
                if(entriesDict.TryAdd(document.Path,entry))
                {
                    docsList.Add(document);
                }
                else
                {
                    // Match legacy ToDictionary behavior (duplicate paths are unique by schema, but keep parity if encountered).
                    entriesDict[document.Path]=entry;
                }
                discoveredRoots?.Add(document.Root);
            }
            var docsArray=docsList.ToArray();
            var roots=currentAccess.Roots??discoveredRoots!.ToArray();
            if(trackable)
            {
                Volatile.Write(
                    ref cachedSemanticEligibility,
                    new CachedSemanticEligibilityCatalog(identity,revision,localMutation,currentAccess.Roots,roots,entriesDict,docsArray));
            }
            return new SemanticEligibilitySnapshot(entriesDict,docsArray,new ContentAccessPolicy(roots,currentAccess.Exclusions),Excluded);
        }
    }
}
