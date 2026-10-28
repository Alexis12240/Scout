using Scout.Core;
namespace Scout;

public partial class MainWindow
{
    readonly BackgroundMaintenanceSupervisor backgroundMaintenance=new();
    void RetryBackgroundMaintenance()
    {foreach(var kind in System.Enum.GetValues<BackgroundMaintenanceKind>())backgroundMaintenance.Retry(kind);semanticRefreshPoll.Retry();}
    BackgroundMaintenanceContext CaptureMaintenanceContext()=>new(indexReady,paused,queryBusy||foregroundSearches>0,
        indexingBusy,applyingFileChanges,catalogConfigurationChanging,exiting,ManualInitialization);
}
