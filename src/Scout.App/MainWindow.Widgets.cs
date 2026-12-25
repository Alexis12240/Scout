using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using Scout.Core;
using Scout.Glass;
namespace Scout;

public partial class MainWindow
{
    static readonly TimeSpan WidgetsReadLimit=TimeSpan.FromMilliseconds(250);
    WidgetsPanel? widgetsPanel;
    bool widgetsOpening;

    internal bool WidgetsShowPlayer=>widgetsPanel is {Leaving:false,HasPlayer:true};
    /// <summary>The glass of the bar, from the corner of the window.</summary>
    internal Rect BarBounds=>BarIsland.TransformToAncestor(this).TransformBounds(new Rect(BarIsland.RenderSize));

    /// <summary>Opens the widgets beside the bar, or closes them (Shift+F4).</summary>
    async Task ToggleWidgets()
    {
        if(widgetsPanel is {} open){open.Leave();return;}
        if(widgetsOpening||exiting)return;
        widgetsOpening=true;
        try
        {
            if(!ManualInitialization)InitializeMediaAndHardwareWidgets();
            // The levels are read before it opens, so it never appears with a hole; a slow monitor does not hold it back.
            if(hardwareSliderService is {} levels)await Task.WhenAny(levels.RefreshAsync(true),Task.Delay(WidgetsReadLimit));
            if(exiting||!IsVisible||widgetsPanel is not null)return;
            var panel=new WidgetsPanel(this,mediaWidgetService,hardwareSliderService,WebWidgetCatalog.ResolveEnabled(settings.EnabledWebWidgets),page=>OpenWebWidgetAsync(page).Observe("web-widget"));
            if(!panel.HasContent){Notify(EnglishLevels?"There is nothing to show in the widgets yet":"Todavía no hay nada que mostrar en los widgets");return;}
            widgetsPanel=panel;
            panel.Finished+=()=>
            {
                if(!ReferenceEquals(widgetsPanel,panel))return;
                widgetsPanel=null;
                if(liquidBackdrop is not null)liquidBackdrop.Companion=IntPtr.Zero;
                if(!exiting)UpdateNowPlayingStripVisibility();
            };
            var (tint,frosted,edge)=WidgetsGlass();
            panel.Open(glassLive?liquidBackdrop:null,tint,frosted,edge);
            if(liquidBackdrop is not null){liquidBackdrop.Companion=panel.Handle;liquidBackdrop.RequestImmediateCapture();}
            // The strip under the bar is the small version of the same player.
            UpdateNowPlayingStripVisibility();
        }
        finally{widgetsOpening=false;}
    }

    (Brush Tint,bool Frosted,double Edge) WidgetsGlass()
    {
        bool contrast=SystemParameters.HighContrast,frosted=!contrast&&!glassLive;
        return (frosted?LiquidBrushes.CreateFrost(true):LiquidBrushes.CreateWidgetsGlass(LiquidBrushes.ActiveBackdropTint),frosted,contrast?0:BarRim.Opacity);
    }

    void RefreshWidgetsGlass()
    {
        if(widgetsPanel is not {} panel)return;
        var (tint,frosted,edge)=WidgetsGlass();
        panel.ShowGlass(glassLive?liquidBackdrop:null,tint,frosted,edge);
    }
}
