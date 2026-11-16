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
        foreach(var id in favoriteKeys.Keys)Native.UnregisterHotKey(source.Handle,id);favoriteKeys.Clear();Register(old);Notify(UiText.TranslateLabel("Un atajo está ocupado. Se conservan los favoritos anteriores."));return false;
    }
    bool CommitFavorites(List<Favorite> next)
    {
        var old=settings.Favorites;if(!RegisterFavoriteKeys(next))return false;
        try{settings.Favorites=next;settings.Save();return true;}
        catch(Exception ex){settings.Favorites=old;RegisterFavoriteKeys(old);Notify(UiText.TranslateLabel("No se guardaron los cambios de favoritos: ")+ex.Message);return false;}
    }
    string ResolveFavoriteTarget(Favorite f)=>LauncherHistory.ReconcileApplications(new[]{new UsageItem(f.Title,f.Target,f.Kind,f.Project,1,DateTime.UnixEpoch)},apps,ShortcutMetadata.CachedTarget).FirstOrDefault()?.Target??f.Target;
    ResultItem FavoriteItem(Favorite f)
    {
        var command=f.Target.StartsWith("cmd:")?CommandCatalog.All.FirstOrDefault(c=>"cmd:"+c.Id==f.Target):null;
        string target=ResolveFavoriteTarget(f);
        return new(new(f.Title,target,f.Project,UiText.TranslateLabel("Favorito · ")+f.Alias,f.Kind),"Fijados",command);
    }
    async Task PinSelected(ResultItem result)
    {
        var existing=settings.Favorites.FirstOrDefault(f=>f.Target.Equals(result.Hit.Path,StringComparison.OrdinalIgnoreCase));

        var dialog=new FavoriteEditorPage(existing??new(Guid.NewGuid().ToString(),result.Title,result.Hit.Path,result.Hit.Kind,result.Hit.Project),settings.Favorites,SetHotkeyCapture){Owner=this};
        ShowInternalWindow(dialog,async accepted=>
        {
            SetHotkeyCapture(false);if(!accepted||dialog.Result is not Favorite f)return;
            var next=existing is null?settings.Favorites.Append(f).ToList():settings.Favorites.Select(item=>item.Id==f.Id?f:item).ToList();if(CommitFavorites(next))await RefreshResults();
        });
        await Task.CompletedTask;
    }
    async Task ManageFavorites()
    {
        var dialog=new FavoritesWindow(settings.Favorites,SmartSuggestions(200),apps,settings.HiddenSuggestions,settings.AutomaticFavorites){Owner=this,Capture=SetHotkeyCapture};
        ShowInternalWindow(dialog,async accepted=>{SetHotkeyCapture(false);if(accepted&&CommitFavorites(dialog.Favorites)){settings.HiddenSuggestions=dialog.HiddenSuggestions;try{settings.Save();}catch(Exception ex){Notify(UiText.TranslateLabel("No se guardaron las sugerencias ocultas: ")+ex.Message);}await RefreshResults();}});
        await Task.CompletedTask;
    }
    async Task ExecuteFavorite(Favorite favorite)
    {
        var target=Native.Capture();if(Native.ValidExternal(target))previous=target;
        if(favorite.Target.StartsWith("cmd:")&&!CommandCatalog.All.Any(c=>"cmd:"+c.Id==favorite.Target)){ShowScout();Notify(UiText.TranslateLabel("El comando de este favorito ya no está disponible."));return;}
        await ExecuteItem(FavoriteItem(favorite));
    }
}
