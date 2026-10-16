using System;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;
public partial class MainWindow
{
    async Task<bool> ExecuteScoutCommand(string id)
    {
        if(ScoutActions.Mode(id) is string selectedMode)
        {
            if(semanticBusy||queryBusy){Notify("Detén la tarea o espera a que termine antes de cambiar el modo.");return true;}
            var previousMode=settings.SemanticMode;
            settings.SemanticMode=selectedMode;
            try{settings.Save();}catch{settings.SemanticMode=previousMode;throw;}
            ReleaseWorker();Notify(selectedMode+" seleccionado. Se aplicará al iniciar el motor.");return true;
        }
        switch(id)
        {
            case "scout-status":ShowDiagnostics();return true;
            case "scout-preferences":Preferences();return true;
            case "scout-appearance":OpenPreferences("Apariencia");return true;
            case "scout-favorites":await ManageFavorites();return true;
            case "scout-storage":ShowInternalPage("Almacenamiento",new StorageView());return true;
            case "scout-semantic-start":if(!settings.SemanticEnabled)OpenPreferences("Semántica");else await IndexSemantic();return true;
            case "scout-semantic-pause":if(semanticBusy&&!semanticPaused)ToggleSemanticPause();return true;
            case "scout-semantic-resume":if(semanticBusy&&semanticPaused)ToggleSemanticPause();return true;
            default:return false;
        }
    }
    CommandSpec ScoutCommandState(CommandSpec command)=>ScoutActions.Mode(command.Id)==settings.SemanticMode
        ?command with{Detail="Seleccionado · "+command.Detail}:command;
}
