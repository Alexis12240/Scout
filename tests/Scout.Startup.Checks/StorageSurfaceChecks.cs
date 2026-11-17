using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scout.Core;

internal static partial class Program
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll",EntryPoint="GetCurrentThread")]static extern IntPtr StorageThread();
    [System.Runtime.InteropServices.DllImport("kernel32.dll",EntryPoint="GetThreadPriority")]static extern int StorageThreadPriority(IntPtr thread);
    static async Task RunStorageSurfaceChecks(Scout.MainWindow window,string root)
    {
        var settings=(ScoutSettings)Get(window,"settings")!;string originalLanguage=settings.UILanguage,originalTheme=settings.ThemeMode;
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads=0,measureThread=0,uiThread=Environment.CurrentManagedThreadId;
        var fixture=new StorageSnapshot([
            new("Application","fixture/app",100,1,0){Key="Application"},
            new("Indexes","fixture/profile",150,2,0){Key="Indexes"},
            new("Shared","fixture/shared",50,1,0,true){Key="SharedModels"}],
            [new("index.sqlite","fixture/index.sqlite",120,"Index"),new("index.sqlite-wal","fixture/index.sqlite-wal",30,"Wal")])
            {Volumes=[new(@"C:\",1000,200,300),new(@"D:\",2000,1000,0)]};
        var view=new Scout.StorageView(token=>
        {
            Interlocked.Increment(ref reads);measureThread=Environment.CurrentManagedThreadId;
            entered.TrySetResult();release.Task.GetAwaiter().GetResult();token.ThrowIfCancellationRequested();return fixture;
        });
        try
        {
            var priority=await Task.Factory.StartNew(()=>{int before=StorageThreadPriority(StorageThread());bool active;using(var scope=new Scout.StorageScanPriority())active=scope.Active;return (before,after:StorageThreadPriority(StorageThread()),active);},CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
            Check(priority.active&&priority.before==priority.after,"storage background resource mode is accepted by Windows and restores the dedicated worker's scheduling priority");
            Check(!string.IsNullOrWhiteSpace(((TextBlock)Get(view,"diskSummary")!).Text)&&((ComboBox)Get(view,"volumes")!).Visibility==Visibility.Collapsed,"storage initially shows a loading explanation instead of an empty selector/card");
            var measurement=(Task)Call(view,"Refresh")!;
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            bool input=false;await window.Dispatcher.InvokeAsync(()=>input=true,DispatcherPriority.Input);
            Check(input&&!measurement.IsCompleted&&measureThread!=uiThread,"storage measurement executes outside WPF and keeps input responsive while filesystem reader waits");
            release.TrySetResult();await measurement.WaitAsync(TimeSpan.FromSeconds(5));
            Call(window,"ShowInternalPage","Almacenamiento",view,null!);
            view.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            var bar=(Grid)Get(view,"segments")!;var selector=(ComboBox)Get(view,"volumes")!;
            Check(bar.ColumnDefinitions.Count==3&&Math.Abs(bar.ColumnDefinitions[0].Width.Value-.3)<.00001&&Math.Abs(bar.ColumnDefinitions[1].Width.Value-.5)<.00001&&Math.Abs(bar.ColumnDefinitions[2].Width.Value-.2)<.00001,"storage bar proportions are measured Scout, unattributed used space and free space");
            Check(selector.Visibility==Visibility.Visible&&selector.Items.Count==2,"storage exposes a selector for multiple relevant volumes");
            selector.SelectedItem=@"D:\";
            Check(Math.Abs(bar.ColumnDefinitions[1].Width.Value-.5)<.00001&&bar.ColumnDefinitions[0].Width.Value==0,"volume selection changes disk attribution without scanning files again");
            selector.SelectedItem=@"C:\";
            foreach(string language in new[]{"es-MX","en-US"})
            {
                settings.UILanguage=language;Call(window,"ApplyUiLanguage");
                Check(((TextBlock)Get(view,"summary")!).Text==ScoutLocalization.Get(UiStrings.StorageTotal,language,StorageUsage.FormatBytes(250)),"retained storage summary uses selected language: "+language);
                Check(AutomationProperties.GetName(bar).Contains(ScoutLocalization.Get(UiStrings.StorageFree,language)),"storage chart accessibility labels use selected language: "+language);
                Check(reads==1&&ReferenceEquals(fixture,Get(view,"snapshot")),"language change reuses measured snapshot without rereading files: "+language);
                view.Measure(new Size(760,740));view.Arrange(new Rect(0,0,760,740));view.UpdateLayout();
                var background=new DrawingVisual();using(var drawing=background.RenderOpen())drawing.DrawRectangle((Brush)Application.Current.FindResource("SurfaceBrush"),null,new Rect(0,0,760,740));
                var bitmap=new RenderTargetBitmap(760,740,96,96,PixelFormats.Pbgra32);bitmap.Render(background);bitmap.Render(view);
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using(var file=File.Create(Path.Combine(root,"storage-"+language+".png")))encoder.Save(file);
            }
            var cancelled=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancellable=new Scout.StorageView(token=>{try{token.WaitHandle.WaitOne();token.ThrowIfCancellationRequested();return fixture;}finally{cancelled.TrySetResult();}});
            var pending=(Task)Call(cancellable,"Refresh")!;cancellable.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            await pending.WaitAsync(TimeSpan.FromSeconds(5));
            Check(Get(cancellable,"snapshot") is null,"leaving storage cancels measurement without publishing a stale snapshot");
            var cache=typeof(Scout.StorageView).GetField("sessionCache",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!;
            object? previousCache=cache.GetValue(null);
            try
            {
                cache.SetValue(null,(ScoutSettings.DataDirectory,fixture,DateTime.Now));
                var reopened=new Scout.StorageView();
                Check(ReferenceEquals(fixture,Get(reopened,"snapshot"))&&Get(reopened,"scan") is null,"reopening storage immediately reuses the session measurement without starting a new scan");
                Check(((TextBlock)Get(reopened,"note")!).Text.Contains(DateTime.Now.ToString("d")),"cached storage displays measurement time rather than claiming live category totals");
                cache.SetValue(null,(ScoutSettings.DataDirectory,fixture,DateTime.Now.AddMinutes(-31)));
                Check((bool)Get(new Scout.StorageView(),"NeedsMeasurement")!,"storage keeps the cached view but requests fresh measurement after thirty minutes");
            }
            finally{cache.SetValue(null,previousCache);}
            const long gib=1L<<30;
            var reference=fixture with{Buckets=[new("Application",@"C:\Fixture\Scout",gib/2,1000,0){Key="Application"},new("Indexes",@"C:\Fixture\Profile",17*gib/2,10,0){Key="Indexes"}],Volumes=[new(@"C:\",512*gib,154*gib,9*gib)],General=new DiskStorageAnalysis(
                new[]{("Programs",53), ("Development",36),("Images",58),("Video",44),("Documents",41),("Audio",12),("Data",25),("Archives",22),("Caches",17),("Trash",31),("Scout",9),("OtherFiles",7)}.Select(v=>new DiskStorageCategory(v.Item1,v.Item2*gib,123,@"C:\")).ToArray(),[new("Example Editor","Fixture","1.0",@"C:\Fixture\Apps",2*gib)],[],1353,0,0,false)
                {LargestFiles=[new("Programs",@"C:\Fixture\huge.exe",12*gib)]}};
            var compact=new Scout.StorageView(_=>reference);await (Task)Call(compact,"Refresh")!;
            settings.ThemeMode="Claro";Call(window,"ApplyAppearance");
            void CaptureReference(int width,string name,FrameworkElement? target=null)
            {
                target??=compact;target.Measure(new Size(width,740));target.Arrange(new Rect(0,0,width,740));target.UpdateLayout();
                var background=new DrawingVisual();using(var drawing=background.RenderOpen())drawing.DrawRectangle((Brush)Application.Current.FindResource("SurfaceBrush"),null,new Rect(0,0,width,740));
                var image=new RenderTargetBitmap(width,740,96,96,PixelFormats.Pbgra32);image.Render(background);image.Render(target);
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using var output=File.Create(Path.Combine(root,name+".png"));encoder.Save(output);
            }
            CaptureReference(760,"storage-clove-light");
            var chart=(Scout.StorageMap)Get(compact,"map")!;
            Check(chart.HitCategory(new Point(chart.ActualWidth*53/512/2,20))=="Programs"&&chart.HitCategory(new Point(chart.ActualWidth*.9,20))=="Free","compact storage band hit-testing uses measured byte proportions including free space");
            chart.Highlight("Programs");
            Check(((TextBlock)Get(compact,"categoryHint")!).Text.Contains("huge.exe"),"category hover presents measured file count and largest file in the stable header line");
            CaptureReference(760,"storage-clove-highlight");chart.Highlight(null);
            Check(((TextBlock)Get(compact,"categoryHint")!).Text.Contains(StorageUsage.FormatBytes(154*gib)),"leaving category highlight restores available disk space");
            ((Button)((System.Windows.Controls.Primitives.UniformGrid)Get(compact,"legend")!).Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(((StackPanel)Get(compact,"categoryDetails")!).Children.Count>0,"category legend is keyboard-operable through the real button action and opens measured details");
            chart.Select(null);CaptureReference(520,"storage-clove-narrow");
            Check(((System.Windows.Controls.Primitives.UniformGrid)Get(compact,"legend")!).Columns==2,"compact storage legend adapts to narrow settings views");
            settings.UILanguage="es-MX";Call(window,"ApplyUiLanguage");typeof(Scout.StorageView).GetMethod("Render",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance,null,Type.EmptyTypes,null)!.Invoke(compact,null);CaptureReference(520,"storage-clove-narrow-es");
            settings.ThemeMode="Oscuro";Call(window,"ApplyAppearance");Call(compact,"RefreshTheme");CaptureReference(760,"storage-clove-dark-es");
            Check(new[]{"refresh","expandedScan","cleanup"}.All(name=>ReferenceEquals(((Button)Get(compact,name)!).Foreground,Application.Current.FindResource("Ink"))),"retained storage action buttons use the current dark palette instead of stale dark text");
            Check(((Button)Get(compact,"cleanup")!).Content.ToString()==Scout.UiText.Get(UiStrings.CleanupReviewTemp),"retained cleanup action follows the selected language");
            string cleanupRoot=Path.Combine(Path.GetTempPath(),"CodexRecycleFixture-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(cleanupRoot);
            string reviewFile=Path.Combine(cleanupRoot,"review.txt");File.WriteAllText(reviewFile,"Disposable review fixture");
            var policy=new StorageCleanupPolicy([cleanupRoot],[]);bool consent=false;int moves=0;
            var cleaner=new Scout.StorageCleanupView(policy,token=>policy.Review([reviewFile],token),confirm:(_,_)=>consent,recycle:(_,_)=>{moves++;return false;});
            await cleaner.LoadReview();var cleanupRows=(List<Scout.StorageCleanupView.Row>)Get(cleaner,"rows")!;
            Check(cleanupRows.Count==1&&!cleanupRows[0].Selected&&!((Button)Get(cleaner,"send")!).IsEnabled,"cleanup review starts with no selected files and cannot execute an empty selection");
            cleanupRows[0].Selected=true;await cleaner.Commit();Check(moves==0&&File.Exists(reviewFile),"declining cleanup confirmation never invokes file operations");
            consent=true;File.AppendAllText(reviewFile," modified after review");await cleaner.Commit();Check(moves==0&&File.Exists(reviewFile),"cleanup execution revalidates and skips a file changed after review");
            await cleaner.LoadReview();cleanupRows[0].Selected=true;await cleaner.Commit();Check(moves==1&&File.Exists(reviewFile),"failed recycling retains the original and never falls back to permanent deletion");
            var lockedCleaner=new Scout.StorageCleanupView(policy,token=>policy.Review([reviewFile],token),confirm:(_,_)=>true);
            await lockedCleaner.LoadReview();((List<Scout.StorageCleanupView.Row>)Get(lockedCleaner,"rows")!)[0].Selected=true;
            using(var locked=File.Open(reviewFile,FileMode.Open,FileAccess.Read,FileShare.Read))await lockedCleaner.Commit();
            Check(File.Exists(reviewFile),"real Shell cleanup leaves a file open in another application unchanged");
            int lateConfirm=0;var closedCleaner=new Scout.StorageCleanupView(policy,token=>policy.Review([reviewFile],token),confirm:(_,_)=>{lateConfirm++;return true;});
            await closedCleaner.LoadReview();((List<Scout.StorageCleanupView.Row>)Get(closedCleaner,"rows")!)[0].Selected=true;closedCleaner.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));await closedCleaner.Commit();
            Check(lateConfirm==0&&File.Exists(reviewFile),"closing cleanup prevents delayed confirmation and file operations");
            string recycleFile=Path.Combine(cleanupRoot,"Codex-disposable-recycle-"+Guid.NewGuid().ToString("N")+".txt");File.WriteAllText(recycleFile,"Only this newly created fixture may be recycled by the integration test.");
            var nativeCleaner=new Scout.StorageCleanupView(policy,token=>policy.Review([recycleFile],token),confirm:(_,_)=>true);
            await nativeCleaner.LoadReview();CaptureReference(760,"storage-cleanup-review",nativeCleaner);((List<Scout.StorageCleanupView.Row>)Get(nativeCleaner,"rows")!)[0].Selected=true;await nativeCleaner.Commit();
            Check(!File.Exists(recycleFile)&&((TextBlock)Get(nativeCleaner,"status")!).Text==Scout.UiText.Get(UiStrings.CleanupResult,1,0),"Windows Shell confirms a newly created disposable fixture actually reached the Recycle Bin; no personal file or bin emptying involved");
            Check(Scout.StorageRecycle.Usage(Path.GetPathRoot(recycleFile)!) is {Bytes:>=0,Items:>0},"Recycle Bin category reads actual current-user totals through the Windows API");
            Check(await (Task<bool>)Call(window,"ExecuteScoutCommand","scout-updates")!,"Scout update search action is connected to production command execution");
            Check(((TextBlock)Get(window,"PageTitle")!).Text==ScoutLocalization.Get(UiStrings.UpdatesTitle,settings.UILanguage),"Scout update command opens the updates page rather than the application catalogue");
            phases.Add(new{phase="storage-surface",reads,ui_responsive=input,segments=new[]{.3,.5,.2},renders=new[]{"storage-es-MX.png","storage-en-US.png"}});
        }
        finally
        {
            release.TrySetResult();view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            Call(window,"CloseInternalPage",true);settings.UILanguage=originalLanguage;settings.ThemeMode=originalTheme;Call(window,"ApplyUiLanguage");Call(window,"ApplyAppearance");
        }
    }
}
