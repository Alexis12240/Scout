using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;
public partial class MainWindow
{
    readonly HotkeyRegistrations hotkeys=new();
    bool hotkeyCapture=>hotkeys.Capturing;
    bool RegisterFavoriteKeys(List<Favorite> next)
    {
        var result=hotkeys.ReplaceFavorites(next,settings.HotkeyModifiers,settings.HotkeyKey);
        if(result==FavoriteKeysResult.RestoredPrevious)Notify(UiText.Get(UiStrings.ShortcutUsePreviousFavorites));
        return result==FavoriteKeysResult.Applied;
    }
    bool CommitFavorites(List<Favorite> next)
    {
        var old=settings.Favorites;if(!RegisterFavoriteKeys(next))return false;
        try{settings.Favorites=next;settings.Save();ApplyShortcuts();return true;}
        catch(Exception ex){settings.Favorites=old;RegisterFavoriteKeys(old);NotifyFailure(UiText.Get(UiStrings.FavoriteChangesWereNot)+PlainError.Text(ex,UiText.Language));return false;}
    }
    string ResolveFavoriteTarget(Favorite f)=>LauncherHistory.ReconcileApplications(new[]{new UsageItem(f.Title,f.Target,f.Kind,f.Project,1,DateTime.UnixEpoch)},apps,ShortcutMetadata.CachedTarget).FirstOrDefault()?.Target??f.Target;
    ResultItem FavoriteItem(Favorite f)
    {
        var command=f.Target.StartsWith("cmd:")?CommandCatalog.All.FirstOrDefault(c=>"cmd:"+c.Id==f.Target):null;
        string target=ResolveFavoriteTarget(f);
        return new(new(f.Title,target,f.Project,UiText.Get(UiStrings.Favorite)+f.Alias,f.Kind),ResultGroups.Pinned,command);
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
        ShowInternalWindow(dialog,async accepted=>{SetHotkeyCapture(false);if(accepted&&CommitFavorites(dialog.Favorites)){settings.HiddenSuggestions=dialog.HiddenSuggestions;try{settings.Save();}catch(Exception ex){NotifyFailure(UiText.Get(UiStrings.HiddenSuggestionsWereNot)+PlainError.Text(ex,UiText.Language));}await RefreshResults();}});
        await Task.CompletedTask;
    }
    async Task ExecuteFavorite(Favorite favorite)
    {
        var target=Native.Capture();if(Native.ValidExternal(target))previous=target;
        if(favorite.Target.StartsWith("cmd:")&&!CommandCatalog.All.Any(c=>"cmd:"+c.Id==favorite.Target)){ShowScout();NotifyFailure(UiText.Get(UiStrings.FavoriteCommandUnavailable));return;}
        await ExecuteItem(FavoriteItem(favorite));
    }
    sealed class WindowHotkeyRegistrar(IntPtr window):IHotkeyRegistrar
    {
        public bool Register(int id,uint modifiers,uint key)=>Native.RegisterHotKey(window,id,modifiers,key);
        public void Unregister(int id)=>Native.UnregisterHotKey(window,id);
    }
}
