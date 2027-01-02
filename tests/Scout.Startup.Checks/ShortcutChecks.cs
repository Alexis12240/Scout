using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Scout.Core;

internal static partial class Program
{
    [DllImport("user32.dll")]static extern bool GetKeyboardState(byte[] keys);
    [DllImport("user32.dll")]static extern bool SetKeyboardState(byte[] keys);

    /// <summary>The Windows key brings Scout through a key that Windows delivers. Listening holds Esc for a while, and letting
    /// go of it left the Windows key without an answer until Scout was opened again.</summary>
    static async Task RunWindowsKeyChecks(Scout.MainWindow window)
    {
        var settings=(ScoutSettings)Get(window,"settings")!;
        bool kept=settings.UseWindowsKey;
        var hotkeys=Get(window,"hotkeys")!;
        async Task<bool> Tap()
        {
            window.Hide();
            ((Scout.WindowsKey)Get(window,"windowsKey")!).HandleTap();
            for(var end=DateTime.UtcNow.AddSeconds(3);DateTime.UtcNow<end&&!window.IsVisible;)await Task.Delay(20);
            return window.IsVisible;
        }
        try
        {
            Call(window,"ShowScout"); // The keys belong to the window, which exists once it has been shown.
            settings.UseWindowsKey=true;Call(window,"ApplyWindowsKey");
            Check(await Tap(),"the Windows key brings Scout");
            for(int turn=1;turn<=2;turn++)
            {
                Call(hotkeys,"HoldEscape",true);
                Check(await Tap(),$"the Windows key brings Scout while it listens ({turn})");
                Call(hotkeys,"HoldEscape",false);
                Check(await Tap(),$"the Windows key brings Scout after it has listened ({turn})");
            }
            // Scout busy: whoever sees nothing taps again, and the second tap must not hide what the first one opened.
            window.Hide();
            var key=(Scout.WindowsKey)Get(window,"windowsKey")!;key.HandleTap();key.HandleTap();
            await Task.Delay(700);
            Check(window.IsVisible&&(int)Get(window,"leaving")! ==0,"two taps while Scout is busy leave it open");
            key.HandleTap();
            for(var end=DateTime.UtcNow.AddSeconds(3);DateTime.UtcNow<end&&window.IsVisible;)await Task.Delay(20);
            Check(!window.IsVisible,"and a tap with Scout in sight still hides it");
        }
        finally{settings.UseWindowsKey=kept;Call(window,"ApplyWindowsKey");window.Hide();}
    }

    /// <summary>Every shortcut that Scout writes somewhere, pressed with the keyboard in each place where the user can have it.</summary>
    static async Task RunShortcutChecks(Scout.MainWindow window)
    {
        await RunWindowsKeyChecks(window);
        var folder=Directory.CreateTempSubdirectory("scout-keys-");
        string file=Path.Combine(folder.FullName,"nota.txt");
        File.WriteAllText(file,"una nota");
        var failures=new List<string>();
        // Where Scout was, so that a failure says why.
        string Now()=>$"visible {window.IsVisible}, active {window.IsActive}, small {Get(window,"compact")}, page {Get(window,"internalPageOpen")}, web {Get(window,"webVisible")}, big {Get(window,"previewOpen")}, document {Get(window,"preview") is not null}, menu {(Get(window,"actionPanel") as Scout.ActionPanel)?.IsOpen}, keyboard on {Keyboard.FocusedElement?.GetType().Name} {(Keyboard.FocusedElement as FrameworkElement)?.Name}, chosen {((Get(window,"Results") as ListBox)?.SelectedItem as Scout.ResultItem)?.Hit.Path}, of {(Get(window,"Results") as ListBox)?.Items.Count}";
        void Expect(bool good,string what){if(!good)what+=$" [{Now()}]";Console.WriteLine((good?"  ok: ":"  FAILS: ")+what);if(!good)failures.Add(what);}
        async Task<bool> When(Func<bool> ready){for(var end=DateTime.UtcNow.AddSeconds(5);DateTime.UtcNow<end;await Task.Delay(20))if(ready())return true;return ready();}

        // As the keyboard does it: WPF reads which keys are held from the state of the thread.
        bool Press(Key key,params Key[] held)
        {
            var before=new byte[256];GetKeyboardState(before);
            var now=(byte[])before.Clone();
            foreach(var one in held)
            {
                now[KeyInterop.VirtualKeyFromKey(one)]=0x80;
                now[one==Key.LeftCtrl?0x11:0x10]=0x80;
            }
            SetKeyboardState(now);
            try
            {
                if(held.Length>0&&Keyboard.Modifiers==ModifierKeys.None)throw new InvalidOperationException("the keys that are held are not seen");
                var at=Keyboard.FocusedElement as UIElement??window;
                var pressed=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(at)??PresentationSource.FromVisual(window)!,Environment.TickCount,key){RoutedEvent=Keyboard.PreviewKeyDownEvent};
                at.RaiseEvent(pressed);
                return pressed.Handled;
            }
            finally{SetKeyboardState(before);}
        }
        var settings=(ScoutSettings)Get(window,"settings")!;
        var query=(TextBox)Get(window,"QueryBox")!;
        var list=(ListBox)Get(window,"Results")!;
        var actions=(Button)Get(window,"ActionsButton")!;
        bool Big()=>(bool)Get(window,"previewOpen")!;
        // The page with the details is the only big one without a document.
        bool Details()=>Big()&&Get(window,"preview") is null;
        var note=new Hit("nota.txt",file,"","",HitKinds.File);
        void Choose(Hit hit)
        {
            var items=new List<Scout.ResultItem>{new(hit,ResultGroups.Documents)};
            list.ItemsSource=items;list.SelectedItem=items[0];
        }
        async Task Clean()
        {
            (Get(window,"actionPanel") as Scout.ActionPanel)?.Close();
            if((bool)Get(window,"internalPageOpen")!)Call(window,"CloseInternalPage");
            if(Big())Call(window,"ClosePreview");
            await Task.Delay(60);
            // A search that was still on its way would come in the middle of a check.
            ((System.Windows.Threading.DispatcherTimer)Get(window,"searchTimer")!).Stop();
            Call(window,"InvalidateSearch");
            Choose(note);
        }
        Task Open()=>(Task)Call(window,"OpenPreview",note,"keys\n"+file,null)!;

        bool compact=settings.CompactLauncher;
        settings.CompactLauncher=false;
        Call(window,"ShowScout");
        await When(()=>window.IsVisible&&window.IsActive);
        Call(window,"UpdateLauncherLayout");
        await Task.Delay(400);
        string written=query.Text;
        try
        {
            // The list is alive, and Scout searches again by itself, more so just after it opens: with the path of the note written,
            // every one of those searches finds the note, instead of leaving in its place something without information.
            query.Text=file;
            if(!await When(()=>(list.SelectedItem as Scout.ResultItem)?.Hit.Path==file))throw new InvalidOperationException("Scout does not find the note by its path ["+Now()+"]");
            var places=new (string Name,Func<Task> Go)[]
            {
                ("in the bar",()=>{query.Focus();return Task.CompletedTask;}),
                ("on a result",async()=>{list.UpdateLayout();await Task.Delay(30);(list.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem)?.Focus();}),
                ("on a button of the footer",()=>{actions.Focus();return Task.CompletedTask;}),
                ("in the big preview",async()=>await Open()),
            };
            foreach(var (name,go) in places)
            {
                await Clean();await go();
                string at=Now();
                bool taken=Press(Key.I,Key.LeftCtrl);string then=Now();
                bool told=await When(Details);
                Expect(told,$"Ctrl I opens the information, with the keyboard {name}{(told?"":$" (taken {taken}; before {at}; after {then})")}");
                if(Details()){Press(Key.I,Key.LeftCtrl);Expect(await When(()=>!Details()),$"and Ctrl I again leaves it, {name}");}

                await Clean();await go();
                Press(Key.K,Key.LeftCtrl);
                bool opened=await When(()=>Get(window,"actionPanel") is Scout.ActionPanel {IsOpen:true});
                Expect(opened,$"Ctrl K opens the actions, {name}");
                if(opened)
                {
                    await Task.Delay(120);
                    Press(Key.I,Key.LeftCtrl);
                    Expect(await When(Details),$"and Ctrl I works in them, {name}");

                    // Pressed before the menu has taken the keyboard.
                    await Clean();await go();
                    Press(Key.K,Key.LeftCtrl);
                    await When(()=>Get(window,"actionPanel") is Scout.ActionPanel {IsOpen:true});
                    query.Focus();
                    Press(Key.I,Key.LeftCtrl);
                    Expect(await When(Details),$"also right after opening them, {name}");
                }

                await Clean();await go();
                await Scout.SharedClipboard.SetText("antes");
                // Setting the clipboard takes a moment, and the list is still alive: what counts is the result chosen when the keys are pressed.
                string chosen=Big()?file:((Scout.ResultItem)list.SelectedItem).Hit.Path;
                Press(Key.C,Key.LeftCtrl,Key.LeftShift);
                // Asked for calmly: whoever reads the clipboard keeps the others out of it.
                string? copied=null;
                for(int turn=0;turn<20&&copied!=chosen;turn++){await Task.Delay(200);copied=await Scout.SharedClipboard.OnlyText();}
                Expect(copied==chosen,$"Ctrl Shift C copies the path of the chosen result, {name} ({copied}, chosen {chosen})");

                await Clean();await go();
                Press(Key.OemComma,Key.LeftCtrl);
                Expect(await When(()=>(bool)Get(window,"internalPageOpen")!),$"Ctrl , opens Settings, {name}");

                await Clean();await go();
                Press(Key.G,Key.LeftCtrl);
                Expect(await When(()=>Get(window,"widgetsPanel") is not null),$"Ctrl G opens the widgets, {name}");
                Press(Key.G,Key.LeftCtrl);
                await When(()=>Get(window,"widgetsPanel") is null);
            }

            await Clean();await Open();
            Press(Key.Space,Key.LeftCtrl);
            Expect(await When(()=>!Big()),"Ctrl Space, which opens the preview, also leaves it");

            // The player has its own key, and the old ones are free again.
            await Clean();query.Focus();
            var player=(Scout.Glass.NowPlayingBar)Get(window,"NowPlayingStrip")!;
            bool playerShown=player.IsExpanded;
            Expect(!Press(Key.F4)&&!Press(Key.F4,Key.LeftShift),"F4 and Shift F4 are nobody's until the user chooses them");
            await Task.Delay(200);
            Expect(player.IsExpanded==playerShown&&Get(window,"widgetsPanel") is null,"and they do nothing");
            // Without music there is nothing to show, so the island is opened first and the key takes it away.
            player.SetExpanded(true);
            Expect(Press(Key.R,Key.LeftCtrl)&&await When(()=>!player.IsExpanded),"Ctrl R takes the player away");

            // The keys that the user chose answer at once, and the ones from before do not.
            var kept=settings.Shortcuts;
            try
            {
                settings.Shortcuts=[new(ShortcutMap.Widgets,Hotkeys.Control,'E'),new(ShortcutMap.CopyPath,Hotkeys.Control,'D'),new(ShortcutMap.CommandPrefix+"timer",Hotkeys.Control,'T')];
                Call(window,"ApplyShortcuts");
                Press(Key.G,Key.LeftCtrl);await Task.Delay(200);
                Expect(Get(window,"widgetsPanel") is null,"with other keys chosen, Ctrl G no longer opens the widgets");
                Press(Key.E,Key.LeftCtrl);
                Expect(await When(()=>Get(window,"widgetsPanel") is not null),"and the chosen ones do");
                Press(Key.E,Key.LeftCtrl);await When(()=>Get(window,"widgetsPanel") is null);
                Expect(((Button)Get(window,"WidgetsButton")!).ToolTip?.ToString()?.Contains("Ctrl E")==true,"the button of the widgets says the new keys");
                await Clean();await Scout.SharedClipboard.SetText("antes");
                Press(Key.D,Key.LeftCtrl);string? now=null;
                for(int turn=0;turn<20&&now!=file;turn++){await Task.Delay(200);now=await Scout.SharedClipboard.OnlyText();}
                Expect(now==file,$"an action of a result answers to its new keys ({now})");
                await Clean();query.Focus();Press(Key.T,Key.LeftCtrl);
                Expect(await When(()=>query.Text.EndsWith(' ')&&query.Text.Length>5),$"a command of the user runs ({query.Text})");
                query.Text=file;

                // From another program: Scout comes with what was asked for.
                await Clean();window.Hide();
                await (Task)Call(window,"RunShortcut",ShortcutMap.Widgets)!;
                Expect(await When(()=>window.IsVisible&&Get(window,"widgetsPanel") is not null),"from another program, the shortcut brings Scout with the widgets");
                Press(Key.E,Key.LeftCtrl);await When(()=>Get(window,"widgetsPanel") is null);
            }
            finally{settings.Shortcuts=kept;Call(window,"ApplyShortcuts");query.Text=file;}

            await Clean();query.Focus();Call(window,"ShowKeyHints");window.UpdateLayout();
            var hints=(Canvas)Get(window,"keyHints")!;var bar=(FrameworkElement)Get(window,"HeaderDragRegion")!;
            string[] said=hints.Children.OfType<Border>().Select(cap=>((TextBlock)cap.Child).Text).ToArray();
            Expect(hints.IsVisible&&said.Contains("G")&&said.Contains("R")&&said.Contains(",")&&said.Contains("Esc"),$"with Control held, each icon says its key ({string.Join(" · ",said)})");
            var places2=hints.Children.OfType<Border>().Select(cap=>new Rect(cap.TranslatePoint(default,bar),cap.RenderSize)).ToArray();
            Expect(places2.All(one=>new Rect(bar.RenderSize).Contains(one))&&places2.Zip(places2.Skip(1)).All(two=>two.First.Right<=two.Second.Left),$"and the keys fit in the bar without touching ({bar.RenderSize}: {string.Join("; ",places2)})");
            await Task.Delay(400);
            var stage=(FrameworkElement)Get(window,"Stage")!;
            var picture=new System.Windows.Media.Imaging.RenderTargetBitmap((int)(stage.ActualWidth*2),(int)(stage.ActualHeight*2),192,192,System.Windows.Media.PixelFormats.Pbgra32);
            var behind=new System.Windows.Media.DrawingVisual();
            using(var draw=behind.RenderOpen())draw.DrawRectangle(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(52,64,86)),null,new Rect(stage.RenderSize));
            picture.Render(behind);picture.Render(stage);
            var png=new System.Windows.Media.Imaging.PngBitmapEncoder();png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(picture));
            using(var drawn=File.Create(Path.Combine(AppContext.BaseDirectory,"keys-bar.png")))png.Save(drawn);
            Press(Key.I,Key.LeftCtrl);
            Expect(!hints.IsVisible,"another key takes them away");

            // What a result does not have is said, instead of nothing happening.
            await Clean();Choose(new Hit("12","12","","",HitKinds.Calculator));query.Focus();
            Expect(Press(Key.I,Key.LeftCtrl)&&!Big(),"Ctrl I on a sum answers that it has no information");
            await Clean();list.SelectedItem=null;query.Focus();
            Expect(Press(Key.I,Key.LeftCtrl)&&!Big(),"and with nothing chosen it asks for a result");

            await Clean();await Open();
            Expect(((Button)Get(window,"OpenButton")!).Visibility!=Visibility.Visible,"the footer does not promise Enter over the big preview, where it opens nothing");
            Expect(new[]{"Mayús+F8","Shift+F8"}.Any(Scout.UiText.Get(UiStrings.SettingsLiquidRefractionCaptureNote).Contains),"Settings names the keys that pause for the Snipping Tool");
        }
        finally
        {
            await Clean();
            query.Text=written;
            settings.CompactLauncher=compact;
            window.Hide();
            try{folder.Delete(true);}catch(IOException){}
        }
        if(failures.Count>0)throw new InvalidOperationException("Shortcuts that do not answer:\n  "+string.Join("\n  ",failures));
        Check(true,"every announced shortcut answers wherever the keyboard is");
    }
}
