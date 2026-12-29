using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Scout.Core;

internal static partial class Program
{
    /// <summary>The pictures that Scout gives to the graphics card stay a few, however long something moves behind the glass and however
    /// many times a page is opened, made large and closed.</summary>
    static async Task RunGraphicsMemoryChecks(Scout.MainWindow window)
    {
        var faults=new List<string>();
        void Check(bool right,string what){if(right)Program.Check(true,what);else{faults.Add(what);Console.WriteLine("FAIL "+what);}}
        var limit=TimeSpan.FromSeconds(30);
        async Task Until(Func<bool> ready,string what){for(var end=DateTime.UtcNow+limit;!ready();await Task.Delay(30))if(DateTime.UtcNow>end)throw new TimeoutException(what);}
        if(!window.IsVisible)Call(window,"ShowScout");
        await Started(window);
        object? motion=Application.Current.Resources["UseAnimations"];Application.Current.Resources["UseAnimations"]=true;
        var settings=(ScoutSettings)Get(window,"settings")!;var enabled=settings.EnabledWebWidgets;settings.EnabledWebWidgets=["spotify-web"];
        settings.UseBackdrop=true;settings.BackdropTint=30;Call(window,"ApplyWindowMaterials");
        ((TextBox)Get(window,"QueryBox")!).Clear();
        var film=new MovingDesktop();
        const string host="scout-memory.invalid";
        var folder=Directory.CreateTempSubdirectory("scout-memory-");
        File.WriteAllText(Path.Combine(folder.FullName,"index.html"),"<meta charset=utf-8><title>Prueba</title><body style='background:#0b141a;color:#e9edef'>"+string.Concat(Enumerable.Range(1,60).Select(i=>$"<p>Mensaje {i} de prueba</p>")));
        var page=new WebWidgetDescriptor("spotify-web","Prueba",$"https://{host}/index.html","music",WebWidgetCatalog.DefaultUnloadAfterIdleSeconds,true);
        Scout.WebWidgetWindow? small=null;
        using var self=Process.GetCurrentProcess();
        // Every picture of a tint that the glass has been given, and which of them are still there.
        var tints=new List<WeakReference>();var known=new System.Runtime.CompilerServices.ConditionalWeakTable<object,object>();int frames=0;
        var lenses=new List<FrameworkElement>{(FrameworkElement)Get(window,"LiquidBackdropLens")!,(FrameworkElement)Get(window,"ResultsBackdropLens")!};
        void Look(object? s,EventArgs e)
        {
            frames++;
            foreach(var lens in lenses)
                if(lens.Effect is Scout.Glass.GlassEffect{Ramp:ImageBrush{ImageSource:{} picture}}&&!known.TryGetValue(picture,out _)){known.Add(picture,picture);tints.Add(new(picture));}
        }
        double committed(string what)
        {
            try
            {
                var all=new PerformanceCounterCategory("GPU Process Memory");double sum=0;
                foreach(string name in all.GetInstanceNames().Where(name=>name.StartsWith($"pid_{Environment.ProcessId}_")))using(var one=new PerformanceCounter("GPU Process Memory",what,name,true))sum+=one.RawValue/1048576.0;
                return sum;
            }
            catch{return -1;}
        }
        void Tell(string name)
        {
            self.Refresh();
            Console.WriteLine($"INFO graphics {name}: private {self.PrivateMemorySize64/1048576.0:F0} MB, managed {GC.GetTotalMemory(false)/1048576.0:F0} MB, card {committed("Total Committed"):F0} MB; tints {tints.Count}, alive {tints.Count(one=>one.IsAlive)}; {frames} frames; collections {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}");
            Console.WriteLine($"INFO graphics {name}: textures alive {GraphicsLedger.AliveMb:F1} MB, most {GraphicsLedger.PeakMb:F1}; asked for {GraphicsLedger.Made} ({GraphicsLedger.MadeMb:F0} MB) of {GraphicsLedger.Sizes} sizes, {GraphicsLedger.Devices} devices; {GraphicsLedger.Largest(9)}");
        }
        async Task Part(string name,Func<Task> act){frames=0;GraphicsLedger.Restart();await act();Tell(name);}
        try
        {
            film.Start();
            CompositionTarget.Rendering+=Look;
            if(!window.IsVisible)Call(window,"ShowScout");
            await Until(()=>window.IsVisible,"Scout on screen");await Task.Delay(1500);
            var glass=(Scout.Glass.LiquidBackdropCapture)Get(window,"liquidBackdrop")!;
            Console.WriteLine($"INFO graphics glass: enabled {glass.IsEnabled}, streaming {glass.IsStreaming}, {glass.ActiveBackend}, waits for {glass.SuspendReason}");
            Tell("start");
            await Part("bar 20 s over a film",()=>Task.Delay(20000));
            await Part("bar shown 10 times",async()=>{for(int i=0;i<10;i++){Call(window,"LeaveScout");await Until(()=>!window.IsVisible,"gone");Call(window,"ShowScout");await Task.Delay(500);}});

            small=(Scout.WebWidgetWindow)Call(window,"WebWindowFor",page)!;
            Call(small,"Prepare");
            var inside=(Scout.WebWidgetPage)Get(small,"page")!;
            inside.Wake();await inside.Start().WaitAsync(limit);
            inside.Core!.SetVirtualHostNameToFolderMapping(host,folder.FullName,CoreWebView2HostResourceAccessKind.Allow);
            inside.Go(page.Url);
            await Until(()=>inside.State==Scout.WebPageState.Ready,"the page is ready");
            var plate=Get(small,"glass")!;lenses.Add((FrameworkElement)Get(plate,"lens")!);
            async Task Open(){await (Task)Call(window,"OpenWebWindow",page,page.Url)!;await Until(()=>(bool)Get(small,"AtRest")!,"the page is still");}
            async Task Close(){small.Leave();await Until(()=>!small.IsVisible,"the page is gone");}
            await Open();await Close();Tell("page once");Console.WriteLine($"INFO graphics page glass: {((FrameworkElement)Get(plate,"lens")!).Effect}, screen {SystemParameters.PrimaryScreenWidth}x{SystemParameters.PrimaryScreenHeight}, duplicating {((Scout.Glass.DesktopFrameStream)Get(glass,"stream")!).IsDuplicating}");
            await Part("page 15 times",async()=>{for(int i=0;i<15;i++){await Open();await Task.Delay(100);await Close();}});
            await Open();
            await Part("page 20 s over a film",()=>Task.Delay(20000));
            await Part("page large and back 10 times",async()=>{for(int i=0;i<20;i++){Call(small,"ToggleLarge");await Until(()=>(bool)Get(small,"AtRest")!,"the page is still");await Task.Delay(250);}});
            typeof(Scout.WebWidgetWindow).GetProperty("Pinned",Fields)!.SetValue(small,true);
            Call(window,"LeaveScout");await Until(()=>!window.IsVisible,"Scout gone");
            await Part("page alone 20 s over a film",()=>Task.Delay(20000));
            small.Leave(atOnce:true);await Task.Delay(500);
            Tell("all hidden");
            for(int i=0;i<3;i++){GC.Collect();GC.WaitForPendingFinalizers();await Task.Delay(300);}
            Tell("all hidden and collected");
            Call(window,"ShowScout");await Task.Delay(1500);Tell("and shown again");
        }
        finally
        {
            CompositionTarget.Rendering-=Look;film.Stop();small?.Finish();
            settings.EnabledWebWidgets=enabled;settings.UseBackdrop=false;Call(window,"ApplyWindowMaterials");
            Application.Current.Resources["UseAnimations"]=motion;window.Hide();try{folder.Delete(true);}catch(IOException){}
        }
        if(faults.Count>0)throw new Exception("graphics memory: "+string.Join(" | ",faults));
    }

    /// <summary>Something that moves behind everything, painted by Windows so that it takes nothing from the graphics card in the name of Scout.</summary>
    sealed class MovingDesktop
    {
        System.Windows.Forms.Form? form;
        internal void Start()
        {
            var ready=new ManualResetEventSlim();
            var thread=new Thread(()=>
            {
                var dice=new Random(5);var shades=Enumerable.Range(0,24).Select(_=>dice.Next(256)).ToArray();var aims=shades.ToArray();
                form=new Still{FormBorderStyle=System.Windows.Forms.FormBorderStyle.None,ShowInTaskbar=false,StartPosition=System.Windows.Forms.FormStartPosition.Manual,Bounds=System.Windows.Forms.SystemInformation.VirtualScreen};
                form.Paint+=(_,e)=>{int high=form.Height/shades.Length+1;for(int i=0;i<shades.Length;i++)using(var brush=new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(shades[i],shades[i],shades[i])))e.Graphics.FillRectangle(brush,0,i*high,form.Width,high);};
                var timer=new System.Windows.Forms.Timer{Interval=33};
                timer.Tick+=(_,_)=>{for(int i=0;i<shades.Length;i++){if(Math.Abs(shades[i]-aims[i])<9)aims[i]=dice.Next(256);shades[i]+=Math.Sign(aims[i]-shades[i])*8;shades[i]=Math.Clamp(shades[i],0,255);}form.Invalidate();};
                form.Shown+=(_,_)=>{timer.Start();ready.Set();};
                System.Windows.Forms.Application.Run(form);
            }){IsBackground=true};
            thread.SetApartmentState(ApartmentState.STA);thread.Start();ready.Wait(10000);
        }
        internal void Stop(){if(form is {} one)one.BeginInvoke(one.Close);}
        sealed class Still:System.Windows.Forms.Form
        {
            internal Still()=>DoubleBuffered=true;
            protected override bool ShowWithoutActivation=>true;
        }
    }
}
