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
            if(semanticBusy||queryBusy){Notify(UiText.TranslateLabel("Detén la tarea o espera a que termine antes de cambiar el modo."));return true;}
            var previousMode=settings.SemanticMode;
            settings.SemanticMode=selectedMode;
            try{settings.Save();}catch{settings.SemanticMode=previousMode;throw;}
            ReleaseWorker();Notify(UiText.Format($"{UiText.TranslateLabel(selectedMode)} seleccionado. Se aplicará al iniciar el motor."));return true;
        }
        switch(id)
        {
            case "scout-updates":ShowReleaseUpdatesCore(true);return true;
            case "scout-about":ShowScoutInformation();return true;
            case "scout-status":ShowDiagnostics();return true;
            case "scout-preferences":Preferences();return true;
            case "scout-appearance":OpenPreferences("Apariencia");return true;
            case "scout-identity":OpenPreferences("Identidad");return true;
            case "scout-semantic-settings":OpenPreferences("Semántica");return true;
            case "scout-favorites":await ManageFavorites();return true;
            case "scout-ntfs":ShowNtfsSettings();return true;
            case "scout-storage":OpenPreferences("Almacenamiento");return true;
            case "scout-center":WindowState=WindowState.Normal;var area=CurrentWorkArea();Width=Math.Min(Width,area.Width);Height=Math.Min(Height,area.Height);Left=area.Left+(area.Width-Width)/2;Top=area.Top+(area.Height-Height)/2;return true;
            case "scout-folders":await ChooseFolders();return true;
            case "scout-index":case "scout-resume":paused=false;await IndexNow();return true;
            case "scout-pause":paused=true;indexing?.Cancel();UpdateStatus();return true;
            case "scout-refresh-apps":if(refreshingApps)Notify(UiText.TranslateLabel("La lista de aplicaciones ya se está actualizando."));else{await RefreshApps(true);Notify(appDiscoveryError.Length==0?UiText.TranslateLabel("Lista de aplicaciones actualizada."):UiText.TranslateLabel("No se pudo actualizar: ")+appDiscoveryError);}return true;
            case "scout-semantic-start":if(!settings.SemanticEnabled)OpenPreferences("Semántica");else await IndexSemantic();return true;
            case "scout-semantic-pause":if(semanticBusy&&!semanticPaused)ToggleSemanticPause();return true;
            case "scout-semantic-resume":if(semanticBusy&&semanticPaused)ToggleSemanticPause();return true;
            case "scout-semantic-cancel":StopSemanticIndexing();return true;
            case "scout-release-model":if(semanticBusy||queryBusy)Notify(UiText.TranslateLabel("Espera a que termine la tarea o la consulta antes de liberar el modelo."));else{ReleaseWorker();Notify(UiText.TranslateLabel("Modelo liberado."));}return true;
            default:return false;
        }
    }

}
