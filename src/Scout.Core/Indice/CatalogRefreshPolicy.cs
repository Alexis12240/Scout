namespace Scout.Core;

public sealed record CatalogRefreshDecision(bool Reconcile,bool NativePreferred,string Reason);
public sealed class CatalogRefreshPolicy(TimeProvider? timeProvider=null)
{
    readonly TimeProvider clock=timeProvider??TimeProvider.System;
    // The NTFS service is often not continuous yet when a session starts. A saved USN cursor
    // lets it replay the offline window (or record its own gap) once it answers, so a session
    // waits this long for it before falling back to sweeping every root through Win32.
    public static readonly TimeSpan NativeStartupGrace=TimeSpan.FromMinutes(3);
    /// <summary>The rest between two sweeps asked for only by journal records nobody could
    /// place. Such a record says something changed somewhere on the disk, not that it was in a
    /// selected folder, and a busy disk writes one a minute: without a rest the catalog was swept
    /// without end. Changes in the folders themselves have records and watchers of their own.</summary>
    public static readonly TimeSpan FirstUnplacedRest=TimeSpan.FromMinutes(5),LongestUnplacedRest=TimeSpan.FromHours(1);
    readonly long created=(timeProvider??TimeProvider.System).GetTimestamp();
    readonly object gate=new();bool startupSettled;DateTimeOffset lastSuccess=DateTimeOffset.MinValue,nextAllowed;int failures;
    bool sweepingUnplaced;int unplacedSweeps;DateTimeOffset nextUnplaced=DateTimeOffset.MinValue;
    internal static bool Continuous(string root,IReadOnlyList<NtfsRootHealth> health,DateTimeOffset now)
        =>health.Any(h=>h.Root.Equals(root,StringComparison.OrdinalIgnoreCase)&&h.Healthy&&now-h.ObservedAt>=TimeSpan.Zero&&now-h.ObservedAt<TimeSpan.FromSeconds(20));
    /// <summary>Roots whose offline window must be recovered conservatively (integrity gap)
    /// because native continuity was not proven at session start. With a saved USN cursor
    /// the answer waits for <see cref="NativeStartupGrace"/>: the pump replays the window, or
    /// records its own gap, once the service answers. Returns each root at most once per
    /// session; once every root is continuous nothing is returned.</summary>
    public IReadOnlyList<string> PendingStartupRecovery(IReadOnlyList<string> roots,IReadOnlyList<NtfsRootHealth> health,bool resumableNative)
    {
        lock(gate)
        {
            if(startupSettled)return [];
            var now=clock.GetUtcNow();var missing=roots.Where(root=>!Continuous(root,health,now)).ToArray();
            if(missing.Length==0){startupSettled=true;return [];}
            if(resumableNative&&clock.GetElapsedTime(created)<NativeStartupGrace)return [];
            startupSettled=true;return missing;
        }
    }
    public void Started(){lock(gate)nextAllowed=clock.GetUtcNow().AddSeconds(30);}
    public void Finished(bool complete)
    {
        lock(gate)
        {
            var now=clock.GetUtcNow();if(complete){lastSuccess=now;nextAllowed=now.AddSeconds(1);failures=0;
                if(sweepingUnplaced)nextUnplaced=now+TimeSpan.FromTicks(Math.Min(LongestUnplacedRest.Ticks,FirstUnplacedRest.Ticks<<Math.Min(unplacedSweeps++,10)));
                sweepingUnplaced=false;
            }
            else nextAllowed=now.AddSeconds(Math.Min(300,30*Math.Pow(2,Math.Min(failures++,4))));
        }
    }
    /// <param name="resumableNative">The change journal holds a USN cursor from an earlier
    /// session, so native continuity can still be proven by replaying from it.</param>
    public CatalogRefreshDecision Decide(IReadOnlyList<string> roots,IReadOnlyList<NtfsRootHealth> health,ChangeSnapshot changes,IReadOnlyList<CatalogScanEvidence> evidence,bool force=false,bool resumableNative=false)
    {
        lock(gate)
        {
            if(roots.Count==0)return new(false,false,"no-roots");var now=clock.GetUtcNow();
            bool native=roots.All(root=>Continuous(root,health,now));
            bool baseline=roots.All(root=>evidence.Any(e=>e.Root.Equals(root,StringComparison.OrdinalIgnoreCase)&&e.State=="complete"&&e.Errors==0&&e.FoldersReady&&!string.IsNullOrEmpty(e.RunId)));
            // The durable receipt survives process restarts. It is useful only
            // with continuous USN coverage; fallback must still reconcile offline changes.
            if(native&&baseline&&lastSuccess==DateTimeOffset.MinValue)
            {
                var receipts=roots.Select(root=>evidence.First(e=>e.Root.Equals(root,StringComparison.OrdinalIgnoreCase))).ToArray();
                if(receipts.All(e=>e.ObservedAt.HasValue&&e.ObservedAt.Value<=now))lastSuccess=receipts.Min(e=>e.ObservedAt!.Value);
            }
            if(!native&&baseline&&resumableNative&&!force&&changes.Gaps.Count==0&&clock.GetElapsedTime(created)<NativeStartupGrace)
                return new(false,false,"native-starting");
            string reason=force?"policy-change":changes.Gaps.Count>0?"journal-gap":!baseline?"initial-or-incomplete-catalog":!native?"win32-fallback": "native-usn-continuous";
            if(native&&baseline&&changes.Gaps.Count==0&&!force&&now-lastSuccess>=TimeSpan.FromHours(24))reason="native-coverage-audit";
            bool due=force||changes.Gaps.Count>0||!baseline||now-lastSuccess>=(native?TimeSpan.FromHours(24):TimeSpan.FromMinutes(5));
            bool unplaced=native&&baseline&&!force&&changes.Gaps.Count>0&&changes.Gaps.All(g=>g.Reason=="usn-unresolved");
            if(unplaced&&now<nextUnplaced&&nextUnplaced-now<=LongestUnplacedRest)return new(false,false,"usn-unresolved-rest");
            if(now>=nextAllowed)
            {
                sweepingUnplaced=unplaced;
                // A disk that went quiet starts over.
                if(unplaced&&now-nextUnplaced>LongestUnplacedRest)unplacedSweeps=0;
            }
            return new(due&&now>=nextAllowed,native&&baseline&&changes.Gaps.Count==0,now<nextAllowed&&due?"reconciliation-backoff":reason);
        }
    }
}
public sealed record CatalogChangeResult(int Applied,ChangeSnapshot Changes,CatalogRefreshDecision Refresh);
