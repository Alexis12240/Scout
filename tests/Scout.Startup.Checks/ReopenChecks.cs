using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Scout.Core;

internal static partial class Program
{
    /// <summary>Scout hidden for a while and asked for again: it has everything it draws with, and nothing else competes with the bar
    /// that comes out. And a button that is taken away by what it did does not stop the window.</summary>
    static async Task RunReopenChecks(Scout.MainWindow window)
    {
        var faults=new List<string>();
        void Check(bool right,string what){if(right)Program.Check(true,what);else{faults.Add(what);Console.WriteLine("FAIL "+what);}}
        async Task<bool> When(Func<bool> ready,int seconds=20){for(var end=DateTime.UtcNow.AddSeconds(seconds);DateTime.UtcNow<end;await Task.Delay(20))if(ready())return true;return ready();}
        if(!window.IsVisible)Call(window,"ShowScout");
        await Started(window);
        // Starting reads the settings of the test, which come without movement.
        object? motion=Application.Current.Resources["UseAnimations"];Application.Current.Resources["UseAnimations"]=true;
        var settings=(ScoutSettings)Get(window,"settings")!;bool semantic=settings.SemanticEnabled;settings.SemanticEnabled=false;
        ((TextBox)Get(window,"QueryBox")!).Clear();
        using var pace=new WindowPace(window.Dispatcher);
        using var self=Process.GetCurrentProcess();
        double InUse(){self.Refresh();return self.WorkingSet64/1048576.0;}
        async Task Show(string name)
        {
            await pace.Part(name,async()=>
            {
                var watch=Stopwatch.StartNew();Call(window,"ShowScout");
                await window.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.Loaded);
                Console.WriteLine($"INFO reopen {name}: on screen after {watch.ElapsedMilliseconds} ms");
                await Task.Delay(700);
            });
        }
        async Task Leave(){Call(window,"LeaveScout");await When(()=>!window.IsVisible);await Task.Delay(300);}
        try
        {
            await Leave();
            for(int i=0;i<3;i++){await Show("bar warm "+i);await Leave();}
            // What a search by meaning leaves in memory.
            var held=Enumerable.Range(0,24).Select(_=>{var piece=new byte[4<<20];Array.Fill(piece,(byte)1);return piece;}).ToArray();
            for(int i=0;i<3;i++)
            {
                double before=InUse();var paused=GC.GetTotalPauseDuration();
                var long_ago=DateTime.UtcNow.AddMinutes(-6-i);
                Set(window,"semanticLastUse",long_ago);Set(window,"backgroundSearchLastUse",long_ago);Set(window,"semanticBusy",false);
                Call(window,"ReleaseIdleModel");
                Check(await When(()=>Get(window,"idleCachesClearedFor")!.Equals(long_ago)),"reopen: what a search kept is let go of when Scout has been hidden for a while");
                await Task.Delay(400);
                double pause=(GC.GetTotalPauseDuration()-paused).TotalMilliseconds,after=InUse();
                Console.WriteLine($"INFO reopen rest {i}: in use {before:F0} to {after:F0} MB, stopped {pause:F0} ms");
                Check(after>before*.6,"reopen: hidden, Scout keeps what it draws with");
                await Show("bar after rest "+i);await Leave();
            }
            GC.KeepAlive(held);

            // The applications are looked at again once the bar is out, not while it comes.
            Set(window,"lastAppScan",DateTime.UtcNow.AddMinutes(-5));Set(window,"appsDirty",false);
            int frames=0,together=0;
            void OnFrame(object? s,EventArgs e){if(!window.IslandsInMotion)return;frames++;if((bool)Get(window,"refreshingApps")!)together++;}
            CompositionTarget.Rendering+=OnFrame;
            try{await Show("bar with old applications");}finally{CompositionTarget.Rendering-=OnFrame;}
            Check(frames>0&&together==0,$"reopen: the applications are not read while the bar comes out, {together} of {frames} frames");
            Check(await When(()=>DateTime.UtcNow-(DateTime)Get(window,"lastAppScan")!<TimeSpan.FromMinutes(1),40),"reopen: and they are read afterwards");

            // What is pressed disappears with its own click.
            foreach(string way in new[]{"taken out","taken out with its row","moved to another place"})
            {
                var button=new Button{Content="x",Width=80,Height=30};
                var row=new StackPanel{Children={button}};var other=new StackPanel();
                var stage=new Window{Width=300,Height=200,ShowActivated=false,ShowInTaskbar=false,Content=new StackPanel{Children={row,other}}};
                stage.Show();await Task.Delay(100);
                string failed="";
                try
                {
                    var press=typeof(Scout.MainWindow).Assembly.GetTypes().First(type=>type.Name=="LiquidPress");
                    press.GetMethod("Press",Fields|System.Reflection.BindingFlags.Static)!.Invoke(null,[button,new Point(5,5)]);
                    stage.UpdateLayout();
                    var glow=AdornerLayer.GetAdornerLayer(button)?.GetAdorners(button)?.FirstOrDefault();
                    if(way=="taken out")row.Children.Clear();
                    else if(way=="taken out with its row")((StackPanel)stage.Content).Children.Remove(row);
                    else{row.Children.Clear();other.Children.Add(button);}
                    stage.UpdateLayout();
                    glow?.GetDesiredTransform(Transform.Identity);
                    if(glow is null)failed="no light";
                }
                catch(Exception error){failed=(error.InnerException??error).ToString();}
                stage.Close();
                Check(failed.Length==0,"reopen: a pressed button is "+way+" without a fault "+failed);
            }
        }
        finally{settings.SemanticEnabled=semantic;Application.Current.Resources["UseAnimations"]=motion;window.Hide();}
        if(faults.Count>0)throw new Exception("reopen: "+string.Join(" | ",faults));
    }
}
