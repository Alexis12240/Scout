using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Scout.Core;

internal static partial class Program
{
    /// <summary>The welcome and the page turn one into the other, and the page opens and closes with its glass, frame by frame
    /// in the real window. It leaves a strip of each, with the browser as a green box.</summary>
    static async Task RunPageTurnChecks(Scout.MainWindow window)
    {
        // Every fault is told at once: the pictures of what comes after one also help to understand it.
        var faults=new List<string>();
        void Check(bool right,string what){if(right)Program.Check(true,what);else{faults.Add(what);Console.WriteLine("FAIL "+what);}}
        Application.Current.Resources["UseAnimations"]=true;
        Check(Scout.ScoutMotion.Enabled,"turn: Windows lets things move in this session");
        var limit=TimeSpan.FromSeconds(30);
        async Task Until(Func<bool> ready,string what){for(var end=DateTime.UtcNow+limit;!ready();await Task.Delay(30))if(DateTime.UtcNow>end)throw new TimeoutException(what);}
        const string host="scout-turn.invalid";
        var folder=Directory.CreateTempSubdirectory("scout-turn-");
        File.WriteAllText(Path.Combine(folder.FullName,"index.html"),"<meta charset=utf-8><title>Prueba</title><style>body{margin:0;display:flex;height:100vh;background:#0b141a;color:#e9edef;font:14px sans-serif}nav{width:40%;background:#111b21;overflow:hidden}nav div{padding:14px;border-bottom:1px solid #222d34}main{flex:1;padding:16px;overflow:hidden}p{background:#005c4b;border-radius:8px;padding:10px;margin:0 0 10px 25%}p:nth-child(odd){background:#202c33;margin:0 25% 10px 0}</style><nav><input><button>Uno</button><button>Dos</button>"+string.Concat(Enumerable.Range(1,14).Select(i=>$"<div>Conversación {i}</div>"))+"</nav><main>"+string.Concat(Enumerable.Range(1,12).Select(i=>$"<p>Mensaje {i} de prueba, con un texto que ocupa más o menos líneas según el ancho que tenga la página en este momento</p>"))+"</main><script>/* As slow to arrange itself as a page of messages. */addEventListener('resize',()=>{for(const t=performance.now();performance.now()-t<120;);})</script>");
        var page=new WebWidgetDescriptor("spotify-web","Prueba",$"https://{host}/index.html","music",WebWidgetCatalog.DefaultUnloadAfterIdleSeconds,true);
        Call(window,"ShowScout");
        await Until(()=>window.IsVisible,"Scout on screen");
        var small=(Scout.WebWidgetWindow)Call(window,"WebWindowFor",page)!;
        try
        {
            Call(small,"Prepare");
            var inside=(Scout.WebWidgetPage)Get(small,"page")!;
            inside.Wake();await inside.Start().WaitAsync(limit);
            inside.Core!.SetVirtualHostNameToFolderMapping(host,folder.FullName,CoreWebView2HostResourceAccessKind.Allow);
            inside.Go(page.Url);
            await Until(()=>inside.State==Scout.WebPageState.Ready,"the page is ready");
            Set(small,"welcoming",false);
            var frame=(Scout.WebWidgetFrame)Get(small,"frame")!;var pane=(FrameworkElement)Get(small,"pane")!;
            var welcome=(FrameworkElement)Get(frame,"WelcomeHost")!;var back=(FrameworkElement)Get(frame,"PageBack")!;

            bool framed=true;
            Rect Glass()=>(Rect)Call(small,"OnScreen",Get(small,"GlassNow")!)!;
            Rect Browser(){if(!IsWindowVisible(inside.Handle))return Rect.Empty;GetWindowRect(inside.Handle,out var at);return at.Left<-30000?Rect.Empty:new(at.Left,at.Top,at.Right-at.Left,at.Bottom-at.Top);}
            // While the browser is aside its picture is the page.
            var picture=(FrameworkElement)Get(small,"picture")!;
            bool Covered()=>(bool)Get(small,"covered")!;
            Rect Shown()=>Covered()?new(picture.PointToScreen(new Point()),picture.PointToScreen(new Point(picture.ActualWidth,picture.ActualHeight))):Browser();
            async Task<List<(Rect Glass,Rect Page,double Content)>> Film(string name,Action act,Func<bool> done)
            {
                var seen=new List<(Rect,Rect,double)>();var pictures=new List<BitmapSource>();
                void Look()
                {
                    if(!small.IsVisible)return;
                    double Of(FrameworkElement one)=>one.IsVisible?one.Opacity:0;
                    var browser=Shown();
                    var edge=(FrameworkElement)Get(small,"glass")!;
                    if(pane.Opacity>0&&pane.IsArrangeValid&&edge.IsArrangeValid)framed&=Math.Abs(pane.ActualWidth-edge.ActualWidth)<=1&&Math.Abs(pane.TranslatePoint(new Point(),edge).X)<=1;
                    seen.Add((Glass(),browser,pane.Opacity*Math.Max(Of(welcome),Of(back))));
                    if(pictures.Count<14&&(seen.Count<2||seen[^1]!=seen[^2]))pictures.Add(Picture(Browser()));
                }
                BitmapSource Picture(Rect browser)
                {
                    var whole=new RenderTargetBitmap((int)small.ActualWidth,(int)small.ActualHeight,96,96,PixelFormats.Pbgra32);whole.Render(small);
                    var drawing=new DrawingVisual();
                    using(var to=drawing.RenderOpen())
                    {
                        to.DrawRectangle(Brushes.SlateGray,null,new Rect(0,0,1000,700));
                        to.DrawImage(whole,new Rect(0,0,whole.PixelWidth,whole.PixelHeight));
                        if(!browser.IsEmpty){var corner=small.PointFromScreen(browser.TopLeft);to.DrawRectangle(Brushes.SeaGreen,null,new Rect(corner,small.PointFromScreen(browser.BottomRight)));}
                    }
                    var picture=new RenderTargetBitmap(500,350,48,48,PixelFormats.Pbgra32);picture.Render(drawing);return picture;
                }
                void OnFrame(object? sender,EventArgs e)=>Look();
                CompositionTarget.Rendering+=OnFrame;
                act();Look();
                try{await Until(done,name);await Task.Delay(100);}finally{CompositionTarget.Rendering-=OnFrame;}
                Look();
                var strip=new DrawingVisual();
                using(var to=strip.RenderOpen())for(int i=0;i<pictures.Count;i++)to.DrawImage(pictures[i],new Rect(i%5*502,i/5*352,500,350));
                var sheet=new RenderTargetBitmap(5*502,3*352,96,96,PixelFormats.Pbgra32);sheet.Render(strip);
                var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(sheet));
                using(var file=File.Create(Path.Combine(AppContext.BaseDirectory,"turn-"+name+".png")))png.Save(file);
                Console.WriteLine($"  {name}: "+string.Join(" ",seen.Select(one=>$"{one.Item1.Width:0}x{one.Item1.Height:0}{(one.Item2.IsEmpty?"":$"[{one.Item2.Width:0}x{one.Item2.Height:0}]")}/{one.Item3:0.0}")));
                return seen;
            }
            bool Still()=>(bool)Get(small,"AtRest")!;
            static bool Within(Rect page,Rect glass)=>page.IsEmpty||page.Left>=glass.Left-1&&page.Top>=glass.Top-1&&page.Right<=glass.Right+1&&page.Bottom<=glass.Bottom+1;

            var opening=await Film("open",()=>small.Open(null,Brushes.Black,0),Still);
            var page1=Glass();
            Check(opening.Count(one=>!one.Page.IsEmpty)>=2&&opening.Any(one=>!one.Page.IsEmpty&&one.Glass.Height<page1.Height*0.95),"turn: a page that is ready opens with its glass, not after it");
            Check(framed,"turn: nothing of the frame is seen outside the glass");
            Check(opening.All(one=>Within(one.Page,one.Glass)),"turn: the page never comes out of the glass");
            var whole=Browser();

            // Large and back: the same page, in sight all the way.
            void Resize()=>((System.Windows.Controls.Button)frame.FindName("Expand")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            foreach(string way in new[]{"grow","shrink"})
            {
                var from=Glass();
                // The pointer gets to the button before it is pressed.
                ((UIElement)frame.FindName("Expand")).RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice,Environment.TickCount){RoutedEvent=UIElement.MouseEnterEvent});
                var asked=System.Diagnostics.Stopwatch.StartNew();
                await Until(()=>Get(small,"ahead") is not null,"the picture of the page");
                double photo=asked.Elapsed.TotalMilliseconds;
                bool inSight=false;var arranged=inside.Arranged;bool wasSeen=!Browser().IsEmpty;double covered=0,back2=0;asked.Restart();
                void Size(object? sender,EventArgs e)
                {
                    bool now=!Browser().IsEmpty;
                    if(inside.Arranged!=arranged){arranged=inside.Arranged;inSight|=wasSeen&&now;}
                    wasSeen=now;
                    if(covered==0&&Covered())covered=asked.Elapsed.TotalMilliseconds;
                    if(covered>0&&back2==0&&!Covered())back2=asked.Elapsed.TotalMilliseconds;
                }
                CompositionTarget.Rendering+=Size;
                List<(Rect Glass,Rect Page,double Content)> film;
                try{film=await Film(way,Resize,Still);await Until(()=>!Covered(),"the browser back in its place");await Task.Delay(120);}finally{CompositionTarget.Rendering-=Size;}
                Console.WriteLine($"INFO turn {way}: picture in {photo:F0} ms, browser aside from {covered:F0} to {back2:F0} ms, {film.Count} frames");
                Check(covered>0&&!inSight,$"turn: {way}, the browser takes its new size out of sight");
                Check(!Browser().IsEmpty&&(bool)Get(picture,"Clean")!,$"turn: {way}, the browser is back and nothing of the picture is left");
                var to=Glass();
                Check(way=="grow"?to.Width>from.Width+50:to==page1&&Browser()==whole,$"turn: {way}, it ends with its size ({from} to {to})");
                Check(film.Any(one=>one.Glass.Width>Math.Min(from.Width,to.Width)+4&&one.Glass.Width<Math.Max(from.Width,to.Width)-4),$"turn: {way}, it passes through the sizes in between");
                Check(film.All(one=>!one.Page.IsEmpty&&Within(one.Page,one.Glass)),$"turn: {way}, the page is seen all the way and never comes out of the glass");
                // Growing it goes one frame behind, or it would come out. A frame is told more than once.
                var steps=film.Where((one,i)=>i==0||one!=film[i-1]).ToList();
                Check(steps.Zip(steps.Skip(1)).All(two=>two.Second.Page.Width>=Math.Min(two.First.Glass.Width,two.Second.Glass.Width)-40),$"turn: {way}, the page fills its glass");
            }

            var home=await Film("page-to-welcome",()=>small.ShowWelcome(),Still);
            var cover=Glass();
            Check(Math.Abs(home[0].Glass.Width-page1.Width)<=2&&Math.Abs(home[0].Glass.Height-page1.Height)<=2,"turn: going back starts at the size of the page");
            Check(home.Any(one=>one.Glass.Height<page1.Height-4&&one.Glass.Height>cover.Height+4),"turn: and passes through the sizes in between");
            Check(home.All(one=>one.Page.IsEmpty)&&home.All(one=>one.Content>0.2),"turn: there is always something in the glass going back");
            Check(Math.Abs(small.Width-24-400)<1&&welcome.Opacity==1&&back.Visibility==Visibility.Collapsed,"turn: the window ends with the size of the welcome");

            var go=await Film("welcome-to-page",()=>Call(small,"Enter",(object?)null),Still);
            Check(Math.Abs(go[0].Glass.Width-cover.Width)<=2&&Math.Abs(go[0].Glass.Height-cover.Height)<=2,"turn: going in starts at the size of the welcome");
            Check(go.All(one=>one.Content>0.2||!one.Page.IsEmpty)&&go.All(one=>Within(one.Page,one.Glass)),"turn: there is always something in the glass going in");
            Check(Glass()==page1&&Browser()==whole,"turn: the page is back in its place, with its size");

            // Turned round half way.
            small.ShowWelcome();await Task.Delay(60);var half=Glass();
            var again=await Film("half-way",()=>Call(small,"Enter",(object?)null),Still);
            Check(Math.Abs(again[0].Glass.Width-half.Width)<=40&&Glass()==page1,"turn: changed its mind half way, it goes on from there");

            var closing=await Film("close",()=>small.Leave(),()=>!small.IsVisible);
            Check(closing.Where(one=>!one.Page.IsEmpty).Select(one=>one.Page.Height).Distinct().Count()>=2&&closing.All(one=>Within(one.Page,one.Glass)),"turn: the page closes with its glass");
            Check(!IsWindowVisible(inside.Handle),"turn: and nothing of it is left");

            // The widgets turn into the page.
            var settings=(ScoutSettings)Get(window,"settings")!;var enabled=settings.EnabledWebWidgets;settings.EnabledWebWidgets=["spotify-web"];
            try
            {
                await ((Task)Call(window,"ToggleWidgets")!).WaitAsync(limit);
                var panel=(Scout.WidgetsPanel)Get(window,"widgetsPanel")!;
                await Until(()=>Get(panel,"growth") is 1.0,"the widgets are open");
                var plate=(FrameworkElement)Get(panel,"Glass")!;
                var widgets=new Rect(plate.PointToScreen(new Point()),plate.PointToScreen(new Point(plate.ActualWidth,plate.ActualHeight)));
                bool gap=false,both=false;
                void Watch(object? sender,EventArgs e){gap|=!panel.IsOpen&&!small.IsVisible;both|=panel.IsOpen&&small.IsVisible;}
                CompositionTarget.Rendering+=Watch;
                List<(Rect Glass,Rect Page,double Content)> turned;
                BitmapSource? icon=null;
                // The real icon of a page can arrive at that very moment, and the row of shortcuts is made again.
                try{turned=await Film("widgets-to-page",()=>{Call(window,"RefreshShortcuts");Call(window,"OpenWebWindow",page);icon=((System.Windows.Controls.Image?)Get(small,"traveller"))?.Source as BitmapSource;},Still);}finally{CompositionTarget.Rendering-=Watch;}
                Check(Math.Abs(turned[0].Glass.X-widgets.X)<=2&&Math.Abs(turned[0].Glass.Y-widgets.Y)<=2&&Math.Abs(turned[0].Glass.Width-widgets.Width)<=2&&Math.Abs(turned[0].Glass.Height-widgets.Height)<=2,$"turn: the page starts from the glass of the widgets ({turned[0].Glass} from {widgets})");
                int Alpha(double x){var one=new byte[4];icon!.CopyPixels(new Int32Rect((int)(icon.PixelWidth*x),icon.PixelHeight/2,1,1),one,4,0);return one[3];}
                Check(icon is not null&&Alpha(0.08)>0&&Alpha(0.08)==Alpha(0.92),"turn: the icon that was pressed travels whole");
                Check(both&&!gap,"turn: one is on screen before the other goes");
                Check(!panel.IsOpen&&Get(window,"widgetsPanel") is null&&Get(small,"guest") is null&&frame.Badge.Opacity==1&&Browser().Width==whole.Width&&Within(Browser(),Glass()),"turn: the widgets are gone and the page is whole, inside its glass");
                var bar=window.BarBounds;var bounds=new Rect(window.PointToScreen(bar.TopLeft),window.PointToScreen(bar.BottomRight));var ends=Glass();
                Check(Scout.BesideBar.Covers(ends,widgets)&&ends.Left<=Math.Max(widgets.Left,0)+1&&!Scout.BesideBar.Covers(ends,bounds),$"turn: the page stays where the widgets were ({ends} from {widgets}, bar {bounds})");

                // Closed while it was still turning.
                small.ShowWelcome();await Task.Delay(60);var cut=Glass();
                var fold=await Film("close-half-way",()=>small.Leave(),()=>!small.IsVisible);
                Check(Math.Abs(fold[0].Glass.Width-cut.Width)<=40&&fold.Min(one=>one.Glass.Height)<cut.Height*0.7,$"turn: closed half way, it folds from the size it had ({cut} then {fold[0].Glass})");
                Check(!IsWindowVisible(inside.Handle)&&fold.All(one=>Within(one.Page,one.Glass)),"turn: and the page goes with it");
            }
            finally{settings.EnabledWebWidgets=enabled;((Scout.WidgetsPanel?)Get(window,"widgetsPanel"))?.Leave(atOnce:true);}
        }
        finally{small.Finish();window.Hide();try{folder.Delete(true);}catch(IOException){}}
        Program.Check(faults.Count==0,"turn: "+(faults.Count==0?"everything goes with its glass":faults.Count+" faults: "+string.Join("; ",faults)));
    }
}
