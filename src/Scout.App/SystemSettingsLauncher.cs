using System;
using System.Threading.Tasks;
using System.Windows;
using Scout.Core;
using System.Linq;
using System.Net.NetworkInformation;

namespace Scout;

internal static class SystemSettingsLauncher
{
    internal static string LastNavigation { get; private set; }="none";
    static long generation;
    internal static async Task Open(string target,string? action=null,Window? owner=null)
    {
        var spec=action is null?null:SettingsFocusCatalog.For(action);
        if(action=="win:network-properties")
        {
            var adapters=await Task.Run(()=>NetworkInterface.GetAllNetworkInterfaces()
                .Where(n=>n.OperationalStatus==OperationalStatus.Up).ToArray());
            bool wifi=adapters.Any(n=>n.NetworkInterfaceType==NetworkInterfaceType.Wireless80211);
            // Use the actual internet profile when both wired and wireless are up.
            try{var profile=Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile();if(profile is not null)wifi=profile.IsWlanConnectionProfile;}catch(System.Runtime.InteropServices.COMException){}
            bool ethernet=adapters.Any(n=>n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet);
            target=wifi?"ms-settings:network-wifi":ethernet?"ms-settings:network-ethernet":"ms-settings:network-status";
            spec=wifi||ethernet?SettingsFocusCatalog.NetworkProperties(wifi):null;
        }
        if(!Uri.TryCreate(target,UriKind.Absolute,out var uri)||uri.Scheme!="ms-settings")throw new ArgumentException(UiText.TranslateLabel("Destino de Configuración inválido."));
        bool accepted=await Windows.System.Launcher.LaunchUriAsync(uri);
        if(!accepted)throw new InvalidOperationException(UiText.TranslateLabel("Windows no pudo abrir esa sección de Configuración."));
        owner?.Hide();
        long current=++generation;
        LastNavigation="page-opened";
        if(spec is null)return;
        var result=await SettingsFocusWorker.Find(spec);
        if(current!=generation)return;
        LastNavigation=result.State;
        SettingsHighlight.ShowResult(result);
    }
}
