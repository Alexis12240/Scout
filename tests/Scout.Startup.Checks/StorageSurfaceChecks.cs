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
    static async Task RunStorageSurfaceChecks(Scout.MainWindow window,string root)
    {
        var settings=(ScoutSettings)Get(window,"settings")!;string originalLanguage=settings.UILanguage;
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
                Check(((TextBlock)Get(view,"summary")!).Text==ScoutLocalization.Get("Storage.Total",language,StorageUsage.FormatBytes(250)),"retained storage summary uses selected language: "+language);
                Check(AutomationProperties.GetName(bar).Contains(ScoutLocalization.Get("Storage.Free",language)),"storage chart accessibility labels use selected language: "+language);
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
            phases.Add(new{phase="storage-surface",reads,ui_responsive=input,segments=new[]{.3,.5,.2},renders=new[]{"storage-es-MX.png","storage-en-US.png"}});
        }
        finally
        {
            release.TrySetResult();view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            Call(window,"CloseInternalPage",true);settings.UILanguage=originalLanguage;Call(window,"ApplyUiLanguage");
        }
    }
}
