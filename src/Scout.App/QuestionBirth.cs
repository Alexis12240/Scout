using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Scout.Glass;
namespace Scout;

/// <summary>A question grows out of the button that asked for it, over it, and goes back into it with the answer. Asked for in any other
/// way, with a key or from a menu that is already gone, it opens in the middle as always.</summary>
internal static class QuestionBirth
{
    internal static readonly Spring Grow=Spring.Opening;
    internal static readonly TimeSpan Leave=TimeSpan.FromMilliseconds(190);
    static readonly TimeSpan contentWait=TimeSpan.FromMilliseconds(110),contentTime=TimeSpan.FromMilliseconds(180);
    const double ContentBlur=6;
    // The question opens in the same turn as the click; anything older was another button's.
    const long Fresh=600;

    static WeakReference<Button>? pressed;
    static long pressedAt;
    static bool watching;

    internal static void Watch()
    {
        if(watching)return;
        watching=true;
        EventManager.RegisterClassHandler(typeof(Button),ButtonBase.ClickEvent,new RoutedEventHandler((sender,_)=>{if(sender is Button button)Note(button);}));
    }
    internal static void Note(Button button){pressed=new(button);pressedAt=Environment.TickCount64;}

    /// <summary>The button that has just been pressed, if it is still in sight.</summary>
    internal static Button? Origin()=>pressed is not null&&Environment.TickCount64-pressedAt<Fresh&&pressed.TryGetTarget(out var button)&&button.IsVisible&&button.ActualWidth>0&&PresentationSource.FromVisual(button) is not null?button:null;

    /// <summary>Where a question of that size goes: over its button and sharing the corner that is nearest to the side of the window, so it
    /// opens towards the middle, and always whole on the screen.</summary>
    internal static Point Place(Rect button,Size question,Rect window,Rect screen)
    {
        bool right=button.X+button.Width/2>window.X+window.Width/2,low=button.Y+button.Height/2>window.Y+window.Height/2;
        double x=right?button.Right-question.Width:button.X,y=low?button.Bottom-question.Height:button.Y;
        return new(Math.Clamp(x,screen.X,Math.Max(screen.X,screen.Right-question.Width)),Math.Clamp(y,screen.Y,Math.Max(screen.Y,screen.Bottom-question.Height)));
    }

    /// <summary>Call it before the dialog is shown.</summary>
    internal static void From(Button origin,MaterialWindow dialog,Window owner)
    {
        dialog.WindowStartupLocation=WindowStartupLocation.Manual;
        // A panel of its own, such as the widgets, stays over the windows of Scout.
        if(Window.GetWindow(origin) is not {} home||PresentationSource.FromVisual(home)!=PresentationSource.FromVisual(origin))dialog.Topmost=true;
        var piece=(FrameworkElement)dialog.Content;
        piece.Opacity=0;
        Growth? growth=null;
        dialog.Loaded+=(_,_)=>
        {
            var seed=Settle(origin,dialog,owner);
            piece.Opacity=1;
            if(Motion.Enabled&&!seed.IsEmpty){growth=new(piece,dialog.Surface.Child,seed);growth.Come();return;}
            if(Motion.Level==MotionLevel.None)return;
            var fade=Motion.FadeFloating(1,0);fade.FillBehavior=FillBehavior.Stop;
            piece.BeginAnimation(UIElement.OpacityProperty,fade);
        };
        bool leaving=false,gone=false;
        dialog.Closing+=(_,e)=>
        {
            if(gone)return;
            if(leaving){e.Cancel=true;return;}
            if(!Motion.Enabled||growth is null||!origin.IsVisible)return;
            // The answer is kept while the question goes back.
            bool? answer=dialog.DialogResult;
            leaving=e.Cancel=true;piece.IsHitTestVisible=false;
            growth.Go(()=>
            {
                gone=true;
                if(answer is {} said)dialog.DialogResult=said;
                if(dialog.IsVisible)dialog.Close();
            });
        };
    }

    /// <summary>Puts the dialog over its button. Returns the button, measured from the piece of glass.</summary>
    static Rect Settle(Button origin,MaterialWindow dialog,Window owner)
    {
        if(PresentationSource.FromVisual(origin) is null)return Rect.Empty;
        const double halo=MaterialWindow.Halo;
        double scale=VisualTreeHelper.GetDpi(owner).DpiScaleX;
        Rect Units(Rect pixels)=>new(pixels.X/scale,pixels.Y/scale,pixels.Width/scale,pixels.Height/scale);
        static Rect OnScreen(FrameworkElement one)=>new(one.PointToScreen(new Point()),one.PointToScreen(new Point(one.ActualWidth,one.ActualHeight)));
        var button=OnScreen(origin);
        var area=System.Windows.Forms.Screen.FromPoint(new((int)(button.X+button.Width/2),(int)(button.Y+button.Height/2))).WorkingArea;
        var size=new Size(dialog.ActualWidth-2*halo,dialog.ActualHeight-2*halo);
        var from=Units(button);
        var at=Place(from,size,owner.IsVisible?Units(OnScreen((FrameworkElement)owner.Content)):Units(new(area.X,area.Y,area.Width,area.Height)),Units(new(area.X,area.Y,area.Width,area.Height)));
        dialog.Left=at.X-halo;dialog.Top=at.Y-halo;
        return LiquidMenuMorph.Nearest(new Rect(from.X-at.X,from.Y-at.Y,from.Width,from.Height),new Rect(size));
    }

    /// <summary>The whole piece, with its edge and its shadow, starts with the size and the place of the button. The words come into focus once there
    /// is room for them. Answered half way, it goes back from where it is.</summary>
    sealed class Growth
    {
        readonly FrameworkElement piece;
        readonly UIElement words;
        readonly Rect seed;
        readonly ScaleTransform size=new();
        readonly TranslateTransform move=new();
        readonly SpringRun run;

        internal Growth(FrameworkElement piece,UIElement words,Rect seed)
        {
            this.piece=piece;this.words=words;this.seed=seed;
            run=new(Draw,near:0.001);
            piece.RenderTransformOrigin=new Point();
            piece.RenderTransform=new TransformGroup{Children={size,move}};
        }

        void Draw(double part)
        {
            size.ScaleX=1+(seed.Width/piece.ActualWidth-1)*(1-part);size.ScaleY=1+(seed.Height/piece.ActualHeight-1)*(1-part);
            move.X=seed.X*(1-part);move.Y=seed.Y*(1-part);
        }

        internal void Come()
        {
            run.To(1,Grow,0);
            piece.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(60)){FillBehavior=FillBehavior.Stop});
            var haze=new BlurEffect{Radius=ContentBlur,RenderingBias=RenderingBias.Performance};
            words.Effect=haze;words.Opacity=0;
            var clear=new DoubleAnimation(ContentBlur,0,contentTime){BeginTime=contentWait};
            clear.Completed+=(_,_)=>{if(ReferenceEquals(words.Effect,haze))words.Effect=null;};
            haze.BeginAnimation(BlurEffect.RadiusProperty,clear);
            words.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(0,1,contentTime){BeginTime=contentWait});
        }

        internal void Go(Action gone)
        {
            run.Stop();
            var ease=new QuadraticEase{EasingMode=EasingMode.EaseIn};
            DoubleAnimation To(double value)=>new(value,Leave){EasingFunction=ease};
            size.BeginAnimation(ScaleTransform.ScaleXProperty,To(seed.Width/piece.ActualWidth));
            size.BeginAnimation(ScaleTransform.ScaleYProperty,To(seed.Height/piece.ActualHeight));
            move.BeginAnimation(TranslateTransform.XProperty,To(seed.X));
            move.BeginAnimation(TranslateTransform.YProperty,To(seed.Y));
            var fade=To(0);
            fade.Completed+=(_,_)=>gone();
            piece.BeginAnimation(UIElement.OpacityProperty,fade);
        }
    }
}
