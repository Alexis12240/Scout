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
            SetWindowDisplayAffinity(handle,0);Thread.Sleep(60);
            GetWindowRect(handle,out var at);
            var picture=new System.Drawing.Bitmap(at.Right-at.Left,at.Bottom-at.Top);
            using(var to=System.Drawing.Graphics.FromImage(picture))to.CopyFromScreen(at.Left,at.Top,0,0,picture.Size);
            SetWindowDisplayAffinity(handle,0x11);
            if(shots is not null){Directory.CreateDirectory(shots);picture.Save(Path.Combine(shots,name+".png"));}
            return picture;
        }
        double scale=VisualTreeHelper.GetDpi(window).DpiScaleX;
        void Keep(double? at,bool snap=true){foreach(var mask in masks)mask.CacheMode=at is {} size?new BitmapCache(size){SnapsToDevicePixels=snap}:null;}
        using var behind=new StillDesktop();
        async Task Measure(string name,Action<int> step)
        {
            await Task.Delay(500);
            int frames=0;var spans=new List<double>();long last=0;long shown=GraphicsLedger.Shown;
            void Frame(object? s,EventArgs e){long now=Stopwatch.GetTimestamp();if(last!=0)spans.Add(Stopwatch.GetElapsedTime(last,now).TotalMilliseconds);last=now;step(frames++);}
            self.Refresh();var cpu=self.TotalProcessorTime;var watch=Stopwatch.StartNew();
            CompositionTarget.Rendering+=Frame;await Task.Delay(3000);CompositionTarget.Rendering-=Frame;
            self.Refresh();double spent=(self.TotalProcessorTime-cpu).TotalMilliseconds;spans.Sort();
            Console.WriteLine($"INFO still {name}: {frames/watch.Elapsed.TotalSeconds:F0} turns/s, {(GraphicsLedger.Shown-shown)/watch.Elapsed.TotalSeconds:F0} frames shown/s, middle {spans[spans.Count/2]:F1} ms, 95 in {spans[spans.Count*95/100]:F1}, processor {spent/Math.Max(1,GraphicsLedger.Shown-shown):F1} ms each frame shown, {100*spent/watch.Elapsed.TotalMilliseconds:F0} % of a core");
        }
        async Task Compare(string scene,ScrollViewer viewer,ScrollViewer? other)
        {
            void Scroll(int frame){double way=viewer.ScrollableHeight;if(way>0)viewer.ScrollToVerticalOffset(Math.Abs(frame*3%(2*way)-way));}
            var panel=other is null?null:(Panel)VisualTreeHelper.GetParent(Scout.SmoothScroll.Find<ScrollContentPresenter>(viewer)!);
            for(int turn=1;turn<=2;turn++)
            {
                Keep(null);await Measure($"{scene} as it was {turn}",Scroll);
                Keep(1);await Measure($"{scene} kept {turn}",Scroll);
                if(turn==2)break;
                foreach(var lens in lenses)lens.Opacity=0;
                await Measure($"{scene} without glass",Scroll);
                foreach(var lens in lenses)lens.Opacity=1;
                var soft=Scout.SmoothScroll.Find<ScrollContentPresenter>(viewer) is {} content?VisualTreeHelper.GetParent(content) as Panel:null;
                var effect=soft?.Effect;
                await Measure($"{scene} kept, nothing moves",_=>{});
                Console.WriteLine($"INFO still {scene}: edge {effect?.GetType().Name??"none"}, lens {lenses[1].ActualWidth:F0}x{lenses[1].ActualHeight:F0} {lenses[1].Effect?.GetType().Name}");
            }
            // A film behind: the glass changes by itself, and keeping it is one more copy.
            var film=new MovingDesktop();film.Start();
            foreach(double? size in new double?[]{null,1,null,1})
            {
                Keep(size);await Measure($"{scene} over a film{(size is null?"":" kept")}",_=>{});
                await Measure($"{scene} over a film, scrolling{(size is null?"":" kept")}",Scroll);
            }
            film.Stop();await Task.Delay(500);
            var glass=(FrameworkElement)Get(window,"ResultsGlass")!;
            foreach(double? size in new double?[]{null,1,null,1}){Keep(size);await Measure($"{scene} growing{(size is null?"":" kept")}",frame=>glass.Margin=new Thickness(0,0,0,Math.Abs(frame*2%200-100)));}
            glass.Margin=new Thickness(0);
            viewer.ScrollToVerticalOffset(0);
            Keep(null);await Task.Delay(2500);using var before=Shoot(scene+" as it was");
            async Task Same(string how,double? size,bool snap)
            {
                Keep(null);await Task.Delay(200);GraphicsLedger.Restart();Keep(size,snap);await Task.Delay(900);using var after=Shoot(scene+" "+how);
                int worst=0,off=0;for(int y=0;y<before.Height;y++)for(int x=0;x<before.Width;x++){var a=before.GetPixel(x,y);var b=after.GetPixel(x,y);int d=Math.Max(Math.Abs(a.R-b.R),Math.Max(Math.Abs(a.G-b.G),Math.Abs(a.B-b.B)));worst=Math.Max(worst,d);if(d>2)off++;}
                Console.WriteLine($"INFO still {scene}: {how} differs by {worst} at most, {off} of {before.Width*before.Height} points by more than 2; {GraphicsLedger.Largest(6)}");
            }
            await Same("drawn again",null,false);
            await Same("kept at 1",1,false);
            await Same("kept at 1 on its points",1,true);
            if(scale!=1)await Same("kept at scale",scale,false);
            if(scale!=1)await Same("kept at scale on its points",scale,true);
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
                await Compare("results"+size,Scout.SmoothScroll.Find<ScrollViewer>(list)!,null);
                Call(window,"Preferences");await Until(()=>(bool)Get(window,"internalPageOpen")!,"the settings");await Task.Delay(1200);
                Call(Get(window,"activePreferences")!,"SelectSection",PreferenceSection.Appearance,true);await Task.Delay(800);
                await Compare("page"+size,(ScrollViewer)Get(Get(window,"activePreferences")!,"contentViewer")!,null);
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
        internal StillDesktop()
        {
            var ready=new ManualResetEventSlim();
            var thread=new Thread(()=>
            {
                form=new Quiet{FormBorderStyle=System.Windows.Forms.FormBorderStyle.None,ShowInTaskbar=false,StartPosition=System.Windows.Forms.FormStartPosition.Manual,Bounds=System.Windows.Forms.SystemInformation.VirtualScreen};
                form.Paint+=(_,e)=>
                {
                    var dice=new Random(7);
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
