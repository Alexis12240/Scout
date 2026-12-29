using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using System.Xml.Linq;
using Scout;
using Scout.Core;
using Scout.Shell;

internal static partial class Program
{
    /// <summary>The real Scout.exe, closed for good, and Windows alone to open it again when something is due.</summary>
    static int RunClosedReminderChecks()
    {
        var root=Path.Combine(Path.GetTempPath(),"scout-closed-"+Guid.NewGuid().ToString("N"));
        string profile=Path.Combine(root,"profile"),library=Path.Combine(root,"library"),kept=Path.Combine(profile,"assistant.bin");
        Directory.CreateDirectory(library);Directory.CreateDirectory(profile);
        string scout=Directory.EnumerateFiles(Path.Combine(Environment.CurrentDirectory,"src","Scout.App","bin"),"Scout.exe",SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).First();
        Console.WriteLine("Scout: "+Path.GetRelativePath(Environment.CurrentDirectory,scout));
        new ScoutSettings{Roots=[library],SemanticEnabled=false,UseWindowsKey=false,UseBackdrop=false,UseAnimations=false,StartWithWindows=false}.Save(profile);
        XNamespace ns=ScoutStartupTask.Ns;
        try
        {
            var due=DateTime.UtcNow.AddSeconds(100);due=due.AddTicks(-(due.Ticks%TimeSpan.TicksPerSecond));
            AssistantFile.Write(kept,new([new(due,"Llamar al taller",false),new(due,"Apunta pagar la luz",false,"apunta pagar la luz"),new(due.AddHours(20),"",true)],[]));
            Open("--background");
            Check(Until(60,()=>ScoutReminderTask.Registered(false,profile) is not null&&ScoutReminderTask.Registered(true,profile) is not null),"closed: Windows is told the next hour and the next alarm");
            var next=XDocument.Parse(ScoutReminderTask.Registered(false,profile)!);var alarm=XDocument.Parse(ScoutReminderTask.Registered(true,profile)!);
            Check(DateTimeOffset.Parse(next.Descendants(ns+"TimeTrigger").Single().Element(ns+"StartBoundary")!.Value).UtcDateTime==due&&next.Descendants(ns+"StartWhenAvailable").Single().Value=="true","closed: at that very hour, or as soon as it can");
            Check(next.Descendants(ns+"LogonTrigger").Count()==1&&next.Descendants(ns+"StateChange").Single().Value=="SessionUnlock","closed: and when the user comes back after it");
            Check(next.Descendants(ns+"WakeToRun").SingleOrDefault()?.Value is null or "false"&&alarm.Descendants(ns+"WakeToRun").Single().Value=="true","closed: only the alarm wakes the computer");
            Check(!next.ToString().Contains("taller",StringComparison.OrdinalIgnoreCase)&&!next.ToString().Contains("luz",StringComparison.OrdinalIgnoreCase),"closed: Windows does not learn what it is about");
            Open("--exit");
            Check(Until(30,()=>Running().Length==0),"closed: Scout is closed for good");
            Check(DateTime.UtcNow<due.AddSeconds(-5),"closed: and well before the hour");
            bool early=Until((due-DateTime.UtcNow).TotalSeconds-3,()=>Running().Length>0);
            Check(!early,"closed: nothing opens before its hour");
            Check(Until(60,()=>Running().Length>0),"closed: Windows opens Scout at the hour");
            Console.WriteLine($"Opened {(DateTime.UtcNow-due).TotalSeconds:0.0} s after the hour");
            Check(Until(60,()=>Says("Llamar al taller")),"closed: the reminder is said on the screen");
            Console.WriteLine($"Said {(DateTime.UtcNow-due).TotalSeconds:0.0} s after the hour");
            Shoot("closed-reminder.png");
            Check(Until(30,()=>AssistantFile.Read(kept)?.Notes.Contains("Pagar la luz",StringComparer.OrdinalIgnoreCase)==true),"closed: what was left to do is done");
            Check(Until(30,()=>ScoutReminderTask.Registered(false,profile) is {} after&&DateTimeOffset.Parse(XDocument.Parse(after).Descendants(ns+"TimeTrigger").Single().Element(ns+"StartBoundary")!.Value).UtcDateTime==due.AddHours(20)),"closed: and Windows waits for the next one");
            Open("--exit");Check(Until(30,()=>Running().Length==0),"closed: closes again");
            ScoutReminderTask.RemoveOwned(Path.Combine(root,"Scout.exe"),profile);
            Check(ScoutReminderTask.Registered(true,profile) is not null,"closed: uninstalling another Scout leaves these");
            ScoutReminderTask.RemoveOwned(scout,profile);
            Check(ScoutReminderTask.Registered(false,profile) is null&&ScoutReminderTask.Registered(true,profile) is null,"closed: uninstalling this one takes them away");
            Console.WriteLine($"{checks} closed-reminder checks passed.");
            return 0;
        }
        catch(Exception error)
        {
            Console.WriteLine(error);
            try{Shoot("closed-reminder-failed.png");}catch(Exception shot){Console.WriteLine(shot.Message);}
            string failures=Path.Combine(profile,"failures.log");
            foreach(string file in Directory.Exists(profile)?Directory.GetFiles(profile,"*.json*").Append(failures):[])if(File.Exists(file)&&new FileInfo(file).Length<20000)Console.WriteLine(Path.GetFileName(file)+": "+File.ReadAllText(file));
            return 1;
        }
        finally
        {
            foreach(var left in Running())try{left.Kill();left.WaitForExit(5000);}catch(InvalidOperationException){}
            try{ScoutReminderTask.Apply(null,null,scout,profile);}catch(Exception error){Console.WriteLine(error.Message);}
            try{Directory.Delete(root,true);}catch(Exception error) when(error is IOException or UnauthorizedAccessException){}
        }

        void Open(string how){using var started=Process.Start(new ProcessStartInfo(scout){UseShellExecute=false,ArgumentList={"--data-directory",profile,how}});}
        // The workers that read files are Scout.exe too; the one that matters is the one without a worker argument, and all go with it.
        Process[] Running()=>[..Process.GetProcessesByName("Scout").Where(one=>{try{return string.Equals(one.MainModule?.FileName,scout,StringComparison.OrdinalIgnoreCase);}catch(Exception error) when(error is InvalidOperationException or System.ComponentModel.Win32Exception){return false;}})];
        bool Until(double seconds,Func<bool> done)
        {
            var clock=Stopwatch.StartNew();
            while(!done()){if(clock.Elapsed.TotalSeconds>seconds)return false;Thread.Sleep(200);}
            return true;
        }
        // As a screen reader would find it, in a window of that process that is on the screen.
        bool Says(string text)
        {
            foreach(var one in Running())
                foreach(AutomationElement window in AutomationElement.RootElement.FindAll(TreeScope.Children,new PropertyCondition(AutomationElement.ProcessIdProperty,one.Id)))
                    try{if(!window.Current.IsOffscreen&&(window.Current.Name.Contains(text)||window.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.NameProperty,text)) is not null))return true;}
                    catch(ElementNotAvailableException){}
            return false;
        }
        static void Shoot(string name)
        {
            var screen=System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
            using var picture=new System.Drawing.Bitmap(screen.Width,screen.Height);
            using(var pen=System.Drawing.Graphics.FromImage(picture))pen.CopyFromScreen(screen.Location,System.Drawing.Point.Empty,screen.Size);
            picture.Save(Path.Combine(AppContext.BaseDirectory,name));
        }
    }
}
