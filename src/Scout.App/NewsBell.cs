using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scout.Core;
namespace Scout;

/// <summary>The icon the bar gets only while a page has something new: that page's own, or a bell with the total when
/// there are several. There is never more than one.</summary>
internal sealed class NewsBell : Grid
{
    // Material Symbols, Apache 2.0
    static readonly Geometry Chat=Glyph("M20 2H4c-1.1 0-1.99.9-1.99 2L2 22l4-4h14c1.1 0 2-.9 2-2V4c0-1.1-.9-2-2-2zM6 9h12v2H6V9zm8 5H6v-2h8v2zm4-6H6V6h12v2z"),
        Calendar=Glyph("M17 12h-5v5h5v-5zM16 1v2H8V1H6v2H5c-1.11 0-1.99.9-1.99 2L3 19c0 1.1.89 2 2 2h14c1.1 0 2-.9 2-2V5c0-1.1-.9-2-2-2h-1V1h-2zm3 18H5V8h14v11z"),
        Bell=Glyph("M12 22c1.1 0 2-.9 2-2h-4c0 1.1.89 2 2 2zm6-6v-5c0-3.07-1.64-5.64-4.5-6.32V4c0-.83-.67-1.5-1.5-1.5s-1.5.67-1.5 1.5v.68C7.63 5.36 6 7.92 6 11v5l-2 2v1h16v-1l-2-2z");

    readonly System.Windows.Shapes.Path drawing=new(){Width=20,Height=20,Stretch=Stretch.Uniform};
    readonly Image own=new(){Width=20,Height=20};
    readonly TextBlock number=new(){FontSize=10.5,FontWeight=FontWeights.Bold,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};

    internal event Action? Pressed;

    internal NewsBell()
    {
        Width=40;Height=36;
        drawing.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,"Ink");
        RenderOptions.SetBitmapScalingMode(own,BitmapScalingMode.HighQuality);
        var button=new Button{Width=36,Height=32,Padding=new Thickness(0),Margin=new Thickness(0),Focusable=false,Content=new Grid{Children={drawing,own}}};
        button.SetResourceReference(StyleProperty,"QuietButton");
        button.Click+=(_,_)=>Pressed?.Invoke();
        var badge=new Border{MinWidth=16,Height=16,CornerRadius=new CornerRadius(8),Padding=new Thickness(4,0,4,0),HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top,IsHitTestVisible=false,Child=number};
        badge.SetResourceReference(Border.BackgroundProperty,"ButtonAccent");
        number.SetResourceReference(TextBlock.ForegroundProperty,"ButtonAccentInk");
        Children.Add(button);Children.Add(badge);
        Button=button;
    }

    internal Button Button{get;}
    internal string Number=>number.Text;

    /// <param name="page">The page with news, or null when there are several.</param>
    internal void Show(WebWidgetDescriptor? page,BitmapSource? icon,int count,bool english)
    {
        drawing.Data=page is null?Bell:page.IconKey=="calendar"?Calendar:page.IconKey=="message-circle"?Chat:Bell;
        own.Source=page is null?null:icon;
        drawing.Visibility=own.Source is null?Visibility.Visible:Visibility.Collapsed;
        number.Text=count>99?"99+":count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string name=page is null?english?$"{count} new notices":$"{count} avisos nuevos":page.Title+", "+WebNap.Words(page,count,english);
        Button.ToolTip=name;
        AutomationProperties.SetName(Button,name);
    }

    static Geometry Glyph(string data){var shape=Geometry.Parse(data);shape.Freeze();return shape;}
}
