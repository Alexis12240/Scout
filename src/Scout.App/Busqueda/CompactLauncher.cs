using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Scout.Core;
using Scout.Glass;
namespace Scout;
public partial class MainWindow
{
    const double DefaultExpandedHeight=620;
    const double ExpandedMinHeight=480;
    const double StageVerticalMargin=20; // Stage Margin="10" top + bottom
    const double CompactBarHeight=74;
    const double CompactHeight=StageVerticalMargin+CompactBarHeight; // 94 DIP
    static double FooterHeight=>38*TextScale.Row;
    /// <summary>The player is a capsule of fixed height with two lines; its title is cut by the edge and has a hint with all of it.</summary>
    const double PlayerTextLimit=1.2;
    void FollowTextSize()
    {
        foreach(var piece in new FrameworkElement[]{HeaderDragRegion,LauncherPanel,Footer,ActionHost,ToastHost,InternalPageHost,BrowserPanel})TextScale.Follow(piece);
        if(NowPlayingStrip is not null)TextScale.Follow(NowPlayingStrip,PlayerTextLimit);
        TextScale.Changed+=()=>{if(exiting)return;lastLayoutSignature=null;UpdateLauncherLayout();};
    }
    const double SettingsColumnWidth=38;
    const double UnsetWindowCoordinate=-99999;

    bool compact,showSuggestions,initialLayoutPrepared;
    double expandedHeight=DefaultExpandedHeight;
    double ComputeCompactWindowHeight()
    {
        // Reserve the island once. Only its content animates, avoiding HWND resize on every frame.
        double extra=NowPlayingStrip is {Visibility:Visibility.Visible}
            ? Glass.NowPlayingBar.BarHeight+Glass.NowPlayingBar.IslandGap+LiquidIslandMotion.Headroom
            : 0.0;
        double bar=CompactHeight+extra;
        // A notice hangs under the bar, or under the player when it is out, without opening the panel.
        double notice=ToastHost.Visibility==Visibility.Visible?StageVerticalMargin+NoticeTop+NoticeHeight():0.0;
        return Math.Max(bar,notice);
    }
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
            EnsureMode();
        }
        ApplyLauncherLayout(allowMotion:false);
    }
    ActionPanel? leavingCompactMenu;
    /// <summary>The menu of the bar alone goes back into the bar, like the results; until then the window keeps its size.
    /// False when it has to disappear at once.</summary>
    bool FoldCompactMenu(ActionPanel panel)
    {
        if(!actionPanelWasCompact||!IsActive||!IsVisible||panel.Chose||Motion.Level==MotionLevel.None||!ResultsIsland.IsVisible)return false;
        leavingCompactMenu=panel;panel.IsHitTestVisible=false;
        BeginResultsIslandCollapse(FinishCompactMenu);
        return true;
    }
    /// <summary>Ends at once what is left of the menu that goes back into the bar.</summary>
    void FinishCompactMenu()
    {
        if(leavingCompactMenu is not {} panel)return;
        leavingCompactMenu=null;
        RemoveActionPanel(panel);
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
        // Something was written before the menu had left altogether: the results do not wait for it.
        if(whenStill is not null&&leavingCompactMenu is not null&&QueryBox.Text.Length>0)SettleClosing();
        // Opening ActionPanel always expands ResultsIsland cleanly so it never clips.
        bool compactMenu=actionPanelOpen&&actionPanelWasCompact;
        bool collapse=compactMenu||!actionPanelOpen&&settings.CompactLauncher&&!showSuggestions&&string.IsNullOrWhiteSpace(QueryBox.Text)&&mode==SearchModes.All&&!webVisible&&!previewOpen&&!internalPageOpen;
        var layoutSignature=(collapse,compactMenu,internalPageOpen,webVisible,previewOpen);
        bool expandingResults=false,collapsingResults=false;
        if(collapse!=compact)
        {
            if(collapse)
            {
                expandedHeight=Math.Max(ExpandedMinHeight,wishedHeight.Of(Height));compact=true;
                if(allowMotion&&IsLoaded&&Motion.Level!=MotionLevel.None&&!compactMenu&&ResultsIsland is {Visibility:Visibility.Visible})
                {
                    collapsingResults=true;
                }
                else
                {
                    StopResultsIslandReveal();
                    double targetCompactHeight=ComputeCompactWindowHeight();
                    MinHeight=CompactHeight;Height=targetCompactHeight;
                    ClampWindow();
                }
            }
            else
            {
                compact=false;MinHeight=ExpandedMinHeight;Height=wishedHeight.Fit(Math.Max(ExpandedMinHeight,expandedHeight),CurrentWorkArea().Height);
                expandingResults=allowMotion&&IsLoaded;
                ClampWindow();
            }
        }
        if(lastLayoutSignature!=layoutSignature)
        {
            lastLayoutSignature=layoutSignature;
            bool hideMode=(compact&&!collapsingResults)||internalPageOpen||compactMenu;
            bool showResultsIsland=!compact||compactMenu||collapsingResults;
            BodyRow.Height=showResultsIsland?new GridLength(1,GridUnitType.Star):new GridLength(0);
            if(ResultsIsland is not null)ResultsIsland.Visibility=showResultsIsland?Visibility.Visible:Visibility.Collapsed;
            FooterRow.Height=hideMode?new GridLength(0):new GridLength(FooterHeight);
            LauncherPanel.Visibility=(!collapsingResults&&(compact||compactMenu))||webVisible||internalPageOpen||previewOpen?Visibility.Collapsed:Visibility.Visible;
            Footer.Visibility=hideMode?Visibility.Collapsed:Visibility.Visible;
            ShowFilters();
            // Over a page or the big preview, Enter has nothing left to open.
            OpenButton.Visibility=webVisible||previewOpen?Visibility.Collapsed:Visibility.Visible;
            ModeColumn.Width=new GridLength(0);
            // Keep SettingsButton right next to DictateButton in BOTH compact and expanded modes.
            SettingsButton.Visibility=internalPageOpen?Visibility.Collapsed:Visibility.Visible;
            SettingsColumn.Width=internalPageOpen?new GridLength(0):new GridLength(SettingsColumnWidth);
            if(DictateButton is not null)DictateButton.Visibility=internalPageOpen?Visibility.Collapsed:Visibility.Visible;
            if(NowPlayingToggleButton is not null)NowPlayingToggleButton.Visibility=internalPageOpen?Visibility.Collapsed:Visibility.Visible;
            if(WidgetsButton is not null)WidgetsButton.Visibility=internalPageOpen?Visibility.Collapsed:Visibility.Visible;
            UpdateNowPlayingStripVisibility();
            if((expandingResults||compactMenu)&&showResultsIsland)BeginResultsIslandReveal();
            else if(collapsingResults)BeginResultsIslandCollapse(FinishCompactCollapse);
        }
        else if(compact&&!compactMenu&&!resultsRevealFolding)
        {
            double targetCompactHeight=ComputeCompactWindowHeight();
            if(Math.Abs(Height-targetCompactHeight)>0.5)Height=targetCompactHeight;
            LiftForNotice();
        }
        FitPanel(allowMotion);
        PlaceNotice();
        UpdateProgressChip();
    }
    void FinishCompactCollapse()
    {
        if(!compact||(actionPanelOpen&&actionPanelWasCompact))return;
        FooterRow.Height=new GridLength(0);
        Footer.Visibility=Visibility.Collapsed;
        BodyRow.Height=new GridLength(0);
        if(ResultsIsland is not null)ResultsIsland.Visibility=Visibility.Collapsed;
        LauncherPanel.Visibility=Visibility.Collapsed;
        // The document of the last search does not come out with the results of the next one.
        if(preview is {Beside:true})EmptyBeside();
        double targetCompactHeight=ComputeCompactWindowHeight();
        MinHeight=CompactHeight;
        Height=targetCompactHeight;
        ClampWindow();
        PlaceNotice();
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
