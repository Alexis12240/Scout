using System;
using System.Windows;
using System.Windows.Input;
using Scout.Core;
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
        bool collapse=compactMenu||settings.CompactLauncher&&!showSuggestions&&string.IsNullOrWhiteSpace(QueryBox.Text)&&mode==SearchModes.All&&!webVisible&&!previewOpen&&!internalPageOpen&&ToastHost.Visibility!=Visibility.Visible;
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
    void UpdateProgressChip()
    {
        if(IndexHalo is null)return;
        bool active=semanticBusy||queryBusy||indexingBusy;
        bool pausedOnly=semanticBusy&&semanticPaused&&!queryBusy&&!indexingBusy;
        IndexHalo.IsActive=active;IndexHalo.IsPaused=pausedOnly;
        IndexHalo.Progress=semanticBusy&&!queryBusy&&!indexingBusy&&fragmentTotal>0?Math.Clamp((double)fragmentDone/fragmentTotal,0,1):-1;
        string state=queryBusy?UiText.Get(UiStrings.CompactStatusQuerying):indexingBusy?UiText.Get(UiStrings.CompactStatusUpdatingFiles):pausedOnly?UiText.Get(UiStrings.CompactStatusSemanticPaused):semanticBusy?UiText.Get(UiStrings.CompactStatusSemanticActive):"Scout";
        string label=UiText.Get(UiStrings.CompactDragHint,state);
        if(!Equals(WindowDragHandle.ToolTip,label))WindowDragHandle.ToolTip=label;
        System.Windows.Automation.AutomationProperties.SetName(WindowDragHandle,label);
    }
}
