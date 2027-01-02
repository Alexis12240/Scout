using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Scout;
using Scout.Core;
internal static partial class Program
{
    /// <summary>What «vol» shows in the real window: the control and nothing that repeats it, however it is written.</summary>
    static async Task RunLevelChecks(MainWindow window)
    {
        if(!window.IsVisible)Call(window,"ShowScout");
        await Started(window);
        var box=(TextBox)Get(window,"QueryBox")!;var list=(ListBox)Get(window,"Results")!;var slider=(Slider)Get(window,"LevelSlider")!;
        var panel=(FrameworkElement)Get(window,"LevelPanel")!;var filters=(FrameworkElement)Get(window,"FilterHost")!;var nothing=(FrameworkElement)Get(window,"EmptyState")!;
        string[] Rows()=>list.Items.OfType<ResultItem>().Select(row=>row.Hit.Path).ToArray();
        async Task Write(string text)
        {
            box.Focus();box.Text=text;box.CaretIndex=text.Length;
            await Task.Delay(400);
            await ((Task)Call(window,"RefreshResults",false)!).WaitAsync(TimeSpan.FromSeconds(20));
            await Task.Delay(200);
        }
        void Press(UIElement at,Key key)=>at.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(at)!,Environment.TickCount,key){RoutedEvent=Keyboard.PreviewKeyDownEvent});

        await Write("vol");string[] clean=Rows();
        foreach(string text in new[]{"vol","vol|","volu","volumen","volumen 40","brillo","brillo 40","Sube el volumen de setenta","Sube el volumen al setenta","pon el brillo al cien por ciento"})
        {
            await Write(text);
            Check(panel.IsVisible&&!filters.IsVisible&&!nothing.IsVisible,"level: the control is shown, without filters and without «nothing found»: "+text);
            Check(!Rows().Any(path=>path.StartsWith(text.Contains("vol")?"cmd:volume-":"cmd:brightness-",StringComparison.Ordinal)||path=="cmd:scout-ntfs"),"level: no row repeats it: "+text);
            Check(list.SelectedItem is null,"level: nothing else is chosen: "+text);
        }
        await Write("vol|");Check(Rows().SequenceEqual(clean),"level: with a sign that slipped in the results are the same");

        // An order corrected by hand after dictating says what Enter will do.
        await Write("Sube el volumen al setenta");
        if(slider.IsEnabled)Check(((TextBlock)Get(window,"LevelHint")!).Text.Contains("70"),"level: the order says the level that Enter sets");

        // Enter is for the control: nothing is opened, and with a sound device the arrows move the level.
        await Write("volumen");Press(box,Key.Enter);await Task.Delay(200);
        Check(window.IsVisible&&panel.IsVisible&&box.Text=="volumen","level: Enter opens nothing else");
        if(slider.IsEnabled)
        {
            Check(slider.IsKeyboardFocusWithin,"level: Enter takes the keyboard to the slider");
            Press(slider,Key.Escape);Check(box.IsKeyboardFocusWithin&&window.IsVisible,"level: Esc goes back to the words");
        }
        else Console.WriteLine("  skipped: this machine has no sound device, so the slider cannot take the keyboard");
        if(list.Items.Count>0){Press(box,Key.Down);Check(list.SelectedIndex==0,"level: the results are one arrow down");}
        await Write("calculadora");Check(!panel.IsVisible,"level: any other search has no control");
        box.Clear();
    }
}
