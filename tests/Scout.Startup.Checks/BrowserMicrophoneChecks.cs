using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Scout;
using Scout.Core;
using Windows.Media.Control;

internal static partial class Program
{
    /// <summary>Chrome opens the microphone while music plays in a page of Scout, in another program and in Chrome itself:
    /// --browser-microphone folder recording.wav</summary>
    static int RunBrowserMicrophone(string[] command)
    {
        int result=1;
        var dispatcher=Dispatcher.CurrentDispatcher;
        dispatcher.BeginInvoke(async()=>
        {
            try{await BrowserMicrophone(command[1],command[2]);Console.WriteLine($"PASS browser microphone {checks}");result=0;}
            catch(Exception error){Console.Error.WriteLine(error);}
            dispatcher.InvokeShutdown();
        });
        Dispatcher.Run();
        return result;
    }

    static async Task BrowserMicrophone(string home,string wave)
    {
        string chrome=new[]{Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86,Environment.SpecialFolder.LocalApplicationData}
            .Select(folder=>Path.Combine(Environment.GetFolderPath(folder),"Google","Chrome","Application","chrome.exe")).First(File.Exists);
        string root=Path.Combine(home,"navegador");Directory.CreateDirectory(root);File.Copy(wave,Path.Combine(root,"song.wav"),true);
        ScoutSettings.ConfigureDataDirectory(Path.Combine(root,"datos"));
        // A page that plays a song and says so to Windows, as the music services do.
        File.WriteAllText(Path.Combine(root,"song.html"),"""
            <!doctype html><title>Song</title><audio id=song src=song.wav loop autoplay></audio>
            <script>navigator.mediaSession.metadata=new MediaMetadata({title:"Song",artist:"Somebody"});for(const what of["play","pause"])navigator.mediaSession.setActionHandler(what,()=>song[what]())</script>
            """);
        // A page that takes the microphone after a while, for a while.
        File.WriteAllText(Path.Combine(root,"talk.html"),"""
            <!doctype html><title>Talk</title>
            <script>setTimeout(async()=>{const taken=await navigator.mediaDevices.getUserMedia({audio:true});setTimeout(()=>taken.getTracks().forEach(track=>track.stop()),8000)},9000)</script>
            """);
        File.WriteAllText(Path.Combine(root,"hold.html"),"""<!doctype html><title>Hold</title><script>navigator.mediaDevices.getUserMedia({audio:true}).then(taken=>window.taken=taken)</script>""");
        string Page(string name)=>new Uri(Path.Combine(root,name)).AbsoluteUri;
        Process Chrome(string profile,params string[] pages)=>Process.Start(new ProcessStartInfo(chrome,["--user-data-dir="+Path.Combine(root,profile),"--no-first-run","--no-default-browser-check","--autoplay-policy=no-user-gesture-required","--use-fake-ui-for-media-stream","--new-window",..pages.Select(Page)]){UseShellExecute=false})!;
        async Task<bool> Reaches(Func<bool> ready,double seconds=25){for(var end=DateTime.UtcNow.AddSeconds(seconds);!await Task.Run(ready);await Task.Delay(100))if(DateTime.UtcNow>end)return false;return true;}
        var media=await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        void Tell(string when)
        {
            var programs=new RunningPrograms();
            Console.WriteLine($"-- {when}: microphone [{string.Join(", ",MicrophoneUsers.Now().Select(id=>$"{programs.Name(id)} {id} of {programs.Root(id)}"))}]");
            foreach(var sound in OtherSounds.Now())Console.WriteLine($"   {sound.Volume:0.000} playing={sound.Playing} speaking={sound.Speaking} {sound.Program}");
            foreach(var session in media.GetSessions())Console.WriteLine($"   media {session.SourceAppUserModelId} {session.GetPlaybackInfo().PlaybackStatus}");
        }
        int failed=0;
        void Check(bool ok,string text){if(ok)Program.Check(true,text);else{failed++;Console.WriteLine("FAIL "+text);}}
        async Task Case(string name,string program,Func<Process> open,bool pauses=false)
        {
            bool Paused()=>media.GetSessions().Any(session=>session.SourceAppUserModelId=="Chrome"&&session.GetPlaybackInfo().PlaybackStatus==GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused);
            SoundSession? Song()=>OtherSounds.Now().FirstOrDefault(sound=>sound.Playing&&sound.Program.Contains(program,StringComparison.OrdinalIgnoreCase));
            float Volume()=>Song()?.Volume??-1;
            var talking=open();
            try
            {
                Check(await Reaches(()=>Song() is not null),$"browser, {name}: the music plays");
                Song()!.Volume=1; // Windows remembers the one of another day.
                Tell("before");
                int others=MicrophoneUsers.Now().Count;
                Check(await Reaches(()=>MicrophoneUsers.Now().Count>others),$"browser, {name}: Chrome takes the microphone");
                var clock=Stopwatch.StartNew();
                bool low=await Reaches(()=>pauses?Paused():Math.Abs(Volume()-MusicDucking.Left)<.02f,5);Tell("during");
                Check(low,$"browser, {name}: the music goes down ({clock.ElapsedMilliseconds} ms)");
                Check(await Reaches(()=>MicrophoneUsers.Now().Count==others),$"browser, {name}: Chrome leaves the microphone");clock.Restart();
                bool back=await Reaches(()=>!Paused()&&Math.Abs(Volume()-1)<.02f,5);Tell("after");
                Check(back,$"browser, {name}: and it comes back ({clock.ElapsedMilliseconds} ms)");
            }
            finally{talking.Kill(true);await Task.Delay(1500);}
        }
        Process Player()=>Process.Start(new ProcessStartInfo("powershell",["-NoProfile","-Command",$"$p=New-Object System.Media.SoundPlayer '{wave}';$p.PlayLooping();Start-Sleep 120"]){UseShellExecute=false})!;

        // Scout itself, whole, as the user has it open.
        using(var whole=Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"Scout.exe"),["--data-directory",Path.Combine(root,"scout")]){UseShellExecute=false})!)
        using(var player=Player())
            try{await Task.Delay(15000);await Case("with Scout open","powershell",()=>Chrome("zero","talk.html"));}finally{player.Kill(true);whole.Kill(true);await Task.Delay(1500);}

        var clock=Stopwatch.StartNew();for(int i=0;i<50;i++)MicrophoneUsers.Now();Console.WriteLine($"asking the microphones: {clock.Elapsed.TotalMilliseconds/50:0.00} ms");

        // Something that has the microphone since before, and without the notes of Windows.
        using(var always=Process.Start(new ProcessStartInfo(Environment.ProcessPath!,["--hold-microphone",wave]){UseShellExecute=false})!)
        using(var player=Player())
            try
            {
                Check(await Reaches(()=>MicrophoneUsers.Now().Contains(always.Id)),"browser: a program has the microphone all day");
                MicrophoneUsers.Watch(true,notes:false);
                await Case("without the notes of Windows and with another at the microphone","powershell",()=>Chrome("four","talk.html"));
            }
            finally{MicrophoneUsers.Watch(false);player.Kill(true);always.Kill(true);await Task.Delay(1500);}

        MicrophoneUsers.Watch(true);
        try
        {
            using(var player=Player())
                try{await Case("music in another program","powershell",()=>Chrome("one","talk.html"));}finally{player.Kill(true);}

            var view=new WebView2();
            var window=new Window{Content=view,Width=300,Height=200,ShowInTaskbar=false,ShowActivated=false};window.Show();
            await view.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(null,Path.Combine(root,"paginas"),new("--autoplay-policy=no-user-gesture-required")));
            view.CoreWebView2.Navigate(Page("song.html"));
            // Scout itself listens, and the song begins, stops and changes with the microphone already open.
            using(var microphone=new AudioCaptureService())
            {
                SoundSession? PageSound()=>OtherSounds.Now().FirstOrDefault(sound=>sound.Playing&&sound.Program.Contains("msedgewebview2",StringComparison.OrdinalIgnoreCase));
                bool Is(float volume)=>PageSound() is {} page&&Math.Abs(page.Volume-volume)<.02f;
                Check(await Reaches(()=>PageSound() is not null),"page: the song plays");PageSound()!.Volume=1;
                // Already playing for a while, with the page on screen and with it hidden.
                foreach(bool shown in new[]{true,false})
                {
                    if(!shown)window.Hide();
                    await Task.Delay(4000);microphone.Start(null,60);
                    Check(await Reaches(()=>Is(MusicDucking.Left),5),$"page: a song that was already playing goes down (on screen: {shown})");
                    microphone.StopAndDrain();Check(await Reaches(()=>Is(1),5),"page: and comes back");
                }
                window.Show();
                WakeHush.Suspected();Check(await Reaches(()=>Is(MusicDucking.Left),3),"page: it goes down as soon as «Hey Scout» is suspected");
                WakeHush.Dismissed();Check(await Reaches(()=>Is(1),3),"page: if it was not, it comes back");
                WakeHush.Suspected();await Task.Delay(1000);Check(Is(1),"page: and a song that sounds like it does not go up and down");
                WakeHush.Confirmed();
                // Another program has the microphone for long and the user has turned the song up meanwhile.
                using(var holder=Chrome("hold","hold.html"))
                    try
                    {
                        Check(await Reaches(()=>Is(MusicDucking.Left),20),"page: it goes down for another program");
                        PageSound()!.Volume=.6f;await Task.Delay(2500);Check(Is(.6f),"page: turned up by hand, it stays");
                        microphone.Start(null,60);Check(await Reaches(()=>Is(.6f*MusicDucking.Left),5),"page: and to talk to Scout it goes down again");
                        microphone.StopAndDrain();Check(await Reaches(()=>Is(.6f),5),"page: then it goes back to where it was turned up to");
                    }
                    finally{holder.Kill(true);}
                await Task.Delay(3000);PageSound()!.Volume=1;
                await view.CoreWebView2.ExecuteScriptAsync("song.pause()");Check(await Reaches(()=>PageSound() is null),"page: and stops");
                microphone.Start(null,60);await Task.Delay(1000);
                await view.CoreWebView2.ExecuteScriptAsync("song.play()");
                Check(await Reaches(()=>Is(MusicDucking.Left),8),"page: a song that begins while Scout listens goes down");Tell("began listening");
                // The music services change what the same player plays. The wait is on this side: a page slows its own clock when it is silent.
                await view.CoreWebView2.ExecuteScriptAsync("song.pause();song.removeAttribute('src');song.load()");
                Check(await Reaches(()=>PageSound() is null,8),"page: between two songs there is silence");await Task.Delay(1500);
                await view.CoreWebView2.ExecuteScriptAsync("song.src='song.wav?next';song.play().then(()=>window.next='plays',error=>window.next=String(error))");
                await Task.Delay(1000);Console.WriteLine("next song: "+await view.CoreWebView2.ExecuteScriptAsync("window.next+' '+document.visibilityState"));
                Check(await Reaches(()=>Is(MusicDucking.Left),12),"page: and the next one too");Tell("next one");
                microphone.StopAndDrain();Check(await Reaches(()=>Is(1),8),"page: it comes back when Scout stops listening");
            }
            view.CoreWebView2.Navigate(Page("song.html")); // The one above took its song away: the next check begins with the page as it was.
            try{await Case("music in a page of Scout","msedgewebview2",()=>Chrome("two","talk.html"));}finally{view.Dispose();window.Close();await Task.Delay(1500);}

            await Case("music in Chrome too","chrome",()=>Chrome("three","song.html","talk.html"),pauses:true);
        }
        finally{MicrophoneUsers.Watch(false);OtherSounds.Music.Finish(TimeSpan.FromSeconds(2));}
        Program.Check(failed==0,$"browser: {failed} failures");
    }
}
