using Microsoft.Win32;
using Scout.Core;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows;
using System;

namespace Scout;

public partial class MainWindow
{
    StatusText backdropStatus=UiStrings.BackdropNotRequested;
    bool backdropActive;
    event Action<bool,string>? BackdropChanged;
    bool backdropRefreshQueued,backdropRefreshForce,backdropInitialized,suppressAutoBackdropQueue;
    long lastBackdropAppliedTick;
    DispatcherTimer? backdropDebounceTimer;
    internal bool UseGlass=>settings.UseBackdrop;
    internal int GlassTint=>settings.BackdropTint;
    void QueueBackdropRefresh(bool force=false)
    {
        if(force)backdropRefreshForce=true;
        else if(suppressAutoBackdropQueue||(backdropInitialized&&Environment.TickCount64-lastBackdropAppliedTick<150))return;
        if(source is null||backdropRefreshQueued||exiting)return;
        backdropRefreshQueued=true;
        Dispatcher.BeginInvoke(new Action(()=>{bool forced=backdropRefreshForce;backdropRefreshForce=false;backdropRefreshQueued=false;if(!exiting)ApplyBackdrop(forced);}),System.Windows.Threading.DispatcherPriority.Render);
    }
    void QueueSystemBackdropRefresh(bool force)
    {
        if(source is null||exiting)return;
        if(force)backdropRefreshForce=true;
        if(backdropDebounceTimer is null)
        {
            backdropDebounceTimer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(90)};
            backdropDebounceTimer.Tick+=(_,_)=>
            {
                backdropDebounceTimer.Stop();
                bool forced=backdropRefreshForce;backdropRefreshForce=false;
                if(!exiting)ApplyBackdrop(forced);
            };
        }
        backdropDebounceTimer.Stop();
        backdropDebounceTimer.Start();
    }
    void ApplyBackdrop()=>ApplyBackdrop(false);
    void ApplyBackdrop(bool force)
    {
        if(source is null||Surface is null)return;
        lastBackdropAppliedTick=Environment.TickCount64;
        backdropApplications++;
        bool enabled=WindowMaterial.Apply(this,settings.UseBackdrop,settings.BackdropTint,out string reason,force);
        var tint=WindowMaterial.Tint(enabled,settings.BackdropTint);
        if(backdropInitialized&&enabled==backdropActive&&string.Equals(backdropStatus.Show(),reason,StringComparison.Ordinal)&&ReferenceEquals(Surface.Background,tint))return;
        backdropInitialized=true;
        backdropStatus=reason;
        backdropActive=enabled;
        if(!ReferenceEquals(Background,Brushes.Transparent))Background=Brushes.Transparent;
        Surface.Background=tint;
        BackdropChanged?.Invoke(enabled,backdropStatus.Show());
    }
}

public partial class MainWindow
{
    [DllImport("user32.dll",SetLastError=true)]static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);
    [DllImport("user32.dll",EntryPoint="DefWindowProcW")]static extern IntPtr FrameDefWindowProc(IntPtr window,int message,IntPtr wParam,IntPtr lParam);
    void RefreshFrame(){if(source is not null)SetWindowPos(source.Handle,IntPtr.Zero,0,0,0,0,0x0037);}
    // A full client area avoids WindowChrome's native caption/glass strip.
    // DWM still supplies the backdrop; WPF paints a single border over it.
    IntPtr FrameMessage(int message,IntPtr wParam,IntPtr lParam,ref bool handled)
    {
        if(message==0x0083){handled=true;return IntPtr.Zero;} // WM_NCCALCSIZE
        // WM_NCACTIVATE controls frame appearance, not keyboard activation (WM_ACTIVATE).
        // Keep the client-drawn acrylic frame visually active when focus moves away.
        // Do not call Activate/SetForegroundWindow: the other application keeps focus.
        if(message==0x0086&&source is not null&&WindowState!=WindowState.Minimized)
        {handled=true;return FrameDefWindowProc(source.Handle,message,UseGlass?new IntPtr(1):wParam,new IntPtr(-1));}
        if(message!=0x0084||WindowState!=WindowState.Normal||ResizeMode!=ResizeMode.CanResize)return IntPtr.Zero;
        long packed=lParam.ToInt64();var point=PointFromScreen(new Point((short)(packed&0xFFFF),(short)((packed>>16)&0xFFFF)));
        const double edge=6;bool left=point.X<edge,right=point.X>=ActualWidth-edge,top=point.Y<edge,bottom=point.Y>=ActualHeight-edge;
        int hit=top&&left?13:top&&right?14:bottom&&left?16:bottom&&right?17:left?10:right?11:top?12:bottom?15:0;
        if(hit!=0){handled=true;return new IntPtr(hit);}return IntPtr.Zero;
    }
}

/// <summary>Header and mascot drags start only after the pointer really moves.
/// DragMove enters the Windows move/size modal loop even for a plain click; on
/// Windows 11 that loop lingers (snap layouts), so repeated clicks on the mascot
/// stacked those loops and froze the window. A click without movement now never
/// enters it.</summary>
public partial class MainWindow
{
    UIElement? dragSource;Point dragOrigin;
    void BeginPendingDrag(UIElement source,MouseButtonEventArgs e)
    {
        CancelPendingDrag();
        if(!source.CaptureMouse())return;
        dragSource=source;dragOrigin=e.GetPosition(this);
        source.MouseMove+=PendingDragMove;source.MouseLeftButtonUp+=PendingDragUp;source.LostMouseCapture+=PendingDragLost;
    }
    void PendingDragMove(object sender,MouseEventArgs e)
    {
        if(dragSource is null)return;
        if(e.LeftButton!=MouseButtonState.Pressed){CancelPendingDrag();return;}
        var delta=e.GetPosition(this)-dragOrigin;
        if(Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance&&Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance)return;
        CancelPendingDrag();
        MoveScoutWindow();
    }
    void PendingDragUp(object sender,MouseButtonEventArgs e)=>CancelPendingDrag();
    void PendingDragLost(object sender,MouseEventArgs e)=>CancelPendingDrag();
    void CancelPendingDrag()
    {
        if(dragSource is not {} source)return;
        dragSource=null;
        source.MouseMove-=PendingDragMove;source.MouseLeftButtonUp-=PendingDragUp;source.LostMouseCapture-=PendingDragLost;
        if(source.IsMouseCaptured)source.ReleaseMouseCapture();
    }
}

public partial class MainWindow
{
    bool themeSubscribed;
    DispatcherTimer? themeDebounceTimer;
    (string Mode,string BrandColor,ThemeEnvironment Environment,Color WindowColor,Color WindowTextColor)? lastAppliedThemeSnapshot;
    void StopWindowRefreshTimers()
    {
        backdropDebounceTimer?.Stop();
        themeDebounceTimer?.Stop();
    }
    void ApplyTheme()=>ApplyTheme(onlyIfSystemChanged:false);
    void ApplyTheme(bool onlyIfSystemChanged)
    {
        if(!themeSubscribed)
        {
            themeSubscribed=true;SystemEvents.UserPreferenceChanged+=SystemThemeChanged;
            SystemParameters.StaticPropertyChanged+=SystemThemeParameterChanged;
            Closed+=(_,_)=>{StopWindowRefreshTimers();SystemEvents.UserPreferenceChanged-=SystemThemeChanged;SystemParameters.StaticPropertyChanged-=SystemThemeParameterChanged;};
        }
        var environment=ThemePalette.Capture();
        var snapshot=(ThemePalette.Normalize(settings.ThemeMode),settings.BrandColor,environment,SystemColors.WindowColor,SystemColors.WindowTextColor);
        if(onlyIfSystemChanged&&lastAppliedThemeSnapshot==snapshot)return;
        lastAppliedThemeSnapshot=snapshot;
        ThemePalette.Apply(Application.Current.Resources,settings.ThemeMode,settings.BrandColor,environment);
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
    void SystemThemeChanged(object sender,UserPreferenceChangedEventArgs args)
    {
        if(args.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle or UserPreferenceCategory.Accessibility or UserPreferenceCategory.Desktop)
            QueueThemeRefresh();
    }
    void SystemThemeParameterChanged(object? sender,PropertyChangedEventArgs args)
    {
        if(string.IsNullOrEmpty(args.PropertyName)||args.PropertyName is nameof(SystemParameters.HighContrast) or nameof(SystemParameters.WindowGlassColor) or nameof(SystemParameters.WindowGlassBrush))
            QueueThemeRefresh();
    }
    void QueueThemeRefresh()
    {
        if(Dispatcher.HasShutdownStarted||exiting)return;
        // Windows raises these events on different threads and in bursts after wake.
        // Coalesce onto a single short dispatcher timer so one wake doesn't repaint repeatedly.
        Dispatcher.BeginInvoke(new Action(()=>
        {
            if(exiting)return;
            if(themeDebounceTimer is null)
            {
                themeDebounceTimer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(120)};
                themeDebounceTimer.Tick+=(_,_)=>
                {
                    themeDebounceTimer.Stop();
                    if(!exiting)ApplyTheme(onlyIfSystemChanged:true);
                };
            }
            themeDebounceTimer.Stop();
            themeDebounceTimer.Start();
        }),DispatcherPriority.Background);
    }
}

public partial class MainWindow
{
    internal void ApplyUiLanguage()
    {
        UiText.Configure(settings.UILanguage);
        Language=XmlLanguage.GetLanguage(UiText.Language);
        if(tray is not null)tray.Text="Scout · "+PrimaryShortcut;
        trayMenu?.Dismiss();actionPanel?.Close();
        if(RootFilter.Items.Count>0)RootFilter.Items[0]=UiText.Get(UiStrings.SearchAllFolders);
        foreach(var item in results.Visible)item.RefreshLanguage();
        visibleResultsView?.Refresh();
        ApplyBackdrop();
        UpdateResultSelection();UpdateStatus();UpdateProgressChip();
    }
}
