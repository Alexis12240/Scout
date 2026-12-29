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
    /// <summary>Nine pages, and what is looked for only in the sixth, past its middle. In letters thick enough to be told from the paper when the page is small.</summary>
    static void WriteFar(string path)
    {
        var writer = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = writer.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.HelveticaBold);
        for (int number = 1; number <= 9; number++)
        {
            var page = writer.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
            for (int i = 0; i < 45; i++)
                page.AddText(number == 6 && i == 26 ? "El topacio azul se guarda en la caja del taller." : $"Renglon {i + 1} de la hoja {number}, sin novedad en el turno.", 15, new UglyToad.PdfPig.Core.PdfPoint(60, 800 - i * 17), font);
        }
        File.WriteAllBytes(path, writer.Build());
    }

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
            string Name(string part) => ((TextBlock)Shown()!.FindName(part)).Text;
            bool Seen(string part) => ((UIElement)Shown()!.FindName(part)).IsVisible;
            await Until(() => Shown() is not null && Reading() == word && Name("Place").Length > 0);
            var first = Shown();
            double list = window.LauncherPanel.ActualWidth, document = window.PreviewHost.ActualWidth + window.PreviewHost.Margin.Right;
            Check(first is { Beside: true } && window.LauncherPanel.IsVisible && !(bool)Get("previewOpen")!, "Beside: selecting a file is enough to see it, without opening it or hiding the list");
            Check(Math.Abs(document / (list + document) - 0.45) < 0.01 && window.PreviewHost.ActualWidth > 290, $"Beside: 55 % for the results and 45 % for the document, {list:0} and {document:0}");
            Check(!Seen("ToolsRow") && !Seen("CloseButton") && Seen("MaximizeButton"), "Beside: only the name, a fact and the button that makes it big");
            Check(Name("Fact").StartsWith("DOCX · "), "Beside: the fact tells what file it is, " + Name("Fact"));
            Check(Name("Place") == "Coincide por el nombre", "Beside: under the document it says when only its name has what was looked for, " + Name("Place"));
            Check(!first!.IsKeyboardFocusWithin, "Beside: the keyboard stays in the list");
            await Task.Delay(600);
            Check(window.PreviewHost.Opacity == 1, $"Beside: it ends up whole, {window.PreviewHost.Opacity:0.00}");
            Save(window, "AlLado");

            // The same file for other words: the one that is seen stays until the new one is drawn.
            window.QueryBox.Text = "zafir";
            ((DispatcherTimer)Get("searchTimer")!).Stop();
            await ((Task)typeof(MainWindow).GetMethod("RefreshResults", any)!.Invoke(window, [false])!).WaitAsync(TimeSpan.FromSeconds(20));
            window.Results.SelectedItem = window.Results.Items.OfType<ResultItem>().Single(f => f.Hit.Path == word);
            bool empty = false;
            for (int i = 0; i < 400 && (Get("preview") is not PreviewView now || ReferenceEquals(now, first) || window.PreviewHost.Children.OfType<PreviewView>().Count() > 1); i++)
            {
                empty |= !window.PreviewHost.IsVisible || !window.PreviewHost.Children.OfType<PreviewView>().Any(v => v.Opacity > 0);
                await Task.Delay(10);
            }
            await Settle();
            Check(!empty && window.PreviewHost.Children.OfType<PreviewView>().Count() == 1 && !ReferenceEquals(Shown(), first) && Shown()!.Opacity == 1, "Beside: writing another letter changes the document without leaving a hole");
            found = window.Results.Items.OfType<ResultItem>().Where(r => r.Hit.Kind == HitKinds.File).ToList();
            first = Shown();

            window.Results.SelectedItem = found.Single(f => f.Hit.Path == text);
            await Until(() => Shown() is { } now && !ReferenceEquals(now, first) && Reading() == text && Name("Place").Length > 0);
            Check(Shown() is { Beside: true } && Reading() == text, "Beside: another result changes the document");
            Check(Name("Place").StartsWith("Línea 4 · "), "Beside: and says in which line it is, " + Name("Place"));
            var second = Shown()!;
            await Task.Delay(400);
            Save(window, "AlLadoTexto");

            await Ask("ShowPreview");
            Check(ReferenceEquals(Shown(), second) && !second.Beside && (bool)Get("previewOpen")! && !window.LauncherPanel.IsVisible && Seen("ToolsRow") && !Seen("Place"), "Beside: made big it is the same document, with its tools");
            await Ask("BackFromPreview");
            Check(ReferenceEquals(Shown(), second) && second.Beside && window.LauncherPanel.IsVisible && !(bool)Get("previewOpen")!, "Beside: Esc goes back to the side of the list");
            Check(!(bool)typeof(MainWindow).GetMethod("LeaveBesideKeyboard", any)!.Invoke(window, null)!, "Beside: with the keyboard in the search, Esc is not spent on the document");

            window.Hide();
            await Settle();
            Check(Shown() is null, "Beside: with Scout hidden nothing stays open");
            window.Show();
            await Until(() => Shown() is not null && Reading() == text);
            Check(Shown() is { Beside: true }, "Beside: and it is there when Scout comes back");

            // What Office makes is drawn as it is in the window of Scout too, at the side and big, and not only its words.
            string[] office = [Path.Combine(library, "Informe topacio.docx"), Path.Combine(library, "Avance topacio.pptx"), Path.Combine(library, "Tablero topacio.xlsx")];
            WriteReport(office[0]); WriteShadows(office[1]); WriteBoard(office[2]);
            await ((IndexStore)Get("store")!).UpdatePathsAsync(office, [library]);
            window.QueryBox.Text = "topacio";
            ((DispatcherTimer)Get("searchTimer")!).Stop();
            await ((Task)typeof(MainWindow).GetMethod("RefreshResults", any)!.Invoke(window, [false])!).WaitAsync(TimeSpan.FromSeconds(20));
            await Settle();
            foreach (string file in office)
            {
                string kind = Path.GetExtension(file)[1..];
                bool Drawn(PreviewView? view) => view is not null && kind switch
                {
                    "docx" => Board(view) is { IsVisible: true } board && board.Drawn.Any(),
                    "pptx" => ((ListBox)view.FindName("SlidesScroller")).IsVisible && Visuals((ListBox)view.FindName("SlidesScroller")).OfType<Canvas>().Any(c => c.IsVisible && c.Width > 600),
                    _ => Visuals((Grid)view.FindName("SheetGridHost")).OfType<SheetBoard>().Any(b => b.IsVisible)
                };
                window.Results.SelectedItem = window.Results.Items.OfType<ResultItem>().Single(r => r.Hit.Path == file);
                await Until(() => Shown() is not null && Reading() == file && Drawn(Shown()));
                Check(Shown() is { Beside: true } && Reading() == file && Drawn(Shown()), $"Beside: a {kind} is drawn as it is, not only its words");
                await Task.Delay(700);
                Save(window, "AlLado-" + kind);
                await Ask("ShowPreview");
                Check(Shown() is { Beside: false } && Drawn(Shown()), $"Beside: and big too, {kind}");
                await Task.Delay(400);
                Save(window, "Grande-" + kind);
                await Ask("BackFromPreview");
            }

            // A PDF at the side has its page small: big, the place that was found would be under what is seen.
            string manual = Path.Combine(library, "Manual topacio.pdf");
            WriteFar(manual);
            await ((IndexStore)Get("store")!).UpdatePathsAsync([manual], [library]);
            while (await ((IndexStore)Get("store")!).ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256, default) > 0) { }
            string Where()
            {
                if (Shown() is not { } view) return "no document";
                var pages = (ListBox)view.FindName("PdfPages");
                var card = pages.Items.Count > 5 ? pages.ItemContainerGenerator.ContainerFromIndex(5) as FrameworkElement : null;
                double top = card is { IsVisible: true } ? card.TransformToAncestor(pages).Transform(new Point()).Y : double.NaN;
                return $"side {view.Beside}, page 6 at {top:0} and {(pages.Items.Count > 5 ? ((PdfPageItem)pages.Items[5]).Height : 0):0} high in {pages.ActualWidth:0} x {pages.ActualHeight:0}, {Name("Place")}";
            }
            foreach (int wait in new[] { 0, 200, 1500 })
            {
                window.Results.SelectedItem = null;
                window.QueryBox.Text = wait == 200 ? "topacio taller" : "topacio";
                ((DispatcherTimer)Get("searchTimer")!).Stop();
                await ((Task)typeof(MainWindow).GetMethod("RefreshResults", any)!.Invoke(window, [false])!).WaitAsync(TimeSpan.FromSeconds(20));
                window.Results.SelectedItem = window.Results.Items.OfType<ResultItem>().Single(r => r.Hit.Path == manual);
                for (int i = 0; i < 200 && !(Shown() is not null && Reading() == manual); i++) await Task.Delay(20);
                await Task.Delay(wait);
                if (wait == 1500) Save(window, "AlLado-pdf");
                await Ask("ShowPreview");
                int seen = 0;
                for (int i = 0; i < 80 && seen < 6; i++) { seen = Shown() is { Beside: false } big && PdfPassage(big, 6, .55, .59) ? seen + 1 : 0; await Task.Delay(100); }
                Save(window, $"Grande-pdf-{wait}");
                Check(seen >= 6, $"Beside: a PDF made big after {wait} ms keeps in sight what was found, {Where()}");
                await Ask("BackFromPreview");
                seen = 0;
                for (int i = 0; i < 80 && seen < 6; i++) { seen = Shown() is { Beside: true } side && PdfPassage(side, 6, .55, .59) ? seen + 1 : 0; await Task.Delay(100); }
                Save(window, $"DeVuelta-pdf-{wait}");
                Check(seen >= 6, $"Beside: and back at the side too, {wait}, {Where()}");
            }

            var film = new VideoStage();
            film.Open(new Uri(Path.Combine(library, "no.mp4")), TimeSpan.FromSeconds(2), [], play: false);
            Check(!film.IsPlaying, "Beside: a video waits still until it is asked for");
            film.Start();
            Check(film.IsPlaying, "Beside: and moves when it is made big");
            film.Close();
            Check(PreviewView.NamedLike(@"C:\x\Medición del tanque.mp4", "medicion tanque") && !PreviewView.NamedLike(@"C:\x\Prueba.mp4", "medicion") && !PreviewView.NamedLike(@"C:\x\Prueba.mp4", ""), "Beside: it says when what matches is the name");
            Check(MainWindow.FitsBeside(710) && !MainWindow.FitsBeside(690), "Beside: with less than 320 for the document it takes the whole panel");
        }
        finally { typeof(MainWindow).GetField("exiting", any)!.SetValue(window, true); window.Close(); }
    }
}
