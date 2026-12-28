using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scout.Core;
namespace Scout;

internal enum WebPageState{Opening,Ready,Offline,Failed,Refused}

/// <summary>The glass around a web page: its icon, its name and three buttons; and what it says while there is no page to show.</summary>
public partial class WebWidgetFrame : UserControl
{
    internal event Action? HomeRequested,BackRequested,ForwardRequested,PinRequested,ExpandRequested,CloseRequested,RetryRequested,RefusalRequested,OutsideRequested;

    static readonly Brush PinnedFill=Frozen(Color.FromArgb(0x70,255,255,255));
    static SolidColorBrush Frozen(Color color){var brush=new SolidColorBrush(color);brush.Freeze();return brush;}
    static bool English=>UiText.Language.StartsWith("en",StringComparison.OrdinalIgnoreCase);

    public WebWidgetFrame()
    {
        InitializeComponent();
        Label(CloseButton,English?"Close":"Cerrar");
        Retry.Content=English?"Retry":"Reintentar";
        Label(Back,English?"Back":"Atrás");
        Label(Forward,English?"Forward":"Adelante");
        Home.Click+=(_,_)=>HomeRequested?.Invoke();
        Back.Click+=(_,_)=>BackRequested?.Invoke();
        Forward.Click+=(_,_)=>ForwardRequested?.Invoke();
        Pin.Click+=(_,_)=>PinRequested?.Invoke();
        Expand.Click+=(_,_)=>ExpandRequested?.Invoke();
        CloseButton.Click+=(_,_)=>CloseRequested?.Invoke();
        Retry.Click+=(_,_)=>RetryRequested?.Invoke();
        UiText.Bind(SignInNote,TextBlock.TextProperty,UiStrings.AccountPrivate);
        UiText.Bind(Blocked,ContentControl.ContentProperty,UiStrings.AccountBlocked);
        UiText.Bind(Outside,ContentControl.ContentProperty,UiStrings.AccountOutside);
        Blocked.Click+=(_,_)=>RefusalRequested?.Invoke();
        Outside.Click+=(_,_)=>OutsideRequested?.Invoke();
        ShowPinned(false);ShowLarge(false);
        ShowState(WebPageState.Opening);
    }

    WebWidgetDescriptor? shown;

    internal FrameworkElement Handle=>Header;
    /// <summary>What is around the page. The page itself is what the user looks at, so it never fades.</summary>
    internal double ContentStrength{set=>Header.Opacity=SignInRow.Opacity=value;}
    internal FrameworkElement Slot=>PageSlot;

    internal void ShowPage(WebWidgetDescriptor page,BitmapSource? icon)
    {
        shown=page;Title.Text=page.Title;
        Drawing.Data=(Geometry)Resources[page.IconKey switch{"message-circle"=>"ChatGlyph","calendar"=>"CalendarGlyph",_=>"MusicGlyph"}];
        Own.Source=icon;
        Drawing.Visibility=icon is null?Visibility.Visible:Visibility.Collapsed;
    }

    bool back,forward,welcoming,left;

    /// <summary>What Scout shows before the page, on the ones that have it.</summary>
    internal FrameworkElement? Welcome{set{WelcomeSlot.Children.Clear();if(value is not null)WelcomeSlot.Children.Add(value);}}

    /// <param name="left">The page was left behind as it was, and forward goes back to it.</param>
    internal void ShowWelcome(bool on,bool left=false)
    {
        welcoming=on;this.left=left;
        // Turned round half way, it goes back from as much of it as was seen.
        seen=!turning?1:on?PageBack.Opacity:WelcomeHost.Opacity;
        StopTurning();
        WelcomeHost.Visibility=on?Visibility.Visible:Visibility.Collapsed;
        PageBack.Visibility=PageSlot.Visibility=on?Visibility.Collapsed:Visibility.Visible;
        // The page has not been asked for: there is nothing of it to pin, enlarge or go back in.
        Home.IsHitTestVisible=Home.Focusable=!on&&WelcomeSlot.Children.Count>0;
        if(Home.IsHitTestVisible)Label(Home,shown?.IconKey=="calendar"?English?"Back to the start, with your events":"Volver al principio, con tus eventos":English?"Back to the start, with what is playing":"Volver al principio, con lo que suena");else Home.ToolTip=null;
        ShowArrows();
    }

    // --- One taking the place of the other

    /// <summary>Content that leaves is gone after this; the one that arrives comes in right behind it.</summary>
    internal const double LeaveSeconds=0.08,ArriveFrom=0.035,ArriveSeconds=0.08;
    bool turning,crossing;
    double seen=1;

    /// <summary>Where the page goes, counted from the edges of the frame.</summary>
    internal Thickness AroundPage
    {
        get
        {
            var root=(Grid)Content;Thickness edge=root.Margin,slot=PageSlot.Margin;
            double below=SignInRow.Visibility==Visibility.Visible?SignInRow.ActualHeight+SignInRow.Margin.Top+SignInRow.Margin.Bottom:0;
            return new(edge.Left+slot.Left,edge.Top+root.RowDefinitions[0].Height.Value+slot.Top,edge.Right+slot.Right,edge.Bottom+slot.Bottom+below);
        }
    }

    /// <summary>After <see cref="ShowWelcome"/>: what was there before is back, and <see cref="Turn"/> takes it out. While the
    /// frame changes size the welcome keeps its own, so nothing in it moves.</summary>
    /// <param name="whole">The size of the frame around the welcome.</param>
    /// <param name="cross">False when only the size changes.</param>
    internal void BeginTurn(Size whole,bool cross)
    {
        var edge=((Grid)Content).Margin;
        turning=true;ClipToBounds=true;
        WelcomeHost.HorizontalAlignment=HorizontalAlignment.Left;WelcomeHost.VerticalAlignment=VerticalAlignment.Top;
        WelcomeHost.Width=Math.Max(0,whole.Width-edge.Left-edge.Right);
        WelcomeHost.Height=Math.Max(0,whole.Height-edge.Top-edge.Bottom-((Grid)Content).RowDefinitions[0].Height.Value);
        // Half way through a change, the new size does not start the change of content again.
        if(cross){crossing=true;WelcomeHost.Visibility=PageBack.Visibility=Visibility.Visible;WelcomeHost.IsHitTestVisible=welcoming;Turn(0);}
    }

    /// <param name="seconds">Since it began.</param>
    internal void Turn(double seconds)
    {
        if(!crossing)return;
        double leaves=1-Math.Clamp(seconds/LeaveSeconds,0,1),arrives=Math.Clamp((seconds-ArriveFrom)/ArriveSeconds,0,1);
        FrameworkElement before=welcoming?PageBack:WelcomeHost,after=welcoming?WelcomeHost:PageBack;
        before.Opacity=seen*leaves;after.Opacity=arrives;
        if(leaves==0)before.Visibility=Visibility.Collapsed;
        if(arrives==1){crossing=false;before.Visibility=Visibility.Collapsed;}
    }

    /// <summary>Everything in its place, at once.</summary>
    internal void StopTurning()
    {
        if(!turning)return;
        turning=crossing=false;
        ClearValue(ClipToBoundsProperty);
        foreach(var property in new[]{WidthProperty,HeightProperty,HorizontalAlignmentProperty,VerticalAlignmentProperty,OpacityProperty,IsHitTestVisibleProperty})WelcomeHost.ClearValue(property);
        PageBack.ClearValue(OpacityProperty);
        WelcomeHost.Visibility=welcoming?Visibility.Visible:Visibility.Collapsed;
        PageBack.Visibility=welcoming?Visibility.Collapsed:Visibility.Visible;
    }

    /// <summary>Where the title is; the arrows push it when they come and go.</summary>
    internal double TitleAt=>Title.IsVisible?Title.TranslatePoint(new Point(),Header).X:double.NaN;
    internal FrameworkElement Heading=>Title;
    /// <summary>Its icon, where the one that was pressed ends up.</summary>
    internal FrameworkElement Badge=>Home;
    internal Button[] Arrows=>[Back,Forward];

    /// <summary>How tall the whole frame is with the welcome in it.</summary>
    internal double HeightWithWelcome(double width)
    {
        // What changed inside is only told outwards at the next layout; until then the measure of before would be given again.
        // What is on its way out does not count, and neither does the size it is held at.
        var page=PageBack.Visibility;PageBack.Visibility=Visibility.Collapsed;
        WelcomeHost.Width=WelcomeHost.Height=double.NaN;
        Forget(this);
        Measure(new Size(width,double.PositiveInfinity));
        double height=Math.Ceiling(DesiredSize.Height);
        PageBack.Visibility=page;
        return height;

        static void Forget(Visual from)
        {
            (from as UIElement)?.InvalidateMeasure();
            for(int n=VisualTreeHelper.GetChildrenCount(from)-1;n>=0;n--)if(VisualTreeHelper.GetChild(from,n) is Visual child)Forget(child);
        }
    }

    internal void ShowHistory(bool back,bool forward){(this.back,this.forward)=(back,forward);ShowArrows();}

    void ShowArrows()
    {
        bool back=!welcoming&&(this.back||WelcomeSlot.Children.Count>0),forward=welcoming?left:this.forward;
        // The first one stays while there is somewhere to go, so the other does not change place under the pointer.
        Back.Visibility=back||forward&&!welcoming?Visibility.Visible:Visibility.Collapsed;Back.IsEnabled=back;
        Forward.Visibility=forward?Visibility.Visible:Visibility.Collapsed;
    }

    internal void ShowLarge(bool large)
    {
        Label(Expand,large?English?"Back to its size":"Volver a su tamaño":English?"Make it larger":"Ampliar");
        Expand.Content=Resources[large?"ShrinkGlyph":"ExpandGlyph"];
    }

    internal void ShowPinned(bool pinned)
    {
        Label(Pin,pinned?English?"Stop keeping it open":"Dejar de fijar":English?"Keep open when Scout hides":"Fijar: sigue abierta cuando Scout se esconde");
        object drawing=Resources[pinned?"PinGlyph":"PinOutlineGlyph"];
        if(!ReferenceEquals(Pin.Content,drawing))Glass.IconSwap.Turn(Pin,()=>Pin.Content=drawing);
        // On, not a main action: more light, no color.
        if(pinned)Pin.Background=PinnedFill;else Pin.ClearValue(BackgroundProperty);
    }

    /// <summary>While the user is signing in: who sees the password, and a way out if the page does not let them in.</summary>
    internal void ShowSignIn(bool on)=>SignInRow.Visibility=on?Visibility.Visible:Visibility.Collapsed;

    internal void ShowState(WebPageState state)
    {
        Outside.Visibility=state==WebPageState.Refused?Visibility.Visible:Visibility.Collapsed;
        Message.Visibility=state==WebPageState.Ready?Visibility.Collapsed:Visibility.Visible;
        Warning.Visibility=Retry.Visibility=state==WebPageState.Opening?Visibility.Collapsed:Visibility.Visible;
        MessageDetail.Visibility=state==WebPageState.Opening?Visibility.Collapsed:Visibility.Visible;
        (MessageTitle.Text,MessageDetail.Text)=state switch
        {
            WebPageState.Offline=>English?("No connection","It tries again when it comes back"):("No hay conexión","Se vuelve a intentar al regresar"),
            WebPageState.Refused when shown is {} page=>(UiText.Get(UiStrings.AccountRefusedTitle,WebSession.Keeper(page)),
                UiText.Get(UiStrings.AccountRefusedDetail)+(page.Id=="google-calendar"?" "+UiText.Get(UiStrings.AccountRefusedCalendar):"")),
            WebPageState.Failed=>English?("The page did not open","Try again in a moment"):("La página no abrió","Vuelve a intentarlo en un momento"),
            _=>(English?"Opening…":"Abriendo…","")
        };
    }

    static void Label(Button button,string name){button.ToolTip=name;AutomationProperties.SetName(button,name);}
}
