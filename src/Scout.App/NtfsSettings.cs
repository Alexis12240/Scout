using System;
using System.Windows;
using System.Windows.Controls;
using Scout.Core;
namespace Scout;

public partial class MainWindow
{
    void ShowNtfsSettings()
    {
        // Legacy preference retained for compatibility; it no longer enables or disables NTFS.
        settings.NtfsSetupExplained=true;settings.Save();
        var panel=new StackPanel{Margin=new Thickness(18)};
        panel.Children.Add(new TextBlock{Text=UiText.Get(UiStrings.ScoutIndexingCore),FontSize=19,TextWrapping=TextWrapping.Wrap});
        panel.Children.Add(new TextBlock{Text=UiText.Get(UiStrings.MFTUSNPartNormal),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,14,0,14)});
        panel.Children.Add(new TextBlock{Text=UiText.Get(UiStrings.WindowsRequestsAuthorizationPrepare),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,14)});
        var state=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)};panel.Children.Add(state);
        var prepare=new Button{Content=UiText.Get(UiStrings.CompleteScoutSetup),HorizontalAlignment=HorizontalAlignment.Left,MinWidth=220};prepare.SetResourceReference(StyleProperty,"PrimaryButton");panel.Children.Add(prepare);
        var check=new Button{Content=UiText.Get(UiStrings.CheckConnection),HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,10,0,0)};panel.Children.Add(check);
        void Refresh()
        {
            var status=ntfsRuntime.Snapshot;
            state.Text=NtfsRuntimeSummary()+UiText.Get(UiStrings.VerifiedNTFSRootsCompatible,status.VerifiedRoots,status.NativeRoots,status.CompatibleRoots);
            if(status.AuthorizationDeclined)state.Text+=UiText.Get(UiStrings.WindowsDidNotAuthorize);
            prepare.IsEnabled=!authorizingNtfs&&status.State is not (NtfsRuntimeState.Ready or NtfsRuntimeState.NoRoots or NtfsRuntimeState.Compatible);
            prepare.Content=status.State==NtfsRuntimeState.Ready?UiText.Get(UiStrings.CoreConnected):status.State is NtfsRuntimeState.Degraded or NtfsRuntimeState.Faulted?UiText.Get(UiStrings.RepairScoutComponent):UiText.Get(UiStrings.CompleteScoutSetup);
            check.IsEnabled=!authorizingNtfs;
        }
        prepare.Click+=async(_,_)=>{prepare.IsEnabled=false;state.Text=UiText.Get(UiStrings.PreparingNTFSCoreWaiting);await AuthorizeNtfs();Refresh();};
        check.Click+=async(_,_)=>{check.IsEnabled=false;backgroundMaintenance.Wake(BackgroundMaintenanceKind.NtfsRuntime);await RunNtfsRuntimeMaintenance();Refresh();};
        var done=new Button{Content=UiText.Get(UiStrings.BackScout),HorizontalAlignment=HorizontalAlignment.Right,MinWidth=110,Margin=new Thickness(0,20,0,0)};done.Click+=(_,_)=>BackInternalPage();panel.Children.Add(done);
        Refresh();ShowInternalPage(UiText.Get(UiStrings.IndexingCore),new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
    }
}
