using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scout.Core;
internal static partial class Program
{
    static async Task RunIntegrated0138Checks(Scout.MainWindow window,IndexStore store,string root)
    {
        var settings=(ScoutSettings)Get(window,"settings")!;bool learning=settings.QueryLearningEnabled;
        try
        {
            settings.QueryLearningEnabled=true;_ = new QueryAffinityStore(Path.Combine(ScoutSettings.DataDirectory,"query-preferences.sqlite"));
            foreach(int count in new[]{0,1,2,6,21,50,99,100,101,200,245})
            {
                var input=Enumerable.Range(0,count).Select(i=>new Hit("fixture "+i,Path.Combine(root,i+".txt"),root,"","Archivo")).ToArray();
                var output=await (Task<IReadOnlyList<Hit>>)Call(window,"ApplyQueryAffinityAsync","fixture",input,CancellationToken.None)!;
                Check(output.Count==count&&output.Select(h=>h.Path).SequenceEqual(input.Select(h=>h.Path)),"actual learned query preserves eligible results across page boundary: "+count);
                Check((string)Get(window,"queryAffinityError")! =="","personalization does not hide a failure behind fallback: "+count);
            }
            var usage=new[]{new UsageItem("Example Editor",@"C:\Old\Example Editor.lnk","App","",17,DateTime.UtcNow),new UsageItem("Other Tool",@"C:\Gone\Other Tool.lnk","App","",4,DateTime.UtcNow)};
            var catalogue=new[]{new Hit("Example Editor",@"D:\Menu\Example Editor.lnk","New device","","App"),new Hit("Another App",@"D:\Menu\Another App.lnk","New device","","App")};
            var resolved=LauncherHistory.ReconcileApplications(usage,catalogue);
            Check(resolved.Count==1&&resolved[0].Target==catalogue[0].Path&&resolved[0].Uses==17,"generic device catalogue repairs moved app references and omits unavailable apps without rewriting history");
            var ambiguous=catalogue.Append(new Hit("Example Editor",@"E:\Different\Example Editor.exe","","","App")).ToArray();
            Check(LauncherHistory.ReconcileApplications(usage,ambiguous).Count==0,"automatic app repair refuses ambiguous same-name applications");
            var savedUsage=settings.UsageHistory;var savedCounts=settings.UseCounts;var savedApps=Get(window,"apps");
            try
            {
                settings.UsageHistory=usage.ToList();settings.UseCounts=new(){{usage[0].Target,17}};Set(window,"apps",catalogue.ToList());
                Call(window,"Remember",new Scout.ResultItem(catalogue[0],"Aplicaciones"));
                Check(settings.UsageHistory.Single(u=>u.Target==catalogue[0].Path).Uses==18&&settings.UseCounts[catalogue[0].Path]==18,"successful app use continues the generic repaired application's previous frequency");
            }
            finally{settings.UsageHistory=savedUsage;settings.UseCounts=savedCounts;Set(window,"apps",savedApps!);}
            var renamed=usage[0] with{Title="My custom pin"};
            Check(LauncherHistory.ReconcileApplications([renamed],catalogue).Single().Target==catalogue[0].Path,"custom pin title is preserved while its original shortcut name repairs the target");
            Check(LauncherHistory.ReconcileApplications(usage,catalogue).Single().Target==catalogue[0].Path&&usage[0].Target.Contains("Old"),"app reconciliation is a projection and preserves the original user history");

            Check(WindowsSystemCommands.ExactIntent("captura de pantalla")=="screenshot"&&WindowsSystemCommands.IsToolQuery("captura de pantalla"),"explicit screenshot intent retrieves the Windows action without unnecessary inference");
            var previousOverride=Scout.ResultItem.OverridePath;
            try
            {
                Scout.ResultItem.OverridePath=_=>Path.Combine(root,"missing-custom-icon.png");
                var item=new Scout.ResultItem(new Hit("Icon fixture",Environment.ProcessPath!,"","","App"),"Aplicaciones");
                var clock=System.Diagnostics.Stopwatch.StartNew();while(item.Icon is null&&clock.Elapsed<TimeSpan.FromSeconds(5))await Task.Delay(20);
                Check(item.Icon is not null,"missing custom icon falls back to the actual shell icon for any application");
            }
            finally{Scout.ResultItem.OverridePath=previousOverride;}
            var router=new WindowsModifierRouter();router.Process(0x5B,true);
            Check(!router.CanRenew(k=>k==0x5B),"capture never renews while a physical Windows modifier is down");
            Check(router.CanRenew(_=>false),"lost key-up state can recover at a verified physical key-up boundary without waiting for mouse inactivity");
            router.Reset();router.Process(0x41,true);Check(!router.CanRenew(k=>k==0x41),"renewal preserves a held ordinary key and its chord state");
            Call(window,"ShowDiagnostics");var host=(Border)Get(window,"InternalPageHost")!;var status=((Panel)host.Child).Children.OfType<Scout.StatusView>().Single();
            Check(status.Technical.Text.Length==0&&!status.TechnicalDetails.IsExpanded,"status does not assemble a technical report while its details are collapsed");
            bool responsive=false;await window.Dispatcher.InvokeAsync(()=>responsive=true,System.Windows.Threading.DispatcherPriority.Input);Check(responsive,"status sampling admits dispatcher input while persistent state is sampled");
            status.TechnicalDetails.IsExpanded=true;await Task.Delay(1200);
            Check(status.Technical.Text.Length>0&&status.MultimediaState.Text.Length>0,"expanded diagnostics and separate multimedia channel receive the current sampled state");
            status.TechnicalDetails.IsExpanded=false;
            CaptureIntegrated(status,760,740,Path.Combine(root,"status-0138.png"));
            Call(window,"CloseInternalPage",true);
            var drag=(Grid)Get(window,"WindowDragHandle")!;var header=(Grid)Get(window,"HeaderDragRegion")!;CaptureIntegrated(header,730,44,Path.Combine(root,"header-0138.png"));
            Check(drag.ActualWidth>=38,"mascot header reserves the full activity ring width");
            var model=new MascotReaction();model.Begin(1,0);model.Publish(1,0,true,true,100);var empty=model.Sample(650);
            Check(empty.Phase==MascotPhase.Empty,"no-results reaction plays after a completed empty query");
            var negation=new MascotReaction();negation.Begin(1,0);negation.Publish(1,0,true,true,100);
            Check(negation.Sample(100+120) is {Tilt:< -6.9,BodyX:< -1.9}&&negation.Sample(100+395) is {Tilt:> 7.9,BodyX:> 1.9}&&negation.Sample(100+840)==MascotPose.Neutral,"no-results follows the approved Block 1 negation keyframes (−7° at 120 ms, +8° at 395 ms, rest at 840 ms)");
            model.Selection(2000);Check(model.Sample(2300).Phase==MascotPhase.Selected,"selection has a dedicated mascot reaction");
            model.Launch(3000);Check(model.Sample(3368) is {Phase:MascotPhase.Launch,BodyX:< -33.5,Tilt:< -2.7,EyeX:> 9.5,Bob:0,Happy:0,ScaleX:1,ScaleY:1},"opening an app plays the approved \"ceder el paso\" B: eyes +10 u, body −34 u and −2.8° at 368 ms, no hop");
            var found=new MascotReaction();found.Begin(1,0);found.Publish(1,1,true,true,1000);
            Check(found.Sample(1000+240).EyeX>5.5&&found.Sample(1000+480)==MascotPose.Neutral,"Found B glances toward the result and returns to the centre in 480 ms");
            var typing=new MascotReaction();typing.Type(0);
            Check(typing.Sample(130) is {EyeX:> 18.9,Tilt:> 4.9}&&typing.Sample(1400+240)==MascotPose.Neutral,"typing peek reaches +19 u / +5° in 130 ms and returns 240 ms after the 1400 ms hold");
            var rigid=new MascotReaction();rigid.Begin(1,0);var rigidPoses=Enumerable.Range(0,120).Select(i=>rigid.Sample(i*50)).ToList();
            rigid.Publish(1,1,true,true,6000);rigidPoses.AddRange(Enumerable.Range(0,20).Select(i=>rigid.Sample(6000+i*30)));rigid.Selection(7000);rigid.Launch(7300);rigidPoses.AddRange(Enumerable.Range(0,40).Select(i=>rigid.Sample(7000+i*30)));
            Check(rigidPoses.All(p=>p.ScaleX==1&&p.ScaleY==1&&p.Bob==0&&p.Happy==0),"the body stays rigid: no squash, stretch, vertical hop or changed face in any reaction");
            var idle=new MascotReaction();long idleAt=MascotReaction.FirstIdleDelay;int cycle=MascotReaction.FirstIdleDelay;var glances=new List<MascotPose>();
            for(int i=0;i<5;i++){int delay=idle.IdleGesture(idleAt);glances.Add(idle.Sample(idleAt+300));idle.Sample(idleAt+2000);idleAt+=delay;cycle+=delay;}
            Check(cycle-MascotReaction.FirstIdleDelay==28000&&glances[0] is {EyeX:> 6.9,EyeY:< -1.9}&&glances[1] is {EyeX:< -5.9,EyeY:> 3.9}&&glances.All(p=>p.BodyX==0&&p.Tilt==0),"idle follows Block 3 B: five eye-only glances per 28 s cycle with the approved gaze and a still body");
            var poses=new List<MascotPose>();
            foreach(var phase in new[]{MascotPhase.Greeting,MascotPhase.Typing,MascotPhase.Exploring,MascotPhase.Found,MascotPhase.Empty,MascotPhase.Selected,MascotPhase.Launch,MascotPhase.IdleGesture})
            {
                var r=new MascotReaction();long at=450;
                switch(phase){case MascotPhase.Greeting:r.Greet(0);break;case MascotPhase.Typing:r.Type(0);at=180;break;case MascotPhase.Exploring:r.Begin(1,0);at=1200;break;case MascotPhase.Found:r.Begin(1,0);r.Publish(1,1,true,true,0);at=240;break;case MascotPhase.Empty:r.Begin(1,0);r.Publish(1,0,true,true,0);at=575;break;case MascotPhase.Selected:r.Selection(0);at=300;break;case MascotPhase.Launch:r.Launch(0);at=275;break;default:r.IdleGesture(0);at=575;break;}
                poses.Add(r.Sample(at));
            }
            object? previousMotion=Application.Current.Resources["UseAnimations"];Application.Current.Resources["UseAnimations"]=true;
            try
            {
                var strip=new StackPanel{Orientation=Orientation.Horizontal,Background=(Brush)Application.Current.FindResource("SurfaceBrush")};
                foreach(var pose in poses){var mascot=new Scout.MascotView{Width=90,Height=90,Margin=new Thickness(5)};mascot.SetColor("ShellViolet");Set(mascot,"pose",pose);strip.Children.Add(mascot);}
                CaptureIntegrated(strip,800,100,Path.Combine(root,"mascot-0138.png"));
            }
            finally{Application.Current.Resources["UseAnimations"]=previousMotion;}
            var executable=new Scout.ResultItem(new Hit("Desinstalar.exe",Path.Combine(root,"Desinstalar.exe"),root,"","Archivo"),"Documentos");
            Check(executable.Kind==Scout.UiText.Get(UiStrings.SearchExecutableKind)&&executable.Subtitle.Contains(Scout.UiText.Get(UiStrings.SearchExecutableFile,"").Trim()),"executable documents are visibly distinguished from installed application actions");
        }
        finally{settings.QueryLearningEnabled=learning;}
    }
    static void CaptureIntegrated(FrameworkElement target,int width,int height,string path)
    {
        target.Measure(new Size(width,height));target.Arrange(new Rect(0,0,width,height));target.UpdateLayout();
        var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);var background=new DrawingVisual();using(var dc=background.RenderOpen())dc.DrawRectangle((Brush)Application.Current.FindResource("SurfaceBrush"),null,new Rect(0,0,width,height));bitmap.Render(background);bitmap.Render(target);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(path);encoder.Save(file);
    }
}
