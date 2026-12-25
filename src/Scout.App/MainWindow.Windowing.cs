using Microsoft.Win32;
using Scout.Core;
using Scout.Glass;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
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
    IDisposable? resultsScrollFadeAttachment;
    bool glassLive;
    bool liquidGlassInitialized;

    bool windowDragging;

    void InitializeLiquidGlassShell()
    {
        if(liquidGlassInitialized||exiting||Surface is null)return;
        liquidGlassInitialized=true;

        AttachRoundedClip(BarLensMask,LiquidIslandMotion.BarCornerRadius);
        AttachRoundedClip(ResultsLensMask,LiquidIslandMotion.PanelCornerRadius);

        BarGlow.Allowed=()=>glassLive&&!windowDragging;
        LiquidPress.Register();

        LiquidRelief.IsMotionActive=()=>IslandsInMotion||windowDragging;

        if(LiquidBackdropLens is not null)
        {
            liquidBackdrop=new LiquidBackdropCapture(this);
            liquidBackdrop.DragStateChanged+=OnLiquidBackdropDragStateChanged;
            liquidBackdrop.SceneChanged+=OnGlassSceneChanged;
            liquidBackdrop.StateChanged+=OnGlassStateChanged;
            AttachLegibility(liquidBackdrop);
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

    void OnLiquidBackdropDragStateChanged(bool dragging)
    {
        if(windowDragging==dragging)return;
        windowDragging=dragging;
        if(dragging)BarGlow.Cancel();
        else if(queryBusy&&!exiting)BarGlow.SetSearching(true);
    }

    void OnGlassSceneChanged()=>Fusion.RefreshScene(liquidBackdrop);
    void OnGlassStateChanged(object? sender,EventArgs e)=>widgetsPanel?.FollowCapture();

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
            Fusion.SetTints(BarTint.Background,NowPlayingStrip.GlassTint.Background,ResultsTint.Background);
            Fusion.Render(liquidBackdrop,bar,player,panel,barBlur,LiquidBackdropCapture.PanelBlur,BarRim.Opacity);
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
        bool HasBackdropCapture,
        bool Transparency);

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

    /// <summary>Relief setting at which the edge looks as designed.</summary>
    const int DesignedRelief=72;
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
        bool transparency=WindowMaterial.TransparencyEnabled;
        var snapshot=new LiquidRefractionSnapshot(
            highContrast,
            isDark,
            tint,
            intensity,
            settings.LiquidRefraction,
            relief,
            settings.UseBackdrop,
            settings.FrostFromDesktop,
            liquidBackdrop is not null,
            transparency);
        if(!force&&lastLiquidRefractionSnapshot==snapshot)return;
        lastLiquidRefractionSnapshot=snapshot;

        LiquidBrushes.ActiveBackdropTint=tint;
        var barTint=LiquidBrushes.CreateBarGlass(tint);
        var panelTint=LiquidBrushes.CreatePanelGlass(tint);
        var glassBorder=LiquidBrushes.CreateGlassBorder();
        var borderThickness=highContrast?new Thickness(1):new Thickness(0);

        // With Windows' "Transparency effects" off the glass turns to frost and nothing behind it is read.
        bool frosted=!highContrast&&(!transparency||intensity<15&&!settings.FrostFromDesktop);
        if(frosted)
        {
            barTint=panelTint=LiquidBrushes.CreateFrost(isDark);
        }
        BarTint.Background=barTint;
        Surface.BorderThickness=borderThickness;
        Surface.BorderBrush=glassBorder;

        if(ResultsSurface is not null)
        {
            ResultsTint.Background=panelTint;
            ResultsSurface.BorderThickness=borderThickness;
            ResultsSurface.BorderBrush=glassBorder;
        }
        NowPlayingStrip?.RefreshTheme();
        if(frosted&&NowPlayingStrip is not null)NowPlayingStrip.GlassTint.Background=panelTint;
        SetLegibilityBaselines(adapt:!highContrast&&!frosted,isDark,barTint,panelTint);

        double edge=highContrast?0.0:Math.Min(1.0,relief/(double)DesignedRelief);
        BarRim.Show(edge);
        ResultsRim.Show(edge);
        NowPlayingStrip?.ShowEdge(edge);
        bool wantRefraction=(intensity>=15||settings.FrostFromDesktop&&settings.UseBackdrop)&&!highContrast&&transparency;
        glassLive=wantRefraction;
        if(!glassLive)BarGlow.Cancel();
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
        RefreshWidgetsGlass();
    }

    void DisposeLiquidGlassShell()
    {
        widgetsPanel?.Leave(atOnce:true);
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
            liquidBackdrop.StateChanged-=OnGlassStateChanged;
            DetachLegibility(liquidBackdrop);
            liquidBackdrop.DragStateChanged-=OnLiquidBackdropDragStateChanged;
            liquidBackdrop.Dispose();
            liquidBackdrop=null;
        }
        StopBarBlur();
        BarGlow.Cancel();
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
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]static extern bool GetWindowRect(IntPtr window,out NativeBounds bounds);
    [StructLayout(LayoutKind.Sequential)]struct NativePoint{public int X,Y;}
    [StructLayout(LayoutKind.Sequential)]struct NativeBounds{public int Left,Top,Right,Bottom;}

    /// <summary>Moves the window once per presented frame, together with the glass crop, until the button is released.
    /// The system move loop moves it on every pointer message instead, so the window and the picture inside it land in
    /// different frames and the background seems to slip.</summary>
    void DragWithFrames()
    {
        if(source is null||!GetCursorPos(out var start)||!GetWindowRect(source.Handle,out var origin)||!Mouse.Capture(this))return;
        // The pointer may already be far from where it was pressed; the window catches up instead of trailing behind it.
        if(dragPress is {} press)start=press;
        var loop=new DispatcherFrame();
        int x=origin.Left,y=origin.Top,nextX=x,nextY=y;
        char mode=dragTest;dragUsed=mode;dragX=x;dragY=y;
        if(mode=='F'&&!EnterWide(start,origin))dragUsed=mode='A';
        if(mode=='D')ResultsSurface.Visibility=Visibility.Hidden;
        if(mode=='C')liquidBackdrop!.FreezeCrops=true;
        void Move()
        {
            if(nextX==x&&nextY==y)return;
            if(mode is 'B' or 'F')return; // B: the window stays. F: it is the monitor, its contents move.
            x=nextX;y=nextY;
            // NOSIZE|NOZORDER|NOACTIVATE. E adds NOSENDCHANGING: WPF is not told beforehand and does not wait.
            long began=System.Diagnostics.Stopwatch.GetTimestamp();
            SetWindowPos(source.Handle,IntPtr.Zero,x,y,0,0,mode=='E'?0x0415u:0x0015u);
            dragMoveMs.Add(System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalMilliseconds);
        }
        void Track(object? sender,EventArgs e)
        {
            if(exiting||Mouse.LeftButton!=MouseButtonState.Pressed||!ReferenceEquals(Mouse.Captured,this)){loop.Continue=false;return;}
            Move(); // to the place the previous frame was drawn for
            if(GetCursorPos(out var now)){nextX=origin.Left+now.X-start.X;nextY=origin.Top+now.Y-start.Y;}
            if(nextX!=dragX||nextY!=dragY)dragSteps++;
            dragX=nextX;dragY=nextY;
            long began=System.Diagnostics.Stopwatch.GetTimestamp();
            if(mode=='F')
            {
                if(wideArea.Contains(now.X,now.Y)&&FitsWide(nextX,nextY))MoveInside(nextX,nextY);
                else{LeaveWide(nextX,nextY);x=nextX;y=nextY;mode='A';dragUsed='f';} // over the edge of this monitor
            }
            if(mode is not ('C' or 'F'))liquidBackdrop?.DrawAhead(nextX-x,nextY-y);
            dragDrawMs.Add(System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalMilliseconds);
        }
        CompositionTarget.Rendering+=Track;
        try{Dispatcher.PushFrame(loop);}
        finally
        {
            CompositionTarget.Rendering-=Track;
            if(mode=='F')LeaveWide(nextX,nextY);
            else Move();
            if(mode=='C')liquidBackdrop!.FreezeCrops=false;
            if(mode=='D')ResultsSurface.ClearValue(VisibilityProperty);
            liquidBackdrop?.DrawAhead(0,0);
            if(ReferenceEquals(Mouse.Captured,this))Mouse.Capture(null);
        }
    }

    // LOCAL DIAGNOSTIC, never to be published. SCOUT_DRAG_TEST: A as shipped, B draws without moving the window, C moves it
    // without drawing, D hides the contents of the panel, E moves it without notice, F moves the islands inside a window
    // that covers the monitor.
    static readonly char dragTest=Environment.GetEnvironmentVariable("SCOUT_DRAG_TEST") is {Length:1} m&&"ABCDEF".Contains(m[0])?m[0]:'A';
    static readonly System.Collections.Generic.List<double> dragMoveMs=[],dragDrawMs=[],dragWideMs=[];
    static volatile int dragSteps,dragX,dragY;
    static char dragUsed='-'; // what really ran: F falls back to A, f went over the edge of the monitor
    static string dragWhy="";
    System.Drawing.Rectangle wideArea;int wideWidth,wideHeight,wideStyle;Vector wideScale;
    readonly System.Windows.Media.TranslateTransform wideShift=new();
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")]static extern IntPtr GetWindowLongPtr(IntPtr window,int index);
    [DllImport("user32.dll",EntryPoint="SetWindowLongPtrW")]static extern IntPtr SetWindowLongPtr(IntPtr window,int index,IntPtr value);

    // The islands and their shadows must stay whole on this monitor: a window cut at its edge would cut them too.
    bool FitsWide(int left,int top)
    {
        foreach(var screen in System.Windows.Forms.Screen.AllScreens)
            if(!screen.Bounds.Contains(wideArea.Location)&&screen.Bounds.IntersectsWith(new(left,top,wideWidth,wideHeight)))return false;
        return true;
    }
    static bool HasNativeChild(DependencyObject node)
    {
        if(node is System.Windows.Interop.HwndHost{IsVisible:true})return true;
        for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);i++)
            if(HasNativeChild(System.Windows.Media.VisualTreeHelper.GetChild(node,i)))return true;
        return false;
    }
    bool EnterWide(NativePoint cursor,NativeBounds from)
    {
        wideArea=System.Windows.Forms.Screen.FromPoint(new(cursor.X,cursor.Y)).Bounds;
        wideArea.Height--; // the exact size of the monitor would count as a full-screen application
        wideWidth=from.Right-from.Left;wideHeight=from.Bottom-from.Top;
        dragWhy=liquidBackdrop is not {IsStreaming:true}?"no live scene":liquidBackdrop.Companion!=IntPtr.Zero?"widgets open"
            :islandsTicking?"islands moving":!FitsWide(from.Left,from.Top)?"two monitors":HasNativeChild(this)||browserOverlay?.IsAttached==true?"native child":"";
        if(dragWhy.Length>0)return false;
        long began=System.Diagnostics.Stopwatch.GetTimestamp();
        var device=source!.CompositionTarget.TransformToDevice;wideScale=new(device.M11,device.M22);
        // Same size for the islands, so nothing is measured again when the window grows around them.
        Stage.Width=Stage.ActualWidth;Stage.Height=Stage.ActualHeight;
        Stage.HorizontalAlignment=HorizontalAlignment.Left;Stage.VerticalAlignment=VerticalAlignment.Top;
        Stage.RenderTransform=wideShift;
        MoveInside(from.Left,from.Top,draw:false);
        UpdateLayout();
        // Browsers stop painting behind a window that covers them unless it is marked as see-through.
        wideStyle=(int)GetWindowLongPtr(source.Handle,-20);
        SetWindowLongPtr(source.Handle,-20,wideStyle|0x20);
        SetWindowPos(source.Handle,IntPtr.Zero,wideArea.X,wideArea.Y,wideArea.Width,wideArea.Height,0x0014);
        liquidBackdrop!.UpdateCrops();
        dragWideMs.Add(System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalMilliseconds);
        return true;
    }
    void MoveInside(int left,int top,bool draw=true)
    {
        wideShift.X=(left-wideArea.X)/wideScale.X;wideShift.Y=(top-wideArea.Y)/wideScale.Y;
        // The live capture keeps following the islands, not the window around them.
        liquidBackdrop!.DragBounds=new System.Drawing.Rectangle(left,top,wideWidth,wideHeight);
        if(draw)liquidBackdrop.FollowDragBounds();
    }
    void LeaveWide(int left,int top)
    {
        long began=System.Diagnostics.Stopwatch.GetTimestamp();
        wideShift.X=wideShift.Y=0;
        SetWindowPos(source!.Handle,IntPtr.Zero,left,top,wideWidth,wideHeight,0x0014);
        SetWindowLongPtr(source.Handle,-20,wideStyle);
        liquidBackdrop!.DragBounds=null;
        Stage.ClearValue(RenderTransformProperty);
        Stage.ClearValue(WidthProperty);Stage.ClearValue(HeightProperty);
        Stage.ClearValue(HorizontalAlignmentProperty);Stage.ClearValue(VerticalAlignmentProperty);
        UpdateLayout();
        liquidBackdrop.UpdateCrops();
        dragWideMs.Add(System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalMilliseconds);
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
        bool animate=lastAppliedThemeSnapshot.HasValue&&IsVisible&&ScoutMotion.Enabled&&!ThemePalette.HighContrast&&!environment.HighContrast;
        lastAppliedThemeSnapshot=snapshot;
        ThemePalette.Apply(Application.Current.Resources,settings.ThemeMode,settings.BrandColor,environment,animate);
        ApplyWindowMaterials(forceDwm);
        if(browser is not null)
        {
            browser.DefaultBackgroundColor=ThemePalette.DrawingSurfaceColor;
            if(browser.CoreWebView2 is {} core)core.Profile.PreferredColorScheme=ThemePalette.GlassIsDark?Microsoft.Web.WebView2.Core.CoreWebView2PreferredColorScheme.Dark:Microsoft.Web.WebView2.Core.CoreWebView2PreferredColorScheme.Light;
        }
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
