using System;
using System.Windows.Media;
using Scout.Core;
namespace Scout;
public partial class MainWindow
{
    StatusText backdropStatus=UiStrings.BackdropNotRequested;
    bool backdropActive;
    event Action<bool,string>? BackdropChanged;
    bool backdropRefreshQueued;
    internal bool UseGlass=>settings.UseBackdrop;
    internal int GlassTint=>settings.BackdropTint;
    void QueueBackdropRefresh()
    {
        if(source is null||backdropRefreshQueued||exiting)return;
        backdropRefreshQueued=true;
        Dispatcher.BeginInvoke(new Action(()=>{backdropRefreshQueued=false;if(!exiting)ApplyBackdrop();}),System.Windows.Threading.DispatcherPriority.Render);
    }
    void ApplyBackdrop()
    {
        if(source is null||Surface is null)return;
        backdropApplications++;
        bool enabled=WindowMaterial.Apply(this,settings.UseBackdrop,settings.BackdropTint,out string reason);
        backdropStatus=reason;
        backdropActive=enabled;
        Background=Brushes.Transparent;
        Surface.Background=WindowMaterial.Tint(enabled,settings.BackdropTint);
        BackdropChanged?.Invoke(enabled,backdropStatus.Show());
    }
}
