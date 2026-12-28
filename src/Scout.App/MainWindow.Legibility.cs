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
        barLegibility=new(BarTint,BarShadow,BlackGlass.BarTextBottom,slim:true,rim:BarRim);
        panelLegibility=new(ResultsTint,ResultsShadow,rim:ResultsRim);
        if(NowPlayingStrip is not null)playerLegibility=new(NowPlayingStrip.GlassTint,NowPlayingStrip.ContactShadowLayer,slim:true,rim:NowPlayingStrip.Edge);
        panelLegibility.Unsettled+=StartLegibility;
        backdrop.BackdropSampled+=OnBackdropSampled;
        TintedFill.Placed+=RefreshTintedButtons;
    }
    void DetachLegibility(LiquidBackdropCapture backdrop)
    {
        backdrop.BackdropSampled-=OnBackdropSampled;
        TintedFill.Placed-=RefreshTintedButtons;
        TintedFill.Clear(this);
        StopLegibility();
    }
    bool tintedButtons;
    void RefreshTintedButtons()
    {
        if(tintedButtons&&liquidBackdrop is not null)TintedFill.Update(this,liquidBackdrop);
    }
    void SetLegibilityBaselines(bool adapt,bool isDark,Brush bar,Brush panel)
    {
        tintedButtons=adapt;
        if(!adapt)TintedFill.Clear(this);
        // Secondary text is the first to become unreadable.
        var text=ThemePalette.OnGlass("Muted") is SolidColorBrush muted?(Color)muted.GetAnimationBaseValue(SolidColorBrush.ColorProperty):Colors.Gray;
        barLegibility?.SetBaseline(adapt?bar:null,isDark,text);
        panelLegibility?.SetBaseline(adapt?panel:null,isDark,text);
        playerLegibility?.SetBaseline(adapt?NowPlayingStrip?.GlassTint.Background:null,isDark,text);
    }
    void OnBackdropSampled(Border lens,BackdropSample sample)
    {
        LiftVeils();
        var island=ReferenceEquals(lens,LiquidBackdropLens)?barLegibility:ReferenceEquals(lens,ResultsBackdropLens)?panelLegibility:
            ReferenceEquals(lens,NowPlayingStrip?.BackdropLensBorder)?playerLegibility:null;
        if(ReferenceEquals(lens,ResultsBackdropLens))RefreshTintedButtons();
        if(island is not null)island.Observe(sample);
        else if(widgetsPanel is not null)widgetsPanel.Observe(lens,sample);
        else return;
        StartLegibility();
    }
    /// <summary>Passing over three windows would change the tint three times in a second, and so would islands that part.</summary>
    void HoldTints()
    {
        bool held=windowDragging||islandsTicking;
        if(barLegibility is not null)barLegibility.Held=held;
        if(panelLegibility is not null)panelLegibility.Held=held;
        if(playerLegibility is not null)playerLegibility.Held=held;
        widgetsPanel?.HoldTint(held);
        StartLegibility();
    }
    bool TintsSettled=>widgetsPanel is not {Settled:false}&&barLegibility is not {Settled:false}&&panelLegibility is not {Settled:false}&&playerLegibility is not {Settled:false};
    void StartLegibility()
    {
        if(legibilityTicking||TintsSettled)return;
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
        widgetsPanel?.AdvanceLegibility(elapsed,animate);
        if(TintsSettled)StopLegibility();
    }
    void StopLegibility()
    {
        if(!legibilityTicking)return;
        legibilityTicking=false;
        CompositionTarget.Rendering-=OnLegibilityFrame;
    }
}
