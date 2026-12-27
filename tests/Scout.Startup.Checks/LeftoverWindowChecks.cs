using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Scout.Core;

internal static partial class Program
{
    /// <summary>A small window that closes takes the one of its browser with it, however it closes: left on screen it is an empty
    /// outline over the desktop that takes the clicks.</summary>
    static async Task RunLeftoverWindowChecks(Scout.MainWindow window)
    {
        var limit=TimeSpan.FromSeconds(30);
        var folder=Directory.CreateTempSubdirectory("scout-leftover-");
        File.WriteAllText(Path.Combine(folder.FullName,"index.html"),"<title>Prueba</title><body style='background:#fff'><button>Uno</button><button>Dos</button>");
        var failures=new List<string>();
        window.Show();await Task.Delay(500);
        var glass=(Scout.Glass.LiquidBackdropCapture)Get(window,"liquidBackdrop")!;
        bool on=glass.IsEnabled;
        glass.SetEnabled(true);
        var one=Make("left-one",400,520);var two=Make("left-two",520,560);
        try
        {
            foreach(var page in new[]{one,two})
            {
                var inside=Inside(page);
                await inside.Start().WaitAsync(limit);
                // The first try finds no such site; from here on it is served from the folder.
                await Wait(()=>inside.State==Scout.WebPageState.Offline,"the first load ends");
                inside.Core!.SetVirtualHostNameToFolderMapping(page.Page.Id+".invalid",folder.FullName,CoreWebView2HostResourceAccessKind.Allow);
                inside.Go($"https://{page.Page.Id}.invalid/index.html");
            }
            await Step("opened and closed",async()=>{await Open(one);one.Leave();await Task.Delay(900);});
            await Step("closed at once",async()=>{await Open(one);one.Leave(atOnce:true);});
            await Step("closed while it grew",async()=>{Start(one);await Task.Delay(60);one.Leave();await Task.Delay(900);});
            await Step("another took its place",async()=>{await Open(one);await Open(two);two.Leave(atOnce:true);});
            await Step("Scout left",async()=>{await Open(one);window.Hide();await Task.Delay(300);window.Show();});
            await Step("minimized, closed and back",async()=>
            {
                await Open(one);ShowWindow(one.Handle,6);await Task.Delay(400);
                one.Leave(atOnce:true);await Task.Delay(300);ShowWindow(one.Handle,9);await Task.Delay(300);
                ShowWindow(one.Handle,0);
            });
            await Step("its windows put away and brought back",async()=>
            {
                await Open(one);ShowOwnedPopups(one.Handle,false);await Task.Delay(200);
                one.Leave(atOnce:true);ShowOwnedPopups(one.Handle,true);
            });
            await Step("minimized and back",async()=>
            {
                await Open(one);
                GetWindowRect(one.PageHandle,out var place);
                ShowWindow(one.Handle,6);await Task.Delay(400);
                if(IsWindowVisible(one.PageHandle))failures.Add("minimized, its page stays");
                ShowWindow(one.Handle,9);await Task.Delay(400);
                GetWindowRect(one.PageHandle,out var again);
                if(!IsWindowVisible(one.PageHandle)||!place.Equals(again))failures.Add($"back, its page is not in its place ({State(one.PageHandle)})");
            });
            await Step("closed minimized and opened again",async()=>
            {
                await Open(one);ShowWindow(one.Handle,6);await Task.Delay(300);one.Leave(atOnce:true);await Task.Delay(200);
                await Open(one);
                if(IsIconic(one.Handle))failures.Add("opened again, it stays minimized");
            });
            await Step("two at once",async()=>
            {
                await Open(one);await Open(two);
                one.Leave(atOnce:true);await Task.Delay(200);two.Leave(atOnce:true);
            });
            // On changing whether a hidden window comes out in pictures, Windows paints it again: empty, over the desktop.
            await Step("left alone while hidden",async()=>
            {
                Console.WriteLine($"  glass: {(glass.IsSuspended?"suspended, "+glass.SuspendReason+" "+glass.LastError:"live")}");
                await Open(one);
                uint seen=Affinity(one.PageHandle);
                if(seen==0||seen!=Affinity(new System.Windows.Interop.WindowInteropHelper(window).Handle))failures.Add($"on screen, its page does not follow the glass ({seen})");
                window.Hide();await Task.Delay(400);
                if(Affinity(one.PageHandle)!=seen||Affinity(one.Handle)!=seen)failures.Add($"Scout left and its hidden windows changed ({Affinity(one.Handle)}, {Affinity(one.PageHandle)})");
                window.Show();await Task.Delay(500);
                await Open(one);
                glass.ToggleSnipping();
                if(Affinity(one.PageHandle)!=0)failures.Add("its page is missing from a screenshot");
                glass.ToggleSnipping();
                if(Affinity(one.PageHandle)!=seen)failures.Add("after a screenshot its page does not follow the glass");
            });
            var dice=new Random(7);
            await Step("opened and closed many times",async()=>
            {
                for(int at=0;at<40;at++)
                {
                    var page=dice.Next(2)==0?one:two;
                    if(dice.Next(2)==0)Start(page);else page.Leave(atOnce:dice.Next(2)==0);
                    await Task.Delay(dice.Next(350));
                }
                one.Leave(atOnce:true);two.Leave(atOnce:true);
            });
            await Ghosts();
        }
        finally{one.Finish();two.Finish();glass.SetEnabled(on);window.Hide();try{folder.Delete(true);}catch(IOException){}}
        Check(failures.Count==0,"no window of a page is left on screen"+(failures.Count==0?"":": "+string.Join("; ",failures)));

        // Hidden for Windows is not always out of the picture: over a plain colour, whatever is left can be counted.
        async Task Ghosts()
        {
            var plain=new System.Windows.Window{WindowStyle=System.Windows.WindowStyle.None,ShowInTaskbar=false,ShowActivated=false,Background=System.Windows.Media.Brushes.Magenta,Left=0,Top=0,Width=System.Windows.SystemParameters.PrimaryScreenWidth,Height=System.Windows.SystemParameters.PrimaryScreenHeight,Topmost=true};
            plain.Show();await Task.Delay(500);
            try
            {
                await Task.Delay(800);
                await Open(one);await Open(two);
                one.Leave(atOnce:true);two.Leave(atOnce:true);await Task.Delay(500);
                Console.WriteLine($"  ghosts: affinity {Affinity(one.PageHandle)} {Affinity(two.PageHandle)}, before {Count()}");
                window.Hide();await Task.Delay(800);
                Console.WriteLine($"  ghosts: affinity {Affinity(one.PageHandle)} {Affinity(two.PageHandle)}, Scout left {Count()} one {State(one.PageHandle)}");
                foreach(uint value in new uint[]{0x11,0,0x11,0})
                {
                    foreach(var page in new[]{one,two})SetWindowDisplayAffinity(page.PageHandle,value);
                    await Task.Delay(500);
                    Console.WriteLine($"  ghosts: by hand {value}: {Count()} is {Affinity(one.PageHandle)} {State(one.PageHandle)}");
                }
            }
            finally{plain.Close();window.Topmost=false;}
        }
        
        static string Count()
        {
            var area=System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
            using var shot=new Bitmap(area.Width,area.Height);
            using(var draw=Graphics.FromImage(shot))draw.CopyFromScreen(area.Location,Point.Empty,area.Size);
            shot.Save(Path.Combine(AppContext.BaseDirectory,$"leftover-{DateTime.UtcNow:HHmmssfff}.png"));
            int count=0,left=9999,top=9999,right=0,bottom=0;
            for(int y=0;y<area.Height;y+=2)for(int x=0;x<area.Width;x+=2)
            {
                var c=shot.GetPixel(x,y);
                if(c.R>245&&c.G<10&&c.B>245)continue;
                count++;left=Math.Min(left,x);top=Math.Min(top,y);right=Math.Max(right,x);bottom=Math.Max(bottom,y);
            }
            return $"{count} points {left},{top}-{right},{bottom}";
        }

        Scout.WebWidgetWindow Make(string id,double width,double height)
        {
            var made=(Scout.WebWidgetWindow)Call(window,"WebWindowFor",new WebWidgetDescriptor(id,id,$"https://{id}.invalid/index.html","message-circle",WebWidgetCatalog.DefaultUnloadAfterIdleSeconds,true))!;
            made.Width=width;made.Height=height;_=made.PageHandle;
            made.Announces=false;
            return made;
        }
        static Scout.WebWidgetPage Inside(Scout.WebWidgetWindow page)=>(Scout.WebWidgetPage)Get(page,"page")!;
        void Start(Scout.WebWidgetWindow page)=>page.Open(glass,System.Windows.Media.Brushes.Black,1);
        async Task Open(Scout.WebWidgetWindow page)
        {
            Start(page);
            await Wait(()=>IsWindowVisible(page.PageHandle),"the page is seen");
            await Task.Delay(200);
        }
        async Task Wait(Func<bool> done,string what)
        {
            var end=DateTime.UtcNow+limit;
            while(!done()){if(DateTime.UtcNow>end)throw new TimeoutException(what);await Task.Delay(30);}
        }
        async Task Step(string name,Func<Task> act)
        {
            await act();await Task.Delay(300);
            foreach(var page in new[]{one,two})
                if(IsWindowVisible(page.PageHandle)&&!page.IsVisible)failures.Add(name+" ("+page.Page.Id+")");
            Tell(name);
            one.Leave(atOnce:true);two.Leave(atOnce:true);await Task.Delay(100);
        }
        static uint Affinity(IntPtr handle){if(!GetWindowDisplayAffinity(handle,out uint value))throw new System.ComponentModel.Win32Exception();return value;}
        void Tell(string name)=>Console.WriteLine($"  {name}: "+string.Join(" | ",new[]{one,two}.Select(page=>$"{page.Page.Id} frame {State(page.Handle)} page {State(page.PageHandle)}")));
        static string State(IntPtr handle)
        {
            GetWindowRect(handle,out var at);
            return $"{(IsWindowVisible(handle)?"SEEN":"hidden")}{(IsIconic(handle)?" min":"")} {at.Left},{at.Top} {at.Right-at.Left}x{at.Bottom-at.Top}";
        }
    }

    [StructLayout(LayoutKind.Sequential)]struct ScreenArea{public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll")]static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")]static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")]static extern bool ShowWindow(IntPtr window,int command);
    [DllImport("user32.dll")]static extern bool ShowOwnedPopups(IntPtr window,bool show);
    [DllImport("user32.dll")]static extern bool SetWindowDisplayAffinity(IntPtr window,uint affinity);
    [DllImport("user32.dll")]static extern bool GetWindowRect(IntPtr window,out ScreenArea area);
}
