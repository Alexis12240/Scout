using System.Windows;
using System.Windows.Controls;
using Scout.Core;

internal static partial class Program
{
    /// <summary>The pages of Scout and the widgets: how long the window stops when they open and while they stay open.</summary>
    static async Task RunSmoothPageChecks(Scout.MainWindow window,Func<string,Func<Task>,Task> part,Func<Func<bool>,string,Task> until)
    {
        var query=(TextBox)Get(window,"QueryBox")!;query.Clear();await Task.Delay(400);
        bool Shown()=>(bool)Get(window,"internalPageOpen")!;
        async Task Close(){Call(window,"CloseInternalPage",true);await until(()=>!Shown(),"back from the page");await Task.Delay(400);}
        for(int turn=1;turn<=2;turn++)
        {
            await part("settings "+turn,async()=>{Call(window,"Preferences");await until(Shown,"the settings");await Task.Delay(900);});
            foreach(var section in PreferenceSections.All)
            {
                await part($"settings {turn} {section}",async()=>{Call(Get(window,"activePreferences")!,"SelectSection",section,true);await Task.Delay(500);});
            }
            await part("settings close "+turn,Close);
        }
        await part("status",async()=>{Call(window,"ShowDiagnostics");await until(Shown,"the status");await Task.Delay(4000);});
        await Close();
        for(int turn=1;turn<=2;turn++)
        {
            await part("widgets "+turn,async()=>{_=((Task)Call(window,"ToggleWidgets")!).ContinueWith(done=>_=done.Exception);await until(()=>Get(window,"widgetsPanel") is not null,"the widgets");await Task.Delay(1200);});
            await part("widgets close "+turn,async()=>{_=((Task)Call(window,"ToggleWidgets")!).ContinueWith(done=>_=done.Exception);await Task.Delay(800);});
        }
        await part("menu",async()=>{Call(window,"ShowActions");await Task.Delay(700);});
        Call(Get(window,"actionPanel")!,"Close");await Task.Delay(300);
    }
}
