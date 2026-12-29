using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Scout.Core;
namespace Scout;

// The last files and folders opened from Scout, on top of the list that comes down with nothing written.
public partial class MainWindow
{
    internal const int OpenedShown=5;
    // A disk that takes longer than this to answer does not hold the list back.
    static readonly TimeSpan OpenedCheck=TimeSpan.FromMilliseconds(80);

    /// <summary>What was opened last and is still there. Favorites keep their own place in the list.</summary>
    async Task<IReadOnlyList<ResultItem>> LastOpened()
    {
        if(!settings.ShowLastOpened)return [];
        var found=LastOpenedOf(settings.UsageHistory,settings.Favorites.Select(favorite=>favorite.Target));
        if(found.Count==0)return [];
        var gone=Task.Run(()=>found.Where(usage=>usage.Kind==HitKinds.Folder?!Directory.Exists(usage.Target):!File.Exists(usage.Target)).Select(usage=>usage.Target).ToHashSet(StringComparer.OrdinalIgnoreCase));
        await Task.WhenAny(gone,Task.Delay(OpenedCheck));
        // The answer may have arrived while the window was busy, after the wait was over.
        var missing=gone.IsCompleted?await gone:[];
        var now=DateTime.UtcNow;
        return [..found.Where(usage=>!missing.Contains(usage.Target)).Take(OpenedShown).Select(usage=>
        {
            string folder=Path.GetFileName(Path.GetDirectoryName(usage.Target))??"",when=OpenedAgo(usage.LastUsed,now);
            return new ResultItem(new(usage.Title,usage.Target,folder.Length==0?when:folder+" · "+when,"",usage.Kind),ResultGroups.Opened);
        })];
    }

    internal static List<UsageItem> LastOpenedOf(IEnumerable<UsageItem> history,IEnumerable<string> favorites)
    {
        var apart=favorites.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [..history.Where(usage=>usage.Kind is HitKinds.File or HitKinds.Folder&&!string.IsNullOrWhiteSpace(usage.Target)&&!apart.Contains(usage.Target)).OrderByDescending(usage=>usage.LastUsed).Take(OpenedShown*2)];
    }

    /// <summary>How long ago, the way it is said aloud: yesterday is the day before and not 24 hours.</summary>
    internal static string OpenedAgo(DateTime moment,DateTime now)
    {
        var past=now-moment;
        if(past<TimeSpan.FromMinutes(1))return UiText.Get(UiStrings.OpenedNow);
        if(past<TimeSpan.FromHours(1))return UiText.Get(UiStrings.OpenedMinutes,(int)past.TotalMinutes);
        int days=(now.ToLocalTime().Date-moment.ToLocalTime().Date).Days;
        return days switch
        {
            0=>UiText.Get(UiStrings.OpenedHours,(int)past.TotalHours),
            1=>UiText.Get(UiStrings.OpenedYesterday),
            _=>UiText.Get(UiStrings.OpenedDays,days)
        };
    }

    async void ClearOpened_Click(object sender,RoutedEventArgs e)
    {
        try{await ClearOpened();}
        catch(Exception error){FailureLog.RecordTolerated(error,"opened-clear");NotifyFailure(PlainError.Text(error,UiText.Language));}
    }

    /// <summary>Forgets the files and folders for real, not only here: neither their names nor how often they were opened stay on the disk.
    /// Applications keep their count.</summary>
    async Task ClearOpened()
    {
        static bool Opened(UsageItem usage)=>usage.Kind is HitKinds.File or HitKinds.Folder;
        var history=settings.UsageHistory.Where(Opened).ToList();
        var ofApps=settings.UsageHistory.Where(usage=>!Opened(usage)).Select(usage=>usage.Target).Concat(apps.Select(app=>app.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool OfFile(string target)=>!ofApps.Contains(target)&&!target.StartsWith("cmd:",StringComparison.OrdinalIgnoreCase)&&!Queries.IsWeb(target)&&!Path.GetExtension(target).Equals(".lnk",StringComparison.OrdinalIgnoreCase);
        var paths=settings.RecentPaths.Where(OfFile).ToList();
        var counts=settings.UseCounts.Where(count=>OfFile(count.Key)).ToList();
        void Forget()
        {
            settings.UsageHistory.RemoveAll(Opened);
            settings.RecentPaths.RemoveAll(OfFile);
            foreach(var count in counts)settings.UseCounts.Remove(count.Key);
        }
        void Remember()
        {
            // What was opened again in the meantime is newer than what comes back.
            settings.UsageHistory=[..settings.UsageHistory.Concat(history.Where(old=>settings.UsageHistory.All(usage=>!usage.Target.Equals(old.Target,StringComparison.OrdinalIgnoreCase)))).OrderByDescending(usage=>usage.LastUsed)];
            settings.RecentPaths.AddRange(paths.Except(settings.RecentPaths,StringComparer.OrdinalIgnoreCase).ToList());
            foreach(var count in counts)settings.UseCounts[count.Key]=settings.UseCounts.GetValueOrDefault(count.Key)+count.Value;
        }
        Forget();
        try{settings.Save();}
        catch(Exception error){Remember();NotifyFailure(PlainError.Text(error,UiText.Language));return;}
        await RefreshResults();
        NotifyDone(UiText.Get(UiStrings.OpenedCleared),()=>
        {
            Remember();
            try{settings.Save();}
            catch(Exception error){Forget();FailureLog.RecordTolerated(error,"opened-undo");NotifyFailure(UiText.Get(UiStrings.UndoFailed));return;}
            RefreshResults().Observe("opened-undo");
        });
    }
}
