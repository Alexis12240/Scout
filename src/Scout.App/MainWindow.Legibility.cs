using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Scout.Glass;
namespace Scout;

public partial class MainWindow
{
    LiquidLegibility? barLegibility,panelLegibility,playerLegibility;
    IslandFrameClock legibilityClock;
    bool legibilityTicking;

    void AttachLegibility(LiquidBackdropCapture backdrop)
    {
        barLegibility=new(BarTint,BarShadow);
        panelLegibility=new(ResultsTint,ResultsShadow);
        if(NowPlayingStrip is not null)playerLegibility=new(NowPlayingStrip.GlassTint,NowPlayingStrip.ContactShadowLayer);
        backdrop.BackdropSampled+=OnBackdropSampled;
    }
    void DetachLegibility(LiquidBackdropCapture backdrop)
    {
        backdrop.BackdropSampled-=OnBackdropSampled;
        StopLegibility();
    }
    void SetLegibilityBaselines(bool adapt,bool isDark,Brush bar,Brush panel)
    {
        // Secondary text is the first to become unreadable.
        var text=Application.Current?.TryFindResource("Muted") is SolidColorBrush muted?(Color)muted.GetAnimationBaseValue(SolidColorBrush.ColorProperty):Colors.Gray;
        barLegibility?.SetBaseline(adapt?bar:null,isDark,text);
        panelLegibility?.SetBaseline(adapt?panel:null,isDark,text);
        playerLegibility?.SetBaseline(adapt?NowPlayingStrip?.GlassTint.Background:null,isDark,text);
    }
    void OnBackdropSampled(Border lens,BackdropSample sample)
    {
        var island=ReferenceEquals(lens,LiquidBackdropLens)?barLegibility:ReferenceEquals(lens,ResultsBackdropLens)?panelLegibility:playerLegibility;
        if(island is null)return;
        island.Observe(sample);
        if(island.Settled||legibilityTicking)return;
        legibilityTicking=true;
        legibilityClock.Reset();
        CompositionTarget.Rendering+=OnLegibilityFrame;
    }
    // Runs only while a tint is on its way; at rest it costs nothing.
    void OnLegibilityFrame(object? sender,EventArgs e)
    {
        double elapsed=legibilityClock.Advance(e);
        if(elapsed<=0)return;
        bool animate=ScoutMotion.Enabled&&IsVisible;
        barLegibility?.Advance(elapsed,animate);
        panelLegibility?.Advance(elapsed,animate);
        playerLegibility?.Advance(elapsed,animate);
        if(barLegibility is not {Settled:false}&&panelLegibility is not {Settled:false}&&playerLegibility is not {Settled:false})StopLegibility();
    }
    void StopLegibility()
    {
        if(!legibilityTicking)return;
        legibilityTicking=false;
        CompositionTarget.Rendering-=OnLegibilityFrame;
    }
}
