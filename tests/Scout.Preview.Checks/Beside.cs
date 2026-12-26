using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Scout;
using Scout.Core;

internal static partial class Program
{
    /// <summary>The real window: the document at the side of the list, big, and back one step each time.</summary>
    static async Task Beside(string root)
    {
        const BindingFlags any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        string library = Directory.CreateDirectory(Path.Combine(root, "vistas")).FullName;
        string word = Path.Combine(library, "Reporte zafiro.docx"), text = Path.Combine(library, "Notas zafiro.txt");
        WriteWord(word);
        File.WriteAllLines(text, Enumerable.Range(1, 120).Select(i => $"Línea {i}: {(i % 9 == 4 ? "el zafiro quedó en su lugar" : "sin novedad en el turno")}."));
        new ScoutSettings { Roots = [library], UILanguage = "es-MX", SemanticEnabled = false, StartWithWindows = false, UseWindowsKey = false, UseBackdrop = false, UseAnimations = false, CompactLauncher = false }.Save();

        var window = new MainWindow { ManualInitialization = true, ShowInTaskbar = false, Left = -25000, Top = -25000 };
        object? Get(string name) => typeof(MainWindow).GetField(name, any)!.GetValue(window);
        async Task Ask(string name) { if (typeof(MainWindow).GetMethod(name, any)!.Invoke(window, null) is Task running) await running.WaitAsync(TimeSpan.FromSeconds(20)); await Settle(); }
        async Task Until(Func<bool> done) { for (int i = 0; i < 100 && !done(); i++) await Task.Delay(100); await Settle(); }
        try
        {
            ((System.Windows.Forms.NotifyIcon)Get("tray")!).Visible = false;
            window.Show();
            // As wide as it comes, whatever the screen of the machine.
            window.Width = 730;
            await Ask("InitializeIndex");
            await ((IndexStore)Get("store")!).UpdatePathsAsync([word, text], [library]);
            window.QueryBox.Text = "zafiro";
            ((DispatcherTimer)Get("searchTimer")!).Stop();
            await ((Task)typeof(MainWindow).GetMethod("RefreshResults", any)!.Invoke(window, [false])!).WaitAsync(TimeSpan.FromSeconds(20));
            await Settle();
            var found = window.Results.Items.OfType<ResultItem>().Where(r => r.Hit.Kind == HitKinds.File).ToList();
            Check(found.Count == 2, "Beside: the two files are in the list, " + string.Join("|", found.Select(f => f.Title)));

            PreviewView? Shown() => window.PreviewHost.Children.OfType<PreviewView>().FirstOrDefault();
            string Reading() => ((TextBlock)Shown()!.FindName("Heading")).ToolTip as string ?? "";
            window.Results.SelectedItem = found.Single(f => f.Hit.Path == word);
            window.QueryBox.Focus();
            await Ask("ToggleBesidePreview");
            await Task.Delay(500);
            await Settle();
            var first = Shown();
            double list = window.LauncherPanel.ActualWidth, document = window.PreviewHost.ActualWidth + window.PreviewHost.Margin.Right;
            Check(first is { Beside: true } && window.LauncherPanel.IsVisible && !(bool)Get("previewOpen")!, "Beside: the document is shown without hiding the list");
            Check(Math.Abs(document / (list + document) - 0.45) < 0.01 && window.PreviewHost.ActualWidth > 290, $"Beside: 55 % for the results and 45 % for the document, {list:0} and {document:0}");
            Check(!((UIElement)first!.FindName("ToolsRow")).IsVisible && !((UIElement)first.FindName("CloseButton")).IsVisible && ((UIElement)first.FindName("MaximizeButton")).IsVisible, "Beside: only the name, a fact and the button that makes it big");
            Check(((TextBlock)first.FindName("Fact")).Text.StartsWith("DOCX · "), "Beside: the fact tells what file it is, " + ((TextBlock)first.FindName("Fact")).Text);
            Check(!first.IsKeyboardFocusWithin, "Beside: the keyboard stays in the list");
            Save((FrameworkElement)window.Content, "AlLado");

            window.Results.SelectedItem = found.Single(f => f.Hit.Path == text);
            await Until(() => Shown() is { } now && !ReferenceEquals(now, first) && Reading() == text);
            Check(Shown() is { Beside: true } && Reading() == text, "Beside: another result changes the document");
            await Task.Delay(400);
            var second = Shown()!;

            await Ask("ShowPreview");
            Check(ReferenceEquals(Shown(), second) && !second.Beside && (bool)Get("previewOpen")! && !window.LauncherPanel.IsVisible && ((UIElement)second.FindName("ToolsRow")).IsVisible, "Beside: made big it is the same document, with its tools");
            await Ask("BackFromPreview");
            Check(ReferenceEquals(Shown(), second) && second.Beside && window.LauncherPanel.IsVisible && !(bool)Get("previewOpen")!, "Beside: Esc goes back to the side of the list");
            await Ask("LeaveBesidePreview");
            Check(Shown() is null && !(bool)Get("previewBeside")! && window.LauncherPanel.IsVisible, "Beside: and Esc again leaves the list");

            await Ask("ToggleBesidePreview");
            window.Hide();
            await Settle();
            Check(Shown() is null && !(bool)Get("previewBeside")!, "Beside: with Scout hidden nothing stays open");
            Check(MainWindow.FitsBeside(710) && !MainWindow.FitsBeside(690), "Beside: with less than 320 for the document it takes the whole panel");
        }
        finally { typeof(MainWindow).GetField("exiting", any)!.SetValue(window, true); window.Close(); }
    }
}
