using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;
public partial class MainWindow
{
    readonly Dictionary<int,Favorite> favoriteKeys=new();
    bool RegisterFavoriteKeys(List<Favorite> next)
    {
        if(source is null)return false;
        var old=favoriteKeys.Values.ToList();foreach(var id in favoriteKeys.Keys)Native.UnregisterHotKey(source.Handle,id);favoriteKeys.Clear();
        bool Register(IEnumerable<Favorite> values){int id=100;foreach(var f in values.Where(f=>f.Key!=0)){if(f.Key==settings.HotkeyKey&&f.Modifiers==settings.HotkeyModifiers)return false;if(!Native.RegisterHotKey(source.Handle,id,0x4000|f.Modifiers,f.Key))return false;favoriteKeys[id++]=f;}return true;}
        if(Register(next))return true;
        foreach(var id in favoriteKeys.Keys)Native.UnregisterHotKey(source.Handle,id);favoriteKeys.Clear();Register(old);Notify("Un atajo está ocupado. Se conservan los favoritos anteriores.");return false;
    }
    bool CommitFavorites(List<Favorite> next)
    {
        var old=settings.Favorites;if(!RegisterFavoriteKeys(next))return false;
        try{settings.Favorites=next;settings.Save();return true;}
        catch(Exception ex){settings.Favorites=old;RegisterFavoriteKeys(old);Notify("No se guardaron los cambios de favoritos: "+ex.Message);return false;}
    }
    ResultItem FavoriteItem(Favorite f)
    {
        var command=f.Target.StartsWith("cmd:")?CommandCatalog.All.FirstOrDefault(c=>"cmd:"+c.Id==f.Target):null;
        return new(new(f.Title,f.Target,f.Project,"Favorito · "+f.Alias,f.Kind),"Favoritos",command);
    }
    async Task PinSelected(ResultItem result)
    {
        var existing=settings.Favorites.FirstOrDefault(f=>f.Target.Equals(result.Hit.Path,StringComparison.OrdinalIgnoreCase));
        
        if(source is not null){Native.UnregisterHotKey(source.Handle,1);foreach(var id in favoriteKeys.Keys)Native.UnregisterHotKey(source.Handle,id);}windowsKey?.Dispose();windowsKey=null;
        var f=FavoritesWindow.EditFavorite(this,existing??new(Guid.NewGuid().ToString(),result.Title,result.Hit.Path,result.Hit.Kind,result.Hit.Project),settings.Favorites);ApplyWindowsKey();if(source is not null)hotkeyAvailable=Native.RegisterHotKey(source.Handle,1,0x4000|settings.HotkeyModifiers,settings.HotkeyKey);RegisterFavoriteKeys(settings.Favorites);if(f is null)return;
        var next=existing is null?settings.Favorites.Append(f).ToList():settings.Favorites.Select(item=>item.Id==f.Id?f:item).ToList();if(CommitFavorites(next))await RefreshResults();
    }
    async Task ManageFavorites()
    {
        if(source is not null){Native.UnregisterHotKey(source.Handle,1);foreach(var id in favoriteKeys.Keys)Native.UnregisterHotKey(source.Handle,id);}windowsKey?.Dispose();windowsKey=null;
        var dialog=new FavoritesWindow(settings.Favorites){Owner=this};var accepted=dialog.ShowDialog();ApplyWindowsKey();if(source is not null)hotkeyAvailable=Native.RegisterHotKey(source.Handle,1,0x4000|settings.HotkeyModifiers,settings.HotkeyKey);if(accepted!=true){RegisterFavoriteKeys(settings.Favorites);return;}
        if(CommitFavorites(dialog.Favorites))await RefreshResults();
    }
    async Task ExecuteFavorite(Favorite favorite)
    {
        var target=Native.Capture();if(Native.ValidExternal(target))previous=target;
        if(favorite.Target.StartsWith("cmd:")&&!CommandCatalog.All.Any(c=>"cmd:"+c.Id==favorite.Target)){ShowScout();Notify("El comando de este favorito ya no está disponible.");return;}
        await ExecuteItem(FavoriteItem(favorite));
    }
}
