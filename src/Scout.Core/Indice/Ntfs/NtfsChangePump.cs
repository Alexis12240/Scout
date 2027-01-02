using System.ComponentModel;
using System.Diagnostics;

namespace Scout.Core;

/// <summary>Incremental metadata lane below the durable journal. Watchers remain active.</summary>
public sealed record NtfsRootHealth(string Root,bool Healthy,DateTimeOffset ObservedAt,string Reason);

public sealed class NtfsChangePump : IDisposable
{
    readonly SemaphoreSlim gate=new(1);
    readonly TimeProvider clock;
    sealed record RetryState(string Reason,int Attempts,long RetryAt);
    readonly Dictionary<string,RetryState> unavailable=new(StringComparer.OrdinalIgnoreCase);
    readonly Func<string,(INtfsChangeSource? Source,string Reason)>? open;
    long lastPoll;
    /// <summary>The earliest record a poll could not place, whether that poll read to the
    /// journal's end, and how many times reading had to restart from it.</summary>
    sealed record Hold(long Earliest,bool ReachedEnd,int Restarts);
    // Volume -> hold left by the previous poll. The durable cursor stays at Earliest, so a
    // restart (new process, lost session) rereads from there.
    readonly Dictionary<string,Hold> holds=new(StringComparer.OrdinalIgnoreCase);
    /// <summary>
    /// Reading position kept between polls while a record is held. The records that can
    /// place a held one (its folder's own deletion) live in the same session: the service
    /// carries what it filtered out per session, and this pump carries what it read. Each
    /// poll used to reopen and reread from the held record, so a backlog deeper than one
    /// window (a suspend, an install) could never be crossed and ended as a gap on every
    /// root. While a hold exists the session stays open and reading goes on from where it
    /// stopped; without a hold it is closed as before, leaving the service's other slot free.
    /// </summary>
    sealed class Continuation(INtfsChangeSource source,string[] roots,string journal)
    {
        public INtfsChangeSource Source{get;}=source;
        public string[] Roots{get;}=roots;
        public string Journal{get;}=journal;
        public long Durable,ReadFrom;
        public List<NtfsRecord> Carried=[];
        public HashSet<ulong> CarriedAccounted=[];
        public long? BrokerHeld;
        public int BrokerHeldCount;
    }
    readonly Dictionary<string,Continuation> continuations=new(StringComparer.OrdinalIgnoreCase);
    /// <summary>
    /// How far reading has gone past the saved cursor when everything in between was foreign
    /// to the roots. Windows writes to its journal all the time (Scout's own files included),
    /// so saving each of those steps kept the disk awake by itself, every five seconds, all
    /// day. The position is kept here and saved once a minute, or after
    /// <see cref="SkimLimit"/> bytes of journal, or together with the first change that does
    /// matter. A restart rereads at most that stretch, which held nothing of the roots.
    /// </summary>
    sealed record Skim(ChangeJournal Journal,NtfsCursor Durable,string[] Roots,long ReadFrom,long SavedAt);
    readonly Dictionary<string,Skim> skims=new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Deleted folders already accounted for. A program can still hold a file of a folder
    /// that is gone, and the file's last record then comes after the folder's, polls later. Ids
    /// carry a sequence number, so a new folder never answers for an old one.</summary>
    readonly Dictionary<string,HashSet<ulong>> buried=new(StringComparer.OrdinalIgnoreCase);
    public const int BuriedLimit=16384;
    public static readonly TimeSpan SkimInterval=TimeSpan.FromMinutes(1);
    /// <summary>Well inside the smallest journal Windows creates (32 MB), so the saved cursor
    /// never falls off its start.</summary>
    public const long SkimLimit=4L*1024*1024;
    void Release(string volume)
    {
        if(continuations.Remove(volume,out var kept))kept.Source.Dispose();
    }
    /// <summary>Disposes the source at the end of a poll unless it is kept for a hold.</summary>
    sealed class SourceLease(INtfsChangeSource source) : IDisposable
    {
        bool kept;
        public void Keep()=>kept=true;
        public void Dispose(){if(!kept)source.Dispose();}
    }
    /// <summary>Normal window per poll, and the wider catch-up window while a hold exists
    /// (a restart or an install leaves minutes of journal; a page is 64 KB, ~600 records).</summary>
    internal const int PollPages=8,CatchUpPages=64;
    static readonly TimeSpan PollBudget=TimeSpan.FromMilliseconds(250),CatchUpBudget=TimeSpan.FromSeconds(2);
    /// <summary>Times reading may restart from a held record (the session was lost) before
    /// the hold becomes the conservative gap anyway.</summary>
    public const int RestartLimit=3;
    /// <summary>Held records beyond which the hold becomes the gap instead of growing.</summary>
    public const int HeldRecordLimit=65536;
    /// <summary>One poll that met records it could not place: held (cursor kept for one
    /// more poll), a gap after the second poll, or a page the service flagged for
    /// reconciliation. Only USNs and counts: no names or file IDs.</summary>
    public sealed record UnresolvedSample(DateTimeOffset At,string Volume,long Usn,int Records,bool Gap,bool PageFlag);
    readonly Queue<UnresolvedSample> unresolvedSamples=new();
    public const int UnresolvedSampleLimit=20;
    public IReadOnlyList<UnresolvedSample> UnresolvedSamples{get{lock(healthGate)return unresolvedSamples.ToArray();}}
    void RecordUnresolved(string volume,long usn,int records,bool gap,bool pageFlag=false)
    {
        lock(healthGate)
        {
            unresolvedSamples.Enqueue(new(clock.GetUtcNow(),volume,usn,records,gap,pageFlag));
            while(unresolvedSamples.Count>UnresolvedSampleLimit)unresolvedSamples.Dequeue();
        }
    }
    string UnresolvedSummary()
    {
        var samples=UnresolvedSamples;if(samples.Count==0)return "";
        int gaps=samples.Count(s=>s.Gap&&!s.PageFlag),flagged=samples.Count(s=>s.PageFlag),held=samples.Count(s=>!s.Gap);
        var last=samples[^1];
        return $"; sin ubicar (últimas {samples.Count}): {held} retenidas, {gaps} brechas tras dos lecturas, {flagged} páginas marcadas por el servicio; última {last.At.ToLocalTime():HH:mm:ss} USN {last.Usn} ({last.Records} registros)";
    }
    readonly object healthGate=new();readonly Dictionary<string,NtfsRootHealth> health=new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<NtfsRootHealth> Health {get{lock(healthGate)return health.Values.ToArray();}}
    void Observe(IEnumerable<string> roots,bool healthy,string reason)
    {lock(healthGate)foreach(string root in roots)health[root]=new(root,healthy,clock.GetUtcNow(),reason);}
    public NtfsChangePump(Func<string,(INtfsChangeSource? Source,string Reason)>? open=null,TimeProvider? clock=null)
    {this.open=open;this.clock=clock??TimeProvider.System;}
    public string Report {get;private set;}="NTFS pendiente; FileSystemWatcher + Win32 activos";
    public async Task RetryUnavailableAsync(CancellationToken token=default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try{unavailable.Clear();holds.Clear();skims.Clear();foreach(var volume in continuations.Keys.ToArray())Release(volume);lastPoll=0;lock(healthGate)health.Clear();}finally{gate.Release();}
    }
    public void Dispose()
    {
        gate.Wait();
        try{foreach(var volume in continuations.Keys.ToArray())Release(volume);}finally{gate.Release();}
    }
    void Defer(string volume,string reason)
    {
        int attempts=unavailable.TryGetValue(volume,out var prior)?Math.Min(prior.Attempts+1,8):1;
        var delay=TimeSpan.FromSeconds(Math.Min(300,5*Math.Pow(2,attempts-1)));
        unavailable[volume]=new(reason,attempts,clock.GetTimestamp()+(long)(delay.TotalSeconds*clock.TimestampFrequency));
    }
    /// <summary>Largest folder subtree a directory delete/rename is reconciled by exact
    /// path receipts; anything larger, or unreadable, keeps the whole-root gap.</summary>
    public const int SubtreeReceiptLimit=2048;

    /// <summary>
    /// The cataloged entries under a folder that a directory delete or rename may have
    /// moved away, plus the entries now present under its new location. Each becomes an
    /// exact path receipt. Returns null when either side cannot be bounded or read; the
    /// caller then keeps the whole-root reconciliation.
    /// </summary>
    internal static List<string>? SubtreeReceipts(string? prior,string? present,Func<string,int,IReadOnlyList<string>?> catalogSubtree)
    {
        var receipts=new List<string>();
        if(prior is not null)
        {
            var cataloged=catalogSubtree(prior,SubtreeReceiptLimit);
            if(cataloged is null)return null;
            receipts.AddRange(cataloged);
        }
        if(present is not null&&Directory.Exists(present))
        {
            try
            {
                var options=new EnumerationOptions{RecurseSubdirectories=true,IgnoreInaccessible=false,AttributesToSkip=0,ReturnSpecialDirectories=false};
                foreach(var entry in Directory.EnumerateFileSystemEntries(present,"*",options))
                {
                    receipts.Add(entry);
                    if(receipts.Count>2*SubtreeReceiptLimit)return null;
                }
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                return null;
            }
        }
        return receipts.Count>2*SubtreeReceiptLimit?null:receipts;
    }

    public async Task PollAsync(IReadOnlyList<string> roots,ChangeJournal journal,CancellationToken token=default,DurableWorkGraph? dispatchGraph=null,Func<string,int,IReadOnlyList<string>?>? catalogSubtree=null,Func<string,string,bool>? excluded=null,INtfsCatalogNames? catalogNames=null)
    {
        if(!await gate.WaitAsync(0,token))return;
        try
        {
            if(lastPoll!=0&&clock.GetElapsedTime(lastPoll)<TimeSpan.FromSeconds(5))return;
            lastPoll=clock.GetTimestamp();
            lock(healthGate)foreach(var old in health.Keys.Where(r=>!roots.Contains(r,StringComparer.OrdinalIgnoreCase)).ToArray())health.Remove(old);
            var volumesInScope=roots.Select(Path.GetPathRoot).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach(var volume in continuations.Keys.Where(v=>!volumesInScope.Contains(v)).ToArray())Release(volume);
            int volumes=0,events=0;
            foreach(var group in roots.GroupBy(Path.GetPathRoot,StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();if(group.Key is null)continue;
                if(unavailable.TryGetValue(group.Key,out var retry)&&clock.GetTimestamp()<retry.RetryAt)continue;
                using var turn=dispatchGraph is null?null:await DomainWorkTurn.EnterAsync(dispatchGraph,WorkDispatchRoute.Metadata,"usn/"+group.Key,"catalog.usn",token,BackendWorkKind.Catalog).ConfigureAwait(false);
                var selected = group.ToArray();
                // A session kept for a hold is reused while it answers for the same roots. A
                // session the service closed (idle, request limit) or a suspend dropped is
                // not a volume failure: it is reopened and reading restarts from the cursor.
                continuations.TryGetValue(group.Key, out var kept);
                NtfsJournalState? keptState = null;
                if (kept is not null)
                {
                    if (kept.Roots.SequenceEqual(selected, StringComparer.OrdinalIgnoreCase))
                    {
                        try
                        {
                            keptState = await Task.Run(kept.Source.Query, token);
                        }
                        catch (Exception error) when (error is Win32Exception or IOException or InvalidDataException or OverflowException)
                        {
                        }
                    }
                    if (keptState is null)
                    {
                        Release(group.Key);
                        kept = null;
                    }
                }
                INtfsChangeSource? source = kept?.Source;
                bool reusedSession = source is not null;
                if (source is null)
                {
                    var opened=await Task.Run(()=>{if(open is not null)return open(group.Key);var fresh=NtfsSources.TryOpenChanges(group.Key,out var reason,selected,catalogNames);return(Source:fresh,Reason:reason);},token);
                    source=opened.Source;
                    if(source is null){Observe(group,false,opened.Reason);Defer(group.Key,opened.Reason);continue;}
                }
                // The kept session's entry is removed for the poll and stored again at its
                // end only if a record is still held; the lease closes it otherwise.
                continuations.Remove(group.Key);
                using var lease = new SourceLease(source);
                volumes++;
                NtfsJournalState state;
                try
                {
                    state = keptState ?? await Task.Run(source.Query, token);
                }
                catch (Exception error) when (error is Win32Exception or IOException or InvalidDataException or OverflowException)
                {
                    foreach (var root in selected)
                    {
                        journal.TryGap(root, "usn-volume-unavailable");
                    }
                    Observe(selected, false, "volume-unavailable");
                    Defer(group.Key, "volume-unavailable -> Win32");
                    continue;
                }
                unavailable.Remove(group.Key);
                var previous = journal.ReadNtfsCursor(source.Key);
                string identity = state.Id.ToString("X16");
                if (previous is null || previous.Journal != identity || previous.NextUsn < Math.Max(state.First, state.Lowest) || previous.NextUsn > state.Next)
                {
                    await journal.CommitNtfsAsync(previous, new(source.Key, identity, state.Next), [], selected, "usn-baseline-or-gap");
                    Observe(selected, false, "usn-baseline-or-gap");
                    holds.Remove(source.Key);
                    continue;
                }
                // Continue only from the exact cursor this pump committed on the same journal.
                if (kept is not null && (kept.Journal != identity || kept.Durable != previous.NextUsn || kept.ReadFrom < previous.NextUsn || kept.ReadFrom > state.Next))
                {
                    kept = null;
                }
                Observe(selected, true, "usn-continuous");
                // Memoize MFT ID resolutions across pages in one pass so repeated
                // parent directories do not multiply Win32/pipe round-trips.
                var resolvedCache = new Dictionary<ulong, string?>();
                var linkCache = new Dictionary<ulong, IReadOnlyList<string>>();
                var closed = new Dictionary<ulong, bool>();
                if (!buried.TryGetValue(source.Key, out var graves)) buried[source.Key] = graves = [];
                // The poll budget runs on the pump's clock like its other timers: the system
                // clock in Scout, a controlled one in checks (a wall-clock budget expired early
                // on a loaded machine and made fixtures nondeterministic).
                long budgetStart = clock.GetTimestamp();
                // Rereading from a held record with the normal window would see the same
                // pages and the same record again; the catch-up window reads past them.
                holds.TryGetValue(source.Key, out var priorHold);
                int restarts = priorHold is null ? 0 : kept is null ? priorHold.Restarts + 1 : priorHold.Restarts;
                int pageLimit = priorHold is null ? PollPages : CatchUpPages;
                TimeSpan timeLimit = priorHold is null ? PollBudget : CatchUpBudget;
                // A deleted folder tree is logged child-first and often spans journal pages:
                // records that cannot be placed yet are carried to the following pages, and
                // the durable cursor never passes the earliest of them, so the next poll
                // rereads them if this one ends first. Reading continues from readFrom.
                skims.TryGetValue(source.Key, out var skim);
                if (skim is not null && (!ReferenceEquals(skim.Journal, journal) || skim.Durable != previous || skim.ReadFrom > state.Next
                    || !skim.Roots.SequenceEqual(selected, StringComparer.OrdinalIgnoreCase)))
                {
                    skims.Remove(source.Key);
                    skim = null;
                }
                long readFrom = kept?.ReadFrom ?? skim?.ReadFrom ?? previous.NextUsn;
                var carried = kept?.Carried ?? new List<NtfsRecord>();
                var carriedAccounted = kept?.CarriedAccounted ?? new HashSet<ulong>(graves);
                // The broker (protocol 2) carries the records it filters out and reports only
                // the earliest held USN; it holds the cursor exactly like a carried record.
                long? brokerHeld = kept?.BrokerHeld;
                int brokerHeldCount = kept?.BrokerHeldCount ?? 0;
                bool sessionLost = false;
                long? Hold() => carried.Count == 0 ? brokerHeld : Math.Min(carried.Min(r => (long)r.Usn), brokerHeld ?? long.MaxValue);
                for (int pageNumber = 0; pageNumber < pageLimit && readFrom < state.Next && clock.GetElapsedTime(budgetStart) < timeLimit; pageNumber++)
                {
                    token.ThrowIfCancellationRequested();
                    NtfsPage page;
                    try
                    {
                        page = await Task.Run(() => source.Read(readFrom, state.Id), token);
                    }
                    catch (Exception error) when (reusedSession && error is IOException)
                    {
                        // The kept session ended mid-poll (the service caps requests per
                        // session). Nothing past the cursor is lost: the next poll reopens.
                        sessionLost = true;
                        break;
                    }
                    catch (Exception error) when (error is Win32Exception or IOException or InvalidDataException or OverflowException)
                    {
                        // Do not advance over unreadable records. Recovery is authoritative Win32.
                        foreach (var root in selected)
                        {
                            journal.TryGap(root, "usn-read-gap");
                        }
                        Observe(selected, false, "usn-read-gap");
                        Defer(group.Key, "usn-read-fallback");
                        break;
                    }
                    long next = checked((long)page.Next);
                    if (next <= readFrom)
                    {
                        foreach (var root in selected)
                        {
                            journal.TryGap(root, "usn-no-progress");
                        }
                        Observe(selected, false, "usn-no-progress");
                        break;
                    }
                    var paths = new HashSet<(string Root, string Path)>();
                    var content = new HashSet<(string Root, string Path)>();
                    var gaps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    bool uncertain = page.Reconcile;
                    if (page.Reconcile)
                    {
                        gaps.UnionWith(selected);
                    }
                    long commitNext = next;
                    var outside = new HashSet<ulong>();
                    // Folders whose whole subtree was reconciled by exact receipts: their
                    // children's records (logged first, unresolvable once the folder is gone)
                    // are accounted for, as with folders outside every root.
                    var subtreeReceipted = new HashSet<ulong>();
                    var unknown = new List<NtfsRecord>();
                    await Task.Run(() =>
                    {
                        int processed = 0;
                        foreach (var record in page.Records)
                        {
                            token.ThrowIfCancellationRequested();
                            bool overBudget = clock.GetElapsedTime(budgetStart) > timeLimit;
                            if (overBudget && processed > 0 && record.Usn > readFrom && record.Usn < commitNext)
                            {
                                // Stop at an exact unprocessed USN boundary so the next poll
                                // resumes cleanly without dropping pending contentChanges.
                                commitNext = record.Usn;
                                break;
                            }
                            processed++;

                            bool cacheOnly = overBudget && processed > 1;
                            bool isDirectory = (record.Attributes & FileAttributes.Directory) != 0;
                            bool namespaceChange = (record.Reason & 0x00011200) != 0;
                            string? present = ResolveOrNull(source, resolvedCache, record.File, cacheOnly);
                            // The parent-derived name is the record's own location: it is
                            // needed for old names and for files that no longer exist.
                            string? parent = namespaceChange || present is null ? ResolveOrNull(source, resolvedCache, record.Parent, cacheOnly) : null;
                            string? prior = parent is null ? null : Path.Combine(parent, record.Name);
                            // A content write through one hard-link name changes every name
                            // of the file; the record and Resolve carry only one of them.
                            string[] aliases = present is not null && NtfsRecordScope.NeedsLinks(record)
                                ? NtfsRecordScope.InScope(LinksOrEmpty(source, linkCache, record.File), selected)
                                : [];
                            switch (NtfsRecordScope.Place(record, present, prior, selected))
                            {
                                case NtfsRecordScope.Kind.Unrelated when aliases.Length == 0:
                                    // Volume-wide churn outside every root (temp files, caches,
                                    // updates) is not evidence about the selected roots.
                                    outside.Add(record.File);
                                    continue;
                                // A folder Windows does not let this user open holds nothing of the
                                // catalog, which is built by listing folders as the same user. The
                                // system writes in such folders all day long.
                                case NtfsRecordScope.Kind.Unknown when parent is null && !cacheOnly && Closed(source, closed, record.Parent):
                                    outside.Add(record.File);
                                    continue;
                                case NtfsRecordScope.Kind.Unknown:
                                    unknown.Add(record);
                                    continue;
                                case NtfsRecordScope.Kind.RootAncestor:
                                    gaps.UnionWith(selected);
                                    continue;
                            }
                            string? oldCandidate = prior is not null && (namespaceChange || present is null) ? prior : null;
                            bool Indexed(string? candidate) => candidate is not null
                                && selected.Any(r => ContentAccessPolicy.IsWithin(candidate, r) && (excluded is null || !excluded(candidate, r)));
                            // Build outputs, VCS metadata and other excluded folders are never
                            // cataloged: churn that stays inside them is not evidence about a root.
                            if (excluded is not null && !Indexed(present) && !Indexed(oldCandidate) && !aliases.Any(Indexed))
                            {
                                outside.Add(record.File);
                                continue;
                            }

                            // Directory moves/deletes/renames and hard links require root
                            // reconciliation: a folder event cannot confirm its descendants.
                            // A file's delete/rename is exact: old and new paths are verified
                            // by their receipts, without sweeping the whole root.
                            bool hardLinkChange = (record.Reason & 0x00010000) != 0;
                            bool requiresReconcile = hardLinkChange
                                || (isDirectory && (record.Reason & 0x00013200) != 0);
                            // A folder gone from inside a root that the catalog never knew (a
                            // program's temporary one): its parent is compared with the catalog,
                            // and only a difference there asks for more.
                            if (isDirectory && !hardLinkChange && present is null && record.Name.Length == 0)
                            {
                                requiresReconcile = false;
                                subtreeReceipted.Add(record.File);
                            }
                            // A folder inside a root (never a root itself) that was deleted or
                            // renamed is reconciled by exact receipts for its bounded subtree.
                            List<string>? subtree = null;
                            if (requiresReconcile && !hardLinkChange && isDirectory && catalogSubtree is not null && !cacheOnly)
                            {
                                string? oldPlace = oldCandidate;
                                bool touchesRoot = selected.Any(r => string.Equals(Path.TrimEndingDirectorySeparator(r), Path.TrimEndingDirectorySeparator(oldPlace ?? ""), StringComparison.OrdinalIgnoreCase)
                                    || string.Equals(Path.TrimEndingDirectorySeparator(r), Path.TrimEndingDirectorySeparator(present ?? ""), StringComparison.OrdinalIgnoreCase));
                                if (!touchesRoot)
                                {
                                    // An excluded side has nothing cataloged and nothing to catalog.
                                    subtree = SubtreeReceipts(Indexed(oldPlace) ? oldPlace : null, Indexed(present) ? present : null, catalogSubtree);
                                }
                            }
                            if (subtree is not null)
                            {
                                requiresReconcile = false;
                                subtreeReceipted.Add(record.File);
                                foreach (var root in selected)
                                {
                                    foreach (var entry in subtree)
                                    {
                                        if (ContentAccessPolicy.IsWithin(entry, root))
                                        {
                                            paths.Add((root, entry));
                                        }
                                    }
                                }
                            }
                            foreach (var root in selected)
                            {
                                bool affected = false;
                                if (prior is not null && (namespaceChange || present is null) && ContentAccessPolicy.IsWithin(prior, root))
                                {
                                    paths.Add((root, prior));
                                    affected = true;
                                }
                                if (present is not null && ContentAccessPolicy.IsWithin(present, root))
                                {
                                    paths.Add((root, present));
                                    if (!isDirectory && (record.Reason & 0x77) != 0)
                                    {
                                        content.Add((root, present));
                                    }
                                    affected = true;
                                }
                                foreach (string alias in aliases)
                                {
                                    if (ContentAccessPolicy.IsWithin(alias, root))
                                    {
                                        paths.Add((root, alias));
                                        content.Add((root, alias));
                                        affected = true;
                                    }
                                }
                                if (affected && requiresReconcile)
                                {
                                    gaps.Add(root);
                                }
                            }
                        }
                        // Children of a deleted out-of-root folder precede that folder's
                        // own record, possibly on an earlier page of this poll.
                        carriedAccounted.UnionWith(outside);
                        carriedAccounted.UnionWith(subtreeReceipted);
                        carried.AddRange(unknown);
                        carried = NtfsRecordScope.Settle(carried, r => r, carriedAccounted).Unresolved;
                        foreach (var record in page.Records)
                        {
                            if ((record.Attributes & FileAttributes.Directory) == 0 || (record.Reason & 0x200) == 0 || !carriedAccounted.Contains(record.File)) continue;
                            if (graves.Count >= BuriedLimit) graves.Clear();
                            graves.Add(record.File);
                        }
                    }, token);
                    brokerHeld = page.Held;
                    brokerHeldCount = page.HeldCount;
                    long? hold = Hold();
                    long cursorAt = hold is null ? commitNext : Math.Max(previous.NextUsn, Math.Min(commitNext, hold.Value));
                    var cursor = new NtfsCursor(source.Key, identity, cursorAt);
                    if (skim is not null && hold is null && !uncertain && paths.Count == 0 && gaps.Count == 0
                        && cursorAt - skim.Durable.NextUsn < SkimLimit && clock.GetElapsedTime(skim.SavedAt) < SkimInterval)
                    {
                        skims[source.Key] = skim = skim with { ReadFrom = commitNext };
                        readFrom = commitNext;
                        continue;
                    }
                    await journal.CommitNtfsAsync(previous, cursor, paths.ToArray(), gaps.ToArray(), reason: uncertain ? "usn-unresolved" : "usn-namespace-change", contentChanges: content.ToArray());
                    if (uncertain)
                    {
                        // An older service (protocol 1) still reconciles at every page boundary.
                        RecordUnresolved(source.Key, readFrom, 0, gap: true, pageFlag: true);
                    }
                    previous = cursor;
                    readFrom = commitNext;
                    if (hold is null) skims[source.Key] = skim = new Skim(journal, cursor, selected, commitNext, clock.GetTimestamp());
                    else { skims.Remove(source.Key); skim = null; }
                    events += paths.Count;
                }
                long? earliestHeld = Hold();
                if (earliestHeld is null)
                {
                    holds.Remove(source.Key);
                }
                else if (sessionLost)
                {
                    // The cursor stays at the held record; the next poll restarts from it.
                    holds[source.Key] = new Hold(earliestHeld.Value, false, restarts);
                }
                else
                {
                    long earliest = earliestHeld.Value;
                    int count = carried.Count + brokerHeldCount;
                    bool reachedEnd = readFrom >= state.Next;
                    bool sameRecord = priorHold is not null && priorHold.Earliest == earliest;
                    if (!sameRecord) restarts = 0;
                    // Unplaceable only with evidence: two polls read the whole journal after
                    // it without placing it. Reading that keeps restarting, or a hold that
                    // keeps growing, is bounded and becomes the same conservative gap.
                    if (sameRecord && reachedEnd && priorHold!.ReachedEnd || restarts >= RestartLimit || count > HeldRecordLimit)
                    {
                        holds.Remove(source.Key);
                        var advanced = new NtfsCursor(source.Key, identity, Math.Max(previous.NextUsn, readFrom));
                        await journal.CommitNtfsAsync(previous, advanced, [], selected, reason: "usn-unresolved");
                        previous = advanced;
                        RecordUnresolved(source.Key, earliest, count, gap: true);
                    }
                    else
                    {
                        holds[source.Key] = new Hold(earliest, reachedEnd, restarts);
                        RecordUnresolved(source.Key, earliest, count, gap: false);
                        var next = new Continuation(source, selected, identity)
                        {
                            Durable = previous.NextUsn, ReadFrom = readFrom, Carried = carried, CarriedAccounted = carriedAccounted,
                            BrokerHeld = brokerHeld, BrokerHeldCount = brokerHeldCount
                        };
                        continuations[group.Key] = next;
                        lease.Keep();
                    }
                }
            }
            Report=$"Rust USN: {volumes} volúmenes, {events} eventos en la pasada; Win32 + watcher activos"+
                (unavailable.Count==0?"":"; fallback con reintento: "+string.Join(", ",unavailable.Values.Select(v=>v.Reason).Distinct()))+
                UnresolvedSummary();
        }
        finally
        {
            gate.Release();
        }
    }

    static IReadOnlyList<string> LinksOrEmpty(INtfsChangeSource source, Dictionary<ulong, IReadOnlyList<string>> cache, ulong id)
    {
        if (!cache.TryGetValue(id, out var links))
        {
            cache[id] = links = source.Links(id);
        }
        return links;
    }

    static bool Closed(INtfsChangeSource source, Dictionary<ulong, bool> cache, ulong folder)
    {
        if (!cache.TryGetValue(folder, out bool closed)) cache[folder] = closed = source.Inaccessible(folder);
        return closed;
    }

    static string? ResolveOrNull(INtfsChangeSource source, Dictionary<ulong, string?> cache, ulong id, bool cacheOnly)
    {
        if (cache.TryGetValue(id, out string? cached))
        {
            return cached;
        }
        if (cacheOnly)
        {
            return null;
        }
        string? resolved = source.Resolve(id);
        cache[id] = resolved;
        return resolved;
    }
}
