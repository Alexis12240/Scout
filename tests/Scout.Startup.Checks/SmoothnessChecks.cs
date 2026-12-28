using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Scout.Core;

internal static partial class Program
{
    /// <summary>A day with Scout in the real window: open, type, go down the list, look at documents, make one big, go back and
    /// close. Nothing may jump, and it says how long the window thread was busy in each part.</summary>
    static async Task RunSmoothnessChecks(Scout.MainWindow window,IndexStore store,string library)
    {
        var faults=new List<string>();
        void Check(bool right,string what){if(right)Program.Check(true,what);else{faults.Add(what);Console.WriteLine("FAIL "+what);}}
        var limit=TimeSpan.FromSeconds(30);
        async Task Until(Func<bool> ready,string what){for(var end=DateTime.UtcNow+limit;!ready();await Task.Delay(30))if(DateTime.UtcNow>end)throw new TimeoutException(what);}
        object? motion=Application.Current.Resources["UseAnimations"];Application.Current.Resources["UseAnimations"]=true;
        var settings=(ScoutSettings)Get(window,"settings")!;bool semantic=settings.SemanticEnabled;settings.SemanticEnabled=false;
        Check(Scout.ScoutMotion.Enabled,"smooth: Windows lets things move in this session");
        var hooks=window.Dispatcher.Hooks;var begun=new Dictionary<DispatcherOperation,long>();double busy=0,longest=0;string longestAt="";
        void Started(object? s,DispatcherHookEventArgs e)=>begun[e.Operation]=Stopwatch.GetTimestamp();
        void Ended(object? s,DispatcherHookEventArgs e)
        {
            if(!begun.Remove(e.Operation,out long at))return;
            double took=Stopwatch.GetElapsedTime(at).TotalMilliseconds;busy+=took;
            if(took>longest){longest=took;longestAt=e.Operation.Priority.ToString();}
        }
        async Task Part(string name,Func<Task> act)
        {
            var counts=new Scout.FrameLog.Tally();long last=0;busy=0;longest=0;longestAt="";
            void OnFrame(object? s,EventArgs e){long now=Stopwatch.GetTimestamp();if(last!=0)counts.Add(name,Scout.FrameLoad.None,Stopwatch.GetElapsedTime(last,now).TotalMilliseconds);last=now;}
            CompositionTarget.Rendering+=OnFrame;
            var watch=Stopwatch.StartNew();
            try{await act();}finally{CompositionTarget.Rendering-=OnFrame;}
            var line=counts.Worst(1).FirstOrDefault();
            Console.WriteLine($"INFO smooth {name}: {watch.ElapsedMilliseconds} ms, {line.Frames} frames, {line.Late} late, worst {line.WorstMs:F0} ms; window thread {100*busy/watch.Elapsed.TotalMilliseconds:F0} %, longest {longest:F0} ms ({longestAt})");
        }
        double place=0;var run=new Scout.Glass.SpringRun(now=>place=now,near:.3);
        run.To(100,Scout.Glass.Spring.Shape,0);for(int i=0;i<8;i++)run.Step(1/144d);
        double half=place;run.To(0,Scout.Glass.Spring.Shape,half);run.Step(1/144d);
        Check(half is > 5 and < 95&&place>half,$"smooth: what turns round half way keeps its speed ({half:F0}, then {place:F0})");
        for(int i=0;i<200&&run.Running;i++)run.Step(1/144d);
        Check(!run.Running&&place==0,"smooth: and it ends exactly where it was told");
        hooks.OperationStarted+=Started;hooks.OperationCompleted+=Ended;
        try
        {
            for(int i=0;i<40;i++)File.WriteAllText(Path.Combine(library,$"smoothprobe{i:D2}.txt"),string.Join("\n",Enumerable.Range(0,200).Select(n=>$"smoothprobe line {n} of {i}")));
            string big=Path.Combine(library,"longprobe.json");
            File.WriteAllText(big,"[\n"+string.Join(",\n",Enumerable.Range(0,1900).Select(n=>$"  {{ \"id\": {n}, \"kind\": \"{(n%5==0?"longprobe":"other")}\", \"note\": \"line number {n}\" }}"))+"\n]");
            WriteSideDocuments(library);
            await store.IndexMetadataAsync([library],null,CancellationToken.None);while(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256,CancellationToken.None)>0){}
            var query=(TextBox)Get(window,"QueryBox")!;var list=(ListBox)Get(window,"Results")!;
            var side=(FrameworkElement)Get(window,"PreviewHost")!;var column=(ColumnDefinition)Get(window,"PreviewColumn")!;
            Scout.PreviewView? Document()=>((Panel)side).Children.OfType<Scout.PreviewView>().FirstOrDefault(v=>v.Opacity>0);

            await Part("open",async()=>{Call(window,"ShowScout");await Until(()=>window.IsVisible,"Scout on screen");await Task.Delay(700);});
            window.Width=Math.Max(window.Width,760);await Task.Delay(100);
            Check(ForegroundUse.Active,"smooth: background work knows that the window is in use");

            var widths=new List<double>();
            void Watch(object? s,EventArgs e){if(widths.Count==0||Math.Abs(widths[^1]-column.ActualWidth)>.5)widths.Add(column.ActualWidth);}
            CompositionTarget.Rendering+=Watch;
            await Part("type",async()=>
            {
                foreach(string text in new[]{"s","smo","smooth","smoothprobe"}){query.Text=text;query.CaretIndex=text.Length;await Task.Delay(90);}
                await Until(()=>Hits(window).Count(h=>h.Kind=="Archivo")>=20,"the results of what was typed");
                list.SelectedItem=list.Items.OfType<Scout.ResultItem>().First(item=>item.Hit.Kind=="Archivo");
                await Until(()=>Document() is not null,"the document at the side");await Task.Delay(700);
            });
            CompositionTarget.Rendering-=Watch;
            await Until(()=>Math.Abs(column.ActualWidth/((FrameworkElement)side.Parent).ActualWidth-.45)<.005,"the side open");
            double room=((FrameworkElement)side.Parent).ActualWidth;
            Console.WriteLine("INFO smooth side widths "+string.Join(" ",widths.Select(w=>w.ToString("F0"))));
            Check(Math.Abs(column.ActualWidth/room-.45)<.01,"smooth: the document ends with 45 % of the panel");
            Check(widths.Count(w=>w>2&&w<column.ActualWidth-2)>=2,"smooth: the list gives its room little by little");
            await Until(()=>double.IsNaN(side.Width),"the side at rest");
            Check(double.IsNaN(side.Width)&&side.HorizontalAlignment==HorizontalAlignment.Stretch,"smooth: and the side follows the panel again afterwards");

            var viewer=Scout.SmoothScroll.Find<ScrollViewer>(list)!;int moves=0,twice=0;bool hole=false;
            void Scrolled(object? s,ScrollChangedEventArgs e){if(Math.Abs(e.VerticalChange)>.5)moves++;}
            void Look(object? s,EventArgs e)=>hole|=Document() is null;
            viewer.ScrollChanged+=Scrolled;CompositionTarget.Rendering+=Look;
            await Part("arrows",async()=>
            {
                for(int i=0;i<18;i++)
                {
                    moves=0;
                    list.SelectedIndex=Math.Min(list.SelectedIndex+1,list.Items.Count-1);list.ScrollIntoView(list.SelectedItem);
                    await Task.Delay(i%6==5?500:60);
                    if(moves>1)twice++;
                }
                await Task.Delay(600);
            });
            viewer.ScrollChanged-=Scrolled;CompositionTarget.Rendering-=Look;
            Check(twice==0,$"smooth: each arrow moves the list once ({twice} times it moved again)");
            Check(!hole,"smooth: going down the list never leaves the side empty");

            await Part("scroll",async()=>
            {
                for(int i=0;i<6;i++){list.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice,Environment.TickCount,-120){RoutedEvent=UIElement.PreviewMouseWheelEvent});await Task.Delay(80);}
                await Task.Delay(500);
            });
            await Part("make big",async()=>{Call(window,"ShowPreview");await Until(()=>(bool)Get(window,"previewOpen")!,"the document made big");await Task.Delay(500);});
            await Part("go back",async()=>{Call(window,"BackFromPreview");await Until(()=>!(bool)Get(window,"previewOpen")!,"back to the list");await Task.Delay(500);});
            Check(Math.Abs(column.ActualWidth/room-.45)<.01&&((FrameworkElement)Get(window,"LauncherPanel")!).Opacity==1,"smooth: back from the big document everything is in its place");

            // A long file, with its matches all over it.
            RichTextBox? Page()=>(RichTextBox?)Document()?.FindName("Text");
            string Middle(){var box=Page()!;var at=box.GetPositionFromPoint(new Point(60,box.ViewportHeight/2),true);return new System.Windows.Documents.TextRange(at.Paragraph!.ContentStart,at.Paragraph.ContentEnd).Text;}
            await Part("long file",async()=>
            {
                query.Text="longprobe";
                await Until(()=>list.Items.OfType<Scout.ResultItem>().Any(item=>item.Hit.Path==big),"the long file in the list");
                list.SelectedItem=list.Items.OfType<Scout.ResultItem>().First(item=>item.Hit.Path==big);
                await Until(()=>Page()?.Document.Blocks.Count>20&&((TextBlock)Document()!.FindName("Place")).Text.Contains("380"),"the long file at the side, with all its matches counted");
                await Task.Delay(1200);
            });
            Check(Page()!.Document.Blocks.Count<600,$"smooth: at the side only what is near is drawn ({Page()!.Document.Blocks.Count} of 1902 lines)");
            int drawn=Page()!.Document.Blocks.Count;Page()!.ScrollToEnd();
            await Until(()=>Page()!.Document.Blocks.Count>drawn+4,"more of the file when it is scrolled");
            Page()!.ScrollToHome();await Task.Delay(300);string reading=Middle();
            await Part("make it big",async()=>{Call(window,"ShowPreview");await Until(()=>Page()!.Document.Blocks.Count>=1902,"all of the file when it is big");await Task.Delay(300);});
            Page()!.ScrollToVerticalOffset(Page()!.ExtentHeight/2);await Task.Delay(200);
            Check(Page()!.Document.Blocks.Count==1902&&Middle()!=reading,"smooth: made big it is whole");
            Call(window,"BackFromPreview");await Until(()=>!(bool)Get(window,"previewOpen")!,"back from the long file");

            await RunSmoothSideChecks(window,Check,Part,Until);

            var frames=(Scout.FrameLog)Get(window,"Frames")!;
            // Nobody touches the keyboard here, so Scout itself stops looking.
            for(int i=0;i<40;i++){frames.Follow(true);await Task.Delay(50);}
            frames.Follow(false);
            string report=frames.Report();Console.WriteLine("INFO smooth report "+report.Replace("\n"," | "));
            Check(report.Contains("results",StringComparison.Ordinal)&&!report.Contains("smoothprobe",StringComparison.Ordinal)&&!report.Contains('\\'),"smooth: the report counts the frames by what was on screen, without words or paths");
            var counted=new Scout.FrameLog.Tally();
            for(int i=0;i<100;i++)counted.Add("probe",Scout.FrameLoad.None,i<94?7:12,1500.0/144);
            Check(counted.Worst(1)[0] is {Missed:6,Late:0,MostMs:12},"smooth: the report tells the frames that missed their turn at 144 Hz, and 95 in 100 of the times instead of an average");
            var after=new Scout.FrameLog.Spread();for(int i=0;i<100;i++)after.Add(i<96?4.2:900);
            Check(after.Most==4.5&&after.Count==100,"smooth: one long wait does not hide how soon the background usually arrives");
            await Part("close",async()=>{window.Hide();await Task.Delay(300);});
            Check(!ForegroundUse.Active,"smooth: hidden, background work goes on");
            Check(Scout.Glass.DesktopFrameStream.EchoWait(TimeSpan.Zero,true)==0&&Scout.Glass.DesktopFrameStream.EchoWait(TimeSpan.Zero,false)<12&&Scout.Glass.DesktopFrameStream.EchoWait(TimeSpan.FromSeconds(1),false) is > 12 and < 50,"smooth: a still desktop is looked at less often, and one that moves at once");
        }
        finally
        {
            hooks.OperationStarted-=Started;hooks.OperationCompleted-=Ended;
            settings.SemanticEnabled=semantic;Application.Current.Resources["UseAnimations"]=motion;window.Hide();
        }
        Program.Check(faults.Count==0,"smooth: "+(faults.Count==0?"nothing jumps in daily use":faults.Count+" faults: "+string.Join("; ",faults)));
    }
}
