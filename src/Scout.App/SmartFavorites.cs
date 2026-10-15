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
        if(item.Hit.Kind is not ("App" or "Archivo" or "Carpeta"))return;
        var previous=settings.UsageHistory.FirstOrDefault(u=>u.Target.Equals(item.Hit.Path,StringComparison.OrdinalIgnoreCase));
        settings.UsageHistory.RemoveAll(u=>u.Target.Equals(item.Hit.Path,StringComparison.OrdinalIgnoreCase));
        settings.UsageHistory.Add(new(item.Title,item.Hit.Path,item.Hit.Kind,item.Hit.Project,Math.Min(10000,(previous?.Uses??settings.UseCounts.GetValueOrDefault(item.Hit.Path))+1),DateTime.UtcNow));
        settings.UsageHistory=settings.UsageHistory.OrderByDescending(u=>u.LastUsed).Take(200).ToList();
    }
    UsageItem[] SmartSuggestions(int limit=6)
    {
        if(!settings.AutomaticFavorites)return Array.Empty<UsageItem>();
        var knownApps=apps.DistinctBy(a=>a.Path,StringComparer.OrdinalIgnoreCase).ToDictionary(a=>a.Path,a=>a,StringComparer.OrdinalIgnoreCase);
        var legacy=new List<UsageItem>();
        foreach(var target in settings.UseCounts.Keys.Concat(settings.RecentPaths).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var uses=settings.UseCounts.GetValueOrDefault(target,1);if(uses<2)continue;
            if(knownApps.TryGetValue(target,out var app)){legacy.Add(new(app.Title,app.Path,"App",app.Project,uses,DateTime.UnixEpoch));continue;}
            if(target.StartsWith("cmd:",StringComparison.OrdinalIgnoreCase)||Queries.IsWeb(target))continue;
            try{var name=Path.GetFileName(target.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar));var kind=Path.HasExtension(target)?"Archivo":"Carpeta";legacy.Add(new(name,target,kind,"",uses,DateTime.UnixEpoch));}catch(ArgumentException){ /* Ignore malformed legacy history. */ }
        }
        return Personalization.Suggest(Personalization.MergeUsage(settings.UsageHistory,legacy),settings.Favorites.Select(f=>f.Target),settings.HiddenSuggestions,DateTime.UtcNow,limit)
            .ToArray();
    }
}
