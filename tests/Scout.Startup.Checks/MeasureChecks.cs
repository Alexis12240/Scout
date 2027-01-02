using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Scout;
using Scout.Core;

internal static partial class Program
{
    /// <summary>What Scout measures of itself while it is used ends in one file, by itself and without anything private.</summary>
    static async Task RunMeasureChecks(MainWindow window)
    {
        string data=ScoutSettings.DataDirectory;
        const string secret="nominasecreta";
        foreach(var (program,command,role) in new[]{("Scout.exe","\"C:\\x\\Scout.exe\" --native-embedding-worker","meaning"),("Scout.exe","--dictation-worker","dictation"),("llama-server.exe","","dictation-large"),
            ("msedgewebview2.exe","--type=renderer --lang=es","web-page"),("msedgewebview2.exe","--embedded","web-browser"),("privado.exe","C:\\Users\\alice","other")})
            Check(PerformanceSampler.RoleOf(program,command)==role,"measures: a helper is named by what it does, "+role);
        Check(PerformanceSampler.Word("AMD Radeon(TM) Graphics ")=="AMD-Radeon-TM-Graphics","measures: the name of a card fits in one word");

        PerformanceLog.Start(data);
        try
        {
            if(window.IsVisible){Call(window,"LeaveScout");await Wait(()=>!window.IsVisible);}
            Call(window,"ShowScout");await Wait(()=>Kinds("open").Length>0);
            var box=(System.Windows.Controls.TextBox)window.FindName("QueryBox");
            box.Text=secret;await Task.Delay(1500);
            Call(window,"LeaveScout");await Wait(()=>!window.IsVisible);
            Call(window,"ShowScout");await Wait(()=>Kinds("open").Length>1);
            Check(Kinds("open").SequenceEqual(new[]{"first","again"}),"measures: the first opening is told apart: "+string.Join(", ",Kinds("open")));
            Check(All().Where(one=>one.What=="open").All(one=>one.Ms>0&&one.Numbers.ContainsKey("window")),"measures: each opening says how long it took to be seen");
            await window.SetPlayback(false);
            Check(All().Last(one=>one.What=="playback") is {Kind:"pause",Detail:"Nothing",Ms:>=0},"measures: what was asked of the music, and what it answered");
            Call(window,"LeaveScout");await Wait(()=>!window.IsVisible);
            var capsule=(TalkCapsule)Call(window,"OpenTalk")!;
            await Wait(()=>Kinds("talk").Contains("look"));
            var look=All().Last(one=>one is {What:"talk",Kind:"look"});
            Check(Kinds("talk").Contains("drawn")&&look.Detail=="in-sight","measures: it knows that the capsule could be seen: "+look.Detail+" "+string.Join(", ",look.Numbers));
            capsule.Leave(atOnce:true);await Wait(()=>Kinds("talk").Contains("gone"));
            capsule=(TalkCapsule)Call(window,"OpenTalk")!;
            ((System.Windows.UIElement)capsule.Content).BeginAnimation(System.Windows.UIElement.OpacityProperty,null);((System.Windows.UIElement)capsule.Content).Opacity=0;
            int looks=Kinds("talk").Count(kind=>kind=="look");
            await Wait(()=>Kinds("talk").Count(kind=>kind=="look")>looks);
            Check(All().Last(one=>one is {What:"talk",Kind:"look"}).Detail=="not-in-sight","measures: and that it could not");
            capsule.Leave(atOnce:true);

            // A tool that lives in the profile is Scout's; an application opened from Scout is not, nor what that one opens.
            string tools=Path.Combine(data,"herramientas");Directory.CreateDirectory(tools);
            string tool=Path.Combine(tools,"ayudante.exe"),system=Environment.SystemDirectory;File.Copy(Path.Combine(system,"ping.exe"),tool);
            using var helper=Process.Start(new ProcessStartInfo(tool,"-n 60 127.0.0.1"){UseShellExecute=false,CreateNoWindow=true})!;
            using var opened=Process.Start(new ProcessStartInfo(Path.Combine(system,"cmd.exe"),"/c ping -n 60 127.0.0.1"){UseShellExecute=false,CreateNoWindow=true})!;
            var took=Stopwatch.StartNew();
            try{await Task.Run(PerformanceSampler.Now);took.Stop();await Task.Delay(1200);await Task.Run(PerformanceSampler.Now);}
            finally{foreach(var one in new[]{helper,opened})one.Kill(entireProcessTree:true);}
            var samples=All().Where(one=>one.What=="window-memory").ToArray();
            using var self=Process.GetCurrentProcess();double real=self.PrivateMemorySize64/1048576.0;
            Check(samples.Length==2&&Math.Abs(samples[^1].Numbers["private"]-real)<Math.Max(60,real*.25)&&samples[^1].Numbers["handles"]>50&&samples[^1].Numbers["gdi"]>0,$"measures: the window's own memory and handles, {samples[^1].Numbers["private"]:F0} and {real:F0} MB");
            Check(!samples[0].Numbers.ContainsKey("processor")&&samples[^1].Numbers.TryGetValue("processor",out double share)&&share>=0,"measures: the processor since the sample before");
            var others=All().Where(one=>one is {What:"helper",Kind:"other"}).ToArray();
            Check(others.Length==2&&others.All(one=>one.Numbers["private"]>0),"measures: and what its helpers hold");
            Check(others.All(one=>one.Numbers["count"]==1),"measures: but not what the applications opened from Scout hold: "+string.Join(", ",others.Select(one=>one.Numbers["count"])));
            Check(Kinds("machine").Length==2&&Kinds("made-of").Contains("system"),"measures: with how busy the machine was");
            Console.WriteLine($"INFO measures: a sample takes {took.ElapsedMilliseconds} ms away from the window");
            FailureLog.Record(new InvalidOperationException(secret),"measure-check");
            await Task.Delay(200);

            string folder=Path.Combine(data,"entrega");Directory.CreateDirectory(folder);string zip=Path.Combine(folder,"registro.zip");
            PerformanceLog.Export(data,zip,PerformanceLog.Summary(All()));
            using(var archive=ZipFile.OpenRead(zip))
            {
                string all=string.Concat(archive.Entries.Select(entry=>{using var reader=new StreamReader(entry.Open());return entry.FullName+"\n"+reader.ReadToEnd()+"\n";}));
                Check(all.Contains("resumen.txt")&&all.Contains("measure-check")&&all.Contains("ventana-hidden"),"measures: one file with all of it");
                foreach(string mine in new[]{secret,Environment.UserName+"\\",Environment.MachineName,":\\\\",":\\Users"})Check(!all.Contains(mine,StringComparison.OrdinalIgnoreCase),"measures: nothing private in it, "+mine.Length);
                Console.WriteLine(new StreamReader(archive.GetEntry("resumen.txt")!.Open()).ReadToEnd());
            }
        }
        finally{PerformanceSampler.Stop();PerformanceLog.Stop();}

        PerformanceLog.Event[] All(){PerformanceLog.Flush();return [..PerformanceLog.Events(data)];}
        string[] Kinds(string what)=>[..All().Where(one=>one.What==what).Select(one=>one.Kind)];
        static async Task Wait(Func<bool> done){for(var end=DateTime.UtcNow.AddSeconds(15);!done()&&DateTime.UtcNow<end;)await Task.Delay(50);Check(done(),"measures: it arrives");}
    }
}
