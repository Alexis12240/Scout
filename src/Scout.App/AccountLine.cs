using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Scout.Core;
namespace Scout;

/// <summary>How the account of a page is, in words and with an icon, and the button for what can be done with it.</summary>
internal sealed class AccountLine
{
    static readonly Brush Green=Frozen(0x6F,0xD6,0x8A),Amber=Frozen(0xFF,0xB9,0x30);
    // Material Symbols, Apache 2.0
    static readonly Geometry Done=Drawing("M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm-2 15l-5-5 1.41-1.41L10 14.17l7.59-7.59L19 8l-9 9z"),
        Warning=Drawing("M1 21h22L12 2 1 21zm12-3h-2v-2h2v2zm0-4h-2v-4h2v4z");

    readonly string page;
    readonly Func<WebAccount> now;
    readonly bool signOut;
    readonly Path symbol=new(){Width=14,Height=14,Stretch=Stretch.Uniform,Margin=new Thickness(0,0,5,0),VerticalAlignment=VerticalAlignment.Center};
    readonly TextBlock words=new(){FontSize=12.5,VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap};

    internal StackPanel State{get;}=new(){Orientation=Orientation.Horizontal,Margin=new Thickness(0,1,0,0)};
    internal Button Act{get;}=new(){Margin=new Thickness(0),VerticalAlignment=VerticalAlignment.Center};

    /// <param name="signOut">Whether the button also closes the session; if not, it leaves once there is one.</param>
    internal AccountLine(string page,Func<WebAccount> now,Action press,bool signOut)
    {
        this.page=page;this.now=now;this.signOut=signOut;
        words.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        State.Children.Add(symbol);State.Children.Add(words);
        Act.Click+=(_,_)=>press();
        AutomationProperties.SetLiveSetting(words,AutomationLiveSetting.Polite);
        Refresh();
    }

    internal void Refresh()
    {
        var state=now();
        words.Text=UiText.Get(WebAccounts.Text(state));
        symbol.Visibility=state is WebAccount.In or WebAccount.Refused?Visibility.Visible:Visibility.Collapsed;
        (symbol.Data,symbol.Fill)=state==WebAccount.In?(Done,Green):(Warning,Amber);
        string action=UiText.Get(WebAccounts.Act(state));
        Act.Content=action;
        AutomationProperties.SetName(Act,action+", "+page);
        Act.SetResourceReference(FrameworkElement.StyleProperty,state==WebAccount.In?"QuietButton":"SecondaryButton");
        // Without fill, its words start where those above do.
        if(Act.HorizontalAlignment==HorizontalAlignment.Left)Act.Margin=new Thickness(state==WebAccount.In?-14:0,Act.Margin.Top,0,0);
        Act.Visibility=state==WebAccount.In&&!signOut?Visibility.Collapsed:Visibility.Visible;
    }

    static Geometry Drawing(string path){var made=Geometry.Parse(path);made.Freeze();return made;}
    static Brush Frozen(byte r,byte g,byte b){var brush=new SolidColorBrush(Color.FromRgb(r,g,b));brush.Freeze();return brush;}
}
