using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Scout.Core;

namespace Scout;

/// <summary>Registers and releases system hotkeys for one window.</summary>
internal interface IHotkeyRegistrar
{
    bool Register(int id,uint modifiers,uint key);
    void Unregister(int id);
}

internal enum FavoriteKeysResult
{
    NotAttached,
    Applied,
    /// <summary>The new set was rejected and the previous set is registered again.</summary>
    RestoredPrevious,
}

/// <summary>
/// Owns the window's hotkey registrations: the primary shortcut (id 1), the
/// favourite shortcuts (ids from 100), the commands that answer in all of Windows
/// (ids from 1000) and the suspension while a shortcut is being captured in an editor. It holds no WPF state; the window attaches a
/// registrar once its handle exists and maps WM_HOTKEY ids back through
/// <see cref="TryFavorite"/>. Not thread-safe: the window calls it on its
/// dispatcher thread, which is also the thread RegisterHotKey binds ids to.
/// </summary>
internal sealed class HotkeyRegistrations
{
    // One window, one list of ids: letting go of an id lets go of every key registered with it.
    internal const int PrimaryId=1,WindowsKeyId=2,EscapeId=3;
    const int FirstFavoriteId=100,FirstShortcutId=1000;
    // MOD_NOREPEAT: holding the combination must not repeat the action.
    const uint NoRepeat=0x4000;

    readonly Dictionary<int,Favorite> favorites=new();
    readonly Dictionary<int,string> shortcuts=new();
    IHotkeyRegistrar? registrar;

    internal bool IsAttached=>registrar is not null;
    /// <summary>Whether the primary shortcut is registered; true until a registration fails.</summary>
    internal bool PrimaryAvailable {get;private set;}=true;
    internal bool Capturing {get;private set;}

    internal void Attach(IHotkeyRegistrar target)
    {
        registrar=target;
    }

    internal bool RegisterPrimary(uint modifiers,uint key)
    {
        if(registrar is null)
        {
            return false;
        }
        if(!Hotkeys.Valid(modifiers,key))
        {
            PrimaryAvailable=false;
            return false;
        }
        PrimaryAvailable=registrar.Register(PrimaryId,NoRepeat|modifiers,key);
        return PrimaryAvailable;
    }

    internal bool TryFavorite(int id,[MaybeNullWhen(false)] out Favorite favorite)
    {
        return favorites.TryGetValue(id,out favorite);
    }

    /// <summary>
    /// Replaces the favourite shortcuts as one unit. A favourite that repeats the
    /// primary combination or that Windows rejects aborts the change and the
    /// previous favourites are registered again.
    /// </summary>
    internal FavoriteKeysResult ReplaceFavorites(IReadOnlyList<Favorite> next,uint primaryModifiers,uint primaryKey)
    {
        if(registrar is null)
        {
            return FavoriteKeysResult.NotAttached;
        }
        var old=favorites.Values.ToList();
        UnregisterFavorites();
        favorites.Clear();
        if(RegisterFavorites(next,primaryModifiers,primaryKey))
        {
            return FavoriteKeysResult.Applied;
        }
        UnregisterFavorites();
        favorites.Clear();
        RegisterFavorites(old,primaryModifiers,primaryKey);
        return FavoriteKeysResult.RestoredPrevious;
    }

    bool RegisterFavorites(IEnumerable<Favorite> values,uint primaryModifiers,uint primaryKey)
    {
        int id=FirstFavoriteId;
        foreach(var favorite in values.Where(f=>f.Key!=0))
        {
            if(favorite.Key==primaryKey&&favorite.Modifiers==primaryModifiers)
            {
                return false;
            }
            if(!registrar!.Register(id,NoRepeat|favorite.Modifiers,favorite.Key))
            {
                return false;
            }
            favorites[id++]=favorite;
        }
        return true;
    }

    /// <summary>What the command with this id does, as <see cref="ShortcutMap"/> calls it.</summary>
    internal bool TryShortcut(int id,[MaybeNullWhen(false)] out string shortcut)=>shortcuts.TryGetValue(id,out shortcut);

    /// <summary>Asks Windows for each one. Another application that has one of them does not take the others away.</summary>
    /// <returns>The ones that Windows did not give.</returns>
    internal IReadOnlyList<string> ReplaceShortcuts(IEnumerable<ShortcutBinding> next)
    {
        UnregisterShortcuts();
        if(registrar is null||Capturing)
        {
            return [];
        }
        var refused=new List<string>();
        int id=FirstShortcutId;
        foreach(var one in next)
        {
            if(registrar.Register(id,NoRepeat|one.Modifiers,one.Key))
            {
                shortcuts[id++]=one.Id;
            }
            else
            {
                refused.Add(one.Id);
            }
        }
        return refused;
    }

    void UnregisterShortcuts()
    {
        foreach(var id in shortcuts.Keys)
        {
            registrar!.Unregister(id);
        }
        shortcuts.Clear();
    }

    void UnregisterFavorites()
    {
        foreach(var id in favorites.Keys)
        {
            registrar!.Unregister(id);
        }
    }

    /// <summary>
    /// Releases every shortcut so an editor can capture any combination. The
    /// favourite map is kept; <see cref="ReplaceFavorites"/> rebuilds it on resume.
    /// Returns false when nothing changed (not attached or already capturing).
    /// </summary>
    internal bool SuspendForCapture()
    {
        if(registrar is null||Capturing)
        {
            return false;
        }
        Capturing=true;
        registrar.Unregister(PrimaryId);
        UnregisterFavorites();
        UnregisterShortcuts();
        return true;
    }

    /// <summary>Registers the primary shortcut again; the caller then restores the favourites and the commands.</summary>
    internal bool ResumeAfterCapture(uint modifiers,uint key)
    {
        if(registrar is null||!Capturing)
        {
            return false;
        }
        Capturing=false;
        RegisterPrimary(modifiers,key);
        return true;
    }

    /// <summary>
    /// Moves the primary shortcut to a new combination. When Windows rejects it
    /// the previous combination is registered again (unless an editor is
    /// capturing) and false is returned. While capturing, the new combination is
    /// validated and released again so the capture keeps every key free.
    /// </summary>
    internal bool ChangePrimary(uint previousModifiers,uint previousKey,uint modifiers,uint key)
    {
        if(registrar is null||!Hotkeys.Valid(modifiers,key))
        {
            return false;
        }
        registrar.Unregister(PrimaryId);
        if(!registrar.Register(PrimaryId,NoRepeat|modifiers,key))
        {
            if(!Capturing)
            {
                PrimaryAvailable=registrar.Register(PrimaryId,NoRepeat|previousModifiers,previousKey);
            }
            return false;
        }
        PrimaryAvailable=true;
        if(Capturing)
        {
            registrar.Unregister(PrimaryId);
            PrimaryAvailable=false;
        }
        return true;
    }

    /// <summary>Undoes an applied <see cref="ChangePrimary"/> after a later preference step failed.</summary>
    internal void RestorePrimary(uint previousModifiers,uint previousKey)
    {
        if(registrar is null)
        {
            return;
        }
        registrar.Unregister(PrimaryId);
        PrimaryAvailable=!Capturing&&registrar.Register(PrimaryId,NoRepeat|previousModifiers,previousKey);
    }

    /// <summary>While Scout listens without its bar, nothing of it has the keyboard, and Escape still has to stop it.
    /// It is given back as soon as it stops: meanwhile the other programs do not get it.</summary>
    internal void HoldEscape(bool on)
    {
        if(on==escape||registrar is null)return;
        if(on)escape=registrar.Register(EscapeId,NoRepeat,0x1B);
        else{registrar.Unregister(EscapeId);escape=false;}
    }
    bool escape;

    /// <summary>Unregisters every shortcut at exit.</summary>
    internal void Release()
    {
        if(registrar is null)
        {
            return;
        }
        UnregisterFavorites();
        UnregisterShortcuts();
        HoldEscape(false);
        registrar.Unregister(PrimaryId);
    }
}
