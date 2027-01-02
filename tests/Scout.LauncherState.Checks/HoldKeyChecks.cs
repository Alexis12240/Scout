using Scout.Core;

/// <summary>The Windows key, held, against a tap and against the shortcuts of Windows.</summary>
static class HoldKeyChecks
{
    const int Win=0x5B,RightWin=0x5C,E=0x45;

    internal static void Run(Action<bool,string> check)
    {
        var router=new WindowsModifierRouter();
        check(!router.Hold(),"held key: without the key there is nothing held");
        router.Process(Win,true);var tap=router.Process(Win,false);
        check(tap is {Tap:true,Hold:WindowsHold.None},"held key: a tap is still a tap");

        router.Process(Win,true);
        check(router.Hold()&&!router.Hold()&&router.Process(Win,true).Disposition==WindowsKeyDisposition.Block,"held key: it begins once, and the repeats of the keyboard stay withheld");
        check(router.MouseUsed().Disposition==WindowsKeyDisposition.Pass,"held key: the mouse can be used while talking");
        var end=router.Process(Win,false);
        check(end is {Tap:false,Hold:WindowsHold.Released,Disposition:WindowsKeyDisposition.Block},"held key: letting it go ends it without opening Scout or Start");
        router.Process(Win,true);
        check(router.Process(Win,false).Tap,"held key: the next tap works as always");

        router.Process(Win,true);router.Hold();
        var chord=router.Process(E,true);
        check(chord is {Disposition:WindowsKeyDisposition.Replay,Hold:WindowsHold.Broken}&&chord.Prefix.SequenceEqual([Win]),"held key: Windows E, pressed slowly, still reaches Windows and stops the listening");
        check(router.Process(E,false).Disposition==WindowsKeyDisposition.Pass&&router.Process(Win,false) is {Tap:false,Hold:WindowsHold.None,Disposition:WindowsKeyDisposition.Pass},"held key: and its keys are let go for Windows too");

        router.Process(Win,true);router.Process(E,true);
        check(!router.Hold(),"held key: a shortcut of Windows held for long never listens");
        router.Process(E,false);router.Process(Win,false);
        router.Process(0x10,true);router.Process(Win,true);
        check(!router.Hold(),"held key: neither with Shift, Control or Alt already down");
        router.Reset();router.Process(Win,true);router.Process(RightWin,true);
        check(!router.Hold(),"held key: nor with both Windows keys");
        router.Reset();router.Process(Win,true);router.Hold();router.Reset();
        check(!router.HasWithheldWinHold&&router.Process(Win,false).Hold==WindowsHold.None,"held key: locking the computer forgets it");

        // Control Shift Escape opens Task Manager, which is of administrator: Scout no longer hears how those keys are let go.
        bool Nothing(int key)=>false;
        router.Reset();foreach(int key in new[]{0xA2,0xA0,0x1B})router.Process(key,true);
        router.ForgetLost(key=>key==0xA2);
        check(router.Process(Win,true).Disposition==WindowsKeyDisposition.Pass&&!router.Process(Win,false).Tap,"lost key: one that is still down keeps the shortcut for Windows");
        router.ForgetLost(Nothing);
        check(router.Process(Win,true).Disposition==WindowsKeyDisposition.Block&&router.Process(Win,false).Tap,"lost key: let go over an administrator window, the next tap opens Scout and not Start");
        // Windows R, and the permission window comes before the Windows key is up.
        router.Reset();router.Process(Win,true);router.Process(0x52,true);
        router.ForgetLost(Nothing);
        check(router.Process(Win,true).Disposition==WindowsKeyDisposition.Block&&router.Process(Win,false).Tap,"lost key: a Windows key whose release was not seen does not spoil the next tap");
        router.Process(Win,true);router.ForgetLost(Nothing);
        check(router.HasWithheldWinHold&&router.Process(Win,false).Tap,"lost key: a withheld tap, that nobody else sees, is not forgotten");
    }
}
