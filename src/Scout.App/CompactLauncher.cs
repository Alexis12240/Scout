using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Scout.Core;
namespace Scout;
public partial class MainWindow
{
    const double DefaultExpandedHeight=510;
    const double ExpandedMinHeight=350;
    const double CompactHeight=62;
    const double FooterHeight=38;
    const double ModeColumnWidth=110;
    const double SettingsColumnWidth=36;
    const double UnsetWindowCoordinate=-99999;

    bool compact,showSuggestions,initialLayoutPrepared;
    double expandedHeight=DefaultExpandedHeight;
    internal void PrepareInitialLayout()
    {
        if(!initialLayoutPrepared)
        {
            initialLayoutPrepared=true;
            new WindowInteropHelper(this).EnsureHandle();
            if(!startedHidden)
            {
                if(settings.WindowLeft>UnsetWindowCoordinate&&settings.WindowTop>UnsetWindowCoordinate)WindowStartupLocation=WindowStartupLocation.Manual;
                RestoreWindow();
            }
            if(ModeChoice.SelectedIndex<0)ModeChoice.SelectedIndex=0;
        }
        ApplyLauncherLayout(allowMotion:false);
    }
    void UpdateLauncherLayout()
    {
        if(!IsLoaded)return;
        ApplyLauncherLayout(allowMotion:true);
    }
    (bool Collapse,bool CompactMenu,bool InternalPage,bool Web,bool Preview)? lastLayoutSignature;
    string? lastDragHintLabel;
    void ApplyLauncherLayout(bool allowMotion)
    {
        // Opening a menu from the compact bar keeps its compact layout state.
        // The menu sizes only the temporary body; expandedHeight belongs to results.
        bool compactMenu=actionPanelOpen&&actionPanelWasCompact;
        bool collapse=compactMenu||settings.CompactLauncher&&!showSuggestions&&string.IsNullOrWhiteSpace(QueryBox.Text)&&mode==SearchModes.All&&!webVisible&&!previewOpen&&!internalPageOpen&&ToastHost.Visibility!=Visibility.Visible;
        var layoutSignature=(collapse,compactMenu,internalPageOpen,webVisible,previewOpen);
        if(collapse!=compact)
        {
            if(collapse)
            {
                expandedHeight=Math.Max(ExpandedMinHeight,Height);compact=true;
                ResizeMode=ResizeMode.CanMinimize;MinHeight=CompactHeight;Height=CompactHeight;
            }
            else
            {
                compact=false;MinHeight=ExpandedMinHeight;Height=expandedHeight;ResizeMode=ResizeMode.CanResize;
                if(allowMotion&&IsLoaded)ScoutMotion.Reveal(LauncherPanel);
            }
            ClampWindow();
        }
        if(lastLayoutSignature!=layoutSignature)
        {
            lastLayoutSignature=layoutSignature;
            bool hideHeaderControls=compact||internalPageOpen||compactMenu;
            BodyRow.Height=compact&&!compactMenu?new GridLength(0):new GridLength(1,GridUnitType.Star);
            FooterRow.Height=hideHeaderControls?new GridLength(0):new GridLength(FooterHeight);
            LauncherPanel.Visibility=compact||webVisible||internalPageOpen||previewOpen||compactMenu?Visibility.Collapsed:Visibility.Visible;
            Footer.Visibility=hideHeaderControls?Visibility.Collapsed:Visibility.Visible;
            HeaderDivider.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
            ModeChoice.Visibility=hideHeaderControls?Visibility.Collapsed:Visibility.Visible;
            ModeColumn.Width=hideHeaderControls?new GridLength(0):new GridLength(ModeColumnWidth);
            SettingsButton.Visibility=hideHeaderControls?Visibility.Collapsed:Visibility.Visible;
            SettingsColumn.Width=hideHeaderControls?new GridLength(0):new GridLength(SettingsColumnWidth);
        }
        UpdateProgressChip();
    }
    void UpdateProgressChip()
    {
        if(IndexHalo is null)return;
        bool active=semanticBusy||queryBusy||indexingBusy;
        bool pausedOnly=semanticBusy&&semanticPaused&&!queryBusy&&!indexingBusy;
        double progress=semanticBusy&&!queryBusy&&!indexingBusy&&fragmentTotal>0?Math.Round(Math.Clamp((double)fragmentDone/fragmentTotal,0,1),2):-1;
        if(IndexHalo.IsActive!=active)IndexHalo.IsActive=active;
        if(IndexHalo.IsPaused!=pausedOnly)IndexHalo.IsPaused=pausedOnly;
        if(IndexHalo.Progress!=progress)IndexHalo.Progress=progress;
        string state=queryBusy?UiText.Get(UiStrings.CompactStatusQuerying):indexingBusy?UiText.Get(UiStrings.CompactStatusUpdatingFiles):pausedOnly?UiText.Get(UiStrings.CompactStatusSemanticPaused):semanticBusy?UiText.Get(UiStrings.CompactStatusSemanticActive):"Scout";
        string label=UiText.Get(UiStrings.CompactDragHint,state);
        if(!string.Equals(lastDragHintLabel,label,StringComparison.Ordinal))
        {
            lastDragHintLabel=label;
            WindowDragHandle.ToolTip=label;
            System.Windows.Automation.AutomationProperties.SetName(WindowDragHandle,label);
        }
    }
}
