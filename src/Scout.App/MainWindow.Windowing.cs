using Microsoft.Win32;
using Scout.Core;
using Scout.Glass;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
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
    internal bool UseGlass=>settings.UseBackdrop;
    internal int GlassTint=>settings.BackdropTint;

    LiquidBackdropCapture? liquidBackdrop;
    IDisposable? liquidReliefAttachment;
    IDisposable? liquidShineAttachment;
    IDisposable? resultsReliefAttachment;
    IDisposable? resultsShineAttachment;
    IDisposable? resultsScrollFadeAttachment;
    bool liquidGlassInitialized;

    bool windowDragging;

    void InitializeLiquidGlassShell()
    {
        if(liquidGlassInitialized||exiting||Surface is null)return;
        liquidGlassInitialized=true;

        AttachRoundedClip(BarLensMask,LiquidIslandMotion.BarCornerRadius);
        AttachRoundedClip(ResultsLensMask,LiquidIslandMotion.PanelCornerRadius);

        if(LiquidPolishLayer is not null)LiquidPolishLayer.Background=LiquidBrushes.CreatePolish();
        if(ResultsPolishLayer is not null)ResultsPolishLayer.Background=LiquidBrushes.CreatePolish();

        AttachCursorShineHandlers();

        LiquidRelief.IsMotionActive=()=>IslandsInMotion||windowDragging;
        if(LiquidReliefLayer is not null)
            liquidReliefAttachment=LiquidRelief.Attach(LiquidReliefLayer,cornerRadius:LiquidIslandMotion.BarCornerRadius,opacity:0.72);
        if(ResultsReliefLayer is not null)
            resultsReliefAttachment=LiquidRelief.Attach(ResultsReliefLayer,cornerRadius:LiquidIslandMotion.PanelCornerRadius,opacity:0.72);

        if(LiquidBackdropLens is not null)
        {
            liquidBackdrop=new LiquidBackdropCapture(this);
            liquidBackdrop.DragStateChanged+=OnLiquidBackdropDragStateChanged;
            liquidBackdrop.SceneChanged+=OnGlassSceneChanged;
            liquidBackdrop.AttachSurface(LiquidBackdropLens,isPrimary:true);
            if(ResultsBackdropLens is not null)liquidBackdrop.AttachSurface(ResultsBackdropLens,isPrimary:false);
            if(NowPlayingStrip?.BackdropLensBorder is {} npLens)liquidBackdrop.AttachSurface(npLens,isPrimary:false);
        }

        if(WindowDragHandle is not null)
        {
            WindowDragHandle.MouseEnter+=OnDragHandleMouseEnter;
            WindowDragHandle.MouseLeave+=OnDragHandleMouseLeave;
        }

        if(NowPlayingStrip is not null)
        {
            NowPlayingStrip.MotionRequested+=OnPlayerMotionRequested;
        }

        ApplyLiquidRefractionState();
    }

    static void AttachRoundedClip(FrameworkElement? element,double cornerRadius)
    {
        if(element is null)return;
        void UpdateClip()
        {
            if(element.ActualWidth<=0||element.ActualHeight<=0)return;
            var clip=new RectangleGeometry(new Rect(0,0,element.ActualWidth,element.ActualHeight),cornerRadius,cornerRadius);
            clip.Freeze();
            element.Clip=clip;
        }
        element.SizeChanged+=(_,_)=>UpdateClip();
        UpdateClip();
    }

    void OnDragHandleMouseEnter(object sender,MouseEventArgs e)=>liquidBackdrop?.PrimeDragTiles();
    void OnDragHandleMouseLeave(object sender,MouseEventArgs e){if(dragSource is null)liquidBackdrop?.EndDrag();}

    void AttachCursorShineHandlers()
    {
        if(liquidShineAttachment is null&&LiquidShineLayer is not null&&BarIsland is not null)
            liquidShineAttachment=LiquidBrushes.AttachCursorShine(BarIsland,LiquidShineLayer,x=>{if(liquidBackdrop is not null)liquidBackdrop.LightX=x;});
        if(resultsShineAttachment is null&&ResultsShineLayer is not null&&ResultsIsland is not null)
            resultsShineAttachment=LiquidBrushes.AttachCursorShine(ResultsIsland,ResultsShineLayer,x=>{if(liquidBackdrop is not null)liquidBackdrop.LightX=x;});
    }

    void DetachCursorShineHandlers()
    {
        liquidShineAttachment?.Dispose();liquidShineAttachment=null;
        resultsShineAttachment?.Dispose();resultsShineAttachment=null;
    }

    void OnLiquidBackdropDragStateChanged(bool dragging)
    {
        if(windowDragging==dragging)return;
        windowDragging=dragging;
        if(dragging)
        {
            DetachCursorShineHandlers();
            return;
        }

        if(!exiting&&liquidGlassInitialized)
        {
            AttachCursorShineHandlers();
        }
    }

    void OnGlassSceneChanged()=>Fusion.RefreshScene(liquidBackdrop);

    // One clock moves every island, so the player and the results can part, merge or reverse in the same frame.
    IslandFrameClock islandClock;
    bool islandsTicking,islandsFused;
    bool playerMoving,panelMoving,panelOpening;
    double playerProgress,panelProgress=1.0;
    double playerClosing,panelClosing; // 0: shape of an island leaving. 1: shape of one returning. In between after a change of mind.
    double ownGlass=1.0; // 1: each island draws its own glass. 0: the fusion draws all of them.
    Action? resultsCollapseCompleted;
    readonly RectangleGeometry resultsRevealClip=new();
    bool resultsRevealFolding=>panelMoving&&!panelOpening;
    internal bool IslandsInMotion=>islandsTicking;

    void OnPlayerMotionRequested()
    {
        if(exiting)return;
        if(!LiquidSpring.MotionEnabled)
        {
            playerMoving=false;
            FitCompactHeight();
            liquidBackdrop?.UpdateCrops();
            return;
        }
        playerMoving=true;
        playerProgress=NowPlayingStrip.ExpandProgress;
        if(playerProgress is <=0.001 or >=1.0)playerClosing=NowPlayingStrip.IsExpanded?0.0:1.0;
        FitCompactHeight();
        StartIslandMotion();
    }

    void FitCompactHeight()
    {
        if(!compact||actionPanelOpen||resultsRevealFolding)return;
        double targetHeight=ComputeCompactWindowHeight();
        if(Math.Abs(Height-targetHeight)<=0.5)return;
        MinHeight=Math.Min(CompactHeight,targetHeight);
        Height=targetHeight;
    }

    void BeginResultsIslandReveal()
    {
        if(ResultsIsland is null||exiting)return;
        resultsCollapseCompleted=null;
        if(!LiquidSpring.MotionEnabled){StopResultsIslandReveal();return;}
        if(!panelMoving)panelProgress=panelClosing=0.0;
        panelMoving=panelOpening=true;
        StartIslandMotion();
    }

    void BeginResultsIslandCollapse(Action onCompleted)
    {
        if(ResultsIsland is null||exiting||!LiquidSpring.MotionEnabled)
        {
            StopResultsIslandReveal();
            onCompleted();
            return;
        }
        resultsCollapseCompleted=onCompleted;
        if(!panelMoving)panelProgress=panelClosing=1.0;
        panelMoving=true;panelOpening=false;
        StartIslandMotion();
    }

    void StopResultsIslandReveal()
    {
        panelMoving=false;
        panelProgress=1.0;
        resultsCollapseCompleted=null;
        if(ResultsIsland is null)return;
        ResultsIsland.Clip=null;
        ResultsIsland.ClipToBounds=true;
        ResultsSurface.Opacity=1.0;
        if(!islandsTicking)ResultsGlass.Opacity=ResultsShadow.Opacity=1.0;
    }

    void StartIslandMotion()
    {
        if(!islandsTicking)
        {
            islandsTicking=true;
            islandsFused=Fusion.Prepare();
            islandClock.Reset();
            CompositionTarget.Rendering+=OnIslandTick;
            IslandsGrid.LayoutUpdated+=OnIslandLayout;
        }
        DrawIslands();
    }

    void StopIslandMotion()
    {
        if(!islandsTicking)return;
        islandsTicking=false;
        CompositionTarget.Rendering-=OnIslandTick;
        IslandsGrid.LayoutUpdated-=OnIslandLayout;
        ownGlass=1.0;
        Fusion.Hide();
        BarGlass.Opacity=ResultsGlass.Opacity=ResultsShadow.Opacity=1.0;
        NowPlayingStrip?.SetGlassOpacity(1.0);
        liquidBackdrop?.UpdateCrops();
    }

    // The first frame of a panel is measured after it was asked to move; draw it where it really is.
    void OnIslandLayout(object? sender,EventArgs e)=>DrawIslands();

    void OnIslandTick(object? sender,EventArgs e)
    {
        double dt=islandClock.Advance(e);
        if(dt==0)return;
        // Nobody can see a hidden window move: finish at once so its layout is right when it returns.
        if(exiting||!IsVisible||!LiquidSpring.MotionEnabled)dt=10.0;
        const double changeOfMind=0.12;
        playerClosing=LiquidSpring.Sat(playerClosing+(NowPlayingStrip?.IsExpanded==true?-dt:dt)/changeOfMind);
        panelClosing=LiquidSpring.Sat(panelClosing+(panelOpening?-dt:dt)/changeOfMind);
        if(playerMoving&&NowPlayingStrip is {} strip)
        {
            double t=LiquidSpring.Sat(strip.ExpandProgress+(strip.IsExpanded?dt/LiquidIslandMotion.PlayerOpenSeconds:-dt/LiquidIslandMotion.PlayerCloseSeconds));
            if(t==(strip.IsExpanded?1.0:0.0))
            {
                playerMoving=false;
                strip.ShowProgress(t,IslandPose.None,0.0);
                FitCompactHeight();
            }
            else playerProgress=t;
        }
        if(panelMoving)
        {
            panelProgress=LiquidSpring.Sat(panelProgress+(panelOpening?dt/LiquidIslandMotion.PanelOpenSeconds:-dt/LiquidIslandMotion.PanelCloseSeconds));
            if(panelProgress==(panelOpening?1.0:0.0))
            {
                var done=resultsCollapseCompleted;
                StopResultsIslandReveal();
                done?.Invoke();
            }
        }
        ownGlass=LiquidSpring.Sat(ownGlass+(playerMoving||panelMoving?-dt/0.05:dt/0.12));
        if(!playerMoving&&!panelMoving&&ownGlass>=1.0){DrawIslands();StopIslandMotion();return;}
        DrawIslands();
    }

    void DrawIslands()
    {
        if(!islandsTicking||BarIsland is null||NowPlayingStrip is null||BarIsland.ActualWidth<2)return;
        double width=BarIsland.ActualWidth,upperBottom=BarIsland.ActualHeight,upperWidth=width;
        var bar=IslandPose.Rest(new Rect(0,0,width,upperBottom),LiquidIslandMotion.BarCornerRadius);
        var player=IslandPose.None;
        double push=0.0;
        if(NowPlayingStrip.Visibility==Visibility.Visible)
        {
            var rest=new Rect((width-NowPlayingBar.BarWidth)*0.5,upperBottom+NowPlayingBar.IslandGap,NowPlayingBar.BarWidth,NowPlayingBar.BarHeight);
            player=playerMoving?LiquidIslandMotion.Player(Math.Max(0.0001,playerProgress),rest,playerClosing):IslandPose.Rest(rest,LiquidIslandMotion.PlayerCornerRadius);
            if(playerMoving)
            {
                NowPlayingStrip.ShowProgress(Math.Clamp(playerProgress,0.0001,0.9999),player,rest.Top);
                // The player pushes the results down on its way out and lets them rise again on its way in.
                push=Math.Clamp(player.Box.Bottom-rest.Bottom,-(NowPlayingBar.BarHeight+NowPlayingBar.IslandGap),NowPlayingBar.IslandGap);
            }
            upperBottom=rest.Bottom+push;
            upperWidth=player.Box.Width;
        }
        if(ResultsShift.Y!=push)ResultsShift.Y=push;
        var panel=IslandPose.None;
        if(ResultsIsland.Visibility==Visibility.Visible&&ResultsIsland.ActualHeight>1)
        {
            var rest=new Rect(0,upperBottom+LiquidIslandMotion.Gap,ResultsIsland.ActualWidth,ResultsIsland.ActualHeight);
            panel=panelMoving?LiquidIslandMotion.Panel(panelProgress,rest,upperWidth,panelClosing):IslandPose.Rest(rest,LiquidIslandMotion.PanelCornerRadius);
            if(panelMoving)
            {
                resultsRevealClip.Rect=panel.Visible?new Rect(panel.Box.X,panel.Box.Y-rest.Y,panel.Box.Width,panel.Box.Height):new Rect();
                resultsRevealClip.RadiusX=resultsRevealClip.RadiusY=panel.Radius;
                if(!ReferenceEquals(ResultsIsland.Clip,resultsRevealClip))
                {
                    // With both clips WPF intersects two geometries again for every element it measures or reports.
                    ResultsIsland.ClipToBounds=false;
                    ResultsIsland.Clip=resultsRevealClip;
                }
                ResultsSurface.Opacity=panel.Content;
            }
        }
        double own=islandsFused?ownGlass:1.0;
        BarGlass.Opacity=own;
        NowPlayingStrip.SetGlassOpacity(playerMoving?islandsFused?0.0:player.Content:own);
        ResultsGlass.Opacity=ResultsShadow.Opacity=panelMoving?islandsFused?0.0:panel.Content:own;
        if(islandsFused)
        {
            Fusion.SetTints(BarTint.Background,NowPlayingStrip.GlassTint.Background,ResultsTint.Background,LiquidPolishLayer.Background);
            Fusion.Render(liquidBackdrop,bar,player,panel,LiquidReliefLayer.Opacity);
        }
        liquidBackdrop?.UpdateCrops();
    }

    readonly record struct LiquidRefractionSnapshot(
        bool HighContrast,
        bool IsDark,
        int BackdropTint,
        int Intensity,
        bool LiquidRefraction,
        int GlassRelief,
        bool UseBackdrop,
        bool FrostFromDesktop,
        bool HasBackdropCapture);

    readonly record struct BackdropSnapshot(
        bool UseBackdrop,
        bool LiquidRefraction,
        int Intensity,
        int BackdropTint,
        bool IsDark,
        bool HighContrast,
        string ThemeMode,
        int GlassRelief,
        bool FrostFromDesktop,
        bool HasBackdropCapture);

    LiquidRefractionSnapshot? lastLiquidRefractionSnapshot;
    BackdropSnapshot? lastBackdropSnapshot;

    void ApplyLiquidRefractionState(bool force=false)
    {
        if(Surface is null)return;

        bool highContrast=LiquidBrushes.IsHighContrast;
        int tint=Math.Clamp(settings.BackdropTint,0,100);
        int intensity=Math.Clamp(settings.LiquidGlassIntensity,0,100);
        int relief=Math.Clamp(settings.GlassRelief,0,100);
        settings.LiquidGlassIntensity=intensity;
        settings.LiquidRefraction=intensity>=15;
        bool isDark=LiquidBrushes.IsDark;
        var snapshot=new LiquidRefractionSnapshot(
            highContrast,
            isDark,
            tint,
            intensity,
            settings.LiquidRefraction,
            relief,
            settings.UseBackdrop,
            settings.FrostFromDesktop,
            liquidBackdrop is not null);
        if(!force&&lastLiquidRefractionSnapshot==snapshot)return;
        lastLiquidRefractionSnapshot=snapshot;

        LiquidBrushes.ActiveBackdropTint=tint;
        Brush hcSurface=Application.Current?.TryFindResource("SurfaceBrush") as Brush??LiquidBrushes.CreateTint(isDark,tint);
        var barTint=highContrast?hcSurface:LiquidBrushes.CreateTint(isDark,tint);
        var panelTint=highContrast?hcSurface:LiquidBrushes.CreatePanelTint(isDark,tint);
        var glassBorder=LiquidBrushes.CreateGlassBorder();
        var polish=LiquidBrushes.CreatePolish();
        var borderThickness=highContrast?new Thickness(1):new Thickness(0);

        if(!highContrast&&intensity<15&&!settings.FrostFromDesktop)
        {
            barTint=panelTint=LiquidBrushes.CreateFrost(isDark);
        }
        BarTint.Background=barTint;
        Surface.BorderThickness=borderThickness;
        Surface.BorderBrush=glassBorder;
        if(LiquidPolishLayer is not null)LiquidPolishLayer.Background=polish;

        if(ResultsSurface is not null)
        {
            ResultsTint.Background=panelTint;
            ResultsSurface.BorderThickness=borderThickness;
            ResultsSurface.BorderBrush=glassBorder;
        }
        if(ResultsPolishLayer is not null)ResultsPolishLayer.Background=polish;
        NowPlayingStrip?.RefreshTheme();

        double edgeDepth=relief/100.0;
        if(liquidBackdrop!=null)liquidBackdrop.Relief=edgeDepth;
        double edgeOpacity=highContrast?0:LiquidRelief.MaxOpacity*edgeDepth;
        LiquidReliefLayer.Opacity=ResultsReliefLayer.Opacity=edgeOpacity;
        NowPlayingStrip?.SetEdgeOpacity(edgeOpacity);
        bool wantRefraction=(intensity>=15||settings.FrostFromDesktop&&settings.UseBackdrop)&&!highContrast;
        if(wantRefraction&&liquidBackdrop is not null&&LiquidBackdropLens is not null)
        {
            liquidBackdrop.Power=intensity>=15?intensity:0;
            LiquidBackdropLens.Visibility=Visibility.Visible;
            if(ResultsBackdropLens is not null)ResultsBackdropLens.Visibility=Visibility.Visible;
            NowPlayingStrip?.SetBackdropLensVisible(true);
            liquidBackdrop.SetEnabled(true);
        }
        else
        {
            liquidBackdrop?.SetEnabled(false);
            if(LiquidBackdropLens is not null)LiquidBackdropLens.Visibility=Visibility.Collapsed;
            if(ResultsBackdropLens is not null)ResultsBackdropLens.Visibility=Visibility.Collapsed;
            NowPlayingStrip?.SetBackdropLensVisible(false);
        }
    }

    void DisposeLiquidGlassShell()
    {
        lastLiquidRefractionSnapshot=null;
        lastBackdropSnapshot=null;
        LiquidRelief.IsMotionActive=null;
        StopResultsIslandReveal();
        StopIslandMotion();
        if(WindowDragHandle is not null)
        {
            WindowDragHandle.MouseEnter-=OnDragHandleMouseEnter;
            WindowDragHandle.MouseLeave-=OnDragHandleMouseLeave;
        }
        if(NowPlayingStrip is not null)
        {
            NowPlayingStrip.MotionRequested-=OnPlayerMotionRequested;
        }
        windowDragging=false;
        if(liquidBackdrop is not null)
        {
            liquidBackdrop.SceneChanged-=OnGlassSceneChanged;
            liquidBackdrop.DragStateChanged-=OnLiquidBackdropDragStateChanged;
            liquidBackdrop.Dispose();
            liquidBackdrop=null;
        }
        liquidReliefAttachment?.Dispose();liquidReliefAttachment=null;
        DetachCursorShineHandlers();
        resultsReliefAttachment?.Dispose();resultsReliefAttachment=null;
        resultsScrollFadeAttachment?.Dispose();resultsScrollFadeAttachment=null;
    }

    void QueueBackdropRefresh(bool force=false)
    {
        if(force)backdropRefreshForce=true;
        else if(suppressAutoBackdropQueue||IslandsInMotion||(backdropInitialized&&Environment.TickCount64-lastBackdropAppliedTick<150))return;
        if(source is null||backdropRefreshQueued||exiting)return;
        backdropRefreshQueued=true;
        Dispatcher.BeginInvoke(new Action(()=>{bool forced=backdropRefreshForce;backdropRefreshForce=false;backdropRefreshQueued=false;if(!exiting)ApplyBackdrop(forced);}),System.Windows.Threading.DispatcherPriority.Render);
    }
    // WM_SETTINGCHANGE and UserPreferenceChanged usually describe the same
    // transition. Let one dispatcher pass update both the DWM surface and tint.
    bool systemBackdropPending,systemBackdropForce;
    void QueueSystemBackdropRefresh(bool force)
    {
        if(source is null||exiting)return;
        systemBackdropPending=true;
        systemBackdropForce|=force;
        QueueThemeRefresh();
    }
    void ApplyBackdrop()=>ApplyBackdrop(false);
    void ApplyBackdrop(bool force)
    {
        if(source is null||Surface is null)return;
        int tint=Math.Clamp(settings.BackdropTint,0,100);
        int intensity=Math.Clamp(settings.LiquidGlassIntensity,0,100);
        int relief=Math.Clamp(settings.GlassRelief,0,100);
        var snapshot=new BackdropSnapshot(
            settings.UseBackdrop,
            intensity>=15,
            intensity,
            tint,
            LiquidBrushes.IsDark,
            LiquidBrushes.IsHighContrast,
            ThemePalette.Normalize(settings.ThemeMode),
            relief,
            settings.FrostFromDesktop,
            liquidBackdrop is not null);
        if(!force&&backdropInitialized&&lastBackdropSnapshot==snapshot)
        {
            ApplyLiquidRefractionState(force:false);
            return;
        }
        lastBackdropSnapshot=snapshot;
        lastBackdropAppliedTick=Environment.TickCount64;
        backdropApplications++;
        bool enabled=WindowMaterial.Apply(this,settings.UseBackdrop,settings.BackdropTint,out string reason,force);
        backdropInitialized=true;
        backdropStatus=reason;
        backdropActive=enabled;
        if(!ReferenceEquals(Background,Brushes.Transparent))Background=Brushes.Transparent;
        ApplyLiquidRefractionState(force);
        BackdropChanged?.Invoke(enabled,backdropStatus.Show());
    }
}

public partial class MainWindow
{
    [DllImport("user32.dll",SetLastError=true)]static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);
    [DllImport("user32.dll",EntryPoint="DefWindowProcW")]static extern IntPtr FrameDefWindowProc(IntPtr window,int message,IntPtr wParam,IntPtr lParam);
    void RefreshFrame(){if(!AllowsTransparency&&source is not null)SetWindowPos(source.Handle,IntPtr.Zero,0,0,0,0,0x0037);}
    // Layered AllowsTransparency=True windows have no DWM non-client frame; only non-layered
    // windows intercept WM_NCCALCSIZE / WM_NCACTIVATE / WM_NCHITTEST for custom DWM Acrylic.
    IntPtr FrameMessage(int message,IntPtr wParam,IntPtr lParam,ref bool handled)
    {
        if(AllowsTransparency)return IntPtr.Zero;
        if(message==0x0083){handled=true;return IntPtr.Zero;} // WM_NCCALCSIZE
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
    UIElement? dragSource;Point dragOrigin;Action? dragClickAction;NativePoint? dragPress;
    void BeginPendingDrag(UIElement source,MouseButtonEventArgs e,Action? onCleanClick=null)
    {
        CancelPendingDrag();
        if(!source.CaptureMouse())return;
        dragPress=GetCursorPos(out var press)?press:null;
        dragSource=source;dragOrigin=e.GetPosition(this);dragClickAction=onCleanClick;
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
        dragPress=null;
    }
    void PendingDragUp(object sender,MouseButtonEventArgs e)
    {
        var clickAction=dragClickAction;
        var delta=e.GetPosition(this)-dragOrigin;
        CancelPendingDrag();
        if(clickAction is not null&&delta.Length<4.0)clickAction();
    }
    void PendingDragLost(object sender,MouseEventArgs e)=>CancelPendingDrag();
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]static extern bool GetCursorPos(out NativePoint point);
    [DllImport("dwmapi.dll")]static extern int DwmFlush();
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]static extern bool GetWindowRect(IntPtr window,out NativeBounds bounds);
    [StructLayout(LayoutKind.Sequential)]struct NativePoint{public int X,Y;}
    [StructLayout(LayoutKind.Sequential)]struct NativeBounds{public int Left,Top,Right,Bottom;}

    /// <summary>Moves the window once per screen refresh, together with the glass crop, until the button is released.
    /// The system move loop moves it on every pointer message instead, so the window and the picture inside it land in
    /// different frames and the background seems to slip.
    /// The pace comes from the compositor and not from <see cref="CompositionTarget.Rendering"/>: after a frame WPF waits for
    /// the next refresh with a window timer, which Windows rounds up to 15.6 ms, so a drag ran at 64 Hz on any screen.</summary>
    void DragWithFrames()
    {
        if(source is null||!GetCursorPos(out var start)||!GetWindowRect(source.Handle,out var origin)||!Mouse.Capture(this))return;
        // The pointer may already be far from where it was pressed; the window catches up instead of trailing behind it.
        if(dragPress is {} press)start=press;
        var loop=new DispatcherFrame();
        int x=origin.Left,y=origin.Top,nextX=x,nextY=y;
        void Move()
        {
            if(nextX==x&&nextY==y)return;
            x=nextX;y=nextY;
            // NOSIZE|NOZORDER|NOACTIVATE. Do not add NOSENDCHANGING: on that notice WPF waits until the frame it has drawn is
            // finished, and that wait is what keeps the window and the desktop inside it in step.
            SetWindowPos(source.Handle,IntPtr.Zero,x,y,0,0,0x0015);
        }
        bool stopped=false,pending=false;
        void Track()
        {
            Volatile.Write(ref pending,false);
            if(!loop.Continue)return;
            if(exiting||Mouse.LeftButton!=MouseButtonState.Pressed||!ReferenceEquals(Mouse.Captured,this)){loop.Continue=false;return;}
            // To the place the previous frame was drawn for. It also ends WPF's wait, so what is drawn next goes out at once.
            Move();
            if(GetCursorPos(out var now)){nextX=origin.Left+now.X-start.X;nextY=origin.Top+now.Y-start.Y;}
            liquidBackdrop?.DrawAhead(nextX-x,nextY-y);
        }
        var pace=new Thread(()=>
        {
            while(!Volatile.Read(ref stopped))
            {
                if(DwmFlush()<0)Thread.Sleep(7);
                if(Volatile.Read(ref pending)||Dispatcher.HasShutdownStarted)continue;
                Volatile.Write(ref pending,true);
                Dispatcher.BeginInvoke(DispatcherPriority.Render,Track);
            }
        }){IsBackground=true,Name="scout-drag",Priority=ThreadPriority.AboveNormal};
        pace.Start();
        try{Dispatcher.PushFrame(loop);}
        finally
        {
            Volatile.Write(ref stopped,true);
            Move();
            liquidBackdrop?.DrawAhead(0,0);
            if(ReferenceEquals(Mouse.Captured,this))Mouse.Capture(null);
        }
    }
    void CancelPendingDrag()
    {
        if(dragSource is not {} source)return;
        dragSource=null;dragClickAction=null;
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
        systemBackdropPending=systemBackdropForce=false;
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
        bool refreshDwm=systemBackdropPending;
        bool forceDwm=systemBackdropForce;
        systemBackdropPending=systemBackdropForce=false;
        if(onlyIfSystemChanged&&lastAppliedThemeSnapshot==snapshot)
        {
            if(refreshDwm)ApplyBackdrop(forceDwm);
            return;
        }
        bool wasDark=ThemePalette.IsDark;
        bool animate=lastAppliedThemeSnapshot.HasValue&&IsVisible&&ScoutMotion.Enabled&&!ThemePalette.HighContrast&&!environment.HighContrast;
        var previousBar=BarTint.Background;
        var previousPanel=ResultsTint.Background;
        var previousPlayer=NowPlayingStrip?.GlassTint.Background;
        lastAppliedThemeSnapshot=snapshot;
        ThemePalette.Apply(Application.Current.Resources,settings.ThemeMode,settings.BrandColor,environment,animate);
        ApplyWindowMaterials(forceDwm);
        if(animate&&wasDark!=ThemePalette.IsDark)
        {
            BlendGlass(BarTint,previousBar);
            BlendGlass(ResultsTint,previousPanel);
            if(NowPlayingStrip is not null)BlendGlass(NowPlayingStrip.GlassTint,previousPlayer);
        }
        if(browser is not null)
        {
            browser.DefaultBackgroundColor=ThemePalette.DrawingSurfaceColor;
            if(browser.CoreWebView2 is {} core)core.Profile.PreferredColorScheme=ThemePalette.IsDark?Microsoft.Web.WebView2.Core.CoreWebView2PreferredColorScheme.Dark:Microsoft.Web.WebView2.Core.CoreWebView2PreferredColorScheme.Light;
        }
    }
    static void BlendGlass(Border layer,Brush? previous)
    {
        if(!layer.IsVisible||previous is not LinearGradientBrush from||layer.Background is not LinearGradientBrush target
            ||from.GradientStops.Count!=target.GradientStops.Count)return;
        var blend=target.Clone();
        var ease=new CubicEase{EasingMode=EasingMode.EaseInOut};
        for(int i=0;i<blend.GradientStops.Count;i++)
        {
            var stop=blend.GradientStops[i];
            var transition=new ColorAnimation(from.GradientStops[i].Color,stop.Color,TimeSpan.FromMilliseconds(195+i*14))
                {EasingFunction=ease,FillBehavior=FillBehavior.Stop};
            stop.BeginAnimation(GradientStop.ColorProperty,transition);
        }
        layer.Background=blend;
    }
    void ApplyWindowMaterials(bool force=false)
    {
        ApplyBackdrop(force);
        foreach(Window window in Application.Current.Windows)if(window!=this&&window is not HwndOverlayWindow)DialogTheme.Apply(window);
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
    int themeRefreshPending;
    void QueueThemeRefresh()
    {
        if(Dispatcher.HasShutdownStarted||exiting)return;
        if(System.Threading.Interlocked.Exchange(ref themeRefreshPending,1)!=0)return;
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
                    System.Threading.Interlocked.Exchange(ref themeRefreshPending,0);
                    if(!exiting)ApplyTheme(onlyIfSystemChanged:true);
                };
            }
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
