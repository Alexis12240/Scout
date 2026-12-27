using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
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
        using var before=Desktop();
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
                inside.Core!.SetVirtualHostNameToFolderMapping(page.Page.Id+".invalid",folder.FullName,CoreWebView2HostResourceAccessKind.Allow);
                inside.Go($"https://{page.Page.Id}.invalid/index.html");
                for(int look=0;look<10&&inside.State!=Scout.WebPageState.Ready;look++)
                {
                    await Task.Delay(1500);
                    Console.WriteLine($"  starting {inside.State} arrived {Get(inside,"arrived")} at {inside.Core?.Source} suspended {inside.Core?.IsSuspended} script {await inside.Core!.ExecuteScriptAsync(Scout.PageCalm.Script).WaitAsync(limit)}");
                }
                if(inside.State!=Scout.WebPageState.Ready)
                {
                    inside.Go($"https://{page.Page.Id}.invalid/index.html?2");Start(page);
                    await Wait(()=>inside.State==Scout.WebPageState.Ready,"ready: "+inside.State+" "+inside.Core?.Source);
                    page.Leave(atOnce:true);
                }
            }
            await Step("opened and closed",async()=>{await Open(one);one.Leave();await Task.Delay(900);});
            await Step("closed at once",async()=>{await Open(one);one.Leave(atOnce:true);});
            await Step("closed while it grew",async()=>{Start(one);await Task.Delay(60);one.Leave();await Task.Delay(900);});
            await Step("another took its place",async()=>{await Open(one);await Open(two);two.Leave(atOnce:true);});
            await Step("Scout left",async()=>{await Open(one);window.Hide();await Task.Delay(300);window.Show();});
            await Step("minimized, closed and back",async()=>
            {
                await Open(one);ShowWindow(one.Handle,6);await Task.Delay(400);Tell("  minimized");
                one.Leave(atOnce:true);await Task.Delay(300);ShowWindow(one.Handle,9);await Task.Delay(300);Tell("  restored");
                ShowWindow(one.Handle,0);
            });
            await Step("its windows put away and brought back",async()=>
            {
                await Open(one);ShowOwnedPopups(one.Handle,false);await Task.Delay(200);
                one.Leave(atOnce:true);ShowOwnedPopups(one.Handle,true);
            });
            await Step("the desktop was shown",async()=>
            {
                await Open(one);Toggle();await Task.Delay(1200);Tell("  desktop");
                one.Leave(atOnce:true);await Task.Delay(300);Toggle();await Task.Delay(1200);
            });
            await Step("the desktop was shown twice",async()=>
            {
                await Open(two);Toggle();await Task.Delay(1000);window.Hide();await Task.Delay(300);Toggle();await Task.Delay(1000);Toggle();await Task.Delay(1000);Toggle();await Task.Delay(1000);window.Show();
            });
            await Step("both pinned by turns",async()=>
            {
                await Open(one);await Open(two);
                Tell("  both");one.Leave(atOnce:true);await Task.Delay(200);two.Leave(atOnce:true);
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
            // Out of the glass they are not in a picture of the screen either.
            foreach(var page in new[]{one,two})foreach(var handle in new[]{page.Handle,page.PageHandle})SetWindowDisplayAffinity(handle,0);
            window.Hide();await Task.Delay(1000);
            using var after=Desktop();
            Console.WriteLine("  desktop changed in "+Changed(before,after));
            after.Save(Path.Combine(AppContext.BaseDirectory,"leftover-desktop.png"));
        }
        finally{one.Finish();two.Finish();glass.SetEnabled(on);window.Hide();try{folder.Delete(true);}catch(IOException){}}
        Check(failures.Count==0,"no window of a page is left on screen"+(failures.Count==0?"":": "+string.Join("; ",failures)));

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
        void Tell(string name)=>Console.WriteLine($"  {name}: "+string.Join(" | ",new[]{one,two}.Select(page=>$"{page.Page.Id} frame {State(page.Handle)} page {State(page.PageHandle)}")));
        static string State(IntPtr handle)
        {
            GetWindowRect(handle,out var at);DwmGetWindowAttribute(handle,14,out int cloaked,4);
            return $"{(IsWindowVisible(handle)?"SEEN":"hidden")}{(IsIconic(handle)?" min":"")}{(cloaked!=0?" cloaked "+cloaked:"")} {at.Left},{at.Top} {at.Right-at.Left}x{at.Bottom-at.Top}";
        }
        static void Toggle(){dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;shell.ToggleDesktop();}
        static Bitmap Desktop()
        {
            var area=System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
            var shot=new Bitmap(area.Width,area.Height);
            using var draw=Graphics.FromImage(shot);
            draw.CopyFromScreen(area.Location,Point.Empty,area.Size);
            return shot;
        }
        static string Changed(Bitmap a,Bitmap b)
        {
            int left=int.MaxValue,top=int.MaxValue,right=-1,bottom=-1,count=0;
            for(int y=0;y<a.Height;y++)for(int x=0;x<a.Width;x++)
                if(a.GetPixel(x,y)!=b.GetPixel(x,y)){count++;left=Math.Min(left,x);right=Math.Max(right,x);top=Math.Min(top,y);bottom=Math.Max(bottom,y);}
            return count==0?"nothing":$"{count} pixels, {left},{top} to {right},{bottom}";
        }
    }

    [StructLayout(LayoutKind.Sequential)]struct ScreenArea{public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll")]static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")]static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")]static extern bool ShowWindow(IntPtr window,int command);
    [DllImport("user32.dll")]static extern bool ShowOwnedPopups(IntPtr window,bool show);
    [DllImport("user32.dll")]static extern bool GetWindowRect(IntPtr window,out ScreenArea area);
    [DllImport("user32.dll")]static extern bool SetWindowDisplayAffinity(IntPtr window,uint affinity);
    [DllImport("dwmapi.dll")]static extern int DwmGetWindowAttribute(IntPtr window,int attribute,out int value,int size);
}
