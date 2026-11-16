using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Scout.Core;
namespace Scout;
internal sealed class FavoritesWindow : Window
{
    readonly ListBox list=new(){DisplayMemberPath="Title",MinHeight=180,Background=System.Windows.Media.Brushes.Transparent,Foreground=System.Windows.Media.Brushes.White};
    readonly List<Favorite> favorites;
    internal List<Favorite> Favorites=>favorites.ToList();
    internal FavoritesWindow(IEnumerable<Favorite> source)
    {
        favorites=source.ToList();Style=(Style)Application.Current.FindResource("ScoutWindow");Title="Scout · Favoritos";Width=650;Height=480;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var panel=new DockPanel{Margin=new Thickness(18)};Content=panel;
        var note=new TextBlock{Text="Orden, nombre, alias y atajo global. Los alias exactos tienen prioridad al buscar.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)};DockPanel.SetDock(note,Dock.Top);panel.Children.Add(note);
        var buttons=new WrapPanel{Margin=new Thickness(0,12,0,0)};DockPanel.SetDock(buttons,Dock.Bottom);panel.Children.Add(buttons);
        var notice=new TextBlock{TextWrapping=TextWrapping.Wrap,Foreground=System.Windows.Media.Brushes.Salmon,Margin=new Thickness(0,8,0,0)};DockPanel.SetDock(notice,Dock.Bottom);panel.Children.Add(notice);
        void Add(string label,Action run){var b=new Button{Content=label};b.Click+=(_,_)=>{try{notice.Text="";run();}catch(Exception ex){notice.Text=ex.Message;}};buttons.Children.Add(b);}
        void Refresh(int index=0){list.ItemsSource=null;list.ItemsSource=favorites;list.SelectedIndex=Math.Clamp(index,0,Math.Max(0,favorites.Count-1));}
        void Edit(Favorite value,bool fresh){var edited=EditFavorite(this,value,favorites);if(edited is null)return;if(fresh)favorites.Add(edited);else favorites[favorites.FindIndex(f=>f.Id==value.Id)]=edited;Refresh(favorites.FindIndex(f=>f.Id==edited.Id));}
        Add("Editar",()=>{if(list.SelectedItem is Favorite f)Edit(f,false);});
        Add("Quitar",()=>{if(list.SelectedItem is Favorite f){favorites.Remove(f);Refresh();}});
        void Move(int delta){int i=list.SelectedIndex,j=i+delta;if(i<0||j<0||j>=favorites.Count)return;(favorites[i],favorites[j])=(favorites[j],favorites[i]);Refresh(j);}
        Add("Subir",()=>Move(-1));Add("Bajar",()=>Move(1));
        Add("Archivo",()=>{var d=new Microsoft.Win32.OpenFileDialog();if(d.ShowDialog(this)==true)Edit(new(Guid.NewGuid().ToString(),System.IO.Path.GetFileName(d.FileName),d.FileName,"Archivo"),true);});
        Add("Carpeta",()=>{var d=new Microsoft.Win32.OpenFolderDialog();if(d.ShowDialog(this)==true)Edit(new(Guid.NewGuid().ToString(),System.IO.Path.GetFileName(d.FolderName),d.FolderName,"Carpeta"),true);});
        Add("Comando",()=>
        {
            var dialog=new Window{Owner=this,Title="Elegir comando",Width=460,Height=180,WindowStartupLocation=WindowStartupLocation.CenterOwner,Style=Style};var stack=new StackPanel{Margin=new Thickness(16)};dialog.Content=stack;
            var choice=new ComboBox{ItemsSource=CommandCatalog.All,DisplayMemberPath="Title",SelectedIndex=0};stack.Children.Add(choice);var button=new Button{Content="Elegir"};stack.Children.Add(button);button.Click+=(_,_)=>dialog.DialogResult=true;
            if(dialog.ShowDialog()==true&&choice.SelectedItem is CommandSpec c)Edit(new(Guid.NewGuid().ToString(),c.Title,"cmd:"+c.Id,"Sistema",c.Category),true);
        });
        Add("Guardar",()=>DialogResult=true);panel.Children.Add(list);Refresh();
    }
    internal static Favorite? EditFavorite(Window owner,Favorite value,IEnumerable<Favorite> existing)
    {
        var dialog=new Window{Owner=owner,Title="Scout · Editar favorito",Width=520,Height=410,WindowStartupLocation=WindowStartupLocation.CenterOwner,Style=(Style)Application.Current.FindResource("ScoutWindow")};var panel=new StackPanel{Margin=new Thickness(20)};dialog.Content=panel;
        TextBox Field(string label,string text){panel.Children.Add(new TextBlock{Text=label,Margin=new Thickness(0,8,0,4)});var box=new TextBox{Text=text};panel.Children.Add(box);return box;}
        var title=Field("Nombre",value.Title);var alias=Field("Alias (opcional)",value.Alias);var hotkey=Field("Atajo global (opcional)",value.Key==0?"Sin atajo":Hotkeys.Describe(value.Modifiers,value.Key));hotkey.IsReadOnly=true;uint mods=value.Modifiers,key=value.Key;
        hotkey.PreviewKeyDown+=(_,e)=>
        {
            e.Handled=true;var k=e.Key==Key.System?e.SystemKey:e.Key;if(k is Key.Back or Key.Delete){mods=key=0;hotkey.Text="Sin atajo";return;}
            uint m=0;if(Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))m|=1;if(Keyboard.Modifiers.HasFlag(ModifierKeys.Control))m|=2;if(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))m|=4;if(Keyboard.Modifiers.HasFlag(ModifierKeys.Windows))m|=8;uint vk=(uint)KeyInterop.VirtualKeyFromKey(k);if(Hotkeys.Valid(m,vk)){mods=m;key=vk;hotkey.Text=Hotkeys.Describe(m,vk);}
        };
        panel.Children.Add(new TextBlock{Text=value.Target,TextTrimming=TextTrimming.CharacterEllipsis,Foreground=System.Windows.Media.Brushes.Gray,Margin=new Thickness(0,10,0,10)});
        var error=new TextBlock{TextWrapping=TextWrapping.Wrap,Foreground=System.Windows.Media.Brushes.Salmon};panel.Children.Add(error);Favorite? result=null;var save=new Button{Content="Guardar"};panel.Children.Add(save);save.Click+=(_,_)=>{try{var candidate=value with{Title=title.Text.Trim(),Alias=alias.Text.Trim(),Modifiers=mods,Key=key};FavoriteRules.Validate(candidate,existing);result=candidate;dialog.DialogResult=true;}catch(Exception ex){error.Text=ex.Message;}};
        return dialog.ShowDialog()==true?result:null;
    }
}
