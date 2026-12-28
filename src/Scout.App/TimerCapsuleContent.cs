using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
namespace Scout;

/// <summary>What the capsule of the timer shows: a ring with what is left, the time and, with the pointer near, its two
/// buttons. They are always in their place; the glass opens to uncover them.</summary>
internal sealed class TimerCapsuleContent : Grid
{
    internal const double CapsuleHeight=44;
    const double Buttons=74;
    readonly Ring ring=new(){Width=24,Height=24,Margin=new Thickness(10,0,9,0),VerticalAlignment=VerticalAlignment.Center};
    readonly TextBlock time=new(){FontSize=17,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center};
    readonly StackPanel actions=new(){Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Left};
    bool english;

    internal Button Pause{get;}
    internal Button Remove{get;}
    internal double Closed{get;private set;}=104;
    internal double Open=>Closed+Buttons;

    internal TimerCapsuleContent()
    {
        Height=CapsuleHeight;Background=Brushes.Transparent;
        time.SetResourceReference(TextBlock.ForegroundProperty,"Ink");
        System.Windows.Documents.Typography.SetNumeralAlignment(time,FontNumeralAlignment.Tabular);
        Pause=Round("PauseMaterialIcon",16);Remove=Round("CloseMaterialIcon",14);
        Remove.Margin=new Thickness(6,0,0,0);
        actions.Children.Add(Pause);actions.Children.Add(Remove);
        Children.Add(new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Left,Children={ring,time}});
        Children.Add(actions);
        Uncover(0);
    }

    /// <summary>The buttons come out from under the round end of the glass, not past it.</summary>
    protected override Geometry GetLayoutClip(Size slot)
    {
        var clip=new RectangleGeometry(new Rect(RenderSize),CapsuleHeight/2,CapsuleHeight/2);
        clip.Freeze();
        return clip;
    }

    static Button Round(string icon,double size)
    {
        var button=new Button{Width=32,Height=32,MinHeight=32,Padding=new Thickness(0),Margin=new Thickness(0),Focusable=false};
        button.Resources["ButtonCorner"]=new CornerRadius(16);
        button.SetResourceReference(StyleProperty,"SecondaryButton");
        button.Content=Drawing(icon,size);
        return button;
    }

    static System.Windows.Shapes.Path Drawing(string icon,double size)
    {
        var path=new System.Windows.Shapes.Path{Width=size,Height=size,Stretch=Stretch.Uniform};
        path.SetResourceReference(System.Windows.Shapes.Path.DataProperty,icon);
        path.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,"Ink");
        return path;
    }

    internal void Show(ScoutTimer timer,bool inEnglish)
    {
        english=inEnglish;
        string left=TimerWords.Clock(timer.Left);
        time.Text=left;
        // The same air at both ends, also with hours and under ten minutes.
        Closed=left.Length switch{>5=>114,5=>104,_=>94};
        actions.Margin=new Thickness(Closed-6,0,0,0);
        ring.Show(timer.Total>TimeSpan.Zero?timer.Left/timer.Total:0);
        ring.Opacity=time.Opacity=timer.Paused?0.6:1;
        string action=timer.Paused?english?"Resume":"Reanudar":english?"Pause":"Pausar";
        if(!Equals(Pause.ToolTip,action))
        {
            Pause.ToolTip=action;
            Pause.Content=Drawing(timer.Paused?"PlayMaterialIcon":"PauseMaterialIcon",16);
            AutomationProperties.SetName(Pause,action+(english?" the timer":" el temporizador"));
        }
        Pause.IsEnabled=!timer.Due;
        string remove=english?"Remove the timer":"Quitar el temporizador";
        if(!Equals(Remove.ToolTip,remove)){Remove.ToolTip=remove;AutomationProperties.SetName(Remove,remove);}
        AutomationProperties.SetName(this,(english?"Timer, ":"Temporizador, ")+left);
    }

    /// <param name="open">From 0 to 1.</param>
    internal void Uncover(double open)
    {
        actions.Opacity=Math.Clamp((open-0.4)/0.6,0,1);
        actions.IsHitTestVisible=open>0.6;
    }

    /// <summary>White on white: next to other glass the accent would compete.</summary>
    sealed class Ring : FrameworkElement
    {
        const double Thick=3;
        double share;
        internal void Show(double value){value=Math.Clamp(value,0,1);if(Math.Abs(value-share)<0.002&&value is not(0 or 1))return;share=value;InvalidateVisual();}

        protected override void OnRender(DrawingContext drawing)
        {
            if((TryFindResource("Ink") as SolidColorBrush)?.Color is not {} ink)return;
            double radius=(Width-Thick)/2;var middle=new Point(Width/2,Height/2);
            var line=new Pen(new SolidColorBrush(ink),Thick){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
            drawing.DrawEllipse(null,new Pen(new SolidColorBrush(Color.FromArgb(0x38,ink.R,ink.G,ink.B)),Thick),middle,radius,radius);
            if(share>=0.999){drawing.DrawEllipse(null,line,middle,radius,radius);return;}
            if(share<=0)return;
            double angle=share*2*Math.PI;
            var arc=new StreamGeometry();
            using(var path=arc.Open())
            {
                path.BeginFigure(new(middle.X,middle.Y-radius),false,false);
                path.ArcTo(new(middle.X+radius*Math.Sin(angle),middle.Y-radius*Math.Cos(angle)),new Size(radius,radius),0,share>0.5,SweepDirection.Clockwise,true,false);
            }
            arc.Freeze();
            drawing.DrawGeometry(null,line,arc);
        }
    }
}
