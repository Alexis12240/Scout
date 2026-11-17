namespace Scout.Core;

// A pure projection over the device's discovered catalogue. It never rewrites
// the user's history or guesses between applications with the same display name.
public static class LauncherHistory
{
    public static IReadOnlyList<UsageItem> ReconcileApplications(IEnumerable<UsageItem> usage,IReadOnlyList<Hit> applications,Func<string,string>? identity=null)
    {
        identity??=path=>path;
        var byPath=applications.GroupBy(a=>a.Path,StringComparer.OrdinalIgnoreCase).ToDictionary(g=>g.Key,g=>g.First(),StringComparer.OrdinalIgnoreCase);
        var byName=applications.GroupBy(a=>Ranking.Normalize(a.Title),StringComparer.Ordinal).ToDictionary(g=>g.Key,g=>g.ToArray(),StringComparer.Ordinal);
        var result=new List<UsageItem>();
        foreach(var item in usage)
        {
            if(item.Kind!=HitKinds.App){result.Add(item);continue;}
            if(byPath.TryGetValue(item.Target,out var exact)){result.Add(item with{Title=exact.Title,Target=exact.Path,Project=exact.Project});continue;}
            if(!byName.TryGetValue(Ranking.Normalize(item.Title),out var candidates))
            {
                string basename;try{basename=Path.GetFileNameWithoutExtension(item.Target);}catch(ArgumentException){continue;}
                if(!byName.TryGetValue(Ranking.Normalize(basename),out candidates))continue;
            }
            var targets=candidates.GroupBy(a=>identity(a.Path),StringComparer.OrdinalIgnoreCase).ToArray();
            if(targets.Length!=1)continue;
            var replacement=targets[0].First();result.Add(item with{Title=replacement.Title,Target=replacement.Path,Project=replacement.Project});
        }
        return Personalization.MergeUsage(result,[]);
    }
}
