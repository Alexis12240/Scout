using System;
using System.Threading.Tasks;
namespace Scout;
public partial class MainWindow
{
    long shortcutActivationRevision,pendingSelectAllRevision;
    bool lastActivationReturned,lastActivationForeground;
    bool ScoutOwnsForeground=>IsVisible&&source is not null&&Native.IsWindowVisible(source.Handle)&&Native.GetForegroundWindow()==source.Handle;
    bool TryActivateScout()
    {
        if(source is null||!IsVisible)return false;
        if(Native.GetForegroundWindow()==source.Handle){lastActivationReturned=lastActivationForeground=true;return true;}
        SetWindowPos(source.Handle,IntPtr.Zero,0,0,0,0,0x0053); // top, show; no move/size/activation
        lastActivationReturned=Native.SetForegroundWindow(source.Handle);
        return lastActivationForeground=Native.GetForegroundWindow()==source.Handle;
    }
    async void RetryScoutActivation(long revision)
    {
        try
        {
            foreach(int delay in new[]{40,100})
            {
                await Task.Delay(delay);
                if(exiting||revision!=shortcutActivationRevision||!IsVisible)return;
                if(ScoutOwnsForeground){SelectQueryTextForActivation(revision);return;}
                if(TryActivateScout())SelectQueryTextForActivation(revision);
            }
        }
        catch(InvalidOperationException)when(exiting){}
    }
}
