using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NAudio.Wave;
using Scout;
using Scout.Core;

internal static partial class Program
{
    /// <summary>The countdown on the screen in the real windows: it shows, it makes room, and at the end it is said and heard.</summary>
    static async Task RunTimerScreenChecks(MainWindow window)
    {
        await CheckBell();
        async Task Until(Func<bool> ready,string what){for(var end=DateTime.UtcNow.AddSeconds(20);!ready();await Task.Delay(50))if(DateTime.UtcNow>end)throw new TimeoutException(what);}
        void Picture(Window shown,string name)
        {
            var picture=new RenderTargetBitmap((int)Math.Ceiling(shown.ActualWidth*2),(int)Math.Ceiling(shown.ActualHeight*2),192,192,PixelFormats.Pbgra32);picture.Render(shown);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(picture));
            using var file=File.Create(Path.Combine(AppContext.BaseDirectory,"timer-"+name+".png"));encoder.Save(file);
        }
        void Press(Button button)=>button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        if(!window.IsVisible)Call(window,"ShowScout");
        await Started(window);
        var settings=(ScoutSettings)Get(window,"settings")!;var countdown=(ScoutTimer)Get(window,"countdown")!;
        TimerCapsule? Capsule()=>(TimerCapsule?)Get(window,"timerCapsule");
        NoticeWindow? Notice()=>(NoticeWindow?)Get(window,"countdownNotice");
        // The machine of the test may have no speakers: what matters here is when it is asked to sound.
        int ringing=0;string heard="";
        typeof(MainWindow).GetField("bell",Fields)!.SetValue(window,new TimerBell{Sound=async(tone,_,stop)=>{heard=tone;ringing++;try{await Task.Delay(Timeout.Infinite,stop);}finally{ringing--;}}});
        bool Ringing()=>ringing>0;
        var screen=System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
        var area=new Rect(screen.Left,screen.Top,screen.Width,screen.Height);
        settings.TimerTone=TimerTones.Harp;
        window.Hide();countdown.Clear();
        try
        {
            window.StartCountdown(TimeSpan.FromMinutes(25),"estudio");
            await Until(()=>Capsule() is {IsVisible:true},"the capsule shows");
            var capsule=Capsule()!;var home=capsule.GlassBounds;
            Check(!window.IsVisible&&area.Contains(home)&&area.Right-home.Right is >=15 and <=40,$"timer: with Scout hidden it stays on screen, against the right side ({home} in {area})");
            GetWindowRect(capsule.Handle,out ScreenArea frame);
            Check(frame.Right-frame.Left<=home.Width*1.4&&frame.Bottom-frame.Top<=home.Height*1.8,$"timer: its window is only as big as its glass, so what is behind can be used ({frame.Right-frame.Left}x{frame.Bottom-frame.Top})");
            string first=TimerWords.Clock(countdown.Left);
            await Until(()=>TimerWords.Clock(countdown.Left)!=first&&((TextBlock)Get(capsule.Contents,"time")!).Text==TimerWords.Clock(countdown.Left),"the time goes on");
            Picture(capsule,"closed");

            Call(capsule,"Want",true);
            await Until(()=>(double)Get(capsule,"open")! ==1,"it opens");
            Check(Math.Abs(capsule.GlassBounds.Right-home.Right)<=1&&capsule.GlassBounds.Width>home.Width+50,$"timer: with the pointer near it opens away from its side ({home} to {capsule.GlassBounds})");
            await Task.Delay(300);Picture(capsule,"open");
            Check(Math.Abs(capsule.ActualWidth-24-capsule.Contents.ActualWidth)<=1&&capsule.Contents.Remove.IsHitTestVisible,$"timer: open, the window has the size of its glass ({capsule.ActualWidth}, {capsule.Contents.ActualWidth})");
            Press(capsule.Contents.Pause);Check(countdown.Paused,"timer: it pauses from the screen");
            Press(capsule.Contents.Pause);Check(!countdown.Paused,"timer: and goes on");
            Call(capsule,"Want",false);
            await Until(()=>(double)Get(capsule,"open")! ==0&&!(bool)Get(capsule,"ticking")!,"it closes and rests");
            Check(capsule.GlassBounds==home,"timer: closed it is where it was");

            // Dropped where the bar is, it is out of its way while Scout is on screen, and back after it.
            Call(window,"ShowScout");await Until(()=>window.IsVisible,"Scout on screen");
            var bar=window.BarBounds;var over=new Rect(window.PointToScreen(bar.TopLeft),window.PointToScreen(bar.BottomRight));
            Call(window,"KeepTimerPlace",new Rect(new Point(area.Right-home.Width-16,over.Top),home.Size),default(Vector));
            capsule.Follow(atOnce:true);await Task.Delay(400);
            Check(!BesideBar.Covers(capsule.GlassBounds,over),$"timer: it never covers the bar ({capsule.GlassBounds}, bar {over})");
            window.Hide();await Task.Delay(700);
            Check(Math.Abs(capsule.GlassBounds.Top-over.Top)<=2,$"timer: with Scout gone it goes back to its height ({capsule.GlassBounds.Top}, {over.Top})");
            Call(window,"KeepTimerPlace",new Rect(new Point(area.Left+22,area.Top+200),home.Size),default(Vector));
            capsule.Follow(atOnce:true);
            Check(settings.TimerLeft&&capsule.GlassBounds.Left-area.Left is >=15 and <=40&&Math.Abs(capsule.GlassBounds.Top-area.Top-200)<=2,$"timer: dropped at the left it stays there ({capsule.GlassBounds})");

            // Put down anywhere it stays there, and opens and closes without leaving its place.
            var loose=new Point(area.Left+area.Width*.4,area.Top+area.Height*.55);
            Call(window,"KeepTimerPlace",new Rect(loose,home.Size),default(Vector));capsule.Follow(atOnce:true);var put=capsule.GlassBounds;
            Check(Math.Abs(put.Left-loose.X)<=1&&Math.Abs(put.Top-loose.Y)<=1,$"timer: put down in the middle of the screen it stays there ({put}, let go at {loose})");
            Call(capsule,"Want",true);await Until(()=>(double)Get(capsule,"open")! ==1,"it opens there");await Task.Delay(100);
            var opened=capsule.GlassBounds;Picture(capsule,"middle-open");
            Check(opened.Left<put.Left-5&&opened.Right>put.Right+5,$"timer: there it opens towards both sides ({opened})");
            var inside=((FrameworkElement)Get(capsule,"body")!).TranslatePoint(new Point(),capsule);
            Check(Math.Abs(inside.X-12)<=1,$"timer: open, its glass fills its window ({inside})");
            Call(capsule,"Want",false);await Until(()=>(double)Get(capsule,"open")! ==0&&!(bool)Get(capsule,"ticking")!,"it closes there");
            Check(Math.Abs(capsule.GlassBounds.Left-put.Left)<=1,$"timer: and closes where it was ({capsule.GlassBounds})");
            // Thrown, it goes to the corners and to the middle of each side.
            foreach(var (sent,x,y,where) in new[]{(new Vector(area.Width,area.Height),1.0,1.0,"the corner below"),(new Vector(-area.Width*.42,0),.5,1.0,"the middle below"),(new Vector(0,-area.Height),.5,0.0,"the middle above"),(new Vector(-area.Width,area.Height*.45),0.0,.5,"the middle of a side"),(new Vector(0,-area.Height),0.0,0.0,"the corner above")})
            {
                Call(window,"KeepTimerPlace",capsule.GlassBounds,sent);capsule.Follow();
                await Until(()=>!(bool)Get(capsule,"ticking")!,"it lands: "+where);
                GetWindowRect(capsule.Handle,out ScreenArea lands);
                double atX=lands.Left+12,atY=lands.Top+12,wantX=area.Left+16+(area.Width-32-home.Width)*x,wantY=area.Top+12+(area.Height-24-home.Height)*y;
                Check(Math.Abs(atX-wantX)<=2&&Math.Abs(atY-wantY)<=2,$"timer: thrown, it lands in {where} ({atX},{atY}, expected {wantX:F0},{wantY:F0})");
            }
            Check(ScoutSettings.Load() is {TimerAcross:0,TimerHeight:0},"timer: and it is remembered");
            Call(window,"KeepTimerPlace",new Rect(new Point(area.Left+18,area.Top+200),home.Size),default(Vector));capsule.Follow(atOnce:true);

            settings.TimerOnScreen=false;Call(window,"RefreshOwnWidgets");
            await Until(()=>Capsule() is null,"turned off it leaves");
            settings.TimerOnScreen=true;Call(window,"RefreshOwnWidgets");
            await Until(()=>Capsule() is {IsVisible:true},"and turned on it is back");

            // A film: a window without title over the whole screen, of another program.
            using(var film=Film())
            {
                await Until(()=>MainWindow.FullScreenOver(System.Windows.Forms.Screen.PrimaryScreen.Bounds),"the other program fills the screen");
                await Until(()=>Capsule() is null,"timer: over a film it hides");
                film.Kill();film.WaitForExit(5000);
            }
            await Until(()=>Capsule() is {IsVisible:true},"timer: and it is back after it");
            Check(true,"timer: over a film it hides, and it is back after it");

            countdown.Start(TimeSpan.FromSeconds(2),"estudio");
            await Until(()=>Notice() is {IsVisible:true}&&Capsule() is null,"the end is said");
            await Until(Ringing,"it sounds");
            Check(heard==TimerTones.Harp&&Notice()!.GlassBounds.Left-area.Left is >=15 and <=40,$"timer: the end is said where it was, and it sounds ({Notice()!.GlassBounds})");
            await Task.Delay(900);Picture(Notice()!,"notice");
            Call(Notice()!.Said,"Action_Click",Notice()!.Said,new RoutedEventArgs(ButtonBase.ClickEvent));
            await Until(()=>Notice() is null&&Capsule() is {IsVisible:true},"five more");
            await Until(()=>!Ringing(),"it is silenced");
            Check(countdown.Total==TimeSpan.FromMinutes(5),"timer: «5 más» silences it and it is on screen again");
            Press(Capsule()!.Contents.Remove);
            await Until(()=>Capsule() is null,"removed");
            Check(!countdown.Active,"timer: its X removes it");
        }
        finally{countdown.Clear();settings.TimerTone=TimerTones.Wood;settings.TimerOnScreen=true;settings.TimerLeft=false;settings.TimerAcross=null;settings.TimerHeight=0.75;settings.Save();}
    }

    static Process Film()
    {
        const string script="Add-Type -AssemblyName System.Windows.Forms;$f=New-Object Windows.Forms.Form;$f.FormBorderStyle='None';$f.StartPosition='Manual';$f.Bounds=[Windows.Forms.Screen]::PrimaryScreen.Bounds;$f.TopMost=$true;$f.Add_Shown({$f.Activate()});[void]$f.ShowDialog()";
        return Process.Start(new ProcessStartInfo("powershell","-NoProfile -STA -WindowStyle Hidden -Command \""+script+"\""){UseShellExecute=false,CreateNoWindow=true})!;
    }

    static async Task CheckBell()
    {
        foreach(string tone in TimerTones.All.Where(TimerTones.Included))
            using(var sound=TimerBell.Open(tone,""))Check(sound.TotalTime.TotalSeconds is >1 and <4&&sound.WaveFormat is {SampleRate:44100,Channels:2},$"bell: {tone} is there and whole ({sound.TotalTime.TotalSeconds:0.0} s)");
        using(var gone=TimerBell.Open(TimerTones.Own,Path.Combine(AppContext.BaseDirectory,"no-such.mp3")))
        using(var wood=TimerBell.Open(TimerTones.Wood,""))Check(gone.TotalTime==wood.TotalTime,"bell: without the user's file it is the usual one");
        string mine=Path.Combine(AppContext.BaseDirectory,"mine.wav");
        using(var harp=TimerBell.Open(TimerTones.Harp,""))WaveFileWriter.CreateWaveFile(mine,harp);
        using(var own=TimerBell.Open(TimerTones.Own,mine))Check(own is MediaFoundationReader&&own.TotalTime.TotalSeconds is >3 and <4,"bell: and with it, theirs");

        var now=TimeSpan.Zero;int played=0;
        TimerBell Bell(TimeSpan lasts)=>new(){Clock=()=>now,Sound=(_,_,_)=>{played++;now+=lasts;return Task.CompletedTask;},Wait=(time,stop)=>{now+=time;return Task.CompletedTask;}};
        await Bell(TimeSpan.FromSeconds(1.2)).Ring(TimerTones.Wood,"");
        Check(played==15&&now>=TimeSpan.FromMinutes(1)&&now<TimeSpan.FromSeconds(65),$"bell: it repeats for a minute and stops by itself ({played} times, {now})");
        played=0;now=TimeSpan.Zero;await Bell(TimeSpan.FromSeconds(1.2)).Try(TimerTones.Wood,"");Check(played==1,"bell: to choose it, once");
        played=0;await Bell(TimeSpan.FromSeconds(1)).Ring(TimerTones.Silence,"");Check(played==0,"bell: silence is silence");
        bool cut=false;var began=new TaskCompletionSource();
        var held=new TimerBell{Sound=async(_,_,stop)=>{began.TrySetResult();try{await Task.Delay(Timeout.Infinite,stop);}catch(OperationCanceledException){cut=true;}}};
        var ring=held.Ring(TimerTones.Wood,"");await began.Task.WaitAsync(TimeSpan.FromSeconds(10));held.Stop();await ring.WaitAsync(TimeSpan.FromSeconds(10));
        Check(cut,"bell: answered, it stops at once");
    }
}
