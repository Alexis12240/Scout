using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32;
using Scout.Core;
using Windows.Devices.Radios;
using Windows.Networking.Connectivity;
using Windows.Networking.NetworkOperators;
using Windows.System.Power;
namespace Scout;

/// <summary>Reads and changes Windows 11 quick settings through their public interfaces:
/// radios for Wi-Fi and Bluetooth, the tethering manager for the hotspot, the
/// personalization keys for the theme and DisplaySwitch for projection. When Windows
/// refuses a change, the setting's own page opens so the user can finish there.</summary>
internal static class QuickSettings
{
    const string Personalize=@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    /// <summary>Optional test hook notified with the managed thread ID executing <see cref="ReadStateAsync"/>.</summary>
    internal static Action<int>? OnReadStateThread;

    /// <summary>Current state text for a row, or null when Scout cannot know it. Rows ask for it
    /// while the list is being built, and Windows can take hundreds of milliseconds to answer
    /// (the hotspot query is synchronous), so nothing here may run on the interface thread.</summary>
    internal static Task<string?> StateAsync(string id)=>Task.Run(()=>ReadStateAsync(id));

    static async Task<string?> ReadStateAsync(string id)
    {
        OnReadStateThread?.Invoke(Environment.CurrentManagedThreadId);
        try
        {
            return id switch
            {
                QuickToggles.Wifi=>Describe(await RadioIsOn(RadioKind.WiFi)),
                QuickToggles.Bluetooth=>Describe(await RadioIsOn(RadioKind.Bluetooth)),
                QuickToggles.Hotspot=>Describe(HotspotState()),
                QuickToggles.Theme=>UiText.Get(LightTheme()?UiStrings.QuickToggleLight:UiStrings.QuickToggleDark),
                QuickToggles.EnergySaver=>UiText.Get(PowerManager.EnergySaverStatus==EnergySaverStatus.On?UiStrings.QuickToggleOn:UiStrings.QuickToggleOff),
                _=>null
            };
        }
        catch(Exception error) when(IsWindowsRefusal(error)){return null;}
    }

    /// <summary>Changes the setting (idempotently when <paramref name="desiredState"/> or
    /// <paramref name="targetValue"/> specifies a target) and returns the text for its row.</summary>
    internal static async Task<string> ToggleAsync(
        string id,
        DesiredToggleState desiredState = DesiredToggleState.Toggle,
        string? targetValue = null)
    {
        if(QuickToggles.ProjectionArgument(id) is { } mode)
        {
            string tool=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"DisplaySwitch.exe");
            if(!File.Exists(tool))return UiText.Get(UiStrings.QuickToggleUnavailable);
            var start=new System.Diagnostics.ProcessStartInfo(tool){UseShellExecute=false,CreateNoWindow=true};start.ArgumentList.Add(mode);
            await OffWindow.Run(()=>Launcher.Start(start)?.Dispose());
            return UiText.Get(UiStrings.QuickToggleProjected);
        }
        try
        {
            switch(id)
            {
                case QuickToggles.Wifi:return await SetRadioAsync(RadioKind.WiFi,"ms-settings:network-wifi",desiredState);
                case QuickToggles.Bluetooth:return await SetRadioAsync(RadioKind.Bluetooth,"ms-settings:bluetooth",desiredState);
                case QuickToggles.Hotspot:return await SetHotspotAsync(desiredState);
                case QuickToggles.Theme:return await Task.Run(()=>SetTheme(desiredState,targetValue)); // Waits for every open window to repaint.
            }
        }
        catch(Exception error) when(IsWindowsRefusal(error))
        {
            await SystemSettingsLauncher.Open(SettingsPage(id));
            return UiText.Get(UiStrings.QuickToggleDenied);
        }
        throw new InvalidOperationException(UiText.Get(UiStrings.UnknownCommand));
    }

    static string SettingsPage(string id)=>id switch
    {
        QuickToggles.Wifi=>"ms-settings:network-wifi",QuickToggles.Bluetooth=>"ms-settings:bluetooth",
        QuickToggles.Hotspot=>"ms-settings:network-mobilehotspot",_=>"ms-settings:colors"
    };

    static string Describe(bool? on)=>UiText.Get(on is null?UiStrings.QuickToggleUnavailable:on.Value?UiStrings.QuickToggleOn:UiStrings.QuickToggleOff);

    static async Task<Radio?> FindRadio(RadioKind kind)
    {
        var radios=await Radio.GetRadiosAsync();
        return radios.FirstOrDefault(radio=>radio.Kind==kind);
    }

    static async Task<bool?> RadioIsOn(RadioKind kind)=>await FindRadio(kind) is { } radio?radio.State==RadioState.On:null;

    static async Task<string> SetRadioAsync(RadioKind kind,string page,DesiredToggleState desiredState)
    {
        if(await Radio.RequestAccessAsync()!=RadioAccessStatus.Allowed){await SystemSettingsLauncher.Open(page);return UiText.Get(UiStrings.QuickToggleDenied);}
        var radio=await FindRadio(kind);
        if(radio is null)return UiText.Get(UiStrings.QuickToggleUnavailable);
        bool currentlyOn=radio.State==RadioState.On;
        bool targetOn=desiredState switch
        {
            DesiredToggleState.On=>true,
            DesiredToggleState.Off=>false,
            _=>!currentlyOn
        };
        if(currentlyOn==targetOn)return Describe(targetOn);
        var target=targetOn?RadioState.On:RadioState.Off;
        if(await radio.SetStateAsync(target)!=RadioAccessStatus.Allowed){await SystemSettingsLauncher.Open(page);return UiText.Get(UiStrings.QuickToggleDenied);}
        return Describe(targetOn);
    }

    static NetworkOperatorTetheringManager? Tethering()
    {
        var profile=NetworkInformation.GetInternetConnectionProfile();
        if(profile is null)return null;
        return NetworkOperatorTetheringManager.GetTetheringCapabilityFromConnectionProfile(profile)==TetheringCapability.Enabled
            ?NetworkOperatorTetheringManager.CreateFromConnectionProfile(profile):null;
    }

    static bool? HotspotState()=>Tethering() is { } manager?manager.TetheringOperationalState==TetheringOperationalState.On:null;

    static async Task<string> SetHotspotAsync(DesiredToggleState desiredState)
    {
        var manager=Tethering();
        if(manager is null){await SystemSettingsLauncher.Open("ms-settings:network-mobilehotspot");return UiText.Get(UiStrings.QuickToggleDenied);}
        bool currentlyOn=manager.TetheringOperationalState==TetheringOperationalState.On;
        bool targetOn=desiredState switch
        {
            DesiredToggleState.On=>true,
            DesiredToggleState.Off=>false,
            _=>!currentlyOn
        };
        if(currentlyOn==targetOn)return Describe(targetOn);
        var result=targetOn?await manager.StartTetheringAsync():await manager.StopTetheringAsync();
        if(result.Status!=TetheringOperationStatus.Success){await SystemSettingsLauncher.Open("ms-settings:network-mobilehotspot");return UiText.Get(UiStrings.QuickToggleDenied);}
        return Describe(targetOn);
    }

    static bool LightTheme()
    {
        using var key=Registry.CurrentUser.OpenSubKey(Personalize);
        return key?.GetValue("AppsUseLightTheme") is not int value||value!=0;
    }

    /// <summary>Same keys the Windows Colors page writes; the broadcast lets the shell
    /// and running apps repaint now instead of at the next sign-in.</summary>
    static string SetTheme(DesiredToggleState desiredState,string? targetValue)
    {
        bool currentlyLight=LightTheme();
        bool targetLight=AssistantIntentResolver.ResolveDesiredLightTheme(desiredState,targetValue,currentlyLight);
        if(currentlyLight==targetLight)return UiText.Get(targetLight?UiStrings.QuickToggleLight:UiStrings.QuickToggleDark);
        using(var key=Registry.CurrentUser.CreateSubKey(Personalize))
        {
            key.SetValue("AppsUseLightTheme",targetLight?1:0,RegistryValueKind.DWord);
            key.SetValue("SystemUsesLightTheme",targetLight?1:0,RegistryValueKind.DWord);
        }
        SendMessageTimeout((IntPtr)0xFFFF,0x001A,IntPtr.Zero,"ImmersiveColorSet",0x0002,1000,out _);
        return UiText.Get(targetLight?UiStrings.QuickToggleLight:UiStrings.QuickToggleDark);
    }

    static bool IsWindowsRefusal(Exception error)=>error is UnauthorizedAccessException or COMException or InvalidOperationException
        or System.Security.SecurityException or IOException or NotSupportedException;

    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern IntPtr SendMessageTimeout(IntPtr window,uint message,IntPtr wParam,string lParam,uint flags,uint timeout,out IntPtr result);
}
