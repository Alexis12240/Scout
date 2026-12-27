#nullable enable
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using Scout.Core;
namespace Scout;

/// <summary>
/// The window for what stops Scout or its installer: what happened, why, and the technical part folded away.
/// It can open before the theme is ready, so it carries colours of its own, and if it cannot open Windows shows its own box.
/// </summary>
internal static class FailureWindow
{
    internal static void Show(Window? owner,string title,Exception error,string? language)=>Show(owner,title,PlainError.Text(error,language),PlainError.Technical(error),language);
    internal static void Show(Window? owner,string title,string reason,string technical,string? language)
    {
        try{Create(owner is {IsLoaded:true}?owner:null,title,reason,technical,language).ShowDialog();}
        catch(Exception){MessageBox.Show(reason+"\n\n"+technical,title,MessageBoxButton.OK,MessageBoxImage.Error);}
    }

    internal static Window Create(Window? owner,string title,string reason,string technical,string? language)
    {
        string Say(UiString text)=>ScoutLocalization.Text(text,language);
        var (surface,ink,muted)=Colours();
        var window=new Window
        {
            Title=title,Width=420,SizeToContent=SizeToContent.Height,WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,Background=surface,Foreground=ink,
            Owner=owner,ShowInTaskbar=owner is null,Topmost=owner?.Topmost==true,UseLayoutRounding=true,
            WindowStartupLocation=owner is {IsVisible:true}?WindowStartupLocation.CenterOwner:WindowStartupLocation.CenterScreen
        };
        if(Find("UiFont") is FontFamily font)window.FontFamily=font;else if(owner is not null)window.FontFamily=owner.FontFamily;
        window.SourceInitialized+=(_,_)=>{int round=2;_=DwmSetWindowAttribute(new WindowInteropHelper(window).Handle,33,ref round,sizeof(int));};

        var page=new StackPanel{Margin=new Thickness(20),Background=Brushes.Transparent};window.Content=new Border{Child=page};
        page.MouseLeftButtonDown+=(_,e)=>{if(e.ButtonState==MouseButtonState.Pressed)window.DragMove();};
        var heading=new TextBlock{Text=title,Foreground=ink,FontSize=17,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap};
        AutomationProperties.SetHeadingLevel(heading,AutomationHeadingLevel.Level1);page.Children.Add(heading);
        page.Children.Add(new TextBlock{Text=reason,Foreground=muted,FontSize=14,LineHeight=20,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,0)});

        var details=new TextBox{Text=technical,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,Foreground=muted,Background=Brushes.Transparent,BorderThickness=new Thickness(0),FontSize=12,MaxHeight=160,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Padding=new Thickness(0),Margin=new Thickness(-2,8,0,0),Visibility=Visibility.Collapsed};
        AutomationProperties.SetName(details,Say(UiStrings.TechnicalDetails));page.Children.Add(details);

        var row=new DockPanel{Margin=new Thickness(0,28,0,0),LastChildFill=false};page.Children.Add(row);
        var close=Make(Say(UiStrings.SetupClose),"LargePrimaryButton","Primary","#FFA594FF","#FF14121F");close.IsDefault=close.IsCancel=true;close.Click+=(_,_)=>window.Close();
        DockPanel.SetDock(close,Dock.Right);row.Children.Add(close);
        var more=Make(Say(UiStrings.TechnicalDetails),"LargeQuietButton","Quiet","#00FFFFFF","#FFF2F1F7");more.Margin=new Thickness(-(more.Padding.Left>0?more.Padding.Left:16),0,0,0);DockPanel.SetDock(more,Dock.Left);row.Children.Add(more);
        more.Click+=(_,_)=>{details.Visibility=Visibility.Visible;more.Visibility=Visibility.Hidden;details.Focus();};
        window.Loaded+=(_,_)=>close.Focus();return window;
    }

    // Either all three from the theme or none: half a theme could leave white on white.
    static (Brush Surface,Brush Ink,Brush Muted) Colours()
    {
        if(Find("SurfaceBrush") is Brush surface&&Find("Ink") is Brush ink&&Find("Muted") is Brush muted)return(surface,ink,muted);
        if(Find("BaseBrush") is Brush background&&Find("TitleBrush") is Brush title&&Find("TextBrush") is Brush text)return(background,title,text);
        return(Paint("#FF14121F"),Paint("#FFF2F1F7"),Paint("#FFB4B1C4"));
    }
    static object? Find(string key)=>Application.Current?.TryFindResource(key);
    static Brush Paint(string colour){var brush=(Brush)new BrushConverter().ConvertFromInvariantString(colour)!;brush.Freeze();return brush;}
    static Button Make(string text,string appStyle,string setupStyle,string fill,string ink)
    {
        var button=new Button{Content=text,MinWidth=90,Margin=new Thickness(0)};
        if((Find(appStyle)??Find(setupStyle)) is Style style)button.Style=style;
        else
        {
            button.Background=Paint(fill);button.Foreground=Paint(ink);button.FontSize=14;
            button.Template=(ControlTemplate)XamlReader.Parse("<ControlTemplate TargetType='Button' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><Border Background='{TemplateBinding Background}' CornerRadius='18' Padding='16,8'><ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/></Border></ControlTemplate>");
        }
        return button;
    }
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window,int attribute,ref int value,int size);
}
