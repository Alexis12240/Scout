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
    static async Task RunDailyUsabilityChecks(Scout.MainWindow window,IndexStore store,string library,string root)
    {
        var settings=(ScoutSettings)Get(window,"settings")!;bool semantic=settings.SemanticEnabled;
        new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
        try
        {
            settings.SemanticEnabled=false;
            for(int i=0;i<245;i++)File.WriteAllText(Path.Combine(library,$"pageprobe{i:D3}.txt"),"contentpaginationtoken fixture "+i);
            await store.IndexMetadataAsync([library],null,CancellationToken.None);while(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256,CancellationToken.None)>0){}
            var query=(TextBox)Get(window,"QueryBox")!;
            foreach(string text in new[]{"pageprobe","contentpaginationtoken"})
            {
                query.Text=text;((DispatcherTimer)Get(window,"searchTimer")!).Stop();
                await (Task)Call(window,"RefreshResults",false)!;
                Check(Hits(window).Count(h=>h.Kind=="Archivo")==100&&((Button)Get(window,"MoreResultsButton")!).Visibility==Visibility.Visible,"first page contains 100 real results and exposes Show more: "+text);
                string first=Hits(window).First(h=>h.Kind=="Archivo").Path;
                await (Task)Call(window,"LoadMoreResults")!;
                Check(Hits(window).Count(h=>h.Kind=="Archivo")==200&&Hits(window).Any(h=>h.Path==first),"second page retains prior hits and expands to 200 distinct results: "+text);
                await (Task)Call(window,"LoadMoreResults")!;
                Check(Hits(window).Count(h=>h.Kind=="Archivo")==245&&((Button)Get(window,"MoreResultsButton")!).Visibility==Visibility.Collapsed,"last page contains the remaining results and hides Show more: "+text);
            }
            query.Text="pageprobe";((DispatcherTimer)Get(window,"searchTimer")!).Stop();
            Check((int)Get(window,"documentResultLimit")! ==100,"editing the query resets result pagination");
            var language=ScoutPreferenceCatalog.All.Single(entry=>entry.Title==UiStrings.SettingsLanguage);
            Check(await (Task<bool>)Call(window,"ExecuteScoutCommand",language.Id)!,"language search command executes a Scout preference target");
            Check(AutomationText((DependencyObject)Get(window,"InternalPageHost")!).Any(value=>value==ScoutLocalization.Text(language.Title,"es-MX")||value==ScoutLocalization.Text(language.Title,settings.UILanguage)),"Scout language action opens the actual interface-language control");
            Call(window,"CloseInternalPage",true);

            var reaction=new MascotReaction();reaction.Begin(5,0);
            var directions=Enumerable.Range(0,200).Select(i=>reaction.Sample(i*60)).ToArray();
            Check(directions.Any(p=>p.EyeX>8)&&directions.Any(p=>p.EyeX< -8)&&directions.Any(p=>p.EyeY>8)&&directions.Any(p=>p.EyeY< -8),"long searches explore both axes and revisit regions instead of freezing on one gaze");
            reaction.Publish(5,3,true,false,12000);Check(reaction.Sample(12100).Phase==MascotPhase.Found,"first real result batch triggers the found reaction");
            reaction.Sample(12500);reaction.Publish(5,7,true,true,12550);Check(reaction.Sample(12600).Phase==MascotPhase.Updated,"later batches use the update glance rather than repeating found");
            reaction.Sample(13000);reaction.Begin(6,14000);reaction.Publish(5,0,true,true,14010);Check(reaction.Revision==6&&reaction.Sample(14020).Phase!=MascotPhase.Empty,"a late old query cannot overwrite mascot state");
            reaction.Publish(6,0,false,true,14500);Check(reaction.Sample(14600).Phase==MascotPhase.Empty,"completed zero-result query uses the empty reaction");
            reaction.Begin(7,16000);reaction.Fail(7,16100);Check(reaction.Sample(16200).Phase==MascotPhase.Error,"technical failures have a separate reaction from no results");
            reaction.Cancel(7,16500);reaction.Sample(17000);Check(reaction.Sample(17500)==MascotPose.Neutral,"cancelled reactions return completely to neutral");

            object? motion=Application.Current.Resources["UseAnimations"];Application.Current.Resources["UseAnimations"]=true;
            try
            {
                var drawing=new DrawingVisual();using(var dc=drawing.RenderOpen())
                {
                    dc.DrawRectangle((Brush)Application.Current.FindResource("SurfaceBrush"),null,new Rect(0,0,720,160));
                    var samples=new[]{(MascotPhase.Attention,100L),(MascotPhase.Exploring,1000L),(MascotPhase.Found,3100L),(MascotPhase.Updated,3700L),(MascotPhase.Empty,4300L),(MascotPhase.Error,5100L)};
                    for(int i=0;i<samples.Length;i++)
                    {
                        var model=new MascotReaction();model.Begin(1,0);
                        if(samples[i].Item1==MascotPhase.Found)model.Publish(1,1,true,false,3000);
                        if(samples[i].Item1==MascotPhase.Updated){model.Publish(1,1,true,false,3000);model.Sample(3500);model.Publish(1,2,true,true,3600);}
                        if(samples[i].Item1==MascotPhase.Empty)model.Publish(1,0,false,true,4000);
                        if(samples[i].Item1==MascotPhase.Error)model.Fail(1,5000);
                        var mascot=new Scout.MascotView{Width=100,Height=100};mascot.SetColor("ShellViolet");Set(mascot,"pose",model.Sample(samples[i].Item2));mascot.Measure(new Size(100,100));mascot.Arrange(new Rect(0,0,100,100));mascot.UpdateLayout();
                        var image=new RenderTargetBitmap(100,100,96,96,PixelFormats.Pbgra32);image.Render(mascot);dc.DrawImage(image,new Rect(i*120+10,8,100,100));dc.DrawImage(image,new Rect(i*120+45,122,30,30));
                    }
                }
                var rendered=new RenderTargetBitmap(720,160,96,96,PixelFormats.Pbgra32);rendered.Render(drawing);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(rendered));using var output=File.Create(Path.Combine(root,"mascot-reactions.png"));encoder.Save(output);
            }
            finally{Application.Current.Resources["UseAnimations"]=motion;}
            phases.Add(new{phase="daily-0135",pagination=new[]{100,200,245},mascot="mascot-reactions.png",language_target=language.Id});
        }
        finally{settings.SemanticEnabled=semantic;Call(window,"CloseInternalPage",true);}
    }
    static IEnumerable<string> AutomationText(DependencyObject node)
    {
        string name=AutomationProperties.GetName(node);if(name.Length>0)yield return name;
        if(node is TextBlock text)yield return text.Text;
        foreach(object child in LogicalTreeHelper.GetChildren(node))if(child is DependencyObject dependency)foreach(string value in AutomationText(dependency))yield return value;
    }
}
