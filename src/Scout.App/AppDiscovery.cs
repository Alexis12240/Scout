using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using Scout.Core;
namespace Scout;
public partial class MainWindow
{
    readonly List<FileSystemWatcher> appWatchers=[];
    readonly DispatcherTimer appTimer=new(){Interval=TimeSpan.FromSeconds(2)};
    bool appsDirty=true,refreshingApps;
    DateTime appChanged=DateTime.MinValue,lastAppScan=DateTime.MinValue;
    string appDiscoveryError="";
    void WatchApps()
    {
        foreach(var root in Launcher.AppRoots())
        {
            try
            {
                var watcher=new FileSystemWatcher(root,"*.lnk"){IncludeSubdirectories=true,NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.LastWrite};
                void Dirty()=>Dispatcher.BeginInvoke(new Action(()=>{appsDirty=true;appChanged=DateTime.UtcNow;}));
                watcher.Created+=(_,_)=>Dirty();watcher.Deleted+=(_,_)=>Dirty();watcher.Renamed+=(_,_)=>Dirty();watcher.Changed+=(_,_)=>Dirty();watcher.Error+=(_,_)=>Dirty();
                watcher.EnableRaisingEvents=true;appWatchers.Add(watcher);
            }
            catch(IOException){}catch(UnauthorizedAccessException){}
        }
        appTimer.Tick+=async(_,_)=>{if(!refreshingApps&&((appsDirty&&DateTime.UtcNow-appChanged>TimeSpan.FromSeconds(2))||(IsVisible&&DateTime.UtcNow-lastAppScan>TimeSpan.FromMinutes(1))))await RefreshApps();};
        appTimer.Start();
    }
    async Task RefreshApps(bool force=false)
    {
        if(refreshingApps||exiting)return;
        if(!force&&!appsDirty&&DateTime.UtcNow-lastAppScan<TimeSpan.FromMinutes(1))return;
        refreshingApps=true;appsDirty=false;
        try
        {
            var found=await Task.Run(Launcher.Apps);if(exiting)return;
            bool changed=!apps.Select(a=>(a.Title,a.Path)).SequenceEqual(found.Select(a=>(a.Title,a.Path)));
            apps=found;lastAppScan=DateTime.UtcNow;appDiscoveryError="";
            if(changed)
            {
                ShortcutMetadata.Clear();
                if(!webVisible&&preview is null&&!semanticResultsVisible&&!queryBusy&&foregroundSearches==0&&!searchTimer.IsEnabled&&(mode is "Todo" or "Apps" or "Favoritos"))await RefreshResults(background:true);
                // Resolve COM metadata away from typing/rendering; the UI reads cached targets only.
                _ = WarmAppMetadata(found);
                await RefreshRunning();
            }
        }
        catch(Exception ex){appDiscoveryError=ex.Message;lastAppScan=DateTime.UtcNow;}
        finally{refreshingApps=false;}
    }
    bool warmingMetadata;
    async Task WarmAppMetadata(List<Hit> found)
    {
        if(warmingMetadata)return;warmingMetadata=true;
        try{await Task.Run(()=>{foreach(var app in found){if(exiting)break;ShortcutMetadata.Read(app.Path);}});if(!exiting)await RefreshRunning();}
        catch(Exception ex){appDiscoveryError="Metadatos: "+ex.Message;}
        finally{warmingMetadata=false;}
    }
    void StopAppDiscovery(){appTimer.Stop();foreach(var watcher in appWatchers)watcher.Dispose();appWatchers.Clear();}
}
