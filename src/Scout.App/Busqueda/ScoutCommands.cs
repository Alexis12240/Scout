using System;
using System.Threading.Tasks;
using System.Windows;
using Scout.Core;
namespace Scout;
public partial class MainWindow
{
    async Task<bool> ExecuteScoutCommand(string id)
    {
        if(ScoutPreferenceCatalog.Find(id) is {} preference){OpenPreferenceTarget(preference.Section,preference.Title);return true;}
        if(ScoutActions.Mode(id) is string selectedMode)
        {
            if(semanticBusy||queryBusy){Notify(UiText.Get(UiStrings.StopTaskWaitFinish));return true;}
            var previousMode=settings.SemanticMode;
            settings.SemanticMode=selectedMode;
            try{settings.Save();}catch{settings.SemanticMode=previousMode;throw;}
            ResourceGovernor.Process.SetPerformanceMode(selectedMode);
            ReleaseWorker();Notify(UiText.Get(UiStrings.SelectedWillApplyWhen,UiText.Display(selectedMode,SemanticModes.Label)));return true;
        }
        switch(id)
        {
            case "scout-news":ShowWhatsNew();return true;
            case "scout-updates":ShowReleaseUpdatesCore(true);return true;
            case "scout-about":ShowScoutInformation();return true;
            case "scout-status":ShowDiagnostics();return true;
            case "scout-preferences":Preferences();return true;
            case "scout-appearance":OpenPreferences(PreferenceSection.Appearance);return true;
            case "scout-identity":OpenPreferences(PreferenceSection.Identity);return true;
            case "scout-semantic-settings":OpenPreferences(PreferenceSection.Semantic);return true;
            case "scout-widgets":if(widgetsPanel is null)await ToggleWidgets();return true;
            case "scout-favorites":await ManageFavorites();return true;
            case "scout-ntfs":ShowNtfsSettings();return true;
            case "scout-storage":OpenPreferences(PreferenceSection.Storage);return true;
            case ScoutPlaces.Models:ShowModelsSettings();return true;
            case ScoutPlaces.Voice:OpenPreferences(PreferenceSection.Voice);return true;
            case ScoutPlaces.Search:OpenPreferences(PreferenceSection.Search);return true;
            case ScoutPlaces.WidgetSettings:OpenPreferences(PreferenceSection.Widgets);return true;
            case "scout-center":WindowState=WindowState.Normal;var area=CurrentWorkArea();Width=Math.Min(Width,area.Width);Height=Math.Min(Height,area.Height);Left=area.Left+(area.Width-Width)/2;Top=area.Top+(area.Height-Height)/2;return true;
            case "scout-folders":await ChooseFolders();return true;
            case "scout-index":case "scout-resume":paused=false;UpdateStatus();await IndexNow();return true;
            case "scout-pause":paused=true;indexing?.Cancel();UpdateStatus();return true;
            case "scout-refresh-apps":if(refreshingApps)Notify(UiText.Get(UiStrings.ApplicationListAlreadyRefreshing));else{await RefreshApps(true);Notify(appDiscoveryError.Length==0?UiText.Get(UiStrings.ApplicationListRefreshed):UiText.Get(UiStrings.CouldNotRefresh)+appDiscoveryError);}return true;
            case "scout-semantic-start":if(!settings.SemanticEnabled)OpenPreferences(PreferenceSection.Semantic);else await IndexSemantic();return true;
            case "scout-semantic-pause":if(semanticBusy&&!semanticPaused)ToggleSemanticPause();return true;
            case "scout-semantic-resume":if(semanticBusy&&semanticPaused)ToggleSemanticPause();return true;
            case "scout-semantic-cancel":StopSemanticIndexing();return true;
            case "scout-release-model":if(semanticBusy||queryBusy)Notify(UiText.Get(UiStrings.WaitTaskQueryFinish));else{ReleaseWorker();NotifyDone(UiText.Get(UiStrings.ModelReleased));}return true;
            default:return false;
        }
    }

}
