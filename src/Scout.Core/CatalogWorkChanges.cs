namespace Scout.Core;

/// <summary>Per-scan wakeups for derived work. A successful unchanged sweep is
/// not itself new semantic work. Body extraction can progress with Updated=0.</summary>
public sealed class CatalogWorkChanges
{
    int publishedUpdates;
    public bool Observe(IndexProgress progress)
    {
        bool changed=progress.Updated>publishedUpdates;
        publishedUpdates=Math.Max(publishedUpdates,progress.Updated);
        return changed||progress.Current.StartsWith(IndexPhases.UpdatingContent,StringComparison.Ordinal);
    }
    public bool Complete(int countBefore,int countAfter)=>countBefore!=countAfter;
}
