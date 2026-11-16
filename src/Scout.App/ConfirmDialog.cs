using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Scout.Core;
namespace Scout;
internal static class ConfirmDialog
{
    static readonly System.Collections.Generic.HashSet<Window> activeOwners=[];
    internal static bool Ask(Window owner,string message)
    {
        if(!activeOwners.Add(owner))return false;
        try{var dialog=Create(owner,message);return dialog.ShowDialog()==true;}
        finally{activeOwners.Remove(owner);}
    }
    // Separate construction allows layout and native-composition verification
    // without presenting a modal dialog or executing the requested action.
    internal static MaterialWindow Create(Window owner,string message)
    {
        var dialog=new MaterialWindow{Owner=owner,Title=UiText.Get(UiStrings.Surface45),Width=420,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,Style=(Style)Application.Current.FindResource("ScoutWindow")};
        var panel=new StackPanel{Margin=new Thickness(20)};dialog.Surface.Child=panel;
        var header=new DockPanel{LastChildFill=true,Margin=new Thickness(0,0,0,20),Background=Brushes.Transparent};panel.Children.Add(header);
        var close=new Button{Content="×",ToolTip=UiText.Get(UiStrings.Surface46),Width=28,Height=28,Padding=new Thickness(0),Margin=new Thickness(0),FontSize=20};DockPanel.SetDock(close,Dock.Right);header.Children.Add(close);close.Click+=(_,_)=>dialog.DialogResult=false;
        System.Windows.Automation.AutomationProperties.SetName(close,UiText.Get(UiStrings.Surface47));
        var icon=new Image{Width=22,Height=22,Margin=new Thickness(0,0,9,0)};icon.SetResourceReference(Image.SourceProperty,"BrandWindowIcon");header.Children.Add(icon);
        header.Children.Add(new TextBlock{Text="Scout",FontSize=15,VerticalAlignment=VerticalAlignment.Center});
        header.MouseLeftButtonDown+=(_,e)=>{if(e.ChangedButton==MouseButton.Left&&!close.IsMouseOver){dialog.DragMove();e.Handled=true;}};
        panel.Children.Add(new TextBlock{Text=message,TextWrapping=TextWrapping.Wrap,FontSize=15,Margin=new Thickness(0,0,0,22)});
        var row=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};panel.Children.Add(row);
        var cancel=new Button{Content=UiText.Get(UiStrings.Surface47),IsCancel=true,MinWidth=90};cancel.SetResourceReference(FrameworkElement.StyleProperty,"SecondaryButton");var accept=new Button{Content=UiText.Get(UiStrings.Surface48),MinWidth=90};accept.SetResourceReference(FrameworkElement.StyleProperty,"PrimaryButton");row.Children.Add(cancel);row.Children.Add(accept);accept.Click+=(_,_)=>dialog.DialogResult=true;dialog.Loaded+=(_,_)=>cancel.Focus();return dialog;
    }
}
