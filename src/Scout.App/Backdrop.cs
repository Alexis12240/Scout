using System;
using System.Windows.Media;
namespace Scout;
public partial class MainWindow
{
    string backdropStatus="No solicitado";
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
        bool enabled=WindowMaterial.Apply(this,settings.UseBackdrop,settings.BackdropTint,out backdropStatus);
        backdropActive=enabled;
        Background=Brushes.Transparent;
        Surface.Background=WindowMaterial.Tint(enabled,settings.BackdropTint);
        BackdropChanged?.Invoke(enabled,backdropStatus);
    }
}
