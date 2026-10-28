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
        panel.Children.Add(new TextBlock{Text="Núcleo de indexación de Scout",FontSize=19,TextWrapping=TextWrapping.Wrap});
        panel.Children.Add(new TextBlock{Text="MFT/USN forma parte del funcionamiento normal de Scout en unidades NTFS locales. Scout prepara su componente de acceso al disco y lo conecta automáticamente en cada inicio.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,14,0,14)});
        panel.Children.Add(new TextBlock{Text="Windows solicita autorización para preparar o reparar ese componente. La interfaz sigue usando permisos normales. Si falta autorización, la preparación queda pendiente y Scout lo indica; el índice guardado sigue disponible.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,14)});
        var state=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)};panel.Children.Add(state);
        var prepare=new Button{Content="Completar preparación de Scout",HorizontalAlignment=HorizontalAlignment.Left,MinWidth=220};prepare.SetResourceReference(StyleProperty,"PrimaryButton");panel.Children.Add(prepare);
        var check=new Button{Content="Comprobar conexión",HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,10,0,0)};panel.Children.Add(check);
        void Refresh()
        {
            var status=ntfsRuntime.Snapshot;
            state.Text=NtfsRuntimeSummary()+$"\nRaíces NTFS verificadas: {status.VerifiedRoots}/{status.NativeRoots} · acceso compatible: {status.CompatibleRoots}";
            if(status.AuthorizationDeclined)state.Text+="\nWindows no autorizó la preparación. Puedes completarla aquí cuando estés listo.";
            prepare.IsEnabled=!authorizingNtfs&&status.State is not (NtfsRuntimeState.Ready or NtfsRuntimeState.NoRoots or NtfsRuntimeState.Compatible);
            prepare.Content=status.State==NtfsRuntimeState.Ready?"Núcleo conectado":status.State is NtfsRuntimeState.Degraded or NtfsRuntimeState.Faulted?"Reparar componente de Scout":"Completar preparación de Scout";
            check.IsEnabled=!authorizingNtfs;
        }
        prepare.Click+=async(_,_)=>{prepare.IsEnabled=false;state.Text="Preparando el núcleo NTFS · esperando autorización de Windows…";await AuthorizeNtfs();Refresh();};
        check.Click+=async(_,_)=>{check.IsEnabled=false;backgroundMaintenance.Wake(BackgroundMaintenanceKind.NtfsRuntime);await RunNtfsRuntimeMaintenance();Refresh();};
        var done=new Button{Content="Volver a Scout",HorizontalAlignment=HorizontalAlignment.Right,MinWidth=110,Margin=new Thickness(0,20,0,0)};done.Click+=(_,_)=>BackInternalPage();panel.Children.Add(done);
        Refresh();ShowInternalPage("Núcleo de indexación",new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
    }
}
