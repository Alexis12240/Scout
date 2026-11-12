using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
namespace Scout;
public partial class MainWindow
{
    bool themeSubscribed,themeRefreshQueued;
    void ApplyTheme()
    {
        if(!themeSubscribed)
        {
            themeSubscribed=true;SystemEvents.UserPreferenceChanged+=SystemThemeChanged;
            SystemParameters.StaticPropertyChanged+=SystemThemeParameterChanged;
            Closed+=(_,_)=>{SystemEvents.UserPreferenceChanged-=SystemThemeChanged;SystemParameters.StaticPropertyChanged-=SystemThemeParameterChanged;};
        }
        ThemePalette.Apply(Application.Current.Resources,settings.ThemeMode,settings.BrandColor,ThemePalette.Capture());
        ApplyWindowMaterials();
        if(browser is not null)
        {
            browser.DefaultBackgroundColor=ThemePalette.DrawingSurfaceColor;
            if(browser.CoreWebView2 is {} core)core.Profile.PreferredColorScheme=ThemePalette.IsDark?Microsoft.Web.WebView2.Core.CoreWebView2PreferredColorScheme.Dark:Microsoft.Web.WebView2.Core.CoreWebView2PreferredColorScheme.Light;
        }
    }
    void ApplyWindowMaterials()
    {
        ApplyBackdrop();
        foreach(Window window in Application.Current.Windows)if(window!=this)DialogTheme.Apply(window);
    }
    void SystemThemeChanged(object sender,UserPreferenceChangedEventArgs args)=>QueueThemeRefresh();
    void SystemThemeParameterChanged(object? sender,PropertyChangedEventArgs args)=>QueueThemeRefresh();
    void QueueThemeRefresh()
    {
        if(Dispatcher.HasShutdownStarted)return;
        // Windows raises these events on different threads. All resource and
        // material changes are owned by WPF; the queued flag is WPF-owned too.
        Dispatcher.BeginInvoke(new Action(()=>
        {
            if(exiting||themeRefreshQueued)return;themeRefreshQueued=true;
            Dispatcher.BeginInvoke(new Action(()=>{themeRefreshQueued=false;if(!exiting)ApplyTheme();}),DispatcherPriority.Background);
        }),DispatcherPriority.Background);
    }
}
