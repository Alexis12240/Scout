using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Scout.Core;
namespace Scout;
// Content of the About internal page: one centered group (mascot, name, summary, version)
// with its two actions directly underneath, so the page has no stray empty area.
internal static class AboutPage
{
    internal static FrameworkElement Build(string brandColor,string version,Action checkUpdates,Action done)
    {
        var group=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,MaxWidth=440*Glass.TextScale.Row,Margin=new Thickness(18)};
        group.Children.Add(new Image{Source=BrandArt.Vector(brandColor),Width=64,Height=64,Margin=new Thickness(0,0,0,12)});
        var heading=new TextBlock{Text="Scout",FontSize=24,FontWeight=FontWeights.SemiBold,HorizontalAlignment=HorizontalAlignment.Center};heading.SetResourceReference(TextBlock.ForegroundProperty,"Ink");group.Children.Add(heading);
        group.Children.Add(Line(UiText.Get(UiStrings.AboutSummary),13,new Thickness(0,8,0,0)));
        group.Children.Add(Line(UiText.Get(UiStrings.AboutVersion,version),12.5,new Thickness(0,4,0,0)));
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,24,0,0)};
        var updates=new Button{Content=UiText.Get(UiStrings.UpdatesCheck),Margin=new Thickness(0,0,8,0)};updates.Click+=(_,_)=>checkUpdates();actions.Children.Add(updates);
        var finish=new Button{Content=UiText.Get(UiStrings.AboutDone),MinWidth=108,Margin=new Thickness(0)};finish.SetResourceReference(FrameworkElement.StyleProperty,"PrimaryButton");finish.Click+=(_,_)=>done();actions.Children.Add(finish);
        group.Children.Add(actions);
        // What Scout is made with, folded: the few who look for it find it here.
        var licenses=new StackPanel{Margin=new Thickness(0,12,0,0)};
        licenses.Children.Add(Line(UiText.Get(UiStrings.AboutCredits),12.5,new Thickness(0)));
        string folder=System.IO.Path.Combine(AppContext.BaseDirectory,"licenses");
        if(System.IO.Directory.Exists(folder))
        {
            var texts=new Button{Content=UiText.Get(UiStrings.AboutLicenseTexts),HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,12,0,0)};
            texts.Click+=(_,_)=>{OffWindow.OpenAside(()=>System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder){UseShellExecute=true})?.Dispose(),"about-licenses");};licenses.Children.Add(texts);
        }
        group.Children.Add(new Expander{Header=UiText.Get(UiStrings.AboutLicenses),Content=licenses,IsExpanded=false,HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,20,0,0)});
        // Fill the viewport so the group is centered, and still scroll when the window is very short.
        var scroll=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto};scroll.SetResourceReference(Control.ForegroundProperty,"Ink");
        var frame=new Grid{Children={group}};frame.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty,"Ink");frame.SetBinding(FrameworkElement.MinHeightProperty,new Binding(nameof(ScrollViewer.ViewportHeight)){Source=scroll});
        scroll.Content=frame;return scroll;
    }
    static TextBlock Line(string text,double size,Thickness margin)
    {
        var line=new TextBlock{Text=text,FontSize=size,TextWrapping=TextWrapping.Wrap,TextAlignment=TextAlignment.Center,Margin=margin};
        line.SetResourceReference(TextBlock.ForegroundProperty,"Muted");return line;
    }
}
