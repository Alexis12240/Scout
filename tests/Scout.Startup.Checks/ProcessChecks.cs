using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using Microsoft.Web.WebView2.Wpf;

internal static partial class Program
{
    /// <summary>What Task Manager shows under Scout: with nothing open, with a page, with a saved page in the preview, and after closing them.</summary>
    static async Task RunProcessChecks(Scout.MainWindow window,string root)
    {
        var limit=TimeSpan.FromSeconds(40);
        async Task<string[]> Under()
        {
            var start=new ProcessStartInfo("powershell.exe"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true};
            foreach(string part in new[]{"-NoProfile","-Command","ConvertTo-Json -Compress @(Get-CimInstance Win32_Process | Select-Object ProcessId,ParentProcessId,Name,CommandLine)"})start.ArgumentList.Add(part);
            using var ask=Process.Start(start)!;
            var text=ask.StandardOutput.ReadToEndAsync();
            await ask.WaitForExitAsync();
            var all=JsonDocument.Parse(await text).RootElement.EnumerateArray().Select(p=>(Id:p.GetProperty("ProcessId").GetInt32(),Parent:p.GetProperty("ParentProcessId").GetInt32(),Name:p.GetProperty("Name").GetString()!,Line:p.GetProperty("CommandLine").GetString()??"")).ToArray();
            var family=new HashSet<int>{Environment.ProcessId};
            for(int before=0;before!=family.Count;){before=family.Count;foreach(var one in all)if(family.Contains(one.Parent))family.Add(one.Id);}
            return all.Where(p=>p.Id!=Environment.ProcessId&&p.Id!=ask.Id&&family.Contains(p.Id)&&p.Name!="conhost.exe")
                .Select(p=>p.Name+(Regex.Match(p.Line,"--type=([a-z-]+)(?:.*--utility-sub-type=([\\w.]+))?") is {Success:true} type?" "+type.Groups[1].Value+(type.Groups[2].Success?" "+type.Groups[2].Value:""):"")).Order().ToArray();
        }
        void Say(string when,string[] found)=>Console.WriteLine($"PROCESSES {when}: {found.Length}{string.Concat(found.Select(name=>"\n  "+name))}");
        static bool Web(string name)=>name.StartsWith("msedgewebview2",StringComparison.OrdinalIgnoreCase);
        async Task<string[]> Closed(string what)
        {
            var watch=Stopwatch.StartNew();string[] now;
            while((now=await Under()).Any(Web)&&watch.Elapsed<limit)await Task.Delay(500);
            Say($"{what} ({watch.Elapsed.TotalSeconds:0} s)",now);
            return now;
        }

        window.Show();await Task.Delay(1000);
        var idle=await Under();Say("nothing open",idle);
        Check(!idle.Any(Web),"no browser runs until a page is opened");

        var tabs=(Dictionary<string,WebView2>)Get(window,"webTabs")!;
        await ((Task)Call(window,"Navigate","https://scout-probe.invalid/","WebProfile",null,false,"probe")!).WaitAsync(limit);
        await Task.Delay(2000);
        var one=await Under();Say("a page",one);
        Check(one.Any(Web),"a page brings its browser");
        await ((Task)Call(window,"Navigate","https://scout-other.invalid/","WebProfile",null,false,"other")!).WaitAsync(limit);
        await Task.Delay(2000);
        var two=await Under();Say("two pages",two);
        Check(two.Count(name=>name=="msedgewebview2.exe")==1,"two pages share one browser");
        Call(window,"ReturnToLauncher");
        foreach(string id in tabs.Keys.ToArray())Call(window,"CloseLargeTab",id,true);
        Check(!(await Closed("pages closed")).Any(Web),"with no page left, the whole browser goes away");

        string page=Path.Combine(root,"guardada.html");File.WriteAllText(page,"<title>Guardada</title><p>Hola</p>");
        var preview=new Scout.HtmlPreview();
        var host=new Window{Width=400,Height=300,ShowInTaskbar=false,Content=preview};
        host.Show();
        await preview.LoadAsync(page,Path.Combine(root,"PageProfile")).WaitAsync(limit);
        await Task.Delay(2000);
        Say("a saved page in the preview",await Under());
        preview.Dispose();host.Close();
        Check(!(await Closed("preview closed")).Any(Web),"closing the preview closes its browser");
    }
}
