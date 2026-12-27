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
        Label(Expand,English?"Open in the large panel":"Ampliar al panel grande");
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
        ShowPinned(false);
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
        WelcomeSlot.Visibility=on?Visibility.Visible:Visibility.Collapsed;
        PageBack.Visibility=PageSlot.Visibility=on?Visibility.Collapsed:Visibility.Visible;
        // The page has not been asked for: there is nothing of it to pin, enlarge or go back in.
        Home.IsHitTestVisible=Home.Focusable=!on&&WelcomeSlot.Children.Count>0;
        if(Home.IsHitTestVisible)Label(Home,shown?.IconKey=="calendar"?English?"Back to the start, with your events":"Volver al principio, con tus eventos":English?"Back to the start, with what is playing":"Volver al principio, con lo que suena");else Home.ToolTip=null;
        ShowArrows();
    }

    /// <summary>How tall the whole frame is with the welcome in it.</summary>
    internal double HeightWithWelcome(double width)
    {
        // What changed inside is only told outwards at the next layout; until then the measure of before would be given again.
        Forget(this);
        Measure(new Size(width,double.PositiveInfinity));
        return Math.Ceiling(DesiredSize.Height);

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

    internal void ShowPinned(bool pinned)
    {
        Label(Pin,pinned?English?"Stop keeping it open":"Dejar de fijar":English?"Keep open when Scout hides":"Fijar: sigue abierta cuando Scout se esconde");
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
