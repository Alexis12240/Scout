using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Scout.Core;

internal static partial class Program
{
    /// <summary>Every movement of Scout in the real window, twice: the first one also pays for what is only made once.
    /// It says how evenly each one was drawn and how long the thread of the window was busy.</summary>
    static async Task RunTransitionChecks(Scout.MainWindow window,IndexStore store,string library)
    {
        var limit=TimeSpan.FromSeconds(30);
        async Task Until(Func<bool> ready,string what){for(var end=DateTime.UtcNow+limit;!ready();await Task.Delay(15))if(DateTime.UtcNow>end)throw new TimeoutException(what);}
        object? motion=Application.Current.Resources["UseAnimations"];Application.Current.Resources["UseAnimations"]=true;
        var settings=(ScoutSettings)Get(window,"settings")!;bool semantic=settings.SemanticEnabled;settings.SemanticEnabled=false;
        var pages=settings.EnabledWebWidgets;settings.EnabledWebWidgets=["spotify-web"];
        Check(Scout.ScoutMotion.Enabled,"transitions: Windows lets things move in this session");
        using var pace=new WindowPace(window.Dispatcher);
        async Task Twice(string name,Func<Task> there,Func<Task>? back=null)
        {
            for(int turn=1;turn<=2;turn++)
            {
                await pace.Part($"{name} {turn}",there);await Task.Delay(250);
                if(back is null)continue;
                await pace.Part($"{name} back {turn}",back);await Task.Delay(250);
            }
        }
        var query=(TextBox)Get(window,"QueryBox")!;var list=(ListBox)Get(window,"Results")!;
        var folder=Directory.CreateTempSubdirectory("scout-moves-");
        Scout.WebWidgetWindow? small=null;
        try
        {
            string photo=Path.Combine(library,"transitionphoto.png");
            var pixels=new byte[1600*1000*4];for(int i=0;i<pixels.Length;i++)pixels[i]=(byte)(i%4==3?255:(i/1600+i%997)%256);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(1600,1000,96,96,PixelFormats.Bgra32,null,pixels,1600*4)));
            using(var file=File.Create(photo))png.Save(file);
            for(int i=0;i<30;i++)File.WriteAllText(Path.Combine(library,$"transitionprobe{i:D2}.txt"),string.Join("\n",Enumerable.Range(0,120).Select(n=>$"transitionprobe line {n} of {i}")));
            await store.IndexMetadataAsync([library],null,CancellationToken.None);while(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256,CancellationToken.None)>0){}
            query.Clear();if(window.IsVisible)window.Hide();await Task.Delay(300);

            async Task Show(){Call(window,"ShowScout");await Until(()=>window.IsVisible,"Scout on screen");await Task.Delay(700);}
            async Task Leave(){Call(window,"LeaveScout");await Until(()=>!window.IsVisible,"Scout gone");}
            await Twice("bar",Show,Leave);
            await Show();
            async Task Type(string text){query.Text=text;query.CaretIndex=text.Length;await Until(()=>Hits(window).Any(hit=>hit.Path.Contains(text,StringComparison.OrdinalIgnoreCase)),"results of "+text);await Task.Delay(900);}
            async Task Clear(){query.Clear();await Task.Delay(900);Console.WriteLine($"INFO who cleared {Environment.TickCount64%100000} preview {Get(window,"preview") is not null} side {((Panel)Get(window,"PreviewHost")!).Children.Count}");}
            int crowded=0,resized=0,seen=0;var side=(Panel)Get(window,"PreviewHost")!;
            void OnMove(object? s,EventArgs e){if(!(bool)Get(window,"panelMoving")!||!(bool)Get(window,"panelOpening")!)return;seen++;if(side.Children.Count>0)crowded++;
                Console.WriteLine($"INFO who {Environment.TickCount64%100000} children {side.Children.Count} progress {Get(window,"panelProgress"):F2} compact {Get(window,"compact")} leaves {Get(window,"besideLeaves")} text {query.Text.Length} selected {(list.SelectedItem as Scout.ResultItem)?.Hit.Kind} preview {Get(window,"preview") is not null} side {side.Visibility} timer {((System.Windows.Threading.DispatcherTimer)Get(window,"previewSelectionTimer")!).IsEnabled}");}
            void OnSize(object s,SizeChangedEventArgs e){if(e.HeightChanged&&e.NewSize.Height<e.PreviousSize.Height&&window.IslandsInMotion)resized++;}
            System.Windows.Media.CompositionTarget.Rendering+=OnMove;window.SizeChanged+=OnSize;
            try{await Twice("results",()=>Type("transitionprobe"),Clear);}
            finally{System.Windows.Media.CompositionTarget.Rendering-=OnMove;window.SizeChanged-=OnSize;}
            Check(seen>0&&crowded==0,$"transitions: the results come out without a document being built beside them, {crowded} of {seen} frames");
            Check(resized==0,"transitions: the window gets smaller only when nothing moves any more");
            Check((bool)Get(window,"compact")!&&window.Height<200&&((FrameworkElement)Get(window,"ResultsIsland")!).Visibility==Visibility.Collapsed,$"transitions: and it does get smaller, to {window.Height:F0}");
            // Written again while the results are still leaving, they come back whole.
            await Type("transitionprobe");
            query.Clear();await Until(()=>Get(window,"whenStill") is not null||window.Height<200,"the results out of sight");
            await Type("transitionprobe");
            Check(((FrameworkElement)Get(window,"ResultsIsland")!).IsVisible&&window.Height>300&&Get(window,"whenStill") is null,"transitions: what is written as the results leave brings them back");
            await Clear();
            Check((bool)Get(window,"compact")!&&window.Height<200,"transitions: and they leave again");
            await Type("transitionprobe");
            var made=Rows(list).Where(row=>row.IsVisible).ToArray();
            Check(made.Length>=6&&made.All(row=>row.Child is not null&&row.ActualHeight>=43)&&Scout.Glass.RowInTurn.Waiting==0,$"every row in sight is made, {made.Length} of them, and none is left waiting");
            static IEnumerable<Scout.Glass.RowInTurn> Rows(DependencyObject inside)
            {
                for(int i=0;i<VisualTreeHelper.GetChildrenCount(inside);i++)
                {
                    var child=VisualTreeHelper.GetChild(inside,i);
                    if(child is Scout.Glass.RowInTurn row)yield return row;else foreach(var deeper in Rows(child))yield return deeper;
                }
            }
            await Type("transitionphoto");
            list.SelectedItem=list.Items.OfType<Scout.ResultItem>().First(item=>item.Hit.Path==photo);await Task.Delay(900);
            await Twice("photo",async()=>{Call(window,"ShowPreview");await Until(()=>(bool)Get(window,"previewOpen")!,"the photo made big");await Task.Delay(700);},
                async()=>{Call(window,"BackFromPreview");await Until(()=>!(bool)Get(window,"previewOpen")!,"back from the photo");await Task.Delay(700);});
            await Clear();
            await CheckPreviewGrowth(window,Twice,Until,()=>Type("transitionprobe00"));
            await Clear();
            await Twice("menu",async()=>{Call(window,"ShowActions");await Task.Delay(600);},async()=>{Call(Get(window,"actionPanel")!,"Close");await Task.Delay(500);});
            await Twice("settings",async()=>{Call(window,"Preferences");await Task.Delay(900);},async()=>{Call(window,"CloseInternalPage",true);await Task.Delay(600);});
            await Twice("notice",async()=>{Call(window,"Notify","Un aviso de prueba");await Task.Delay(700);},async()=>{Call(window,"HideNotice");await Task.Delay(600);});
            await Twice("widgets",async()=>{await (Task)Call(window,"ToggleWidgets")!;await Task.Delay(900);},async()=>{await (Task)Call(window,"ToggleWidgets")!;await Task.Delay(600);});

            // A page as heavy as the ones that people have open: hundreds of rows with pictures that arrange themselves for each width.
            const string host="scout-moves.invalid";
            var html=new StringBuilder("<title>Prueba</title><style>body{margin:0;background:#181818;color:#eee;font:14px sans-serif}main{display:grid;grid-template-columns:repeat(auto-fill,minmax(150px,1fr));gap:12px;padding:16px}article{background:linear-gradient(#333,#222);border-radius:12px;padding:12px;box-shadow:0 4px 12px #000}i{display:block;aspect-ratio:1;border-radius:8px;background:conic-gradient(red,gold,lime,cyan,blue,red)}</style><main>");
            for(int i=0;i<500;i++)html.Append("<article><i></i><b>Canción ").Append(i).Append("</b><p>Un artista con un nombre largo que ocupa dos líneas</p></article>");
            File.WriteAllText(Path.Combine(folder.FullName,"index.html"),html.Append("</main>").ToString());
            var page=new WebWidgetDescriptor("spotify-web","Prueba",$"https://{host}/index.html","music",WebWidgetCatalog.DefaultUnloadAfterIdleSeconds,true);
            small=(Scout.WebWidgetWindow)Call(window,"WebWindowFor",page)!;Call(small,"Prepare");
            var inside=(Scout.WebWidgetPage)Get(small,"page")!;
            inside.Wake();await inside.Start().WaitAsync(limit);
            inside.Core!.SetVirtualHostNameToFolderMapping(host,folder.FullName,CoreWebView2HostResourceAccessKind.Allow);
            inside.Go(page.Url);await Until(()=>inside.State==Scout.WebPageState.Ready,"the page is ready");
            settings.EnabledWebWidgets=["spotify-web"];
            bool Still()=>(bool)Get(small!,"AtRest")!&&small!.IsVisible;
            async Task Moves(Action act,string what){act();await Until(Still,what);await Task.Delay(300);}
            Set(small,"welcoming",false);
            await Twice("page",()=>Moves(()=>{Call(window,"OpenWebWindow",page);if((bool)Get(small,"welcoming")!)Call(small,"Enter",(object?)null);},"the page open"),async()=>{small.Leave();await Until(()=>!small.IsVisible,"the page closed");});
            await Moves(()=>{Call(window,"OpenWebWindow",page);if((bool)Get(small,"welcoming")!)Call(small,"Enter",(object?)null);},"the page open again");
            Console.WriteLine($"INFO transitions live glass {Get(Get(small,"glass")!,"backdrop") is not null}");
            await Twice("page large",()=>Moves(()=>Call(small,"ToggleLarge"),"the page large"),()=>Moves(()=>Call(small,"ToggleLarge"),"the page small"));
            await Twice("page welcome",()=>Moves(()=>small.ShowWelcome(),"the welcome"),()=>Moves(()=>Call(small,"Enter",(object?)null),"the page from the welcome"));
            small.Leave(atOnce:true);
            await Twice("widgets to page",async()=>{await (Task)Call(window,"ToggleWidgets")!;await Task.Delay(900);await Moves(()=>Call(window,"OpenWebWindow",page),"the page from the widgets");},async()=>{small.Leave();await Until(()=>!small.IsVisible,"the page closed");});

            settings.TimerOnScreen=true;
            window.Hide();await Task.Delay(400);
            await Twice("talk",async()=>
            {
                var capsule=(Scout.TalkCapsule)Call(window,"OpenTalk")!;capsule.Doze();await Task.Delay(500);
                Call(window,"HearTalk",capsule,new DictationEvent(1,1,DictationState.Listening,"",false,null));await Task.Delay(300);
                foreach(string said in new[]{"pon","pon una","pon una canción"}){capsule.Say(said);await Task.Delay(200);}
            },async()=>{((Scout.TalkCapsule?)Get(window,"talk"))?.Leave();await Until(()=>Get(window,"talk") is null,"the capsule gone");});
        }
        finally
        {
            window.WindowState=WindowState.Normal;small?.Finish();window.Hide();settings.EnabledWebWidgets=pages;settings.SemanticEnabled=semantic;Application.Current.Resources["UseAnimations"]=motion;
            try{folder.Delete(true);}catch(IOException){}
        }
    }

    /// <summary>The document of the side made big, that one made the whole screen, and back: always moving, laid out once, and with
    /// nothing left behind at the end.</summary>
    static async Task CheckPreviewGrowth(Scout.MainWindow window,Func<string,Func<Task>,Func<Task>?,Task> twice,Func<Func<bool>,string,Task> until,Func<Task> search)
    {
        var side=(FrameworkElement)Get(window,"PreviewHost")!;var surface=(FrameworkElement)Get(window,"ResultsSurface")!;var island=(FrameworkElement)Get(window,"ResultsIsland")!;
        window.Width=Math.Max(window.Width,760);await search();
        await until(()=>side.IsVisible&&(bool)Get(window,"BesideIsOpen")!,"the document at the side");await Task.Delay(700);
        bool Growing()=>side.Clip is not null;
        bool moved=false;void See(object? s,EventArgs e)=>moved|=Growing();
        CompositionTarget.Rendering+=See;
        try
        {
            await twice("side to large",async()=>{Call(window,"ShowPreview");await until(()=>(bool)Get(window,"previewOpen")!&&!Growing(),"the document made big");await Task.Delay(300);},
                async()=>{Call(window,"BackFromPreview");await until(()=>!(bool)Get(window,"previewOpen")!,"the document back at the side");await Task.Delay(700);});
        }
        finally{CompositionTarget.Rendering-=See;}
        Check(moved,"transitions: the document of the side grows into the large one");
        Call(window,"ShowPreview");await until(()=>(bool)Get(window,"previewOpen")!&&!Growing(),"the document made big");await Task.Delay(300);
        var home=new Rect(window.Left,window.Top,window.Width,window.Height);
        bool Moving()=>(bool)Get(window,"screenMoving")!;
        double small=island.ActualWidth,first=double.NaN;int laid=0;
        void Laid(object s,SizeChangedEventArgs e)=>laid++;
        void Watch(object? s,EventArgs e){if(Moving()&&double.IsNaN(first)&&island.Clip is {} seen)first=seen.Bounds.Width;}
        island.SizeChanged+=Laid;CompositionTarget.Rendering+=Watch;
        async Task Screen(bool large){laid=0;first=double.NaN;Call(window,"ToggleWholeScreen");await until(()=>!Moving()&&(window.WindowState==WindowState.Maximized)==large,large?"the whole screen":"the small window");
            Console.WriteLine($"INFO transitions screen {large}: first seen {first:F0} of {island.ActualWidth:F0}, laid out {laid}");
            Check(laid<=1&&Math.Abs(first-small)<(large?80:double.MaxValue),"transitions: "+(large?"the whole screen starts from the small window and is laid out once":"and goes back with one layout"));await Task.Delay(400);}
        try
        {
            await twice("whole screen",()=>Screen(true),()=>Screen(false));
            Check(surface.RenderTransform.Value.IsIdentity&&surface.Opacity==1&&island.Clip is null&&((FrameworkElement)Get(window,"Surface")!).Margin==default,"transitions: nothing of the movement is left behind");
            Check(Math.Abs(window.Left-home.Left)<1&&Math.Abs(window.Top-home.Top)<1&&Math.Abs(window.Width-home.Width)<1&&Math.Abs(window.Height-home.Height)<1,"transitions: the small window is where it was");
            // Asked for again on the way, it turns round.
            Call(window,"ToggleWholeScreen");await Task.Delay(120);Call(window,"ToggleWholeScreen");await until(()=>!Moving(),"it turned round");
            Check(window.WindowState==WindowState.Normal&&Math.Abs(window.Width-home.Width)<1,"transitions: turned round half way, it ends small");
        }
        finally{island.SizeChanged-=Laid;CompositionTarget.Rendering-=Watch;}
        Call(window,"BackFromPreview");await until(()=>!(bool)Get(window,"previewOpen")!,"the list again");await Task.Delay(700);
    }
}
