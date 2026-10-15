using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;
public partial class MainWindow
{
    Task? indexInitialization;
    bool indexReady;
    readonly Stopwatch startupClock=Stopwatch.StartNew();
    double firstLoadedMs,indexOpenMs,appsReadyMs;
    string startupError="";
    async Task InitializeIndex()
    {
        var watch=Stopwatch.StartNew();
        try
        {
            indexPhase="Abriendo índice guardado · las aplicaciones siguen disponibles";UpdateStatus();
            var opened=await Task.Run(()=>{
                var result=new IndexStore(Path.Combine(ScoutSettings.DataDirectory,"index.sqlite"));
                result.ExcludedFolders=settings.ExcludedFolders.ToArray();return (Store:result,Count:result.Count());
            });
            if(exiting)return;
            store=opened.Store;indexCount=opened.Count;indexReady=true;indexOpenMs=watch.Elapsed.TotalMilliseconds;
            indexPhase="Índice guardado disponible";UpdateStatus();
        }
        catch(Exception ex)
        {
            startupError=ex.Message;indexPhase="No se pudo abrir el índice guardado";UpdateStatus();
            if(!exiting)Notify("Las aplicaciones siguen disponibles. No se pudo abrir el índice: "+ex.Message);
        }
    }
    async Task<bool> EnsureIndexReady()
    {
        indexInitialization??=InitializeIndex();await indexInitialization;return indexReady&&!exiting;
    }
    async Task InitializeAfterFirstFrame()
    {
        firstLoadedMs=startupClock.Elapsed.TotalMilliseconds;
        // Yield through render before migrations, shortcut discovery and filesystem watchers.
        await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ContextIdle);
        if(exiting)return;
        indexInitialization??=InitializeIndex();
        WatchApps();var scan=RefreshApps(true);
        await RefreshResults();
        await scan;appsReadyMs=startupClock.Elapsed.TotalMilliseconds;
        if(exiting)return;
        await RefreshRunning();runningTimer.Start();
        if(await EnsureIndexReady())
        {
            ResetWatchers();fileChangesTimer.Start();updateTimer.Start();
            await RefreshResults();if(settings.Roots.Count>0)await IndexNow();
        }
    }
    string StartupReport()=>$"Arranque: evento Loaded {firstLoadedMs:F0} ms (no mide el primer píxel) · apps disponibles {appsReadyMs:F0} ms · apertura/migración SQLite {indexOpenMs:F0} ms\nÍndice listo: {indexReady}\nError de arranque: {startupError}";
}
