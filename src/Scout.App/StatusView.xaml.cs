using System.Windows.Controls;
namespace Scout;
public partial class StatusView : UserControl
{
    public StatusView(){InitializeComponent();Loaded+=(_,_)=>Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle,new System.Action(()=>StatusScroll.ScrollToTop()));}
}
