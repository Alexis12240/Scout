using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Scout.Core;

internal static partial class Program
{
    /// <summary>A pinned page over the bar makes room for Scout and is back in its place when Scout leaves, in the real windows.</summary>
    static async Task RunPinnedPageChecks(Scout.MainWindow window)
    {
        var limit=TimeSpan.FromSeconds(20);
        async Task Until(Func<bool> ready,string what)
        {
            for(var end=DateTime.UtcNow+limit;!ready();await Task.Delay(50))if(DateTime.UtcNow>end)throw new TimeoutException(what);
        }
        var page=new WebWidgetDescriptor("probe-pinned","Prueba","https://scout-probe.invalid/","music",WebWidgetCatalog.DefaultUnloadAfterIdleSeconds,true);
        Call(window,"ShowScout");
        await Until(()=>window.IsVisible,"Scout on screen");
        await ((Task)Call(window,"ToggleWidgets")!).WaitAsync(limit);
        await Until(()=>Get(window,"widgetsPanel") is Scout.WidgetsPanel {IsOpen:true},"the widgets open");
        var panel=(Scout.WidgetsPanel)Get(window,"widgetsPanel")!;
        Call(window,"OnFocusGone",null,EventArgs.Empty);
        await Until(()=>!panel.IsOpen&&Get(window,"widgetsPanel") is null,"the widgets go");
        Check(window.IsVisible,"widgets: they do not stay in front of another application, and the bar is still there");
        Call(window,"OnFocusBack",null,EventArgs.Empty);
        var small=(Scout.WebWidgetWindow)Call(window,"WebWindowFor",page)!;
        try
        {
            small.Open(null,Brushes.Black,0);
            await Until(()=>small.IsVisible&&Get(small,"growth")! is 1.0,"the page opens");
            var focus=(Scout.Glass.FocusFade)Get(small,"focus")!;var frame=(Scout.WebWidgetFrame)Get(small,"frame")!;
            focus.Aim(0);
            await Until(()=>frame.Handle.Opacity==0.5,"the page steps back without focus");
            focus.Aim(1);
            await Until(()=>frame.Handle.Opacity==1,"and comes back with it");
            typeof(Scout.WebWidgetWindow).GetProperty("Pinned",Fields)!.SetValue(small,true);
            var bar=window.BarBounds;var start=window.PointToScreen(bar.TopLeft);
            Call(small,"MoveTo",start);
            Rect home=default;
            await Until(()=>{home=small.GlassBounds;return Math.Abs(home.Left-start.X)<40;},"the page is over the bar");
            var scout=new WindowInteropHelper(window).Handle;
            var browser=((Scout.WebWidgetPage)Get(small,"page")!).Handle;
            Check(Above(small.Handle,scout),"pinned: until Scout is used the page is in front");

            window.Activate();
            await Until(()=>window.IsActive,"Scout takes the focus");
            Call(window,"AskRoom");
            await Until(()=>small.Behind||small.GlassBounds.TopLeft!=home.TopLeft,"the page makes room");
            var bounds=new Rect(start,window.PointToScreen(bar.BottomRight));
            Check(small.Behind?small.GlassBounds==home&&Above(scout,small.Handle)&&Above(scout,browser)&&Above(browser,small.Handle):!Scout.BesideBar.Covers(small.GlassBounds,bounds),$"pinned: it is behind Scout with its browser, or beside the bar (behind: {small.Behind})");

            window.Hide();
            await Until(()=>!small.Behind&&!(bool)Get(small,"gliding")!,"the page comes back");
            Check(small.IsVisible&&small.Topmost&&small.GlassBounds==home,"pinned: with Scout gone it is in front, where the user had it");

            Call(window,"ShowScout");
            await Until(()=>window.IsVisible,"Scout is back");
            Call(small,"Escape");
            await Until(()=>!window.IsVisible,"Esc in the page takes Scout away");
            await Task.Delay(600);
            Check(small.IsVisible&&!small.Leaving&&small.Pinned,"pinned: Esc in it closes Scout and the page stays");
            Call(small,"Escape");await Task.Delay(400);
            Check(small.IsVisible&&!small.Leaving,"pinned: and with Scout gone Esc does not close it either");

            // Moved aside by hand here: the screen of the test may have no room at the sides.
            Call(window,"ShowScout");
            var aside=new Point(home.X+30,home.Y+60);
            typeof(Scout.WebWidgetWindow).GetProperty("Held",Fields)!.SetValue(small,true);
            small.StepAside(aside);
            await Until(()=>!(bool)Get(small,"gliding")!,"the page gets there");
            Check(Math.Abs(small.GlassBounds.X-aside.X)<=1&&Math.Abs(small.GlassBounds.Y-aside.Y)<=1,"pinned: it goes to the side it is given");
            window.Hide();
            await Until(()=>!(bool)Get(small,"gliding")!,"the page goes home");
            Check(small.GlassBounds==home&&!small.Held,"pinned: and it goes back when Scout leaves");
        }
        finally{small.Finish();if(window.IsVisible)window.Hide();}
    }

    static bool Above(IntPtr one,IntPtr other)
    {
        for(var next=GetTopWindow(IntPtr.Zero);next!=IntPtr.Zero;next=GetWindow(next,2)){if(next==one)return true;if(next==other)return false;}
        return false;
    }
    [DllImport("user32.dll")]static extern IntPtr GetTopWindow(IntPtr parent);
    [DllImport("user32.dll")]static extern IntPtr GetWindow(IntPtr window,uint which);
}
