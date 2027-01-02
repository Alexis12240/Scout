using Scout;
using Scout.Core;

static class HotkeyChecks
{
    const uint NoRepeat=0x4000;
    const uint CtrlAlt=3,Space=32;

    sealed class FakeRegistrar:IHotkeyRegistrar
    {
        // Combinations another process owns; Register fails for them.
        internal readonly HashSet<(uint Modifiers,uint Key)> Occupied=[];
        internal readonly Dictionary<int,(uint Modifiers,uint Key)> Registered=new();
        internal readonly List<string> Calls=[];
        public bool Register(int id,uint modifiers,uint key)
        {
            Calls.Add($"+{id}");
            if(Registered.ContainsKey(id)||Occupied.Contains((modifiers&~NoRepeat,key)))
            {
                return false;
            }
            Registered[id]=(modifiers,key);
            return true;
        }
        public void Unregister(int id)
        {
            Calls.Add($"-{id}");
            Registered.Remove(id);
        }
    }

    static Favorite Fav(string id,uint modifiers,uint key)=>new(id,id,"C:\\"+id+".txt","Archivo",Modifiers:modifiers,Key:key);

    internal static void Run(Action<bool,string> check)
    {
        var detached=new HotkeyRegistrations();
        check(detached.PrimaryAvailable&&!detached.IsAttached,"hotkeys: primary is reported available until a registration fails");
        check(detached.ReplaceFavorites([Fav("a",1,65)],CtrlAlt,Space)==FavoriteKeysResult.NotAttached&&!detached.SuspendForCapture()&&!detached.RegisterPrimary(CtrlAlt,Space),"hotkeys: nothing registers before the window handle exists");

        var os=new FakeRegistrar();var hotkeys=new HotkeyRegistrations();hotkeys.Attach(os);
        check(hotkeys.RegisterPrimary(CtrlAlt,Space)&&os.Registered[HotkeyRegistrations.PrimaryId]==(NoRepeat|CtrlAlt,Space),"hotkeys: primary shortcut registers as id 1 with MOD_NOREPEAT");

        os.Registered[HotkeyRegistrations.WindowsKeyId]=(NoRepeat,0x87);
        hotkeys.HoldEscape(true);hotkeys.HoldEscape(false);
        check(os.Registered.Remove(HotkeyRegistrations.WindowsKeyId),"hotkeys: letting go of Esc after listening keeps the Windows key");

        var favorites=new List<Favorite>{Fav("a",1,65),Fav("none",0,0),Fav("b",2,66)};
        check(hotkeys.ReplaceFavorites(favorites,CtrlAlt,Space)==FavoriteKeysResult.Applied,"hotkeys: favourites with distinct combinations apply");
        check(hotkeys.TryFavorite(100,out var first)&&first.Id=="a"&&hotkeys.TryFavorite(101,out var second)&&second.Id=="b"&&!hotkeys.TryFavorite(102,out _),"hotkeys: favourites without a key are skipped and ids are consecutive from 100");
        check(os.Registered[101]==(NoRepeat|2,66),"hotkeys: favourite ids carry MOD_NOREPEAT and their own modifiers");

        os.Calls.Clear();
        var conflicting=new List<Favorite>{Fav("c",1,67),Fav("primary",CtrlAlt,Space)};
        check(hotkeys.ReplaceFavorites(conflicting,CtrlAlt,Space)==FavoriteKeysResult.RestoredPrevious,"hotkeys: a favourite repeating the primary shortcut rejects the whole set");
        check(hotkeys.TryFavorite(100,out var restored)&&restored.Id=="a"&&hotkeys.TryFavorite(101,out var restoredSecond)&&restoredSecond.Id=="b"&&os.Registered.Count==3,"hotkeys: the previous favourites are registered again after a rejection");
        check(os.Calls.SequenceEqual(["-100","-101","+100","-100","+100","+101"]),"hotkeys: rejection releases partial registrations before restoring");

        os.Occupied.Add((4,68));
        check(hotkeys.ReplaceFavorites([Fav("d",4,68)],CtrlAlt,Space)==FavoriteKeysResult.RestoredPrevious&&hotkeys.TryFavorite(100,out var kept)&&kept.Id=="a","hotkeys: a combination Windows rejects keeps the previous favourites");

        os.Calls.Clear();
        check(hotkeys.SuspendForCapture()&&hotkeys.Capturing&&os.Registered.Count==0,"hotkeys: capture releases the primary and every favourite");
        check(os.Calls.SequenceEqual(["-1","-100","-101"])&&!hotkeys.SuspendForCapture(),"hotkeys: capture releases once and ignores a repeated request");
        check(hotkeys.TryFavorite(100,out _),"hotkeys: the favourite map survives capture until it is rebuilt");
        check(hotkeys.ResumeAfterCapture(CtrlAlt,Space)&&!hotkeys.Capturing&&os.Registered.ContainsKey(1)&&!hotkeys.ResumeAfterCapture(CtrlAlt,Space),"hotkeys: resume registers the primary shortcut once");

        os.Occupied.Add((5,70));
        check(!hotkeys.ChangePrimary(CtrlAlt,Space,5,70)&&hotkeys.PrimaryAvailable&&os.Registered[1]==(NoRepeat|CtrlAlt,Space),"hotkeys: an occupied new primary combination keeps the previous one");
        check(hotkeys.ChangePrimary(CtrlAlt,Space,6,71)&&hotkeys.PrimaryAvailable&&os.Registered[1]==(NoRepeat|6,71),"hotkeys: a free new primary combination replaces the previous one");
        hotkeys.RestorePrimary(CtrlAlt,Space);
        check(hotkeys.PrimaryAvailable&&os.Registered[1]==(NoRepeat|CtrlAlt,Space),"hotkeys: restore puts the previous primary combination back");

        hotkeys.SuspendForCapture();
        check(hotkeys.ChangePrimary(CtrlAlt,Space,6,71)&&!hotkeys.PrimaryAvailable&&!os.Registered.ContainsKey(1),"hotkeys: changing the primary while capturing validates it and leaves it released");
        os.Calls.Clear();hotkeys.RestorePrimary(CtrlAlt,Space);
        check(!hotkeys.PrimaryAvailable&&os.Calls.SequenceEqual(["-1"]),"hotkeys: restore while capturing does not register again");
        os.Occupied.Add((7,72));os.Calls.Clear();
        check(!hotkeys.ChangePrimary(CtrlAlt,Space,7,72)&&os.Calls.SequenceEqual(["-1","+1"]),"hotkeys: a rejected change while capturing does not re-register the previous shortcut");

        hotkeys.ResumeAfterCapture(CtrlAlt,Space);hotkeys.ReplaceFavorites([Fav("a",1,65)],CtrlAlt,Space);os.Calls.Clear();
        hotkeys.Release();
        check(os.Registered.Count==0&&os.Calls.SequenceEqual(["-100","-1"]),"hotkeys: exit releases favourites and then the primary shortcut");
    }
}
