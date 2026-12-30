using System;
using System.Windows.Threading;
using Scout.Core;
using Scout.Shell;

namespace Scout;

/// <summary>
/// The Windows key held alone talks to Scout; a tap still opens it, and with another key it is Windows' own.
/// The key is withheld, so nobody can look whether it is down: who captures it, Scout or its helper, tells each step.
/// </summary>
public partial class MainWindow
{
    bool heldToTalk;
    bool HoldTalks=>settings.HoldWindowsToTalk;
    /// <summary>A helper from before answers the taps, but does not know how long they last.</summary>
    bool KeyBridgeIsOld=>keyBridgeActive&&keyBridgeProtocol<ScoutKeyBridgeProtocol.HoldProtocol;

    // From the thread of the hook, which has to answer Windows at once.
    void WindowsKeyHeld(WindowsHold step)=>Dispatcher.BeginInvoke(DispatcherPriority.Send,new Action(()=>HearHeldKey(step)));

    void HearHeldKey(WindowsHold step)
    {
        if(exiting||hotkeyCapture)return;
        PerformanceLog.Add("key","hold-"+step,null,IsDictationActive?"listening":IsVisible?"in-sight":"hidden");
        switch(step)
        {
            case WindowsHold.Started:
                if(!HoldTalks)return;
                // Already listening, holding it only gives more time.
                if(!IsDictationActive)RunShortcut(ShortcutMap.Talk).Observe("hold-to-talk");
                holdTimer?.Stop();
                heldToTalk=talkHeld=true;
                return;
            case WindowsHold.Released when heldToTalk:
                heldToTalk=talkHeld=false;
                // Let go before saying anything, it goes on until the voice stops.
                if(IsDictationActive&&dictationHeard)dictation?.StopAndFinalizeAsync().Observe("hold-release");
                return;
            case WindowsHold.Broken when heldToTalk:
                heldToTalk=talkHeld=false;
                if(IsDictationActive)CancelDictationSynchronously();
                return;
        }
    }
}
