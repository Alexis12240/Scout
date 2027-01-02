using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Scout.Core;

internal static partial class Program
{
    /// <summary>What it costs to draw each frame while only what is over the glass moves: a page that scrolls, the list with a
    /// document beside it. Without a graphics card Windows draws with the processor, so its time is that of the drawing.</summary>
    static async Task RunStillGlassChecks(Scout.MainWindow window,IndexStore store,string library)
    {
        var faults=new List<string>();
        void Check(bool right,string what){if(right)Program.Check(true,what);else{faults.Add(what);Console.WriteLine("FAIL "+what);}}
        var limit=TimeSpan.FromSeconds(30);
        async Task Until(Func<bool> ready,string what){for(var end=DateTime.UtcNow+limit;!ready();await Task.Delay(30))if(DateTime.UtcNow>end)throw new TimeoutException(what);}
        if(!window.IsVisible)Call(window,"ShowScout");
        await Started(window);
        object? motion=Application.Current.Resources["UseAnimations"];Application.Current.Resources["UseAnimations"]=true;
        var settings=(ScoutSettings)Get(window,"settings")!;settings.SemanticEnabled=false;
        settings.UseBackdrop=true;settings.BackdropTint=30;Call(window,"ApplyWindowMaterials");
        var query=(TextBox)Get(window,"QueryBox")!;var list=(ListBox)Get(window,"Results")!;
        var masks=new[]{(FrameworkElement)Get(window,"BarLensMask")!,(FrameworkElement)Get(window,"ResultsLensMask")!};
        var lenses=new[]{(FrameworkElement)Get(window,"LiquidBackdropLens")!,(FrameworkElement)Get(window,"ResultsBackdropLens")!};
        using var self=Process.GetCurrentProcess();
        var shots=Environment.GetEnvironmentVariable("SCOUT_GLASS_SHOTS");
        System.Drawing.Bitmap Shoot(string name)
        {
            var handle=new WindowInteropHelper(window).Handle;
            bool above=window.Topmost;window.Topmost=false;window.Topmost=true;SetWindowDisplayAffinity(handle,0);Thread.Sleep(120);
            GetWindowRect(handle,out var at);
            var picture=new System.Drawing.Bitmap(at.Right-at.Left,at.Bottom-at.Top);
            using(var to=System.Drawing.Graphics.FromImage(picture))to.CopyFromScreen(at.Left,at.Top,0,0,picture.Size);
            SetWindowDisplayAffinity(handle,0x11);window.Topmost=above;
            if(shots is not null){Directory.CreateDirectory(shots);picture.Save(Path.Combine(shots,name+".png"));}
            return picture;
        }
        static int Apart(System.Drawing.Bitmap one,System.Drawing.Bitmap other,int over=2)
        {
            int off=0;
            for(int y=0;y<one.Height;y++)for(int x=0;x<one.Width;x++)
            {
                var a=one.GetPixel(x,y);var b=other.GetPixel(x,y);
                if(Math.Max(Math.Abs(a.R-b.R),Math.Max(Math.Abs(a.G-b.G),Math.Abs(a.B-b.B)))>over)off++;
            }
            return off;
        }
        double scale=VisualTreeHelper.GetDpi(window).DpiScaleX;
        Check(masks.All(mask=>mask.CacheMode is BitmapCache),"still glass: the glass of the bar and of the panel is kept while it does not change");
        void Keep(bool on){foreach(var mask in masks)mask.CacheMode=on?new BitmapCache():null;}
        using var behind=new StillDesktop();
        async Task<double> Measure(string name,Action<int> step)
        {
            await Task.Delay(500);
            int frames=0;var spans=new List<double>();long last=0;long shown=GraphicsLedger.Shown;
            void Frame(object? s,EventArgs e){long now=Stopwatch.GetTimestamp();if(last!=0)spans.Add(Stopwatch.GetElapsedTime(last,now).TotalMilliseconds);last=now;step(frames++);}
            self.Refresh();var cpu=self.TotalProcessorTime;var watch=Stopwatch.StartNew();
            CompositionTarget.Rendering+=Frame;await Task.Delay(3000);CompositionTarget.Rendering-=Frame;
            self.Refresh();double spent=(self.TotalProcessorTime-cpu).TotalMilliseconds;spans.Sort();
            Console.WriteLine($"INFO still {name}: {frames/watch.Elapsed.TotalSeconds:F0} turns/s, {(GraphicsLedger.Shown-shown)/watch.Elapsed.TotalSeconds:F0} frames shown/s, middle {spans[spans.Count/2]:F1} ms, 95 in {spans[spans.Count*95/100]:F1}, processor {spent/Math.Max(1,GraphicsLedger.Shown-shown):F1} ms each frame shown, {100*spent/watch.Elapsed.TotalMilliseconds:F0} % of a core");
            return spent/Math.Max(1,GraphicsLedger.Shown-shown);
        }
        async Task Compare(string scene,ScrollViewer viewer)
        {
            void Scroll(int frame){double way=viewer.ScrollableHeight;if(way>0)viewer.ScrollToVerticalOffset(Math.Abs(frame*3%(2*way)-way));}
            for(int turn=1;turn<=2;turn++)
            {
                Keep(false);await Measure($"{scene} drawn each time {turn}",Scroll);
                Keep(true);await Measure($"{scene} kept {turn}",Scroll);
            }
            viewer.ScrollToVerticalOffset(0);
            await Task.Delay(2500);
            // Something of the page may change between two pictures, such as the mascot, so each one is next to the other. Both are never
            // the same number: kept, it is rounded once more.
            System.Drawing.Bitmap? drawn=null;int apart=int.MaxValue,all=0;
            for(int turn=0;turn<3&&apart>all/2000;turn++)
            {
                drawn?.Dispose();
                Keep(false);await Task.Delay(900);drawn=Shoot(scene+" drawn each time");
                Keep(true);await Task.Delay(900);using var kept=Shoot(scene+" kept");
                all=drawn.Width*drawn.Height;apart=Apart(drawn,kept);
            }
            Check(apart<=all/2000,$"still glass: {scene}, kept it is the same glass point for point ({apart} of {all} are not)");
            foreach(var lens in lenses)lens.Opacity=0;
            await Task.Delay(300);using(var bare=Shoot(scene+" bare")){int gone=Apart(drawn!,bare);Check(gone>all/5,$"still glass: {scene}, the pictures are of the glass ({gone} points change without it)");}
            foreach(var lens in lenses)lens.Opacity=1;
            drawn!.Dispose();
            // Another desktop behind while it is kept: the glass has to be that of the new one. The tint does not answer to small
            // differences and keeps a trace of what it saw before, up to 4 of 255; an old desktop is far more than that.
            Keep(true);await Task.Delay(900);using(var old=Shoot(scene+" kept, old desktop"))
            {
                behind.Change();await Task.Delay(900);using var fresh=Shoot(scene+" kept, new desktop");
                Keep(false);await Task.Delay(900);using var right=Shoot(scene+" drawn each time, new desktop");
                int changed=Apart(old,fresh,8),late=Apart(fresh,right,8);
                Check(changed>all/5&&late<=all/2000,$"still glass: {scene}, kept it follows the desktop behind ({changed} points change with it, {late} are late)");
            }
        }
        try
        {
            for(int i=0;i<40;i++)File.WriteAllText(Path.Combine(library,$"stillprobe{i:D2}.txt"),string.Join("\n",Enumerable.Range(0,200).Select(n=>$"stillprobe line {n} of {i}")));
            await store.IndexMetadataAsync([library],null,CancellationToken.None);while(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256,CancellationToken.None)>0){}
            window.Width=Math.Max(window.Width,760);
            Console.WriteLine($"INFO still scale: {scale}, screen {SystemParameters.PrimaryScreenWidth}x{SystemParameters.PrimaryScreenHeight}");
            {
                string size=$" at {100*scale:F0}";
                query.Text="stillprobe";await Until(()=>Hits(window).Count(h=>h.Kind=="Archivo")>=20,"the results");
                list.SelectedItem=list.Items.OfType<Scout.ResultItem>().First(item=>item.Hit.Kind=="Archivo");await Task.Delay(2500);
                await Compare("results"+size,Scout.SmoothScroll.Find<ScrollViewer>(list)!);
                Call(window,"Preferences");await Until(()=>(bool)Get(window,"internalPageOpen")!,"the settings");await Task.Delay(1200);
                Call(Get(window,"activePreferences")!,"SelectSection",PreferenceSection.Appearance,true);await Task.Delay(800);
                await Compare("page"+size,(ScrollViewer)Get(Get(window,"activePreferences")!,"contentViewer")!);
                Call(window,"CloseInternalPage",true);await Task.Delay(600);
            }
        }
        finally
        {
            settings.UseBackdrop=false;Call(window,"ApplyWindowMaterials");Application.Current.Resources["UseAnimations"]=motion;window.Hide();
        }
        if(faults.Count>0)throw new Exception("still glass: "+string.Join(" | ",faults));
    }


    /// <summary>A desktop with detail that does not change, so two pictures of the glass can be compared.</summary>
    sealed class StillDesktop:IDisposable
    {
        System.Windows.Forms.Form? form;
        int seed=7;
        internal void Change(){seed++;form?.BeginInvoke(form.Invalidate);}
        internal StillDesktop()
        {
            var ready=new ManualResetEventSlim();
            var thread=new Thread(()=>
            {
                form=new Quiet{FormBorderStyle=System.Windows.Forms.FormBorderStyle.None,ShowInTaskbar=false,StartPosition=System.Windows.Forms.FormStartPosition.Manual,Bounds=System.Windows.Forms.SystemInformation.VirtualScreen};
                form.Paint+=(_,e)=>
                {
                    var dice=new Random(seed);
                    for(int x=0;x<form.Width;x+=40)for(int y=0;y<form.Height;y+=40)using(var brush=new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(dice.Next(256),dice.Next(256),dice.Next(256))))e.Graphics.FillRectangle(brush,x,y,40,40);
                };
                form.Shown+=(_,_)=>{form.SendToBack();ready.Set();};
                System.Windows.Forms.Application.Run(form);
            }){IsBackground=true};
            thread.SetApartmentState(ApartmentState.STA);thread.Start();ready.Wait(10000);
        }
        public void Dispose(){if(form is {} one)one.BeginInvoke(one.Close);}
        sealed class Quiet:System.Windows.Forms.Form{protected override bool ShowWithoutActivation=>true;}
    }
}
