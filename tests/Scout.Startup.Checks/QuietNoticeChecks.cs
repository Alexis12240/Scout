using System;
using System.IO;
using System.Reflection;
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
        box.Clear();await Settle(600);

        // The capsules of the tasks: beside the bar, out of the way of what opens, and never alone.
        NoticeWindow? Capsule()=>(NoticeWindow?)Get(window,"ownNotice");
        Rect Screen(FrameworkElement piece)=>new(piece.PointToScreen(new Point()),piece.PointToScreen(new Point(piece.ActualWidth,piece.ActualHeight)));
        Rect Drawn(NoticeWindow one){GetWindowRect(one.Handle,out ScreenArea at);double room=((FrameworkElement)Get(one,"Body")!).Margin.Left*VisualTreeHelper.GetDpi(one).DpiScaleX;return new(at.Left+room,at.Top+room,at.Right-at.Left-2*room,at.Bottom-at.Top-2*room);}
        async Task Gone(){for(var end=DateTime.UtcNow.AddSeconds(3);Capsule() is not null&&DateTime.UtcNow<end;)await Task.Delay(50);}
        void Tell(bool waits=true){Call(window,"Say",new Notice("CheckGlyph","Análisis semántico listo","214 documentos","Buscar"),(Action)(()=>Call(window,"SearchNow")),waits);if(Capsule() is {} one)((DispatcherTimer)Get(one,"leaving")!).Stop();} // Its six seconds are not what is measured.
        string Seen()=>$"capsule {(Capsule() is {} one?Drawn(one).ToString():"none")}, bar {(window.IsVisible?Screen(bar):default)}, panel {(panel.IsVisible?Screen(panel):default)}";
        // Windows answers whether it is a good time for notices, and a machine without anybody in front says no. Here the answer is given.
        var asks=typeof(MainWindow).GetField("Interruptible",BindingFlags.Static|BindingFlags.NonPublic)!;var asked=(Func<bool>)asks.GetValue(null)!;
        Console.WriteLine($"INFO capsules: this desktop accepts notices: {asked()}");
        asks.SetValue(null,(Func<bool>)(()=>false));Tell();await Settle(300);Check(Capsule() is null,"capsules: when Windows says it is not a good time, nothing is said");
        ((System.Collections.IList)Get(window,"ownNotices")!).Clear();
        asks.SetValue(null,(Func<bool>)(()=>true));
        try
        {
            var before=Application.Current.Resources["UseAnimations"];
            foreach(bool moves in new[]{false,true})
            {
                Application.Current.Resources["UseAnimations"]=moves;string how=moves?"moving":"still";
                Tell();await Settle(900);
                Check(Capsule() is {} first&&Drawn(first).Top>=Screen(bar).Bottom+8,$"capsules, {how}: with the bar alone it is under it · {Seen()}");
                await Search("scoutprobe");await Settle(900);
                Check(Capsule() is {} over&&!BesideBar.Covers(Drawn(over),Screen(panel))&&!BesideBar.Covers(Drawn(over),Screen(bar)),$"capsules, {how}: when the results open it covers neither them nor the bar · {Seen()}");
                box.Clear();await Settle(1200);
                Check(Capsule() is {} back&&Drawn(back).Top>=Screen(bar).Bottom+8,$"capsules, {how}: when they close it is under the bar again · {Seen()}");
                ((Button)Capsule()!.Said.FindName("Dismiss")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));await Gone();
                Check(Capsule() is null,$"capsules, {how}: its X closes it");
            }
            Application.Current.Resources["UseAnimations"]=before;

            Tell();await Settle(400);
            Capsule()!.DropAt(new Point(area.Left+20,area.Top+20));await Settle();var left=Drawn(Capsule()!);
            await Search("scoutprobe");await Settle(300);
            Check(Capsule() is {} kept&&Drawn(kept)==left&&Math.Abs(left.Left-20-area.Left)<=1,$"capsules: moved by the user, it stays there · {Seen()}");
            window.Hide();await Gone();Check(Capsule() is null,"capsules: when the bar leaves, it leaves too");
            Call(window,"ShowScout");box.Clear();Application.Current.Resources["UseAnimations"]=true;await Settle(600);

            // Thrown with the hand: to the side it was sent to, where it stays, and never onto something of Scout.
            double dpi=VisualTreeHelper.GetDpi(window).DpiScaleX;
            foreach(var way in new Vector[]{new(3000,0),new(-3000,0),new(0,-3000),new(0,3000),new(-3000,-2500),new(3000,2500)})
            {
                Tell();await Settle(900);
                var thrown=Capsule()!;var hand=Drawn(thrown);
                thrown.LetGo(hand.TopLeft,way*dpi);await Task.Delay(60);var going=Drawn(thrown);await Settle(900);
                Check(ReferenceEquals(Capsule(),thrown),$"capsules: thrown ({way}), it is still there");
                var rests=Drawn(thrown);double far=(way.X!=0?24:0)+2;
                Check((going.TopLeft-hand.TopLeft)*way>0,$"capsules: thrown ({way}), it goes on from the hand · {hand} to {going}");
                Check((way.X<=0||area.Right*dpi-rests.Right<=far*dpi)&&(way.X>=0||rests.Left-area.Left*dpi<=far*dpi),$"capsules: thrown ({way}), it rests at that side · {rests} in {area}");
                Check((way.Y<=0||rests.Top>hand.Top)&&(way.Y>=0||rests.Top<hand.Top)&&rests.Top>=area.Top*dpi&&rests.Bottom<=area.Bottom*dpi+1,$"capsules: thrown ({way}), up or down as it was sent · {hand} to {rests}");
                Check(!BesideBar.Covers(rests,Screen(bar)),$"capsules: thrown ({way}), it does not cover the bar · {Seen()}");
                Check(((DispatcherTimer)Get(thrown,"leaving")!).IsEnabled,$"capsules: thrown ({way}), it still leaves by itself after a while");
                thrown.Leave();await Gone();
            }
            // Touched outside its button: the same as the button when that is harmless, and otherwise it only goes.
            void Press(NoticeWindow one)=>Call(one,"Press",one,new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0,System.Windows.Input.MouseButton.Left){RoutedEvent=UIElement.MouseLeftButtonDownEvent});
            foreach(bool whole in new[]{true,false})
            {
                int acts=0,closes=0;
                Call(window,"Say",new Notice("ChatGlyph","WhatsApp","2 mensajes","Abrir",Stays:true,Whole:whole),(Action)(()=>acts++),false);await Settle(900);
                var said=Capsule()!;said.Said.Dismissed+=()=>closes++;
                // Caught on its way to a side, that touch only stops it.
                said.LetGo(Drawn(said).TopLeft,new(-3000*dpi,0));await Task.Delay(40);Press(said);Call(said,"Release",true);await Settle(200);
                Check(ReferenceEquals(Capsule(),said)&&acts==0&&closes==0,$"capsules: caught on its way, it only stops (whole {whole})");
                Press(said);Call(said,"Release",false);await Settle(200);
                Check(ReferenceEquals(Capsule(),said)&&acts==0&&closes==0,$"capsules: a touch that something else took does nothing (whole {whole})");
                Press(said);Call(said,"Release",true);await Gone();
                Check(Capsule() is null&&acts==(whole?1:0)&&closes==(whole?0:1),$"capsules: touched outside its button, it {(whole?"opens the same as the button":"goes without doing what the button does")} · {acts}, {closes}");
            }
            // Let go slowly, it stays under the hand.
            Tell();await Settle(900);var slow=Drawn(Capsule()!);Capsule()!.LetGo(slow.TopLeft,new(200*dpi,0));await Settle(400);
            Check(Drawn(Capsule()!)==slow,"capsules: let go slowly, it stays where it was left");
            Application.Current.Resources["UseAnimations"]=before;window.Hide();await Gone();

            Tell();await Settle(400);Check(Capsule() is null,"capsules: with Scout hidden, what is not urgent waits");
            Call(window,"ShowScout");Call(window,"SayNext");await Settle(400);Check(Capsule() is not null,"capsules: and it is said when Scout is back");
            Call(window,"ShowSettings",PreferenceSection.Status);await Settle(400);
            ((Button)Capsule()!.Said.FindName("Action")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));await Gone();await Settle(400);
            Check(window.IsVisible&&!(bool)Get(window,"internalPageOpen")!&&bar.IsVisible&&((FrameworkElement)Get(window,"SearchHeader")!).IsVisible,$"capsules: its button brings back Scout with its bar, not a page · {Now()}");

            window.Hide();await Settle();Tell(waits:false);await Settle(400);
            Check(Capsule() is {IsVisible:true},"capsules: what is urgent is also said with Scout hidden");
            ((Button)Capsule()!.Said.FindName("Action")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));await Gone();await Settle(400);
            Check(window.IsVisible&&bar.IsVisible,$"capsules: and its button opens Scout · {Now()}");
        }
        finally{asks.SetValue(null,asked);}
        box.Clear();await Settle(600);window.Hide();
    }
}
