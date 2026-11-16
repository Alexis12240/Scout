using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using Scout.Core;

namespace Scout;

internal sealed record SettingsFocusResult(string State,long Window=0,double X=0,double Y=0,double Width=0,double Height=0);

/// <summary>Isolated accessibility navigator. Only explicitly named navigation
/// links may be invoked. Toggle, selection and value patterns are never used.</summary>
internal static class SettingsFocusWorker
{
    internal static int? TryRun(string[] args)
    {
        if(args is not ["--settings-focus-worker"])return null;
        return Task.Run(async()=>
        {
            using var input=Console.OpenStandardInput();using var output=Console.OpenStandardOutput();
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(7));SettingsFocusResult result;
            try{var spec=await NtfsBrokerProtocol.ReadAsync<SettingsFocusSpec>(input,deadline.Token).ConfigureAwait(false);result=Locate(spec,deadline.Token);}
            catch(Exception error) when(error is ElementNotAvailableException or InvalidOperationException or ArgumentException or COMException or OperationCanceledException or IOException or System.Text.Json.JsonException){result=new("unavailable");}
            await NtfsBrokerProtocol.WriteAsync(output,result,CancellationToken.None).ConfigureAwait(false);return 0;
        }).GetAwaiter().GetResult();
    }
    internal static async Task<SettingsFocusResult> Find(SettingsFocusSpec spec)
    {
        // Owned Scout worker: Scout.exe helper with a 9 s deadline, killed in
        // finally, so inheriting Scout's directory cannot outlive an update.
        var start=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};start.ArgumentList.Add("--settings-focus-worker");
        using var process=Process.Start(start)??throw new IOException("No se pudo localizar el ajuste.");
        using var job=new ProcessResourceJob(384L*1024*1024,20);job.Assign(process);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(9));var stderr=process.StandardError.ReadToEndAsync();
        try
        {
            await NtfsBrokerProtocol.WriteAsync(process.StandardInput.BaseStream,spec,timeout.Token).ConfigureAwait(false);process.StandardInput.Close();
            var result=await NtfsBrokerProtocol.ReadAsync<SettingsFocusResult>(process.StandardOutput.BaseStream,timeout.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);return result;
        }
        catch(Exception error) when(error is IOException or OperationCanceledException){return new("unavailable");}
        finally{if(!process.HasExited){try{process.Kill(true);}catch(InvalidOperationException){}}await stderr.ConfigureAwait(false);}
    }
    static SettingsFocusResult Locate(SettingsFocusSpec spec,CancellationToken token)
    {
        if(spec.Ids.Length>16||spec.Labels.Length>24||spec.Ids.Concat(spec.Labels).Any(s=>s.Length>256))return new("invalid");
        var labels=spec.Labels.ToList();
        foreach(string id in spec.Ids)
        {
            var text=new StringBuilder(2048);
            if(SHLoadIndirectString("@{windows?ms-resource://Windows.UI.SettingsAppThreshold/SearchResources/"+id+"/Description}",text,(uint)text.Capacity,IntPtr.Zero)==0&&text.Length>0)labels.Add(text.ToString());
        }
        var wanted=labels.Select(Ranking.Normalize).Distinct().ToArray();
        var watch=Stopwatch.StartNew();IntPtr window=IntPtr.Zero;int navigation=0;
        while(watch.Elapsed<TimeSpan.FromSeconds(6))
        {
            token.ThrowIfCancellationRequested();window=FindSettingsWindow();
            if(window!=IntPtr.Zero)
            {
                var root=AutomationElement.FromHandle(window);
                var candidates=new List<(AutomationElement Element,int Score)>();
                var links=new List<AutomationElement>();
                var step=spec.Navigation is { } steps&&navigation<steps.Length?steps[navigation]:null;
                var cache=new CacheRequest();cache.TreeScope=TreeScope.Element;
                foreach(var property in new[]{AutomationElement.AutomationIdProperty,AutomationElement.NameProperty,AutomationElement.ControlTypeProperty,AutomationElement.IsOffscreenProperty,AutomationElement.IsTogglePatternAvailableProperty})cache.Add(property);
                using(cache.Activate())
                {
                    var all=root.FindAll(TreeScope.Descendants,Condition.TrueCondition);
                    for(int i=0;i<Math.Min(all.Count,3000);i++)
                    {
                        token.ThrowIfCancellationRequested();var element=all[i];string id=element.Cached.AutomationId,name=Ranking.Normalize(element.Cached.Name);var type=element.Cached.ControlType;
                        bool identity=spec.Ids.Any(w=>id.Equals(w,StringComparison.OrdinalIgnoreCase)||id.StartsWith(w+"_",StringComparison.OrdinalIgnoreCase));
                        bool label=wanted.Any(w=>name==w||name.StartsWith(w+":",StringComparison.Ordinal));
                        bool role=spec.Role switch{"slider"=>type==ControlType.Slider,"combo"=>type==ControlType.ComboBox,"toggle"=>(bool)element.GetCachedPropertyValue(AutomationElement.IsTogglePatternAvailableProperty),_=>true};
                        if(identity||label&&role)candidates.Add((element,(identity?100:60)+(role?20:0)+(element.Cached.IsOffscreen?0:5)));
                        if(step is not null&&(type==ControlType.Button||type==ControlType.Hyperlink)&&!(bool)element.GetCachedPropertyValue(AutomationElement.IsTogglePatternAvailableProperty)
                            &&(step.Ids.Any(w=>id.Equals(w,StringComparison.OrdinalIgnoreCase))||step.Labels.Any(w=>name==Ranking.Normalize(w))))links.Add(element);
                    }
                }
                var ranked=candidates.OrderByDescending(c=>c.Score).Take(2).ToArray();
                if(ranked.Length>1&&ranked[0].Score==ranked[1].Score){if(token.WaitHandle.WaitOne(250))token.ThrowIfCancellationRequested();continue;}
                if(ranked.Length>0)
                {
                    var selected=ranked[0].Element;
                    if(selected.TryGetCurrentPattern(VirtualizedItemPattern.Pattern,out var virtualItem))((VirtualizedItemPattern)virtualItem).Realize();
                    if(selected.Current.IsOffscreen&&selected.TryGetCurrentPattern(ScrollItemPattern.Pattern,out var scroll))((ScrollItemPattern)scroll).ScrollIntoView();
                    if(token.WaitHandle.WaitOne(100))token.ThrowIfCancellationRequested();
                    var bounds=RowBounds(selected,root);
                    if(!selected.Current.IsOffscreen&&!bounds.IsEmpty&&bounds.Width>1&&bounds.Height>1)return new("found",window.ToInt64(),bounds.X,bounds.Y,bounds.Width,bounds.Height);
                }
                else if(links.Count==1&&GetForegroundWindow()==window&&links[0].TryGetCurrentPattern(InvokePattern.Pattern,out var invoke))
                {
                    // This is a catalogued page link, never Edit, a radio button,
                    // an expandable value selector, or the setting itself.
                    ((InvokePattern)invoke).Invoke();navigation++;
                }
            }
            if(token.WaitHandle.WaitOne(250))token.ThrowIfCancellationRequested();
        }
        return new("not-found",window.ToInt64());
    }
    static System.Windows.Rect RowBounds(AutomationElement selected,AutomationElement root)
    {
        var control=selected.Current.BoundingRectangle;
        var best=control;var parent=selected;double maxHeight=Math.Max(100,Math.Min(180,control.Height+60));
        for(int depth=0;depth<7;depth++)
        {
            parent=TreeWalker.RawViewWalker.GetParent(parent);
            if(parent is null||parent.Equals(root))break;
            var bounds=parent.Current.BoundingRectangle;
            if(bounds.IsEmpty)continue;
            if(bounds.Height>maxHeight)break;
            if(bounds.Height<control.Height||!bounds.Contains(control))continue;
            if(bounds.Width>best.Width+8)best=bounds;
        }
        return best;
    }
    internal static IntPtr FindSettingsWindow()
    {
        var pids=new HashSet<int>();
        foreach(var process in Process.GetProcessesByName("SystemSettings"))
        {
            using(process)
            {try{if(string.Equals(process.MainModule?.FileName,System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"ImmersiveControlPanel","SystemSettings.exe"),StringComparison.OrdinalIgnoreCase))pids.Add(process.Id);}catch(System.ComponentModel.Win32Exception){}}
        }
        IntPtr found=IntPtr.Zero;
        EnumWindows((window,_)=>
        {
            if(!IsWindowVisible(window))return true;
            GetWindowThreadProcessId(window,out uint pid);bool match=pids.Contains((int)pid);
            var kind=new StringBuilder(128);GetClassName(window,kind,kind.Capacity);
            if(!match&&kind.ToString()=="ApplicationFrameWindow")EnumChildWindows(window,(child,_)=>{GetWindowThreadProcessId(child,out uint childPid);if(pids.Contains((int)childPid))match=true;return !match;},IntPtr.Zero);
            if(match)found=window;return !match;
        },IntPtr.Zero);return found;
    }
    delegate bool WindowCallback(IntPtr window,IntPtr state);
    [DllImport("user32.dll")]static extern bool EnumWindows(WindowCallback callback,IntPtr state);
    [DllImport("user32.dll")]static extern bool EnumChildWindows(IntPtr parent,WindowCallback callback,IntPtr state);
    [DllImport("user32.dll")]static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")]static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr window,out uint pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int GetClassName(IntPtr window,StringBuilder text,int count);
    [DllImport("shlwapi.dll",CharSet=CharSet.Unicode)]static extern int SHLoadIndirectString(string source,StringBuilder target,uint count,IntPtr reserved);
}
