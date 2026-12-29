using System.Text.Json.Serialization;

namespace Scout.Core;

/// <summary>Keys pressed together, with the numbers of Windows: 1 Alt, 2 Control, 4 Shift, and the virtual key.</summary>
public readonly record struct KeyChord(uint Modifiers,uint Key)
{
    [JsonIgnore]public bool IsEmpty=>Key==0;
}

/// <summary>A shortcut as the user left it. An empty key means that the user does not want one.</summary>
public sealed record ShortcutBinding(string Id,uint Modifiers=0,uint Key=0,bool Everywhere=false)
{
    [JsonIgnore]public KeyChord Chord=>new(Modifiers,Key);
}

/// <param name="CanBeEverywhere">Whether it means something without Scout on screen. What needs a chosen result does not.</param>
public sealed record ShortcutAction(string Id,UiString Name,KeyChord Factory,bool CanBeEverywhere=false,bool Everywhere=false);

public enum ShortcutProblem
{
    None,
    /// <summary>Alone it writes.</summary>
    Writes,
    /// <summary>Copy, paste, close a window or one of the keys that Scout keeps for itself.</summary>
    Reserved,
    /// <summary>Control and Alt together are AltGr, which writes symbols such as @.</summary>
    WritesSymbols,
    /// <summary>A key that no shortcut can use.</summary>
    Unsupported,
}

/// <summary>What the keyboard does in Scout: the keys from the factory, the ones that the user changed and the commands that the user added.
/// Only what is different from the factory is kept, so a later version can improve the rest.</summary>
public sealed class ShortcutMap
{
    public const string Talk="talk",Widgets="widgets",NowPlaying="now-playing",Preferences="preferences",Actions="actions",
        Preview="preview",Reveal="reveal",CopyPath="copy-path",Information="information",Elevate="elevate";
    /// <summary>First part of the id of a command added by the user; the rest is the command.</summary>
    public const string CommandPrefix="cmd:";
    const uint Alt=Hotkeys.Alt,Control=Hotkeys.Control,Shift=Hotkeys.Shift;
    const uint Enter=13,Comma=0xBC,Period=0xBE,F1=112,F3=114,F8=119,F12=123;

    public static IReadOnlyList<ShortcutAction> InScout{get;}=
    [
        new(Widgets,UiStrings.MenuWidgets,new(Control,'G'),CanBeEverywhere:true),
        new(NowPlaying,UiStrings.NowPlayingTitle,new(Control,'R'),CanBeEverywhere:true),
        new(Preferences,UiStrings.KindSettings,new(Control,Comma)),
        new(Actions,UiStrings.ShortcutActions,new(Control,'K')),
    ];
    public static IReadOnlyList<ShortcutAction> OnResult{get;}=
    [
        new(Preview,UiStrings.ShortcutPreviewName,new(Control,Hotkeys.Space)),
        new(Reveal,UiStrings.ShortcutRevealName,new(Control,Enter)),
        new(CopyPath,UiStrings.ShortcutCopyName,new(Control|Shift,'C')),
        new(Information,UiStrings.ShortcutInformationName,new(Control,'I')),
        new(Elevate,UiStrings.ShortcutElevateName,new(Control|Shift,Enter)),
    ];
    public static ShortcutAction TalkAction{get;}=new(Talk,UiStrings.ShortcutTalk,new(Control|Shift,Hotkeys.Space),CanBeEverywhere:true,Everywhere:true);
    public static IEnumerable<ShortcutAction> All=>InScout.Concat(OnResult).Prepend(TalkAction);
    public static ShortcutAction? Find(string id)=>All.FirstOrDefault(action=>action.Id==id);

    /// <summary>The keys that open Scout and the ones of the favorites, which are chosen elsewhere.</summary>
    public static IEnumerable<KeyChord> Taken(KeyChord opening,IEnumerable<Favorite> favorites)
        =>favorites.Where(one=>one.Key!=0).Select(one=>new KeyChord(one.Modifiers,one.Key)).Prepend(opening);

    readonly Dictionary<string,ShortcutBinding> bindings=new(StringComparer.Ordinal);
    /// <summary>Every action of Scout and every command of the user, also without keys.</summary>
    public IReadOnlyCollection<ShortcutBinding> Bindings=>bindings.Values;
    public IEnumerable<ShortcutBinding> Commands=>bindings.Values.Where(binding=>IsCommand(binding.Id));
    public static bool IsCommand(string id)=>id.StartsWith(CommandPrefix,StringComparison.Ordinal);

    /// <param name="taken">Keys that open Scout or a favorite. They came first, so a key from the factory gives way to them.</param>
    public ShortcutMap(IEnumerable<ShortcutBinding>? changed,IEnumerable<KeyChord>? taken=null)
    {
        var used=(taken??[]).Where(chord=>!chord.IsEmpty).ToHashSet();
        var mine=new Dictionary<string,ShortcutBinding>(StringComparer.Ordinal);
        foreach(var one in changed??[])
        {
            if(one?.Id is not {Length:>0} id||!IsCommand(id)&&Find(id) is null)continue;
            bool may=Find(id)?.CanBeEverywhere??true;
            // The file can be edited by hand: what could not be chosen in Settings is left without keys.
            var chord=one.Chord.IsEmpty||Check(one.Chord)!=ShortcutProblem.None?default:one.Chord;
            mine[id]=new(id,chord.Modifiers,chord.Key,may&&one.Everywhere);
        }
        foreach(var one in mine.Values.Where(one=>one.Key!=0).ToList())if(!used.Add(one.Chord))mine[one.Id]=one with{Modifiers=0,Key=0};
        foreach(var action in All)
        {
            if(mine.Remove(action.Id,out var chosen)){bindings[action.Id]=chosen;continue;}
            bool free=used.Add(action.Factory);
            bindings[action.Id]=new(action.Id,free?action.Factory.Modifiers:0,free?action.Factory.Key:0,action.Everywhere);
        }
        foreach(var one in mine.Values)bindings[one.Id]=one;
    }

    public ShortcutBinding this[string id]=>bindings.GetValueOrDefault(id)??new(id);

    /// <summary>Who has these keys, or null.</summary>
    public string? Owner(KeyChord chord,string? except=null)=>chord.IsEmpty?null:bindings.Values.FirstOrDefault(one=>one.Id!=except&&one.Chord==chord)?.Id;

    public void Set(string id,KeyChord chord)
    {
        if(Owner(chord,id) is not null)throw new InvalidOperationException("Those keys already do something else.");
        var next=this[id] with{Modifiers=chord.Modifiers,Key=chord.Key};
        bindings[id]=next with{Everywhere=next.Everywhere&&CanBeEverywhere(chord)};
    }
    /// <summary>Gives the keys to one and the ones it had to the other.</summary>
    public void Swap(string id,string other)
    {
        var (mine,theirs)=(this[id],this[other]);
        bindings[id]=mine with{Modifiers=theirs.Modifiers,Key=theirs.Key,Everywhere=mine.Everywhere&&CanBeEverywhere(theirs.Chord)};
        bindings[other]=theirs with{Modifiers=mine.Modifiers,Key=mine.Key,Everywhere=theirs.Everywhere&&CanBeEverywhere(mine.Chord)};
    }
    public void SetEverywhere(string id,bool value)
    {
        if(value&&(Find(id) is {CanBeEverywhere:false}||!this[id].Chord.IsEmpty&&!CanBeEverywhere(this[id].Chord)))throw new InvalidOperationException("Those keys cannot answer without Scout.");
        bindings[id]=this[id] with{Everywhere=value};
    }
    public void Remove(string id){if(IsCommand(id))bindings.Remove(id);}

    /// <summary>What has to be kept: the commands of the user and what is not as it came.</summary>
    public List<ShortcutBinding> Changed()=>bindings.Values.Where(one=>Find(one.Id) is not {} action||one.Chord!=action.Factory||one.Everywhere!=action.Everywhere).ToList();
    /// <summary>The same, but what lost its keys to <paramref name="taken"/> without anyone asking is not a change of the user.</summary>
    public List<ShortcutBinding> Changed(ShortcutMap before,IEnumerable<ShortcutBinding>? kept)
    {
        var known=(kept??[]).Select(one=>one.Id).ToHashSet(StringComparer.Ordinal);
        return Changed().Where(one=>known.Contains(one.Id)||one!=before[one.Id]||IsCommand(one.Id)).ToList();
    }

    /// <summary>The actions of Scout as they came. The commands of the user stay, except the keys that Scout needs back.</summary>
    public ShortcutMap Restored(IEnumerable<KeyChord>? taken=null)
    {
        var factory=All.Select(action=>action.Factory).ToHashSet();
        return new(Commands.Select(one=>factory.Contains(one.Chord)?one with{Modifiers=0,Key=0}:one),taken);
    }

    /// <summary>Whether Windows can give Scout these keys while another program is in front.</summary>
    public static bool CanBeEverywhere(KeyChord chord)=>Hotkeys.Valid(chord.Modifiers,chord.Key)&&Hotkeys.IsNonWindows(chord.Modifiers);
    /// <summary>Control and one key belong to every program: taking them everywhere leaves the others without them.</summary>
    public static bool TakesFromOthers(KeyChord chord)=>chord.Modifiers==Control;

    public static ShortcutProblem Check(KeyChord chord)
    {
        var (modifiers,key)=(chord.Modifiers,chord.Key);
        bool function=key is >=F1 and <=F12,writes=key is >='0' and <='9' or >='A' and <='Z' or Hotkeys.Space or Comma or Period;
        if(modifiers>7||!function&&!writes&&key!=Enter)return ShortcutProblem.Unsupported;
        // Find in a document, and the pictures of Scout.
        if(key is F3 or F8)return ShortcutProblem.Reserved;
        if(function)return Hotkeys.IsReservedSystemCombo(modifiers,key)?ShortcutProblem.Reserved:ShortcutProblem.None;
        if((modifiers&(Control|Alt))==0)return ShortcutProblem.Writes;
        if((modifiers&(Control|Alt))==(Control|Alt)&&key!=Hotkeys.Space&&key!=Enter)return ShortcutProblem.WritesSymbols;
        if(modifiers==Control&&(key is 'A' or 'C' or 'V' or 'X' or 'Y' or 'Z' or 'F' or 'L' or '0'))return ShortcutProblem.Reserved;
        // The menu of the window.
        if(modifiers==Alt&&key==Hotkeys.Space)return ShortcutProblem.Reserved;
        return ShortcutProblem.None;
    }

    public static string Describe(KeyChord chord,string? language)=>string.Join(" ",Caps(chord,language));
    /// <summary>One text for each key, in the order in which they are pressed.</summary>
    public static IReadOnlyList<string> Caps(KeyChord chord,string? language)
    {
        if(chord.IsEmpty)return [];
        var caps=new List<string>();
        if((chord.Modifiers&Control)!=0)caps.Add("Ctrl");
        if((chord.Modifiers&Alt)!=0)caps.Add("Alt");
        if((chord.Modifiers&Shift)!=0)caps.Add(ScoutLocalization.Text(UiStrings.ShortcutShiftKey,language));
        caps.Add(chord.Key switch
        {
            Hotkeys.Space=>ScoutLocalization.Text(UiStrings.HotkeySpace,language),
            Enter=>"↵",Comma=>",",Period=>".",
            >=F1 and <=F12=>"F"+(chord.Key-F1+1),
            _=>((char)chord.Key).ToString()
        });
        return caps;
    }
}
