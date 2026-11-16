using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Scout.Core;
namespace Scout;
internal sealed class FavoritesWindow : InternalPageWindow
{
    readonly ListBox list=new(){DisplayMemberPath="Title",MinHeight=100,Background=Brushes.Transparent,BorderThickness=new Thickness(0)};
    readonly List<Favorite> favorites;
    internal List<Favorite> Favorites=>favorites.ToList();
    internal Action<bool>? Capture;
    Action? back;
    internal override bool GoBack(){if(back is null)return false;var action=back;back=null;action();return true;}
    internal FavoritesWindow(IEnumerable<Favorite> source)
    {
        favorites=source.ToList();Style=(Style)Application.Current.FindResource("ScoutWindow");Title="Scout · Favoritos";Width=650;Height=480;
        var host=new Grid();Content=host;
        var panel=new DockPanel{Margin=new Thickness(10)};host.Children.Add(panel);
        var note=new TextBlock{Text="Tus favoritos conservan este orden. Personaliza su nombre, alias y atajo.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)};DockPanel.SetDock(note,Dock.Top);panel.Children.Add(note);
        var buttons=new WrapPanel{Margin=new Thickness(0,12,0,0)};DockPanel.SetDock(buttons,Dock.Bottom);panel.Children.Add(buttons);
        var notice=new TextBlock{TextWrapping=TextWrapping.Wrap,Foreground=Brushes.Salmon,Margin=new Thickness(0,8,0,0)};DockPanel.SetDock(notice,Dock.Bottom);panel.Children.Add(notice);
        void Add(string label,Action run){var button=new Button{Content=label};button.Click+=(_,_)=>{try{notice.Text="";run();}catch(Exception ex){notice.Text=ex.Message;}};buttons.Children.Add(button);}
        void Refresh(int index=0){list.ItemsSource=null;list.ItemsSource=favorites;list.SelectedIndex=Math.Clamp(index,0,Math.Max(0,favorites.Count-1));}
        void Edit(Favorite value,bool fresh)
        {
            var editor=new FavoriteEditor(value,favorites){CaptureStarted=()=>Capture?.Invoke(true),CaptureEnded=()=>Capture?.Invoke(false)};
            panel.Visibility=Visibility.Collapsed;host.Children.Add(editor);
            void Back(){back=null;Capture?.Invoke(false);host.Children.Remove(editor);panel.Visibility=Visibility.Visible;list.Focus();}
            back=Back;editor.Cancelled=Back;
            editor.Saved=edited=>{if(fresh)favorites.Add(edited);else favorites[favorites.FindIndex(f=>f.Id==value.Id)]=edited;Back();Refresh(favorites.FindIndex(f=>f.Id==edited.Id));};
        }
        Add("Editar",()=>{if(list.SelectedItem is Favorite f)Edit(f,false);});
        list.MouseDoubleClick+=(_,_)=>{if(list.SelectedItem is Favorite f)Edit(f,false);};
        Add("Quitar",()=>{if(list.SelectedItem is Favorite f){favorites.Remove(f);Refresh();}});
        void Move(int delta){int i=list.SelectedIndex,j=i+delta;if(i<0||j<0||j>=favorites.Count)return;(favorites[i],favorites[j])=(favorites[j],favorites[i]);Refresh(j);}
        Add("Subir",()=>Move(-1));Add("Bajar",()=>Move(1));
        Add("Archivo",()=>{var picker=new Microsoft.Win32.OpenFileDialog();if(picker.ShowDialog(DialogOwner)==true)Edit(new(Guid.NewGuid().ToString(),System.IO.Path.GetFileName(picker.FileName),picker.FileName,"Archivo"),true);});
        Add("Carpeta",()=>{var picker=new Microsoft.Win32.OpenFolderDialog();if(picker.ShowDialog(DialogOwner)==true)Edit(new(Guid.NewGuid().ToString(),System.IO.Path.GetFileName(picker.FolderName),picker.FolderName,"Carpeta"),true);});
        Add("Comando",()=>
        {
            var chooser=new DockPanel{Margin=new Thickness(10)};panel.Visibility=Visibility.Collapsed;host.Children.Add(chooser);
            var row=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};DockPanel.SetDock(row,Dock.Bottom);chooser.Children.Add(row);
            var choice=new ListBox{ItemsSource=CommandCatalog.All,DisplayMemberPath="Title",SelectedIndex=0,Background=Brushes.Transparent,BorderThickness=new Thickness(0)};chooser.Children.Add(choice);
            var cancel=new Button{Content="Volver"};row.Children.Add(cancel);void Back(){back=null;host.Children.Remove(chooser);panel.Visibility=Visibility.Visible;}back=Back;cancel.Click+=(_,_)=>Back();
            var select=new Button{Content="Elegir comando"};row.Children.Add(select);select.Click+=(_,_)=>{if(choice.SelectedItem is CommandSpec c){back=null;host.Children.Remove(chooser);panel.Visibility=Visibility.Visible;Edit(new(Guid.NewGuid().ToString(),c.Title,"cmd:"+c.Id,"Sistema",c.Category),true);}};
        });
        Add("Guardar cambios",()=>Complete(true));panel.Children.Add(list);Refresh();
    }
}
