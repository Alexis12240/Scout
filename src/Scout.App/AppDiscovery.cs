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
    readonly HashSet<string> changedApps=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,string> appSignatures=new(StringComparer.OrdinalIgnoreCase);
    readonly System.Threading.SemaphoreSlim metadataGate=new(1);
    DateTime appChanged=DateTime.MinValue,lastAppScan=DateTime.MinValue;
    string appDiscoveryError="";
    void WatchApps()
    {
        foreach(var root in Launcher.AppRoots())
        {
            try
            {
                var watcher=new FileSystemWatcher(root,"*.lnk"){IncludeSubdirectories=true,NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.LastWrite};
                void Dirty(string? path)=>Dispatcher.BeginInvoke(new Action(()=>{if(path is not null)changedApps.Add(path);else foreach(var app in apps)changedApps.Add(app.Path);appsDirty=true;appChanged=DateTime.UtcNow;}));
                watcher.Created+=(_,e)=>Dirty(e.FullPath);watcher.Deleted+=(_,e)=>Dirty(e.FullPath);watcher.Renamed+=(_,e)=>{Dirty(e.OldFullPath);Dirty(e.FullPath);};watcher.Changed+=(_,e)=>Dirty(e.FullPath);watcher.Error+=(_,_)=>Dirty(null);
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
            var dirtyApps=changedApps.ToHashSet(StringComparer.OrdinalIgnoreCase);changedApps.Clear();
            var previousSignatures=new Dictionary<string,string>(appSignatures,StringComparer.OrdinalIgnoreCase);
            var snapshot=await Task.Run(()=>{var catalogue=Launcher.Apps();return(Catalogue:catalogue,Signatures:catalogue.Select(a=>a.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(path=>path,AppSignature,StringComparer.OrdinalIgnoreCase));});if(exiting)return;
            var found=snapshot.Catalogue;
            bool changed=!apps.Select(a=>(a.Title,a.Path)).SequenceEqual(found.Select(a=>(a.Title,a.Path)));
            apps=found;lastAppScan=DateTime.UtcNow;appDiscoveryError="";
            var refresh=found.Where(a=>force||dirtyApps.Contains(a.Path)||!previousSignatures.TryGetValue(a.Path,out var signature)||signature!=snapshot.Signatures[a.Path]).ToList();
            foreach(var app in refresh){ShortcutMetadata.Invalidate(app.Path);FileIcons.Invalidate(app.Path);}
            foreach(var path in previousSignatures.Keys.Except(snapshot.Signatures.Keys,StringComparer.OrdinalIgnoreCase)){ShortcutMetadata.Invalidate(path);FileIcons.Invalidate(path);}
            appSignatures.Clear();foreach(var pair in snapshot.Signatures)appSignatures[pair.Key]=pair.Value;
            if(refresh.Count>0)_ = WarmAppMetadata(refresh);
            if(changed)
            {

                if(!webVisible&&preview is null&&!semanticResultsVisible&&!queryBusy&&resultRefresh.ForegroundSearches==0&&!searchTimer.IsEnabled&&(mode is SearchModes.All or SearchModes.Apps or SearchModes.Favorites))await RefreshResults(background:true);
                // Resolve COM metadata away from typing/rendering; the UI reads cached targets only.

                await RefreshRunning();
            }
        }
        catch(Exception ex){appDiscoveryError=ex.Message;lastAppScan=DateTime.UtcNow;}
        finally{refreshingApps=false;}
    }
    static string AppSignature(string path)
    {
        static string Stamp(string file){if(file.StartsWith("shell:",StringComparison.OrdinalIgnoreCase))return "shell";try{var info=new FileInfo(file);return info.Exists?info.Length+":"+info.LastWriteTimeUtc.Ticks:"missing";}catch(ArgumentException){return "unavailable";}catch(IOException){return "unavailable";}catch(UnauthorizedAccessException){return "denied";}}
        var metadata=ShortcutMetadata.Cached(path);return Stamp(path)+"|"+(metadata is null?"":Stamp(metadata.Target)+"|"+Stamp(metadata.Icon));
    }
    async Task WarmAppMetadata(List<Hit> found)
    {
        await metadataGate.WaitAsync();if(exiting){metadataGate.Release();return;}
        try{var signatures=await Task.Run(()=>{var values=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);foreach(var app in found){if(exiting)break;ShortcutMetadata.Read(app.Path);values[app.Path]=AppSignature(app.Path);}return values;});if(!exiting){foreach(var pair in signatures)if(appSignatures.ContainsKey(pair.Key)&&!changedApps.Contains(pair.Key))appSignatures[pair.Key]=pair.Value;foreach(var row in results.Visible.Where(r=>r.Hit.Kind==HitKinds.App))row.RefreshIcon();await RefreshRunning();}}
        catch(Exception ex){appDiscoveryError="Metadatos: "+ex.Message;}
        finally{metadataGate.Release();}
    }
    void StopAppDiscovery(){appTimer.Stop();foreach(var watcher in appWatchers)watcher.Dispose();appWatchers.Clear();}
}
