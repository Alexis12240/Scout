using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
namespace Scout;
internal sealed class FoldersWindow : Window
{
    readonly ListBox list=new() { Margin=new Thickness(12), Background=System.Windows.Media.Brushes.Transparent, Foreground=System.Windows.Media.Brushes.White, BorderThickness=new Thickness(0) };
    internal List<string> Roots => list.Items.Cast<string>().ToList();
    internal FoldersWindow(IEnumerable<string> roots)
    {
        Style=(Style)Application.Current.FindResource("ScoutWindow");
        Title="Scout · Carpetas de proyectos"; Width=660; Height=360; WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var panel=new DockPanel(); Content=panel;
        var note=new TextBlock { Text="Selecciona solo carpetas que quieras buscar. Se excluyen dependencias, compilaciones y archivos ocultos.", TextWrapping=TextWrapping.Wrap, Margin=new Thickness(16) };
        DockPanel.SetDock(note,Dock.Top); panel.Children.Add(note);
        var buttons=new StackPanel { Orientation=Orientation.Horizontal, HorizontalAlignment=HorizontalAlignment.Right };
        DockPanel.SetDock(buttons,Dock.Bottom); panel.Children.Add(buttons);
        void Button(string text,RoutedEventHandler action) { var b=new Button { Content=text }; b.Click+=action; buttons.Children.Add(b); }
        Button("Añadir carpeta",(_,_)=>
        {
            var dialog=new OpenFolderDialog { Title="Carpeta de proyecto" };
            if(dialog.ShowDialog(this)==true && !Roots.Contains(dialog.FolderName,StringComparer.OrdinalIgnoreCase)) list.Items.Add(dialog.FolderName);
        });
        Button("Quitar",(_,_)=> { if(list.SelectedItem is string root) list.Items.Remove(root); });
        Button("Guardar",(_,_)=>DialogResult=true); panel.Children.Add(list);
        foreach(var root in roots)list.Items.Add(root);
    }
}
