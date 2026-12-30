using System.Text.Json;
using Scout;
using Scout.Core;

/// <summary>What the keyboard does: factory keys, the ones that the user changed, conflicts and what Windows is asked for.</summary>
static class ShortcutMapChecks
{
    const uint Alt=Hotkeys.Alt,Ctrl=Hotkeys.Control,Shift=Hotkeys.Shift;

    sealed class FakeRegistrar:IHotkeyRegistrar
    {
        internal readonly Dictionary<int,KeyChord> Registered=new();
        internal KeyChord Occupied;
        public bool Register(int id,uint modifiers,uint key)
        {
            var chord=new KeyChord(modifiers&~0x4000u,key);
            if(chord==Occupied||Registered.ContainsValue(chord))return false;
            Registered[id]=chord;return true;
        }
        public void Unregister(int id)=>Registered.Remove(id);
    }

    internal static void Run(Action<bool,string> check)
    {
        var map=new ShortcutMap(null);
        check(map[ShortcutMap.Widgets].Chord==new KeyChord(Ctrl,'G')&&map[ShortcutMap.NowPlaying].Chord==new KeyChord(Ctrl,'R'),"shortcuts: from the factory, Ctrl G opens the widgets and Ctrl R the player");
        check(map.Changed().Count==0&&ShortcutMap.All.All(action=>ShortcutMap.Check(action.Factory)==ShortcutProblem.None),"shortcuts: the factory keys pass their own rules and nothing is kept");
        check(ShortcutMap.All.Select(action=>action.Factory).Distinct().Count()==ShortcutMap.All.Count(),"shortcuts: no two actions share their factory keys");
        check(map.Bindings.Where(one=>one.Everywhere).Select(one=>one.Id).SequenceEqual([ShortcutMap.Talk])&&ShortcutMap.CanBeEverywhere(map[ShortcutMap.Talk].Chord),"shortcuts: only talking to Scout answers in all of Windows from the factory");

        check(map.Owner(new(Ctrl,'R'))==ShortcutMap.NowPlaying&&map.Owner(new(Ctrl,'R'),ShortcutMap.NowPlaying) is null&&map.Owner(default) is null,"shortcuts: it knows whose the keys are");
        bool refused=false;try{map.Set(ShortcutMap.Widgets,new(Ctrl,'R'));}catch(InvalidOperationException){refused=true;}
        check(refused&&map[ShortcutMap.Widgets].Chord==new KeyChord(Ctrl,'G'),"shortcuts: two actions never keep the same keys");
        map.Swap(ShortcutMap.Widgets,ShortcutMap.NowPlaying);
        check(map[ShortcutMap.Widgets].Chord==new KeyChord(Ctrl,'R')&&map[ShortcutMap.NowPlaying].Chord==new KeyChord(Ctrl,'G'),"shortcuts: they can be swapped");

        map.Set(ShortcutMap.CommandPrefix+"timer",new(Ctrl,'T'));map.SetEverywhere(ShortcutMap.CommandPrefix+"timer",true);map.Set(ShortcutMap.Elevate,default);
        var again=new ShortcutMap(JsonSerializer.Deserialize<List<ShortcutBinding>>(JsonSerializer.Serialize(map.Changed())));
        check(again.Bindings.OrderBy(one=>one.Id).SequenceEqual(map.Bindings.OrderBy(one=>one.Id))&&again[ShortcutMap.Elevate].Chord.IsEmpty,"shortcuts: what was changed, added and taken away comes back the same from the file");
        var back=again.Restored();
        check(back[ShortcutMap.Widgets].Chord==new KeyChord(Ctrl,'G')&&back.Commands.Single() is {Everywhere:true,Key:'T'}&&back.Changed().Count==1,"shortcuts: starting over leaves Scout as it came and keeps the commands of the user");

        var taken=new ShortcutMap(null,[new(Ctrl,'G')]);
        check(taken[ShortcutMap.Widgets].Chord.IsEmpty&&taken.Changed(new(null,[new(Ctrl,'G')]),[]).Count==0,"shortcuts: a favorite that already had the keys keeps them, and that is not written as a choice of the user");
        var broken=new ShortcutMap([new(ShortcutMap.Widgets,0,'G'),new("nothing",Ctrl,'E'),new(ShortcutMap.Preview,Ctrl,'E',true),new(ShortcutMap.Reveal,Ctrl,'E'),null!]);
        check(broken[ShortcutMap.Widgets].Chord.IsEmpty&&!broken[ShortcutMap.Preview].Everywhere&&broken[ShortcutMap.Reveal].Chord.IsEmpty&&broken.Bindings.All(one=>one.Id!="nothing"),"shortcuts: a file edited by hand cannot break the keyboard");

        check(ShortcutMap.Check(new(0,'G'))==ShortcutProblem.Writes&&ShortcutMap.Check(new(Shift,'G'))==ShortcutProblem.Writes&&ShortcutMap.Check(new(0,Hotkeys.Space))==ShortcutProblem.Writes,"shortcuts: a letter alone writes");
        check(new uint[]{'A','C','V','X','Z'}.All(key=>ShortcutMap.Check(new(Ctrl,key))==ShortcutProblem.Reserved)&&ShortcutMap.Check(new(Alt,Hotkeys.F4))==ShortcutProblem.Reserved,"shortcuts: copy, paste and closing a window are not taken");
        check(ShortcutMap.Check(new(Ctrl|Alt,'Q'))==ShortcutProblem.WritesSymbols,"shortcuts: Ctrl Alt with a letter writes symbols on Spanish keyboards");
        check(ShortcutMap.Check(new(Shift,Hotkeys.F4))==ShortcutProblem.None&&ShortcutMap.Check(new(0,Hotkeys.F4))==ShortcutProblem.None,"shortcuts: whoever misses Shift F4 and F4 can have them back");
        check(ShortcutMap.TakesFromOthers(new(Ctrl,'G'))&&!ShortcutMap.TakesFromOthers(new(Ctrl|Shift,'G')),"shortcuts: Ctrl and one letter in all of Windows is warned about");
        check(ShortcutMap.Describe(new(Ctrl|Shift,Hotkeys.Space),"es-MX")=="Ctrl Mayús Espacio"&&ShortcutMap.Describe(new(Ctrl|Shift,Hotkeys.Space),"en-US")=="Ctrl Shift Space","shortcuts: the keys are said in the language of Scout");

        var os=new FakeRegistrar{Occupied=new(Ctrl,'M')};var hotkeys=new HotkeyRegistrations();
        ShortcutBinding[] wanted=[new("a",Ctrl,'B',true),new("busy",Ctrl,'M',true),new("c",Ctrl,'N',true)];
        check(hotkeys.ReplaceShortcuts(wanted).Count==0&&!hotkeys.TryShortcut(1000,out _),"shortcuts: nothing is asked for before the window exists");
        hotkeys.Attach(os);hotkeys.RegisterPrimary(Ctrl|Alt,Hotkeys.Space);
        check(hotkeys.ReplaceShortcuts(wanted).SequenceEqual(["busy"])&&hotkeys.TryShortcut(1000,out var first)&&first=="a"&&hotkeys.TryShortcut(1001,out var third)&&third=="c","shortcuts: one that another program has does not take the others away, and it is said");
        check(hotkeys.SuspendForCapture()&&os.Registered.Count==0&&hotkeys.ResumeAfterCapture(Ctrl|Alt,Hotkeys.Space)&&os.Registered.Count==1,"shortcuts: while new keys are chosen, all of them are free");
        hotkeys.ReplaceShortcuts(wanted);hotkeys.Release();
        check(os.Registered.Count==0,"shortcuts: closing Scout gives every key back");
    }
}
