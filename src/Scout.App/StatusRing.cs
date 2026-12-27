using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
namespace Scout;

/// <summary>The share of an area of the status page: the ring of the installer and the updater with a word inside.
/// A check when it is finished, two bars when it waits for the person, the percentage the rest of the time.
/// A negative fraction means "not measured yet".</summary>
public sealed class StatusRing : Grid
{
    static readonly Geometry CheckShape=Frozen("M 5,12.5 L 10,17.5 L 19,7"),PauseShape=Frozen("M 9,7 L 9,17 M 15,7 L 15,17");
    static Geometry Frozen(string data){var shape=Geometry.Parse(data);shape.Freeze();return shape;}
    static FrameworkPropertyMetadata Shown(object value)=>new(value,(o,_)=>((StatusRing)o).Update());
    public static readonly DependencyProperty FractionProperty=DependencyProperty.Register(nameof(Fraction),typeof(double),typeof(StatusRing),Shown(-1d));
    public static readonly DependencyProperty IsDimmedProperty=DependencyProperty.Register(nameof(IsDimmed),typeof(bool),typeof(StatusRing),Shown(false));
    public static readonly DependencyProperty IsPausedProperty=DependencyProperty.Register(nameof(IsPaused),typeof(bool),typeof(StatusRing),Shown(false));
    public static readonly DependencyProperty IsActiveProperty=DependencyProperty.Register(nameof(IsActive),typeof(bool),typeof(StatusRing),Shown(false));
    public static readonly DependencyProperty SymbolProperty=DependencyProperty.Register(nameof(Symbol),typeof(string),typeof(StatusRing),Shown(""));
    public static readonly DependencyProperty AnimationsEnabledProperty=DependencyProperty.Register(nameof(AnimationsEnabled),typeof(bool),typeof(StatusRing),Shown(true));
    public double Fraction{get=>(double)GetValue(FractionProperty);set=>SetValue(FractionProperty,value);}
    /// <summary>Paused, disabled or "waiting" work keeps its share visible without the accent.</summary>
    public bool IsDimmed{get=>(bool)GetValue(IsDimmedProperty);set=>SetValue(IsDimmedProperty,value);}
    public bool IsPaused{get=>(bool)GetValue(IsPausedProperty);set=>SetValue(IsPausedProperty,value);}
    /// <summary>Work is running. The ring only turns when there is nothing to measure; with a share, the share tells it.</summary>
    public bool IsActive{get=>(bool)GetValue(IsActiveProperty);set=>SetValue(IsActiveProperty,value);}
    public bool AnimationsEnabled{get=>(bool)GetValue(AnimationsEnabledProperty);set=>SetValue(AnimationsEnabledProperty,value);}
    /// <summary>The icon that stands in for the share when it is not a matter of how much: the key of its shape.</summary>
    public string Symbol{get=>(string)GetValue(SymbolProperty);set=>SetValue(SymbolProperty,value);}
    // The light of the ring falls outside of its own room, over the card.
    readonly GlowRing ring=new(){Radius=27,Stroke=6,Margin=new Thickness(-9)};
    readonly TextBlock word=new(){FontSize=12.5,FontWeight=FontWeights.SemiBold,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
    readonly Path symbol=new();
    readonly Path mark=new(){StrokeThickness=2.4,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round};

    public StatusRing()
    {
        // The figure has to fit inside.
        Width=Height=60;IsHitTestVisible=false;Glass.TextScale.SetFactor(this,Math.Min(Glass.TextScale.Current,1.2));
        word.SetResourceReference(TextBlock.ForegroundProperty,"Ink");mark.SetResourceReference(Shape.StrokeProperty,"Ink");
        Children.Add(ring);Children.Add(word);Children.Add(new Viewbox{Width=26,Height=26,Child=new Canvas{Width=24,Height=24,Children={mark}}});Children.Add(new Viewbox{Width=26,Height=26,Child=new Canvas{Width=24,Height=24,Children={symbol}}});symbol.SetResourceReference(Shape.FillProperty,"Ink");
        SetResourceReference(AnimationsEnabledProperty,"UseAnimations");
        Loaded+=(_,_)=>Update();IsVisibleChanged+=(_,_)=>Update();Update();
    }

    internal static string Percent(double fraction)
    {
        if(fraction<0||!double.IsFinite(fraction))return "—";
        double value=Math.Clamp(fraction,0,1)*100;
        // Never round unfinished work up to 100% or started work down to 0%.
        if(value>99&&value<100)return "99%";
        if(value>0&&value<1)return "<1%";
        return value.ToString("F0",CultureInfo.CurrentCulture)+"%";
    }

    void Update()
    {
        bool move=AnimationsEnabled&&SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast&&IsLoaded&&IsVisible;
        bool unknown=Fraction<0||!double.IsFinite(Fraction),done=Fraction>=1&&!IsDimmed;
        ring.SetResourceReference(GlowRing.ColorBrushProperty,IsDimmed?"Muted":"Accent");
        // Out of sight it stops turning, so it costs nothing.
        if(unknown&&IsActive&&move)ring.Turn(true);else ring.Show(unknown?0:Fraction,move);
        mark.Data=IsPaused?PauseShape:done?CheckShape:null;
        bool stands=unknown&&!IsActive&&mark.Data is null&&Symbol.Length>0;
        symbol.Data=stands?TryFindResource(Symbol) as Geometry:null;ring.Opacity=symbol.Data is null?1:0;
        word.Text=mark.Data is null&&symbol.Data is null&&!(unknown&&IsActive)?Percent(Fraction):"";
    }
}
