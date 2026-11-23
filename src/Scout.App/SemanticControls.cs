using System;
using System.Collections.Generic;
using Scout.Core;

namespace Scout;

/// <param name="ShowsScout">The action reports progress in Scout's window, so the tray opens it first.</param>
internal readonly record struct SemanticControl(UiString Label,string Icon,Action Run,bool ShowsScout=false);

public partial class MainWindow
{
    /// <summary>
    /// Semantic indexing controls for the current state. The action panel and the tray
    /// menu both list exactly these, so neither offers to cancel work that is not running
    /// or to start work that already is.
    /// </summary>
    IEnumerable<SemanticControl> SemanticControls()
    {
        if(!settings.SemanticEnabled)yield break;
        if(!semanticBusy)yield return new(UiStrings.TraySemanticIndex,"BrainIcon",async()=>await IndexSemantic(),ShowsScout:true);
        else
        {
            yield return new(semanticPaused?UiStrings.MenuResumeSemantic:UiStrings.MenuPauseSemantic,semanticPaused?"PlayIcon":"PauseIcon",ToggleSemanticPause);
            yield return new(UiStrings.TrayCancelSemantic,"StopIcon",StopSemanticIndexing);
        }
        if(!semanticBusy&&!queryBusy&&semanticWorker is not null)
            yield return new(UiStrings.TrayReleaseModel,"MemoryIcon",()=>{ReleaseWorker();Notify(UiText.Get(UiStrings.ModelReleased));});
    }
}
