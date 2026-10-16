using System;
using System.Windows;
using System.Windows.Input;
namespace Scout;
public partial class MainWindow
{
    bool compact,showSuggestions;
    double expandedHeight=510;
    void UpdateLauncherLayout()
    {
        if(!IsLoaded)return;
        // Opening a menu from the compact bar keeps its compact layout state.
        // The menu sizes only the temporary body; expandedHeight belongs to results.
        bool compactMenu=actionPanelOpen&&actionPanelWasCompact;
        bool collapse=compactMenu||settings.CompactLauncher&&!showSuggestions&&string.IsNullOrWhiteSpace(QueryBox.Text)&&mode=="Todo"&&!webVisible&&!previewOpen&&!internalPageOpen&&Toast.Visibility!=Visibility.Visible;
        if(collapse!=compact)
        {
            if(collapse)
            {
                expandedHeight=Math.Max(350,Height);compact=true;
                ResizeMode=ResizeMode.CanMinimize;MinHeight=62;Height=62;
            }
            else
            {
                compact=false;MinHeight=350;Height=expandedHeight;ResizeMode=ResizeMode.CanResize;ScoutMotion.Reveal(LauncherPanel);
            }
            ClampWindow();
        }
        BodyRow.Height=compact&&!compactMenu?new GridLength(0):new GridLength(1,GridUnitType.Star);
        FooterRow.Height=compact||internalPageOpen||(actionPanelOpen&&actionPanelWasCompact)?new GridLength(0):new GridLength(38);
        LauncherPanel.Visibility=compact||webVisible||internalPageOpen||previewOpen||(actionPanelOpen&&actionPanelWasCompact)?Visibility.Collapsed:Visibility.Visible;
        Footer.Visibility=compact||internalPageOpen||(actionPanelOpen&&actionPanelWasCompact)?Visibility.Collapsed:Visibility.Visible;
        HeaderDivider.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
        ModeChoice.Visibility=compact||internalPageOpen||(actionPanelOpen&&actionPanelWasCompact)?Visibility.Collapsed:Visibility.Visible;
        ModeColumn.Width=compact||internalPageOpen||(actionPanelOpen&&actionPanelWasCompact)?new GridLength(0):new GridLength(110);
        UpdateProgressChip();
    }
    void Progress_Click(object sender,RoutedEventArgs e)=>ShowDiagnostics();
    void UpdateProgressChip()
    {
        if(ProgressChip is null)return;
        bool active=!internalPageOpen&&(semanticBusy||queryBusy||indexingBusy);
        ProgressChip.Visibility=!internalPageOpen?Visibility.Visible:Visibility.Collapsed;
        MiniProgress.Visibility=active?Visibility.Visible:Visibility.Collapsed;
        string label=!active?(semanticError.Length>0?"Scout · revisar último error":"Scout · estado y diagnóstico"):queryBusy?"Consultando…":indexingBusy?"Actualizando índice…":semanticPaused?"Semántica pausada":(semanticStatus.StartsWith("Descargando")||semanticStatus.StartsWith("Preparando dependencias"))?"Cargando modelo…":fragmentTotal>0&&fragmentDone>0?$"Semántica · {Math.Min(100,100.0*fragmentDone/fragmentTotal):F2}%":"Preparando semántica…";
        ProgressLabel.Text=!active?(semanticError.Length>0?"!":"✓"):semanticPaused?"Ⅱ":"•";
        System.Windows.Automation.AutomationProperties.SetName(ProgressChip,label+" · abrir estado de Scout");
        MiniProgress.IsIndeterminate=(queryBusy||indexingBusy||fragmentTotal==0||fragmentDone==0)&&!semanticPaused;
        MiniProgress.Value=fragmentTotal>0?Math.Clamp(100.0*fragmentDone/fragmentTotal,0,100):0;
        ProgressChip.ToolTip=!active?label:label+"\n"+((semanticBusy||queryBusy)?"Semántica: "+semanticDone.ToString("N0")+"/"+semanticTotal.ToString("N0")+" archivos. Pulsa para ver progreso, dispositivo y tiempo estimado.":"Actualizando el índice de archivos. Abre el diagnóstico para ver detalles.");
    }
}
