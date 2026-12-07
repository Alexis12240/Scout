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
        if(!settings.AutomaticFavorites)return;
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
}
