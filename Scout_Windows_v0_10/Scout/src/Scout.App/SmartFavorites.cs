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
    UsageItem[] SmartSuggestions()
    {
        if(!settings.AutomaticFavorites)return Array.Empty<UsageItem>();
        var seeded=apps.Where(a=>settings.UseCounts.GetValueOrDefault(a.Path)>=2).Select(a=>new UsageItem(a.Title,a.Path,a.Kind,a.Project,settings.UseCounts[a.Path],DateTime.UnixEpoch));
        return Personalization.Suggest(settings.UsageHistory.Concat(seeded),settings.Favorites.Select(f=>f.Target),settings.HiddenSuggestions,DateTime.UtcNow)
            .Where(u=>u.Target.StartsWith("shell:")||File.Exists(u.Target)||Directory.Exists(u.Target)).ToArray();
    }
}
