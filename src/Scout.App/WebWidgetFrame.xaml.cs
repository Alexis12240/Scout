using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scout.Core;
namespace Scout;

internal enum WebPageState{Opening,Ready,Offline,Failed}

/// <summary>The glass around a web page: its icon, its name and three buttons; and what it says while there is no page to show.</summary>
public partial class WebWidgetFrame : UserControl
{
    internal event Action? PinRequested,ExpandRequested,CloseRequested,RetryRequested;

    static readonly Brush PinnedFill=Frozen(Color.FromArgb(0x70,255,255,255));
    static SolidColorBrush Frozen(Color color){var brush=new SolidColorBrush(color);brush.Freeze();return brush;}
    static bool English=>UiText.Language.StartsWith("en",StringComparison.OrdinalIgnoreCase);

    public WebWidgetFrame()
    {
        InitializeComponent();
        Label(Expand,English?"Open in the large panel":"Ampliar al panel grande");
        Label(CloseButton,English?"Close":"Cerrar");
        Retry.Content=English?"Retry":"Reintentar";
        Pin.Click+=(_,_)=>PinRequested?.Invoke();
        Expand.Click+=(_,_)=>ExpandRequested?.Invoke();
        CloseButton.Click+=(_,_)=>CloseRequested?.Invoke();
        Retry.Click+=(_,_)=>RetryRequested?.Invoke();
        ShowPinned(false);
        ShowState(WebPageState.Opening);
    }

    internal FrameworkElement Handle=>Header;
    internal FrameworkElement Slot=>PageSlot;

    internal void ShowPage(WebWidgetDescriptor page,BitmapSource? icon)
    {
        Title.Text=page.Title;
        Drawing.Data=(Geometry)Resources[page.IconKey switch{"message-circle"=>"ChatGlyph","calendar"=>"CalendarGlyph",_=>"MusicGlyph"}];
        Own.Source=icon;
        Drawing.Visibility=icon is null?Visibility.Visible:Visibility.Collapsed;
    }

    internal void ShowPinned(bool pinned)
    {
        Label(Pin,pinned?English?"Stop keeping it open":"Dejar de fijar":English?"Keep open when Scout hides":"Fijar: sigue abierta cuando Scout se esconde");
        // On, not a main action: more light, no color.
        if(pinned)Pin.Background=PinnedFill;else Pin.ClearValue(BackgroundProperty);
    }

    internal void ShowState(WebPageState state)
    {
        Message.Visibility=state==WebPageState.Ready?Visibility.Collapsed:Visibility.Visible;
        Warning.Visibility=Retry.Visibility=state==WebPageState.Opening?Visibility.Collapsed:Visibility.Visible;
        MessageDetail.Visibility=state==WebPageState.Opening?Visibility.Collapsed:Visibility.Visible;
        (MessageTitle.Text,MessageDetail.Text)=state switch
        {
            WebPageState.Offline=>English?("No connection","It tries again when it comes back"):("No hay conexión","Se vuelve a intentar al regresar"),
            WebPageState.Failed=>English?("The page did not open","Try again in a moment"):("La página no abrió","Vuelve a intentarlo en un momento"),
            _=>(English?"Opening…":"Abriendo…","")
        };
    }

    static void Label(Button button,string name){button.ToolTip=name;AutomationProperties.SetName(button,name);}
}
