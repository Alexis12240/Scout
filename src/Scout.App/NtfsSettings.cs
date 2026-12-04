using System;
using System.Windows;
using System.Windows.Controls;
using Scout.Core;
namespace Scout;

public partial class MainWindow
{
    const double NtfsPageMargin=18;
    const double NtfsTitleFontSize=19;
    const double NtfsSectionSpacing=14;
    const double NtfsStateBottomMargin=12;
    const double NtfsActionSpacing=10;
    const double NtfsDoneTopMargin=20;
    const double NtfsPrimaryButtonMinWidth=220;
    const double NtfsBackButtonMinWidth=110;

    void ShowNtfsSettings()
    {
        // Legacy preference retained for compatibility; it no longer enables or disables NTFS.
        settings.NtfsSetupExplained=true;settings.Save();
        var panel=new StackPanel{Margin=new Thickness(NtfsPageMargin)};
        panel.Children.Add(new TextBlock{Text=UiText.Get(UiStrings.ScoutIndexingCore),FontSize=NtfsTitleFontSize,TextWrapping=TextWrapping.Wrap});
        panel.Children.Add(new TextBlock{Text=UiText.Get(UiStrings.MFTUSNPartNormal),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,NtfsSectionSpacing,0,NtfsSectionSpacing)});
        panel.Children.Add(new TextBlock{Text=UiText.Get(UiStrings.WindowsRequestsAuthorizationPrepare),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,NtfsSectionSpacing)});
        var state=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,NtfsStateBottomMargin)};panel.Children.Add(state);
        var prepare=new Button{Content=UiText.Get(UiStrings.CompleteScoutSetup),HorizontalAlignment=HorizontalAlignment.Left,MinWidth=NtfsPrimaryButtonMinWidth};prepare.SetResourceReference(StyleProperty,"PrimaryButton");panel.Children.Add(prepare);
        var check=new Button{Content=UiText.Get(UiStrings.CheckConnection),HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,NtfsActionSpacing,0,0)};panel.Children.Add(check);
        void Refresh()
        {
            var status=ntfsRuntime.Snapshot;
            state.Text=NtfsRuntimeSummary()+UiText.Get(UiStrings.VerifiedNTFSRootsCompatible,status.VerifiedRoots,status.NativeRoots,status.CompatibleRoots);
            if(status.AuthorizationDeclined)state.Text+=UiText.Get(UiStrings.WindowsDidNotAuthorize);
            bool elevatedReady=status.State==NtfsRuntimeState.Ready&&status.Service==NtfsServiceState.Running;
            prepare.IsEnabled=!authorizingNtfs&&!elevatedReady&&status.State is not (NtfsRuntimeState.NoRoots or NtfsRuntimeState.Compatible);
            prepare.Content=elevatedReady?UiText.Get(UiStrings.CoreConnected):status.State is NtfsRuntimeState.Degraded or NtfsRuntimeState.Faulted?UiText.Get(UiStrings.RepairScoutComponent):UiText.Get(UiStrings.CompleteScoutSetup);
            check.IsEnabled=!authorizingNtfs;
        }
        prepare.Click+=async(_,_)=>{prepare.IsEnabled=false;state.Text=UiText.Get(UiStrings.PreparingNTFSCoreWaiting);await AuthorizeNtfs();Refresh();};
        check.Click+=async(_,_)=>{check.IsEnabled=false;backgroundMaintenance.Wake(BackgroundMaintenanceKind.NtfsRuntime);await RunNtfsRuntimeMaintenance();Refresh();};
        var done=new Button{Content=UiText.Get(UiStrings.BackScout),HorizontalAlignment=HorizontalAlignment.Right,MinWidth=NtfsBackButtonMinWidth,Margin=new Thickness(0,NtfsDoneTopMargin,0,0)};done.Click+=(_,_)=>BackInternalPage();panel.Children.Add(done);
        Refresh();ShowInternalPage(UiText.Get(UiStrings.IndexingCore),new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
    }
}
