using System;
using System.Windows.Media;
using Scout.Core;
namespace Scout;
public partial class MainWindow
{
    StatusText backdropStatus=UiStrings.BackdropNotRequested;
    bool backdropActive;
    event Action<bool,string>? BackdropChanged;
    bool backdropRefreshQueued,backdropRefreshForce,backdropInitialized;
    internal bool UseGlass=>settings.UseBackdrop;
    internal int GlassTint=>settings.BackdropTint;
    void QueueBackdropRefresh(bool force=false)
    {
        if(force)backdropRefreshForce=true;
        if(source is null||backdropRefreshQueued||exiting)return;
        backdropRefreshQueued=true;
        Dispatcher.BeginInvoke(new Action(()=>{bool forced=backdropRefreshForce;backdropRefreshForce=false;backdropRefreshQueued=false;if(!exiting)ApplyBackdrop(forced);}),System.Windows.Threading.DispatcherPriority.Render);
    }
    void ApplyBackdrop()=>ApplyBackdrop(false);
    void ApplyBackdrop(bool force)
    {
        if(source is null||Surface is null)return;
        backdropApplications++;
        bool enabled=WindowMaterial.Apply(this,settings.UseBackdrop,settings.BackdropTint,out string reason,force);
        var tint=WindowMaterial.Tint(enabled,settings.BackdropTint);
        if(backdropInitialized&&enabled==backdropActive&&string.Equals(backdropStatus.Show(),reason,StringComparison.Ordinal)&&ReferenceEquals(Surface.Background,tint))return;
        backdropInitialized=true;
        backdropStatus=reason;
        backdropActive=enabled;
        if(!ReferenceEquals(Background,Brushes.Transparent))Background=Brushes.Transparent;
        Surface.Background=tint;
        BackdropChanged?.Invoke(enabled,backdropStatus.Show());
    }
}
