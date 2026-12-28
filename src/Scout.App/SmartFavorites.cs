using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Scout.Core;
namespace Scout;
public partial class MainWindow
{
    void Learn(ResultItem item)
    {
        if(!settings.AutomaticFavorites&&!settings.ShowLastOpened)return;
        if(item.Hit.Kind is not (HitKinds.App or HitKinds.File or HitKinds.Folder))return;
        var previous=(item.Hit.Kind==HitKinds.App?LauncherHistory.ReconcileApplications(settings.UsageHistory,apps,ShortcutMetadata.CachedTarget):settings.UsageHistory).FirstOrDefault(u=>u.Target.Equals(item.Hit.Path,StringComparison.OrdinalIgnoreCase));
        if(item.Hit.Kind==HitKinds.App&&previous is not null)settings.UseCounts[item.Hit.Path]=Math.Max(settings.UseCounts.GetValueOrDefault(item.Hit.Path),previous.Uses);
        settings.UsageHistory.RemoveAll(u=>u.Target.Equals(item.Hit.Path,StringComparison.OrdinalIgnoreCase));
        settings.UsageHistory.Add(new(item.Title,item.Hit.Path,item.Hit.Kind,item.Hit.Project,Math.Min(10000,(previous?.Uses??settings.UseCounts.GetValueOrDefault(item.Hit.Path))+1),DateTime.UtcNow));
        settings.UsageHistory=settings.UsageHistory.OrderByDescending(u=>u.LastUsed).Take(200).ToList();
    }
    UsageItem[] SmartSuggestions(int limit=6,bool appsOnly=false)
    {
        if(!settings.AutomaticFavorites)return Array.Empty<UsageItem>();
        var knownApps=apps.DistinctBy(a=>a.Path,StringComparer.OrdinalIgnoreCase).ToDictionary(a=>a.Path,a=>a,StringComparer.OrdinalIgnoreCase);
        var legacy=new List<UsageItem>();
        foreach(var target in settings.UseCounts.Keys.Concat(settings.RecentPaths).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var uses=settings.UseCounts.GetValueOrDefault(target,1);if(uses<2)continue;
            if(knownApps.TryGetValue(target,out var app)){legacy.Add(new(app.Title,app.Path,HitKinds.App,app.Project,uses,DateTime.UnixEpoch));continue;}
            if(appsOnly||target.StartsWith("cmd:",StringComparison.OrdinalIgnoreCase)||Queries.IsWeb(target)||Path.GetExtension(target).Equals(".lnk",StringComparison.OrdinalIgnoreCase))continue;
            try{var name=Path.GetFileName(target.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar));var kind=Path.HasExtension(target)?HitKinds.File:HitKinds.Folder;legacy.Add(new(name,target,kind,"",uses,DateTime.UnixEpoch));}catch(ArgumentException){ /* Ignore malformed legacy history. */ }
        }
        var candidates=LauncherHistory.ReconcileApplications(Personalization.MergeUsage(settings.UsageHistory,legacy).Where(u=>(!appsOnly||u.Kind==HitKinds.App)&&!settings.HiddenSuggestions.Contains(u.Target)&&!settings.Favorites.Any(f=>f.Target.Equals(u.Target,StringComparison.OrdinalIgnoreCase))),apps,ShortcutMetadata.CachedTarget);
        return Personalization.Suggest(candidates,settings.Favorites.Select(ResolveFavoriteTarget),settings.HiddenSuggestions,DateTime.UtcNow,limit)
            .ToArray();
    }
    IReadOnlyList<ResultItem> RecentOpenedItems(SearchQuery filter,string query,int limit=30)
    {
        if(!filter.RecentOnly||limit<=0)return Array.Empty<ResultItem>();
        var items=new List<ResultItem>();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool hasSizeFilter=filter.Filters.Any(f=>f.Kind.StartsWith("size-",StringComparison.Ordinal));
        bool MatchesQuery(string title,string path)=>query.Length==0||Ranking.Score(title,query)>0||Ranking.Score(Path.GetFileName(path),query)>0;
        foreach(var usage in settings.UsageHistory.OrderByDescending(u=>u.LastUsed))
        {
            if(items.Count>=limit)break;
            if(usage.Kind is not (HitKinds.File or HitKinds.Folder))continue;
            if(string.IsNullOrWhiteSpace(usage.Target)||!seen.Add(usage.Target))continue;
            if(!filter.Matches(usage.Target))continue;
            if(!hasSizeFilter&&filter.HasMetadataFilters&&!filter.MatchesMetadata(usage.LastUsed.Ticks,0))continue;
            if(!MatchesQuery(usage.Title,usage.Target))continue;
            string detail=string.IsNullOrWhiteSpace(usage.Project)?Path.GetFileName(Path.GetDirectoryName(usage.Target))??"":usage.Project;
            items.Add(new(new(usage.Title,usage.Target,detail,"",usage.Kind),ResultGroups.Frequent));
        }
        foreach(var target in settings.RecentPaths)
        {
            if(items.Count>=limit)break;
            if(string.IsNullOrWhiteSpace(target)||!seen.Add(target))continue;
            if(target.StartsWith("cmd:",StringComparison.OrdinalIgnoreCase)||Queries.IsWeb(target)||Path.GetExtension(target).Equals(".lnk",StringComparison.OrdinalIgnoreCase))continue;
            if(!filter.Matches(target))continue;
            if(filter.HasMetadataFilters)continue;
            try
            {
                var name=Path.GetFileName(target.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar));
                if(string.IsNullOrWhiteSpace(name)||!MatchesQuery(name,target))continue;
                var kind=Path.HasExtension(target)?HitKinds.File:HitKinds.Folder;
                var parent=Path.GetFileName(Path.GetDirectoryName(target))??"";
                items.Add(new(new(name,target,parent,"",kind),ResultGroups.Frequent));
            }
            catch(ArgumentException){ /* Ignore malformed legacy history. */ }
        }
        return items;
    }
}
