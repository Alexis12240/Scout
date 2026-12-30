namespace Scout.Core;
public record UsageItem(string Title,string Target,string Kind,string Project,int Uses,DateTime LastUsed);
public static class Personalization
{
    // Old use counts and newer detailed history describe the same openings; never add them together.
    public static IReadOnlyList<UsageItem> MergeUsage(IEnumerable<UsageItem> detailed,IEnumerable<UsageItem> legacy)
        =>detailed.Concat(legacy).GroupBy(item=>item.Target,StringComparer.OrdinalIgnoreCase)
            .Select(group=>group.First() with{Uses=group.Max(item=>item.Uses),LastUsed=group.Max(item=>item.LastUsed)}).ToArray();
    public static IReadOnlyList<UsageItem> Suggest(IEnumerable<UsageItem> usage,IEnumerable<string> pinned,IEnumerable<string> hidden,DateTime now,int limit=6)
    {
        var excluded=pinned.Concat(hidden).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return usage.Where(u=>u.Uses>=2&&u.Kind is HitKinds.App or HitKinds.File or HitKinds.Folder&&!u.Target.StartsWith("cmd:")&&!Queries.IsWeb(u.Target)&&!excluded.Contains(u.Target))
            .DistinctBy(u=>u.Target,StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(u=>Math.Log(1+u.Uses)*2+2*Math.Exp(-Math.Max(0,(now-u.LastUsed).TotalDays)/14)).ThenBy(u=>u.Title).Take(limit).ToArray();
    }
    public static string Duration(double seconds,string? language=null)
    {
        if(!double.IsFinite(seconds)||seconds<0)return ScoutLocalization.Text(UiStrings.Calculating,language??"es-MX");
        var time=TimeSpan.FromSeconds(Math.Min(seconds,TimeSpan.MaxValue.TotalSeconds-1));
        return time.Days>0?$"{time.Days} d {time.Hours:00} h {time.Minutes:00} min":$"{(int)time.TotalHours:00} h {time.Minutes:00} min {time.Seconds:00} s";
    }
}
