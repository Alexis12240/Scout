using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scout;
using Scout.Core;
internal static partial class Program
{
    /// <summary>The window goes on loading after it is shown; until it ends, it can still say something.</summary>
    static async Task Started(MainWindow window)
    {
        var last=(DispatcherTimer)Get(window,"updateTimer")!;
        for(var end=DateTime.UtcNow.AddSeconds(60);!last.IsEnabled;await Task.Delay(50))if(DateTime.UtcNow>end)throw new TimeoutException("the window never finished starting");
        await Dispatcher.CurrentDispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);
    }

    /// <summary>In the real window: a sentence never opens the panel, and a search without results only opens what it needs.</summary>
    static async Task RunQuietNoticeChecks(MainWindow window)
    {
        var box=(TextBox)Get(window,"QueryBox")!;box.Clear();
        if(!window.IsVisible)Call(window,"ShowScout");
        var host=(FrameworkElement)Get(window,"ToastHost")!;var panel=(FrameworkElement)Get(window,"ResultsIsland")!;var bar=(FrameworkElement)Get(window,"BarIsland")!;var retry=(Button)Get(window,"ToastButton")!;
        async Task Settle(int time=250){await Task.Delay(time);await Dispatcher.CurrentDispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);window.UpdateLayout();}
        Rect Place(FrameworkElement piece)=>piece.TransformToAncestor(window).TransformBounds(new Rect(piece.RenderSize));
        bool Whole()=>Place(host).Bottom<=window.ActualHeight&&host.ActualHeight>=40;
        void Picture(string name)
        {
            var picture=new RenderTargetBitmap((int)window.ActualWidth*2,(int)window.ActualHeight*2,192,192,PixelFormats.Pbgra32);picture.Render(window);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(picture));
            using var file=File.Create(Path.Combine(AppContext.BaseDirectory,"notice-"+name+".png"));encoder.Save(file);
        }
        async Task Search(string text){box.Text=text;((DispatcherTimer)Get(window,"searchTimer")!).Stop();await ((Task)Call(window,"RefreshResults",false)!).WaitAsync(TimeSpan.FromSeconds(20));await Settle();}

        string Now()=>$"compact {Get(window,"compact")}, panel {panel.IsVisible} {panel.ActualHeight:0}, notice {host.IsVisible} {(host.IsVisible?Place(host):default):0}, window {window.Top:0} {window.Height:0}, loaded {window.IsLoaded}, text '{box.Text}', page {Get(window,"internalPageOpen")} '{((TextBlock)Get(window,"PageTitle")!).Text}', web {Get(window,"webVisible")}, preview {Get(window,"previewOpen")}, menu {Get(window,"actionPanelOpen")}, suggestions {Get(window,"showSuggestions")}, mode {Get(window,"mode")}, compact mode {((ScoutSettings)Get(window,"settings")!).CompactLauncher}";
        // What Scout finds when it starts is said, and no page opens by itself.
        await Started(window);await Settle();
        bool attention=LauncherSurface.NtfsNeedsAttention(((NtfsRuntimeCoordinator)Get(window,"ntfsRuntime")!).Snapshot.State);
        Check(!(bool)Get(window,"internalPageOpen")!&&!panel.IsVisible,$"notices: when it starts, no page opens by itself · {Now()}");
        Check(!attention||host.IsVisible&&((TextBlock)Get(window,"Toast")!).Text==UiText.Get(UiStrings.DiskNotReady)&&Whole(),$"notices: if disk reading is not ready, it is said under the bar · {Now()}");
        if(attention)Picture("start");
        box.Clear();Call(window,"HideNotice");await Settle(600);
        double closed=window.Height,top=window.Top;
        Check((bool)Get(window,"compact")!&&!panel.IsVisible,$"notices: it starts with the bar alone · {Now()}");

        Call(window,"Notify",UiText.Get(UiStrings.VoiceTranscribing));await Settle();Picture("bar");
        Check(!panel.IsVisible&&(bool)Get(window,"compact")!,$"notices: with the bar alone, a notice does not open the panel · {Now()}");
        Check(Whole()&&Place(host).Top>=Place(bar).Bottom+8&&window.Height<closed+80,$"notices: it hangs under the bar and the window only grows for it ({closed:0} to {window.Height:0}) · {Now()}");
        Call(window,"HideNotice");await Settle();
        Check(Math.Abs(window.Height-closed)<1&&Math.Abs(window.Top-top)<1,$"notices: and when it leaves, everything is as it was · {Now()}");

        int again=0;Call(window,"NotifyFailure",string.Join(" ",System.Linq.Enumerable.Repeat("No se pudo cambiar el nivel de este equipo.",5)),(Action)(()=>again++));await Settle();Picture("long");
        Check(!panel.IsVisible&&Whole()&&host.ActualHeight>50,$"notices: a long one is read whole, also without the panel · {Now()}");
        retry.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));await Settle();
        Check(again==1&&host.Visibility!=Visibility.Visible,$"notices: its button works there · {Now()}");

        // With the bar at the bottom of the screen there is no room under it.
        var area=SystemParameters.WorkArea;window.Top=area.Bottom-closed;await Settle();double low=window.Top;
        Call(window,"Notify","Aviso");await Settle();
        Check(window.Top+window.ActualHeight<=area.Bottom+1&&Whole(),$"notices: at the bottom of the screen it is still seen · {Now()}");
        Call(window,"HideNotice");await Settle();Check(Math.Abs(window.Top-low)<1,$"notices: and the bar goes back to its place · {Now()}");
        window.Top=top;await Settle();

        // Typing with a notice in sight, and clearing it: it changes place and it is never lost.
        Call(window,"Notify","Aviso");await Search("scoutprobe");
        Check(panel.IsVisible&&host.IsVisible&&Place(host).Bottom<=Place(panel).Bottom&&panel.IsAncestorOf(host),$"notices: when the panel opens, it goes into it · {Now()}");
        double full=panel.ActualHeight;
        box.Clear();await Settle(600);
        Check(!panel.IsVisible&&host.IsVisible&&Whole(),$"notices: when the panel closes, it hangs from the bar again · {Now()}");
        Call(window,"HideNotice");await Settle();

        await Search("zzqqxxwwkkjj");await Settle(900);Picture("nothing"); // The document at the side takes a moment to leave.
        var empty=(FrameworkElement)Get(window,"EmptyState")!;
        // From the last row to the footer: with the filters in sight the panel is taller, and it still ends where its content does.
        double Spare(){var list=(ListBox)Get(window,"Results")!;var last=list.Items.Count>0?list.ItemContainerGenerator.ContainerFromIndex(list.Items.Count-1) as FrameworkElement:null;return Place(panel).Bottom-((Border)Get(window,"ResultsSurface")!).Padding.Bottom-((RowDefinition)Get(window,"FooterRow")!).ActualHeight-Place(last??empty).Bottom;}
        Check(empty.IsVisible&&panel.ActualHeight<full-100&&Math.Abs(Spare())<=16&&Place(empty).Bottom<=Place(panel).Bottom,$"nothing found: the panel is as tall as what it says ({full:0} to {panel.ActualHeight:0}, spare {Spare():0}, sentence {empty.IsVisible}, document {((FrameworkElement)Get(window,"PreviewHost")!).IsVisible}, nothing {Get(window,"foundNothing")}, height {Get(window,"panelTarget")}) · {Now()}");
        Call(window,"Notify","Aviso");await Settle();
        Check(Place(host).Top>=Place(panel).Bottom+8&&Whole(),$"nothing found: a notice does not cover what it says · {Now()}");
        Call(window,"HideNotice");
        await Search("scoutprobe");Check(Math.Abs(panel.ActualHeight-full)<1,$"nothing found: with results it is whole again · {Now()}");
        box.Clear();await Settle(600);window.Hide();
    }
}
