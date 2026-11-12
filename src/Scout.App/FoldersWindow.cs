using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
namespace Scout;
internal sealed class FoldersWindow : InternalPageWindow
{
    readonly ListBox list=new() { Margin=new Thickness(12), Background=System.Windows.Media.Brushes.Transparent,  BorderThickness=new Thickness(0) };
    readonly ListBox excluded=new(){Background=System.Windows.Media.Brushes.Transparent,BorderThickness=new Thickness(0)};
    internal List<string> Excluded=>excluded.Items.Cast<string>().ToList();
    internal List<string> Roots => list.Items.Cast<string>().ToList();
    internal FoldersWindow(IEnumerable<string> roots,IEnumerable<string> exclusions)
    {
        list.UseTheme(Control.ForegroundProperty,"Ink");excluded.UseTheme(Control.ForegroundProperty,"Ink");
        Style=(Style)Application.Current.FindResource("ScoutWindow");
        Title=UiText.TranslateLabel("Scout · Carpetas de proyectos"); Width=660; Height=360; WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var panel=new DockPanel(); Content=panel;
        var note=new TextBlock { Text=UiText.TranslateLabel("Selecciona solo carpetas que quieras buscar. Se excluyen dependencias, compilaciones y archivos ocultos."), TextWrapping=TextWrapping.Wrap, Margin=new Thickness(16) };
        DockPanel.SetDock(note,Dock.Top); panel.Children.Add(note);
        var tabs=new TabControl();tabs.Items.Add(new TabItem{Header=UiText.TranslateLabel("Carpetas a buscar"),Content=list});tabs.Items.Add(new TabItem{Header=UiText.TranslateLabel("Carpetas excluidas"),Content=excluded});tabs.SelectedIndex=0;
        var buttons=new StackPanel { Orientation=Orientation.Horizontal, HorizontalAlignment=HorizontalAlignment.Right };
        DockPanel.SetDock(buttons,Dock.Bottom); panel.Children.Add(buttons);
        void Button(string text,RoutedEventHandler action) { var b=new Button { Content=UiText.TranslateLabel(text) }; b.Click+=action; buttons.Children.Add(b); }
        Button(UiText.TranslateLabel("Añadir carpeta"),(_,_)=>
        {
            var dialog=new OpenFolderDialog { Title=UiText.TranslateLabel("Carpeta de proyecto") };
            if(dialog.ShowDialog(DialogOwner)==true){var target=tabs.SelectedIndex==1?excluded:list;if(!target.Items.Cast<string>().Contains(dialog.FolderName,StringComparer.OrdinalIgnoreCase))target.Items.Add(dialog.FolderName);}
        });
        Button(UiText.TranslateLabel("Quitar"),(_,_)=> { var target=tabs.SelectedIndex==1?excluded:list;if(target.SelectedItem is string root)target.Items.Remove(root); });
        Button(UiText.TranslateLabel("Guardar"),(_,_)=>Complete(true)); panel.Children.Add(tabs);
        foreach(var root in roots)list.Items.Add(root);foreach(var folder in exclusions)excluded.Items.Add(folder);
    }
}
