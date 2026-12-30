using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using Scout.Core;
namespace Scout;

/// <summary>What the window tells <see cref="PerformanceLog"/>. Only fixed words and numbers: never what was written, said or opened.</summary>
public partial class MainWindow
{
    long hiddenAt=Stopwatch.GetTimestamp();
    bool openedOnce;

    /// <summary>From the key until the first picture. Already in sight, it is not an opening.</summary>
    void MeasureOpening(double windowMs,double paintMs)
    {
        PerformanceLog.Add("open",openedOnce?"again":"first",paintMs,SemanticPower.OnBattery()==true?"battery":"plugged",
            ("window",windowMs),("away",Stopwatch.GetElapsedTime(hiddenAt).TotalSeconds),("since-start",startupClock.Elapsed.TotalSeconds));
        openedOnce=true;
    }

    void MeasureHiding()
    {
        hiddenAt=Stopwatch.GetTimestamp();
        MeasureFrames();
        PerformanceSampler.Look(visible:false);
    }

    /// <summary>How the frames went since the last time, by what was on screen and what was being done.</summary>
    void MeasureFrames()
    {
        if(!PerformanceLog.On)return;
        foreach(var line in Frames.Since())
            PerformanceLog.Add("frames",line.Name.Replace(" + ","-"),null,null,("hz",Frames.Hz),("seconds",line.Seconds),("fps",line.Frames/Math.Max(.001,line.Seconds)),
                ("p95",line.MostMs),("worst",line.WorstMs),("missed",line.Missed),("late",line.Late),("stumbles",line.Stumbles));
    }

    void MeasureReady()=>PerformanceLog.Add("ready",startedHidden?"hidden":"shown",startupClock.Elapsed.TotalMilliseconds,null,
        ("loaded",firstLoadedMs),("index",indexOpenMs),("apps",appsReadyMs),("files",indexCount),("programs",apps.Count),
        ("meaning",settings.SemanticEnabled?1:0),("called",settings.WakeWordEnabled?1:0),("hold",settings.HoldWindowsToTalk?1:0));

    /// <summary>The capsule that listens: when it was really drawn, and whether it can be seen where it should be.</summary>
    static void MeasureTalk(TalkCapsule capsule)
    {
        if(!PerformanceLog.On)return;
        long asked=Stopwatch.GetTimestamp();
        capsule.ContentRendered+=(_,_)=>PerformanceLog.Add("talk","drawn",Stopwatch.GetElapsedTime(asked).TotalMilliseconds);
        capsule.Finished+=()=>PerformanceLog.Add("talk","gone",Stopwatch.GetElapsedTime(asked).TotalMilliseconds);
        Look().Observe("measure-talk");

        async Task Look()
        {
            // Grown and still.
            await Task.Delay(600);
            var handle=new WindowInteropHelper(capsule).Handle;
            if(handle==IntPtr.Zero||capsule.Leaving)return;
            bool placed=GetWindowRect(handle,out var place);
            var middle=new ScreenPoint{X=(place.Left+place.Right)/2,Y=(place.Top+place.Bottom)/2};
            bool onScreen=placed&&System.Windows.Forms.Screen.AllScreens.Any(screen=>screen.Bounds.Contains(middle.X,middle.Y));
            _=DwmGetWindowAttribute(handle,14,out int cloaked,sizeof(int));
            bool shown=Native.IsWindowVisible(handle),front=onScreen&&GetAncestor(WindowFromPoint(middle),2)==handle;
            double opacity=(capsule.Content as UIElement)?.Opacity??0;
            PerformanceLog.Add("talk","look",Stopwatch.GetElapsedTime(asked).TotalMilliseconds,shown&&onScreen&&cloaked==0&&opacity>.5?"in-sight":"not-in-sight",
                ("shown",shown?1:0),("on-screen",onScreen?1:0),("cloaked",cloaked),("front",front?1:0),("opacity",opacity));
        }
    }

    // --- Handing it over

    /// <summary>One file in Downloads with everything measured, shown in its folder.</summary>
    async Task SavePerformanceLog()
    {
        string data=ScoutSettings.DataDirectory;
        MeasureFrames();
        try
        {
            string zip=await Task.Run(()=>
            {
                PerformanceSampler.Now();
                string target=Path.Combine(DownloadsFolder(),$"Scout-registro-{DateTime.Now:yyyy-MM-dd-HHmm}.zip");
                PerformanceLog.Flush();
                PerformanceLog.Export(data,target,PerformanceLog.Summary(PerformanceLog.Events(data)));
                return target;
            });
            if(exiting)return;
            NotifyOffer(UiText.Get(UiStrings.LogSaved),UiStrings.LogShow,()=>OffWindow.OpenAside(()=>Launcher.Reveal(zip),"measure-show"));
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){FailureLog.RecordTolerated(error,"measure-save");NotifyFailure(PlainError.Text(error,UiText.Language),()=>SavePerformanceLog().Observe("measure-save"));}
    }

    static string DownloadsFolder()
    {
        string usual=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
        try
        {
            using var folders=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
            if(folders?.GetValue("{374DE290-123F-4565-9164-39C4925E467B}") is string moved&&Directory.Exists(moved))return moved;
        }
        catch(Exception error) when(error is System.Security.SecurityException or UnauthorizedAccessException or IOException){}
        return Directory.Exists(usual)?usual:Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    }

    [StructLayout(LayoutKind.Sequential)]struct ScreenPoint{public int X,Y;}
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll")]static extern IntPtr WindowFromPoint(ScreenPoint point);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll")]static extern IntPtr GetAncestor(IntPtr window,uint which);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("dwmapi.dll")]static extern int DwmGetWindowAttribute(IntPtr window,int attribute,out int value,int size);
}
