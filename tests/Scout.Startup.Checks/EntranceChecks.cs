using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scout;
using Scout.Core;
using Scout.Glass;
internal static partial class Program
{
    [DllImport("user32.dll",EntryPoint="SystemParametersInfoW")] static extern bool SystemParametersInfo(uint action,uint number,nint value,uint notify);

    /// <summary>A server without a screen comes with the animations of Windows off. WPF asks only once, so this goes before the window.</summary>
    static void AllowAnimations(string[] command)
    {
        if((command.Contains("--entrance")||command.Contains("--page-turn")||command.Contains("--smoothness")||command.Contains("--reopen")||command.Contains("--still-glass")||command.Contains("--several")||command.Contains("--graphics-memory")||command.Contains("--transitions")||command.Contains("--small-touches")||command.Contains("--talk"))&&Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true")SystemParametersInfo(0x1043,0,1,0);
    }

    /// <summary>In the real window: how Scout comes and goes in every way, and the cover that travels to the island and back.</summary>
    static async Task RunEntranceChecks(MainWindow window)
    {
        // Every fault is told at once: the pictures of what comes after one also help to understand it.
        var faults=new List<string>();
        void Check(bool right,string what){if(right)Program.Check(true,what);else{faults.Add(what);Console.WriteLine("FAIL "+what);}}
        var box=(TextBox)Get(window,"QueryBox")!;box.Clear();
        if(!window.IsVisible)Call(window,"ShowScout");
        await Started(window);
        var settings=(ScoutSettings)Get(window,"settings")!;var stage=(FrameworkElement)Get(window,"Stage")!;var surface=(FrameworkElement)Get(window,"Surface")!;
        var strip=(NowPlayingBar)Get(window,"NowPlayingStrip")!;var button=(FrameworkElement)Get(window,"NowPlayingToggleButton")!;var cover=(FrameworkElement)Get(window,"CoverTravel")!;
        var bars=(PlayingBars)Get(window,"PlayingBars")!;var mascot=(FrameworkElement)Get(window,"WindowDragHandle")!;var art=(FrameworkElement)strip.FindName("ArtFrame");
        Application.Current.Resources["UseAnimations"]=true;
        Check(Motion.Enabled,"entrance: Windows lets things move in this session");

        var watch=new Stopwatch();var frames=new List<(double At,double Wide,double Stage,double Scale)>();
        void Frame(object? sender,EventArgs e)=>frames.Add((watch.Elapsed.TotalSeconds,surface.Clip is RectangleGeometry clip?clip.Rect.Width:surface.ActualWidth,stage.Opacity,(stage.RenderTransform as ScaleTransform)?.ScaleX??1));
        async Task Film(Action begin,Func<bool> done,string what)
        {
            frames.Clear();watch.Restart();CompositionTarget.Rendering+=Frame;
            try{begin();while(!done()){if(watch.Elapsed.TotalSeconds>4)throw new TimeoutException("entrance: "+what+" never ended");await Task.Delay(8);}}
            finally{CompositionTarget.Rendering-=Frame;}
            Console.WriteLine($"{what}: {watch.ElapsedMilliseconds} ms, {frames.Count} frames");
        }
        bool Still()=>!window.IslandsInMotion&&!(bool)Get(window,"arriving")!;
        void Picture(string name)
        {
            window.UpdateLayout();
            var picture=new RenderTargetBitmap((int)window.ActualWidth*2,(int)window.ActualHeight*2,192,192,PixelFormats.Pbgra32);picture.Render(window);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(picture));
            using var file=File.Create(Path.Combine(AppContext.BaseDirectory,"entrance-"+name+".png"));encoder.Save(file);
        }
        void Whole(string when)=>Check(stage.Opacity==1&&stage.IsHitTestVisible&&surface.Clip is null&&mascot.RenderTransform.Value.IsIdentity&&((FrameworkElement)Get(window,"SettingsButton")!).Opacity==1&&!window.Topmost
            &&((stage.RenderTransform as ScaleTransform)?.ScaleX??1)==1&&(int)Get(window,"leaving")! ==0,"entrance: everything is in its place "+when);

        window.Hide();
        foreach(string mode in EntranceModes.All)
        {
            settings.Entrance=mode;
            await Film(()=>Call(window,"ShowScout"),Still,mode+" in");
            Check(window.IsVisible,"entrance: it is shown");Whole("after coming in as "+mode);
            if(mode==EntranceModes.Capsule)Check(frames.Any(f=>f.Wide<300)&&frames.Any(f=>f.Wide is >300 and <650),"entrance: the capsule opens in several steps · "+string.Join(" ",frames.Select(f=>$"{f.At*1000:0}:{f.Wide:0}").Take(30)));
            if(mode==EntranceModes.Gather)Check(frames.Any(f=>f.Scale<0.99),"entrance: it grows into its place");
            await Film(()=>Call(window,"LeaveScout"),()=>!window.IsVisible,mode+" out");
            double time=watch.Elapsed.TotalSeconds;
            Check(mode==EntranceModes.None?time<0.1:time<0.7,"entrance: leaving is short");
            if(mode==EntranceModes.Capsule)Check(frames.Any(f=>f.Wide<400),"entrance: it closes into the capsule");
            if(mode==EntranceModes.Gather)Check(frames.Any(f=>f.Scale<0.995),"entrance: it gathers");
            if(mode!=EntranceModes.None)Check(frames.Any(f=>f.Stage<0.95),"entrance: it fades at the end");
            Whole("after leaving as "+mode);
        }

        settings.Entrance=EntranceModes.Capsule;
        Call(window,"ShowScout");await Task.Delay(30);box.Text="s";
        Check(surface.Clip is null&&!(bool)Get(window,"barMoving")!,"entrance: whoever writes at once is not made to wait");
        box.Clear();await Film(()=>{},Still,"after writing");
        Call(window,"LeaveScout");await Task.Delay(60);Call(window,"ShowScout");await Film(()=>{},Still,"called back");
        await Task.Delay(400);
        Check(window.IsVisible,"entrance: called back while it was leaving, it stays");Whole("after being called back");

        // Called back half gone: it returns from there, and does not appear whole at once.
        foreach(string mode in new[]{EntranceModes.Gather,EntranceModes.Fade})
        {
            settings.Entrance=mode;
            double gone=1,small=1;int from=-1;
            void CallBack(object? sender,EventArgs e)
            {
                if(from>=0||stage.Opacity>=0.9)return;
                from=frames.Count;gone=stage.Opacity;small=(stage.RenderTransform as ScaleTransform)?.ScaleX??1;
                Call(window,"ShowScout");
            }
            CompositionTarget.Rendering+=CallBack;
            try{await Film(()=>Call(window,"LeaveScout"),()=>from>=0&&watch.ElapsedMilliseconds>700||!window.IsVisible,mode+" called back");}finally{CompositionTarget.Rendering-=CallBack;}
            var returned=frames.Skip(from+1).ToList();
            Console.WriteLine($"INFO {mode} called back at {gone:F2}, size {small:F3}: "+string.Join(" ",returned.Take(12).Select(f=>$"{f.Stage:F2}/{f.Scale:F3}")));
            Check(from>=0&&window.IsVisible&&returned.Count>0&&returned.All(f=>f.Stage>=gone-0.02),"entrance: called back half gone, it does not go on leaving");
            if(mode==EntranceModes.Gather)Check(returned.Any(f=>f.Scale>small+0.002&&f.Scale<0.999),"entrance: and it grows back from the size it had");
            Whole("after being called back as "+mode);
        }
        settings.Entrance=EntranceModes.Capsule;

        // Drawn at fixed moments, so the pictures do not depend on how fast this computer is.
        Set(window,"barMoving",true);object fused=Get(window,"islandsFused")!;Set(window,"islandsFused",false);
        var text=(FrameworkElement)Get(window,"SearchHeader")!;
        foreach(double open in new[]{0.0,0.3,0.6,0.85,1.0}){Set(window,"barOpen",open);Call(window,"ShowBar");Picture($"capsule-{open*100:000}");Check(text.TranslatePoint(new Point(),mascot).X>=mascot.ActualWidth-1,"entrance: the mascot does not walk over the text");}
        Call(window,"FinishBar");Set(window,"islandsFused",fused);

        // A song with a cover.
        var paint=new DrawingVisual();using(var drawing=paint.RenderOpen()){drawing.DrawRectangle(new LinearGradientBrush(Colors.OrangeRed,Colors.MediumVioletRed,60),null,new Rect(0,0,96,96));drawing.DrawEllipse(Brushes.Gold,null,new Point(60,36),18,18);}
        var image=new RenderTargetBitmap(96,96,96,96,PixelFormats.Pbgra32);image.Render(paint);
        using var bytes=new MemoryStream();var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));png.Save(bytes);
        var song=NowPlayingSnapshot.Empty with{IsAvailable=true,SourceAppId="probe",SourceDisplayName="Prueba",Title="Una canción",Artist="Alguien",PlaybackState=MediaPlaybackState.Playing,CanPlayPause=true,CanNext=true,CanPrevious=true,Position=TimeSpan.FromSeconds(60),Duration=TimeSpan.FromSeconds(200),ThumbnailBytes=bytes.ToArray()};
        var before=Get(window,"mediaWidgetService");
        using var service=new SystemMediaWidgetService();
        Set(service,"_currentSnapshot",song);
        Set(window,"mediaWidgetService",service);
        if(before is null)Call(window,"InitializePlayingBars");
        try
        {
            strip.SetExpanded(false);await Film(()=>{},Still,"the island is in");
            strip.ApplyMediaSnapshot(song);
            for(int i=0;i<100&&strip.Cover is null;i++)await Task.Delay(20);
            Check(strip.Cover is not null,"music: the cover is read");
            bars.Playing=true;bars.CoverAway=0;bars.Rest();window.UpdateLayout();
            Check(Math.Abs(button.ActualWidth-PlayingBars.Wide)<1&&bars.CoverHere,$"music: the button makes room for the cover ({button.ActualWidth:0})");
            for(int i=0;i<12;i++)bars.Advance(0.035);
            Picture("music-button");
            // In pause, and with nobody using Scout, the cover is still there.
            var rested=song with{PlaybackState=MediaPlaybackState.Paused};
            Set(service,"_currentSnapshot",rested);strip.ApplyMediaSnapshot(rested);Call(window,"UpdatePlayingBars");
            for(int i=0;i<60;i++)bars.Advance(0.035);
            window.UpdateLayout();Picture("music-paused");
            Check(bars.CoverHere&&Math.Abs(button.ActualWidth-PlayingBars.Wide)<1,$"music: in pause the button keeps the cover ({button.ActualWidth:0})");
            Set(service,"_currentSnapshot",song);strip.ApplyMediaSnapshot(song);Call(window,"UpdatePlayingBars");
            bars.Live=false;bool settles=false;for(int i=0;i<120&&!settles;i++)settles=!bars.Advance(0.035);
            Check(settles&&bars.CoverHere,"music: with another application in front the bars stop drawing and the cover stays");
            bars.Live=true;Check(bars.Advance(0.035),"music: and they move again when Scout is used");

            var way=new List<(double Y,double Size,double Art)>();
            void Follow(object? sender,EventArgs e){if(cover.IsVisible){var m=cover.RenderTransform.Value;way.Add((m.OffsetY,m.M11,art.Opacity));}}
            CompositionTarget.Rendering+=Follow;
            await Film(()=>strip.SetExpanded(true),Still,"the island comes out");
            CompositionTarget.Rendering-=Follow;window.UpdateLayout();
            Check(way.Count>3&&way[^1].Y>way[0].Y+40&&way[^1].Size>way[0].Size+0.3&&way.All(w=>w.Art==0),$"music: the cover travels down and grows, and is never twice · {way.Count} frames · "+string.Join(" ",way.Where((_,i)=>i%5==0).Select(w=>$"{w.Y:0}/{w.Size:0.00}/{w.Art:0}")));
            Check(!cover.IsVisible&&art.Opacity==1&&Math.Abs(button.ActualWidth-PlayingBars.Narrow)<1,"music: it arrives, and the button gives back its room");
            Point Middle(FrameworkElement piece)=>piece.TranslatePoint(new Point(piece.ActualWidth/2,piece.ActualHeight/2),stage);
            var place=Middle(art);var home=button.TranslatePoint(new Point(),stage);
            foreach(double at in new[]{0.25,0.45,0.65,0.85})
            {
                Set(window,"islandsTicking",true);Set(window,"playerMoving",true);Set(window,"playerProgress",at);Set(window,"playerClosing",0.0);
                Set(window,"coverTravels",true);strip.CoverIsAway=true;cover.Visibility=Visibility.Visible;
                Call(window,"DrawIslands");Picture($"music-{at*100:00}");
                var now=Middle(cover);var spot=Middle(art);Check(now.Y>=home.Y&&now.Y<=Math.Max(place.Y,spot.Y)+1&&now.X>=place.X-1&&now.X<=home.X+button.ActualWidth&&(at<0.8||(now-spot).Length<1),$"music: at {at:0.00} the cover is between its button and the island ({now:0} to {spot:0}, at rest {place:0})");
                Set(window,"islandsTicking",false);
            }
            Set(window,"playerMoving",false);Call(window,"EndCoverTravel");strip.ShowProgress(1,IslandPose.None,0);

            await Film(()=>Call(window,"LeaveScout"),()=>!window.IsVisible,"capsule out with the island");
            Check(strip.Visibility==Visibility.Visible&&strip.ExpandProgress==1&&art.Opacity==1,"music: the island is ready for the next time");
            Call(window,"ShowScout");await Film(()=>{},Still,"capsule in with the island");Whole("with the island out");
            Check(strip.ExpandProgress==1,"music: the island came out of the bar again");
            way.Clear();CompositionTarget.Rendering+=Follow;
            Set(window,"nowPlayingUserHidden",true);
            await Film(()=>strip.SetExpanded(false),Still,"the island goes back");
            CompositionTarget.Rendering-=Follow;window.UpdateLayout();
            Check(way.Count>3&&way[^1].Y<way[0].Y-30&&Math.Abs(button.ActualWidth-PlayingBars.Wide)<1&&bars.CoverHere,"music: the cover goes back to its button");
        }
        finally{Set(window,"mediaWidgetService",before);bars.Playing=false;bars.Rest();}

        Application.Current.Resources["UseAnimations"]=false;
        Call(window,"LeaveScout");for(int i=0;i<50&&window.IsVisible;i++)await Task.Delay(20);
        Check(!window.IsVisible&&surface.Clip is null,"entrance: without animations it only fades");
        Call(window,"ShowScout");Whole("without animations");
        if(faults.Count>0)throw new Exception($"{faults.Count} faults: "+string.Join(" · ",faults));
    }
}
