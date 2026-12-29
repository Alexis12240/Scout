using System.Diagnostics;
using Scout.Core;

internal static partial class Program
{
    /// <summary>What Estado says the window's memory is made of agrees with Windows, tells apart what Scout's code holds, and
    /// keeps the reading taken while Scout was hidden.</summary>
    static async Task RunWindowMemoryChecks(Scout.MainWindow window)
    {
        using var self=Process.GetCurrentProcess();
        static Scout.WindowMemory Settled(){GC.Collect();return Scout.WindowMemory.Read();}
        var before=Settled();self.Refresh();
        double windows=self.PrivateMemorySize64/1048576.0,said=before.Private/1048576.0;
        Check(Math.Abs(windows-said)<Math.Max(30,windows*.15),$"window memory: its own memory is the one Windows counts, {said:F0} and {windows:F0} MB");
        Check(before.Data>0&&before.Reserved>=0&&before.Rest>0&&before.Data+before.Reserved+before.Rest==before.Private,"window memory: its three parts add up to the whole");
        // In a method of its own: here, the array would stay referenced until the end of the test.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static Scout.WindowMemory Holding(){var held=new byte[96<<20];Array.Fill(held,(byte)1);var read=Settled();GC.KeepAlive(held);return read;}
        var with=Holding();double grown=(with.Data-before.Data)/1048576.0;
        Check(grown is >80 and <130,$"window memory: 96 MB held by the code show up as data, {grown:F0} MB");
        var without=Settled();
        Check((with.Data-without.Data)/1048576.0>80,"window memory: and they leave when they are let go of");

        if(window.IsVisible){Call(window,"LeaveScout");for(var end=DateTime.UtcNow.AddSeconds(20);window.IsVisible&&DateTime.UtcNow<end;)await Task.Delay(50);}
        var since=DateTime.Now;Call(window,"ReleaseIdleModel");
        Check(Get(window,"hiddenMemory") is Scout.WindowMemory hidden&&hidden.At>=since&&hidden.Private>0,"window memory: it is read while Scout is hidden");
        string report=(string)Call(window,"WindowMemoryReport")!;
        Check(report.Split('\n').Length==2&&!report.Contains('{'),"window memory: Estado tells both readings: "+report);
        Call(window,"ShowScout");await Task.Delay(300);var kept=Get(window,"hiddenMemory");Call(window,"ReleaseIdleModel");
        Check(window.IsVisible&&Equals(kept,Get(window,"hiddenMemory")),"window memory: with Scout open the hidden reading stays as it was");
        window.Hide();
    }
}
