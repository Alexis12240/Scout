using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Scout.Core;
using Scout.Shell;

namespace Scout;

/// <summary>
/// Over an administrator window only the protected helper can hear the Windows key, and it answers to the copy of Scout that
/// was approved. A copy without it says so and offers it; Windows asks for the permission, and only after the button.
/// </summary>
public partial class MainWindow
{
    const int KeyBridgeOfferTurns=3;
    bool keyBridgeOfferWatched,administratorSeen;
    int keyBridgeOffers;
    IntPtr foregroundWatch;Native.ForegroundChanged? foregroundHeard;

    static string ThisCopy=>Path.Combine(Path.GetFullPath(AppContext.BaseDirectory),"Scout.exe");
    /// <param name="elsewhere">The helper is installed, for another copy: it was already wanted.</param>
    /// <param name="offeredTo">The copy that already offered it. Who never had it is asked in one copy only.</param>
    internal static bool KeyBridgeOfferDue(bool elsewhere,bool administratorSeen,string offeredTo,string copy)
        =>elsewhere?!string.Equals(offeredTo,copy,StringComparison.OrdinalIgnoreCase):administratorSeen&&offeredTo.Length==0;

    void WatchForKeyBridgeOffer()
    {
        if(keyBridgeOfferWatched||Environment.IsPrivilegedProcess||!CanPrepareKeyBridgeFromCurrentApp())return;
        bool elsewhere=IsKeyBridgeInstalledForAnotherCopy();
        if(elsewhere?!KeyBridgeOfferDue(true,false,settings.KeyBridgeOfferedTo,ThisCopy):settings.KeyBridgeOfferedTo.Length>0)return;
        keyBridgeOfferWatched=true;
        IsVisibleChanged+=OfferKeyBridgeWhenOpen;
        if(elsewhere)return;
        // Without it, the first administrator window in front is where the key stops answering. Seen once, it is no longer watched.
        foregroundHeard=(_,_,window,_,_,_,_)=>
        {
            if(administratorSeen)return;
            Native.GetWindowThreadProcessId(window,out uint pid);
            if(!Native.Elevated(pid))return;
            administratorSeen=true;Native.UnhookWinEvent(foregroundWatch);foregroundWatch=IntPtr.Zero;
        };
        foregroundWatch=Native.WatchForeground(foregroundHeard);
    }

    async void OfferKeyBridgeWhenOpen(object sender,DependencyPropertyChangedEventArgs e)
    {
        if(!IsVisible)return;
        // After the bar has arrived, and never over something else Scout is saying or showing.
        await Task.Delay(1200);
        if(exiting||!IsVisible||leaving!=0||internalPageOpen||webVisible||previewOpen||IsDictationActive||ToastHost.Visibility==Visibility.Visible)return;
        if(!settings.UseWindowsKey||IsKeyBridgeInstalledForCurrentApp()){EndKeyBridgeOffer(false);return;}
        if(!KeyBridgeOfferDue(IsKeyBridgeInstalledForAnotherCopy(),administratorSeen,settings.KeyBridgeOfferedTo,ThisCopy))return;
        OfferKeyBridge();
    }

    void OfferKeyBridge()
    {
        NotifyOffer(UiText.Get(UiStrings.KeyBridgeOffer),UiStrings.KeyBridgeOfferAccept,()=>AcceptKeyBridge().Observe("key-bridge-offer"));
        // It leaves by itself in a few seconds, so once can pass unseen; more than a few times is a nuisance.
        if(++keyBridgeOffers>=KeyBridgeOfferTurns)EndKeyBridgeOffer(true);
    }

    void EndKeyBridgeOffer(bool told)
    {
        IsVisibleChanged-=OfferKeyBridgeWhenOpen;keyBridgeOfferWatched=false;
        if(foregroundWatch!=IntPtr.Zero){Native.UnhookWinEvent(foregroundWatch);foregroundWatch=IntPtr.Zero;}
        if(!told)return;
        settings.KeyBridgeOfferedTo=ThisCopy;
        try{settings.Save();}catch(Exception error){FailureLog.RecordTolerated(error,"key-bridge-offer-save");}
    }

    async Task AcceptKeyBridge()
    {
        EndKeyBridgeOffer(true);
        if(IsKeyBridgeInstalledForCurrentApp()||!await ToggleKeyBridgeOptInAsync())return;
        // Installed is not yet answering: it is said when the helper has the key.
        for(int turn=0;turn<75&&!(keyBridgeActive&&!keyBridgeHandoffPending);turn++)await Task.Delay(200);
        if(exiting)return;
        if(keyBridgeActive&&!keyBridgeHandoffPending)NotifyDone(UiText.Get(UiStrings.KeyBridgeOfferDone));
        else NotifyFailure(UiText.Get(UiStrings.KeyBridgeOfferLate));
    }
}
