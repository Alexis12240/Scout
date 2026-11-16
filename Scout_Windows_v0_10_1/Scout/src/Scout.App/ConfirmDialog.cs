using System.Windows;
using System.Windows.Controls;
namespace Scout;
internal static class ConfirmDialog
{
    internal static bool Ask(Window owner,string message)
    {
        var dialog=new Window{Owner=owner,Title="Scout · Confirmar",Width=450,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner,Style=(Style)Application.Current.FindResource("ScoutWindow")};
        var panel=new StackPanel{Margin=new Thickness(22)};dialog.Content=panel;
        panel.Children.Add(new TextBlock{Text=message,TextWrapping=TextWrapping.Wrap,FontSize=14,Margin=new Thickness(0,0,0,20)});
        var row=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};panel.Children.Add(row);
        var cancel=new Button{Content="Cancelar",IsCancel=true,MinWidth=90};var accept=new Button{Content="Confirmar",MinWidth=90};row.Children.Add(cancel);row.Children.Add(accept);accept.Click+=(_,_)=>dialog.DialogResult=true;dialog.Loaded+=(_,_)=>cancel.Focus();return dialog.ShowDialog()==true;
    }
}
