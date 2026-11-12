namespace Scout.Core;

public sealed record CatalogRefreshDecision(bool Reconcile,bool NativePreferred,string Reason);
public sealed class CatalogRefreshPolicy(TimeProvider? timeProvider=null)
{
    readonly TimeProvider clock=timeProvider??TimeProvider.System;
    readonly object gate=new();DateTimeOffset lastSuccess=DateTimeOffset.MinValue,nextAllowed;int failures;
    internal static bool Continuous(string root,IReadOnlyList<NtfsRootHealth> health,DateTimeOffset now)
        =>health.Any(h=>h.Root.Equals(root,StringComparison.OrdinalIgnoreCase)&&h.Healthy&&now-h.ObservedAt>=TimeSpan.Zero&&now-h.ObservedAt<TimeSpan.FromSeconds(20));
    public void Started(){lock(gate)nextAllowed=clock.GetUtcNow().AddSeconds(30);}
    public void Finished(bool complete)
    {
        lock(gate)
        {
            var now=clock.GetUtcNow();if(complete){lastSuccess=now;nextAllowed=now.AddSeconds(1);failures=0;}
            else nextAllowed=now.AddSeconds(Math.Min(300,30*Math.Pow(2,Math.Min(failures++,4))));
        }
    }
    public CatalogRefreshDecision Decide(IReadOnlyList<string> roots,IReadOnlyList<NtfsRootHealth> health,ChangeSnapshot changes,IReadOnlyList<CatalogScanEvidence> evidence,bool force=false)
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
            string reason=force?"policy-change":changes.Gaps.Count>0?"journal-gap":!baseline?"initial-or-incomplete-catalog":!native?"win32-fallback": "native-usn-continuous";
            if(native&&baseline&&changes.Gaps.Count==0&&!force&&now-lastSuccess>=TimeSpan.FromHours(24))reason="native-coverage-audit";
            bool due=force||changes.Gaps.Count>0||!baseline||now-lastSuccess>=(native?TimeSpan.FromHours(24):TimeSpan.FromMinutes(5));
            return new(due&&now>=nextAllowed,native&&baseline&&changes.Gaps.Count==0,now<nextAllowed&&due?"reconciliation-backoff":reason);
        }
    }
}
public sealed record CatalogChangeResult(int Applied,ChangeSnapshot Changes,CatalogRefreshDecision Refresh);
