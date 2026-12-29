using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scout;
using Scout.Core;
using Scout.Glass;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

// The search inside a document, on the real preview and with invented files.
internal static partial class Program
{
    static int checks;
    static string renders = "";

    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("FAIL: " + message);
        checks++;
        Console.WriteLine("PASS " + message);
    }

    [STAThread]
    static int Main()
    {
        // The pages of a PDF are drawn by another process of this same program.
        if (MediaVisualWorker.TryRun(Environment.GetCommandLineArgs()[1..]) is int worker) return worker;
        App.SuppressAutomaticStartup = true;
        renders = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "renders")).FullName;
        string root = Path.Combine(Path.GetTempPath(), "scout-preview-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        // Everything Scout may write goes to a profile that is thrown away.
        ScoutSettings.ConfigureDataDirectory(Path.Combine(root, "profile"));
        var app = new App();
        app.InitializeComponent();
        UiText.Configure("es-MX");
        ThemePalette.Apply(app.Resources, "Oscuro", "ShellViolet", new(false, false));
        int code = 0;
        app.Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                Finder();
                Neighbors();
                await Documents(root);
                await Slides(root);
                await Word(root);
                await Sheets(root);
                await Fine(root);
                await Tools(root);
                await Places(root);
                // Both open documents from the results: one that fails does not hide the other.
                Exception? beside = null;
                try { await Beside(root); } catch (Exception error) { beside = error; Console.WriteLine(error.Message); }
                await Passages(root);
                if (beside is not null) throw beside;
                await Page(root);
                await Offline(root);
                await Player(root);
                Console.WriteLine($"{checks} preview checks passed.");
            }
            catch (Exception error) { Console.Error.WriteLine(error); code = 1; }
            app.Shutdown(code);
        });
        app.Run();
        try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return code;
    }

    static void Finder()
    {
        static string Found(string text, params string[] terms) => string.Join("|", MatchFinder.Find(text, terms).Select(m => text.Substring(m.Start, m.Length)));
        Check(Found("La medición y la MEDICION", "medicion") == "medición|MEDICION", "Accents and capitals do not hide a match");
        Check(Found("canción cancio\u0301n", "canción") == "canción|cancio\u0301n", "An accent stored as its own letter is part of the match");
        Check(Found("plain ascii code", "código", "ASCII") == "ascii", "A plain text is searched the same way");
        Check(MatchFinder.Find("presupuesto anual", ["presupuesto", "puesto"]).Count == 1, "Two words over the same letters are one match");
        Check(MatchFinder.Find("aaaa", ["aa"]).Count == 2, "Matches that only touch are counted one by one");
        Check(MatchFinder.Find("text", [""]).Count == 0 && !MatchFinder.Contains("", ["x"]), "Nothing is found where there is nothing");
        var hit = new Hit("a.txt", "a.txt", "", "[Página 3] la [medición] del equipo", HitKinds.File);
        Check(PreviewView.DocumentTerms(hit, "la medición del agua", _ => true).SequenceEqual(["medición", "agua"]), "Only the words that were looked for are painted");
    }

    static void Neighbors()
    {
        Check(PreviewView.Neighbor(2, 1, 3) == 0 && PreviewView.Neighbor(0, -1, 3) == 2, "After the last match comes the first");
        Check(PreviewView.Neighbor(-1, 1, 3) == 0 && PreviewView.Neighbor(-1, -1, 3) == 2, "From no match the arrows go to the ends");
        Check(PreviewView.Neighbor(-1, 1, 0) == -1, "Without matches the arrows do nothing");
    }

    static async Task Documents(string root)
    {
        string library = Directory.CreateDirectory(Path.Combine(root, "library")).FullName;
        string text = Path.Combine(library, "bitacora.txt"), code = Path.Combine(library, "Medidor.cs"), word = Path.Combine(library, "informe.docx"),
            slides = Path.Combine(library, "avance.pptx"), sheet = Path.Combine(library, "gastos.xlsx"), paper = Path.Combine(library, "manual.pdf");
        File.WriteAllLines(text, Enumerable.Range(1, 400).Select(i => i % 60 == 5 ? $"Línea {i}: la medición de la bomba quedó en {i} litros." : $"Línea {i}: sin novedad en el turno."));
        File.WriteAllLines(code, ["using System;", "", "// Guarda cada medicion del equipo", "class Medidor", "{", "    double medicion = 0.5;", "    string nombre = \"medicion inicial\";", "}"]);
        WriteWord(word);
        WriteSlides(slides);
        WriteSheets(sheet);
        WritePdf(paper);
        var store = new IndexStore(Path.Combine(root, "scout.db"));
        store.ConfigureAccess([library]);
        await store.UpdatePathsAsync([text, code, word, slides, sheet, paper], [library]);
        ShellPreviewHost.ActivationOverrideForTests = (_, _, _) => Task.FromResult(IntPtr.Zero);

        await With(store, text, "medicion", "Texto", async (view, find) =>
        {
            var box = (RichTextBox)view.FindName("Text");
            Check(Count(find) == "1 de 7", "Text: the count says which match is on screen");
            Check(Strong(box.Document) == 1 && Soft(box.Document) == 6, "Text: one strong match and the others in soft amber");
            Press(view, Key.F3); await Settle();
            Check(Count(find) == "2 de 7" && InMiddle(box), "Text: F3 goes to the next one and leaves it in the middle");
            Click(find, 0); await Settle(); Click(find, 0); await Settle();
            Check(Count(find) == "7 de 7" && Strong(box.Document) == 1, "Text: the arrow back goes round to the last one");
            await Write(find, "novedad");
            Check(Count(find).StartsWith("1 de 393"), "Text: another word is looked for without leaving the document, " + Count(find));
            await Write(find, "zzz");
            Check(Count(find) == "0" && !Arrows(find).Any(b => b.IsEnabled), "Text: a word that is not there says 0 and turns the arrows off");
            await Write(find, "medicion");
            Check(Count(find) == "1 de 7", "Text: the first search comes back");
        });
        await With(store, code, "medicion", "Codigo", (view, find) =>
        {
            var document = ((RichTextBox)view.FindName("Text")).Document;
            Check(Count(find) == "1 de 3", "Code: comments, names and strings are all searched, " + Count(find));
            Check(Runs(document).First(r => IsAmber(r.Background, 0xD9)).Foreground is SolidColorBrush ink && ink.Color == Color.FromRgb(0x14, 0x14, 0x1B), "Code: the match being read has dark letters");
            return Task.CompletedTask;
        });
        await With(store, word, "medición", "Word", async (view, find) =>
        {
            Check(Count(find) == "1 de 4", "Word: headings, paragraphs, lists and tables are all counted, " + Count(find));
            Press(view, Key.F3); Press(view, Key.F3); await Settle();
            Check(Count(find) == "3 de 4", "Word: F3 walks the document");
        });
        await With(store, slides, "medición", "PowerPoint", async (view, find) =>
        {
            Check(Count(find) == "1 de 3", "PowerPoint: every match is counted, not every slide, " + Count(find));
            var number = (Button)view.FindName("SlideLabel");
            Check((string)number.Content == "Diapositiva 1 de 6", "PowerPoint: the number of the slide is in the tools");
            Press(view, Key.F3); await Settle(); Press(view, Key.F3); await Settle();
            Check(Count(find) == "3 de 3" && (string)number.Content == "Diapositiva 5 de 6", "PowerPoint: the number follows the match, " + number.Content);
            var cards = (ListBox)view.FindName("SlidesScroller");
            Check(Visuals(cards).OfType<TextBlock>().SelectMany(t => t.Inlines.OfType<Run>()).Count(r => IsAmber(r.Background, 0xD9)) == 1, "PowerPoint: only one match is strong");
            ((Button)view.FindName("PrevSlideButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Settle();
            Check((string)number.Content == "Diapositiva 4 de 6", "PowerPoint: the arrows of the slides move one slide, " + number.Content);
        });
        await With(store, sheet, "medición", "Excel", async (view, find) =>
        {
            var host = (Grid)view.FindName("SheetGridHost");
            int Lit() => Visuals(host).OfType<TextBlock>().SelectMany(t => t.Inlines.OfType<Run>()).Count(r => IsAmber(r.Background, 0xD9));
            Check(Count(find) == "1 de 3", "Excel: every cell with the word is a match, " + Count(find));
            Check(Lit() == 1, "Excel: the cell being read is the strong one");
            Press(view, Key.F3); await Settle();
            Check(Count(find) == "2 de 3" && Lit() == 1, "Excel: a match far down is scrolled into view");
            Press(view, Key.F3); await Settle();
            Check(Count(find) == "3 de 3" && Lit() == 1 && ((StackPanel)view.FindName("SheetTabsPanel")).Children.OfType<Button>().Last().FontWeight == FontWeights.SemiBold, "Excel: the next match opens its own sheet");
        });
        await Reader(store, paper);
    }

    static async Task Reader(IndexStore store, string paper)
    {
        await With(store, paper, "bomba", "PDF", async (view, find) =>
        {
            var pages = (ListBox)view.FindName("PdfPages");
            var items = pages.Items.Cast<PdfPageItem>().ToArray();
            await Until(() => Count(find) == "2 de 6", "PDF: it opens at the page of the result and counts the others, " + Count(find));
            int Marked() => items.SelectMany(p => p.Highlights).Count(h => h.Line != Brushes.Transparent);
            Check(items.Select(p => p.Found).SequenceEqual([1, 0, 0, 1, 0, 0, 2, 0, 0, 1, 0, 1]), "PDF: each page knows how many matches it has");
            Check(Marked() == 1 && items[3].Highlights.Count == 1, "PDF: only the match being read has a border");
            var viewer = Visuals(pages).OfType<ScrollViewer>().First();
            Press(view, Key.F3); await Until(() => items[6].Image is not null, "PDF: F3 draws the page of the next match");
            await Task.Delay(300);
            Check(Count(find) == "3 de 6" && ((TextBox)view.FindName("PdfPageInput")).Text == "7", "PDF: the page number follows the match, " + ((TextBox)view.FindName("PdfPageInput")).Text);
            Check(items[6].Highlights.Any(h => h.Fill is ImageBrush), "PDF: the letters are kept under the amber");
            Click(view, "PdfSidebarButton");
            await Until(() => items[6].Thumbnail is not null, "PDF: the panel draws a small picture of the page being read");
            await Task.Delay(600);
            Save((FrameworkElement)view.Parent, "PDF-panel");
            Click(view, "PdfSidebarButton");
            Call(view, "SetPdfZoom", 2d, null); await Task.Delay(400);
            Press(view, Key.F3); await Task.Delay(500);
            var match = items[6].Highlights.Single(h => h.Line != Brushes.Transparent);
            var card = (FrameworkElement)pages.ItemContainerGenerator.ContainerFromIndex(6);
            var layer = Visuals(card).OfType<PdfSelectionLayer>().Single();
            var place = layer.TransformToAncestor(viewer).Transform(new Point(match.X + match.Width / 2, match.Y + match.Height / 2));
            Check(Count(find) == "4 de 6" && Math.Abs(place.X - viewer.ViewportWidth / 2) < 40 && Math.Abs(place.Y - viewer.ViewportHeight / 2) < 40, $"PDF: at 200 % the next match is centered both ways, {place.X:0},{place.Y:0} of {viewer.ViewportWidth:0}x{viewer.ViewportHeight:0}");
            Call(view, "SetPdfZoom", 1d, null); Call(view, "TurnPdf"); await Task.Delay(600);
            Check(items[6].ShownHeight < items[6].ShownWidth && items[6].Highlights.Count == 2, "PDF: a turned page keeps its matches");
            Save((FrameworkElement)view.Parent, "PDF-girado");
            Call(view, "TurnPdf"); Call(view, "TurnPdf"); Call(view, "TurnPdf"); await Task.Delay(400);
            await Write(find, "valvula");
            Check(Count(find) == "1 de 1" && items.Sum(p => p.Found) == 1, "PDF: another word is counted again, " + Count(find));
            await Write(find, "zzz");
            Check(Count(find) == "0" && items.All(p => p.Highlights.Count == 0), "PDF: without matches nothing stays painted");
            await Write(find, "bomba"); await Task.Delay(500);
        }, "Revisar la [bomba] antes de encender");
    }

    static async Task Player(string root)
    {
        // The picture stands for a video, so the drawing does not depend on the codecs of this machine.
        var stage = new VideoStage();
        var window = new Window { Width = 860, Height = 560, WindowStyle = WindowStyle.None, Content = stage, Background = Brushes.Black, ShowActivated = false };
        window.Show();
        var picture = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0.4, 1) };
        foreach (var (color, at) in new[] { (Colors.White, 0d), (Color.FromRgb(0xF6, 0xB0, 0x5C), 0.35), (Color.FromRgb(0x7A, 0x5C, 0x86), 0.7), (Color.FromRgb(0x1E, 0x2C, 0x3A), 1) })
            picture.GradientStops.Add(new GradientStop(color, at));
        ((Grid)stage.FindName("Scene")).Children.Insert(0, new System.Windows.Shapes.Rectangle { Fill = picture });
        T Part<T>(string name) => (T)stage.FindName(name);
        var seek = Part<Slider>("Seek");
        stage.SetMoments([(1090, null), (31, "para empezar"), (761, "el sensor de gas"), (5000, "fuera")]);
        stage.Ready(1160, true, true);
        await Settle();
        Check(Part<Canvas>("Marks").Children.Count == 3, "Video: only the moments inside the video are marked");
        Check(stage.ControlsShown && Part<TextBlock>("Total").Text == "19:20", "Video: the controls are there when it opens");
        stage.StepMoment(1); stage.StepMoment(1); await Settle();
        Check(seek.Value == 761 && Part<TextBlock>("Elapsed").Text == "12:41" && Part<TextBlock>("SaidText").Text == "12:41  «el sensor de gas»", "Video: F3 goes to the next moment and says what was said");
        Save(stage, "Video");
        stage.StepMoment(1); stage.StepMoment(1);
        Check(seek.Value == 31, "Video: after the last moment comes the first");
        stage.StepMoment(-1);
        Check(seek.Value == 1090, "Video: and the other way round, " + seek.Value);
        Check(stage.Press(Key.J, ModifierKeys.None, null) && seek.Value == 1080 && stage.Press(Key.Right, ModifierKeys.None, null) && seek.Value == 1085, "Video: J goes back 10 seconds and the arrow forward 5");
        Check(!stage.Press(Key.J, ModifierKeys.Control, null), "Video: keys with Ctrl are not of the player");
        stage.Press(Key.K, ModifierKeys.None, null);
        Check(stage.IsPlaying, "Video: K plays");
        await Until(() => !stage.ControlsShown, "Video: after two seconds the controls go away");
        await Task.Delay(300);
        Check(Part<Grid>("Trace").Opacity == 1 && Part<System.Windows.Shapes.Rectangle>("Dim").Opacity == 0 && Part<Grid>("Controls").Opacity == 0, "Video: the picture gets its light back and a line stays below");
        Save(stage, "Video-solo");
        stage.Press(Key.K, ModifierKeys.None, null);
        await Task.Delay(2600);
        Check(!stage.IsPlaying && stage.ControlsShown, "Video: in pause the controls stay");
        // The pointer is left on the button that was just pressed, and nothing else is touched.
        Part<Button>("PlayButton").Focus();
        Part<Button>("PlayButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => !stage.ControlsShown, "Video: after pressing play they also go away, with the focus still on the button");
        bool reading = true;
        ScreenReader.OverrideForTests = () => reading;
        stage.Show(true);
        await Task.Delay(2600);
        Check(stage.IsPlaying && stage.ControlsShown, "Video: with a screen reader the controls stay");
        reading = false;
        await Until(() => !stage.ControlsShown, "Video: and when it is closed they go away without moving anything");
        ScreenReader.OverrideForTests = null;
        stage.Press(Key.K, ModifierKeys.None, null);
        window.Width = 460; window.Height = 320; await Settle();
        Check(Part<Button>("PlayButton").ActualWidth < 60 && Part<Button>("BackButton").IsVisible, "Video: in a narrow preview the buttons are smaller");
        Save(stage, "Video-angosto");
        window.Width = 340; await Settle();
        Check(!Part<Button>("BackButton").IsVisible && Part<Button>("PlayButton").IsVisible, "Video: with very little room only play stays");
        window.Width = 860; window.Height = 560;
        ((Grid)stage.FindName("Scene")).Children.RemoveAt(0);
        stage.Ready(200, false, false); await Settle();
        Check(!Part<Button>("FullButton").IsVisible && !Part<Button>("MuteButton").IsVisible && Part<Border>("Cover").IsVisible, "Video: what the file does not have has no button");
        stage.Ready(200, false, true); await Settle();
        Save(stage, "Audio");
        stage.Fail("0xC00D109B"); await Settle();
        Check(Part<Border>("Failure").IsVisible && !Part<Grid>("Controls").IsVisible, "Video: a file that does not open says so, with a way out");
        Save(stage, "Video-error");
        stage.Close();
        window.Close();

        string sound = Path.Combine(root, "library", "nota.wav");
        WriteSound(sound);
        var store = new IndexStore(Path.Combine(root, "scout.db"));
        store.ConfigureAccess([Path.Combine(root, "library")]);
        await store.UpdatePathsAsync([sound], [Path.Combine(root, "library")]);
        using var view = new PreviewView();
        var host = new Window { Width = 860, Height = 640, Content = view, ShowActivated = false };
        view.MaximizeRequested += () => host.WindowState = host.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        host.Show();
        await view.Load(new Hit("nota.wav", sound, "", "", HitKinds.File), store);
        var player = (VideoStage)view.FindName("Video");
        await Task.Delay(1500);
        // This machine may have no codecs at all, so it is only told.
        Console.WriteLine("  a real sound " + (((Border)player.FindName("Failure")).IsVisible ? "does not open here" : player.IsPlaying && ((Slider)player.FindName("Seek")).Maximum > 0 ? "plays" : "is still opening"));
        Check(player.IsVisible && !((TextBlock)view.FindName("Note")).IsVisible, "Video: the player takes the preview, without a technical note");
        player.Ready(100, true, true);
        Press(view, Key.F); await Settle();
        Check(player.FullScreen && host.WindowState == WindowState.Maximized && !((DockPanel)view.FindName("HeaderRow")).IsVisible, "Video: F takes the whole screen");
        view.PausePlayback(); await Settle();
        Check(!player.FullScreen && host.WindowState == WindowState.Normal && ((DockPanel)view.FindName("HeaderRow")).IsVisible, "Video: leaving the preview gives the screen back");
        host.Close();
    }

    static async Task Tools(string root)
    {
        string library = Path.Combine(root, "library");
        string picture = Path.Combine(library, "logo.png"), plan = Path.Combine(library, "plano.dwg"), broken = Path.Combine(library, "foto.png");
        WritePicture(picture);
        File.WriteAllText(plan, "AC1032");
        File.WriteAllText(broken, "no es una imagen");
        var store = new IndexStore(Path.Combine(root, "scout.db"));
        store.ConfigureAccess([library]);
        await store.UpdatePathsAsync([picture, plan, broken], [library]);

        async Task Open(string name, string save, Func<PreviewView, Task> look)
        {
            using var view = new PreviewView();
            var host = Host(view);
            await view.Load(new Hit(name, Path.Combine(library, name), "", "", HitKinds.File), store);
            await Settle();
            await look(view);
            Save((FrameworkElement)view.Parent, save);
            host.Close();
        }
        static string Fact(PreviewView view) => ((TextBlock)view.FindName("Fact")).Text;
        static bool Seen(PreviewView view, string name) => ((UIElement)view.FindName(name)).IsVisible;

        await Open("logo.png", "Imagen", async view =>
        {
            Check(Fact(view) == "2000 × 900" && Seen(view, "PictureTools") && !Seen(view, "Note"), "Picture: its size is in the header and its tools in their row, " + Fact(view));
            var surface = (Grid)view.FindName("PictureSurface");
            var scroller = (ScrollViewer)view.FindName("PictureScroller");
            Check(surface.ActualWidth <= scroller.ActualWidth + 1 && Math.Abs(surface.ActualWidth / surface.ActualHeight - 2000d / 900) < 0.02, "Picture: it is whole when it opens");
            Choose(view, "PictureSizeHost", 1); await Settle();
            Check(Math.Abs(surface.ActualWidth * VisualTreeHelper.GetDpi(view).DpiScaleX - 2000) < 2 && scroller.ScrollableWidth > 0, "Picture: in its real size each point is a point");
            Save((FrameworkElement)view.Parent, "Imagen-real");
            Choose(view, "PictureSizeHost", 0); await Settle();
            Check(scroller.ScrollableWidth == 0, "Picture: and it fits again");
        });
        await Open("plano.dwg", "Sin-vista", view =>
        {
            Check(Seen(view, "Nothing") && Seen(view, "NothingActions") && !Seen(view, "ToolsRow"), "No preview: it says so and offers to open the file");
            return Task.CompletedTask;
        });
        await Open("foto.png", "Danado", view =>
        {
            Check(Seen(view, "Nothing") && Seen(view, "NothingActions") && ((TextBlock)view.FindName("NothingDetail")).Text.Contains("dañado"), "A damaged file: there is an explanation and a way out");
            return Task.CompletedTask;
        });
        await Open("Medidor.cs", "Codigo-sin-ajustar", async view =>
        {
            var text = (RichTextBox)view.FindName("Text");
            Check(Fact(view) == "8 líneas" && Seen(view, "WrapButton"), "Code: the lines are counted in the header, " + Fact(view));
            Click(view, "WrapButton"); await Settle();
            Check(text.HorizontalScrollBarVisibility == ScrollBarVisibility.Auto && text.Document.PageWidth > 0, "Code: the lines can be left without wrapping");
            Click(view, "WrapButton"); await Settle();
            Check(text.HorizontalScrollBarVisibility == ScrollBarVisibility.Disabled, "Code: and wrapped again");
        });
        await Open("informe.docx", "Word-papel", view =>
        {
            Check(((Border)view.FindName("TextCardFrame")).Background is SolidColorBrush { Color: { R: 255, G: 255, B: 255 } } && !Seen(view, "WrapButton"), "Word: it is read on white paper");
            Check(((RichTextBox)view.FindName("Text")).Document.Foreground is SolidColorBrush { Color.R: < 40 }, "Word: with dark ink");
            return Task.CompletedTask;
        });
        await Open("avance.pptx", "PowerPoint-panel", view =>
        {
            Check(Fact(view) == "6 diapositivas" && Seen(view, "SlideThumbs") && ((ListBox)view.FindName("SlideThumbs")).Items.Count == 6, "PowerPoint: the slides are listed beside, " + Fact(view));
            return Task.CompletedTask;
        });
        await Open("gastos.xlsx", "Excel-papel", view =>
        {
            Check(Fact(view) == "2 hojas" && !Seen(view, "SlideThumbs"), "Excel: the sheets are counted in the header, " + Fact(view));
            return Task.CompletedTask;
        });
    }

    /// <summary>A real page in the real browser of Windows.</summary>
    static async Task Page(string root)
    {
        string library = Path.Combine(root, "library"), page = Path.Combine(library, "receta.html"), other = Path.Combine(library, "otra.html");
        const string style = "<!doctype html><meta charset=utf-8><style>body{font:17px 'Segoe UI';margin:36px;color:#223}h1{color:#1450a0}.lejos{height:1400px}</style>";
        File.WriteAllText(page, style + "<h1>Bitácora del agua</h1><p>La primera <b>medi</b>ción se hizo temprano.</p><p>La <a id=ir href=otra.html>segunda medicion</a> fue por la tarde.</p><p style='display:none'>medición oculta</p><div class=lejos></div><p id=fin>Última MEDICIÓN del día.</p><div class=lejos></div>");
        File.WriteAllText(other, style + "<h1>Otra página</h1><p>Aquí hay una medición.</p>");
        var store = new IndexStore(Path.Combine(root, "scout.db"));
        store.ConfigureAccess([library]);
        await store.UpdatePathsAsync([page, other], [library]);
        await With(store, page, "medición", "HTML", async (view, find) =>
        {
            var html = (HtmlPreview)((Grid)view.FindName("HtmlHost")).Children[0];
            async Task<string> Ask(string script) => await html.Browser.CoreWebView2.ExecuteScriptAsync(script);
            const string place = "(()=>{const r=[...CSS.highlights.get('scout-current')][0].getBoundingClientRect();return Math.abs(r.top+r.height/2-innerHeight/2)<30})()";
            await Until(() => Count(find) == "1 de 3", "HTML: the page opens with its matches in amber, and what is hidden does not count");
            Check(((FrameworkElement)view.FindName("HtmlTools")).IsVisible && !((UIElement)view.FindName("Note")).IsVisible && !((UIElement)view.FindName("HtmlBackButton")).IsVisible, "HTML: its tools are in the same row as the others");
            using (var file = File.Create(Path.Combine(renders, "preview-HTML-pagina.png")))
                await html.Browser.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, file);
            var corner = new byte[4];
            new FormatConvertedBitmap(BitmapFrame.Create(new Uri(Path.Combine(renders, "preview-HTML-pagina.png"))), PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(4, 4, 1, 1), corner, 4, 0);
            Check(corner[0] == 255 && corner[2] == 255, "HTML: a page without a background of its own is read on white");
            Press(view, Key.F3); await Until(() => Count(find) == "2 de 3", "HTML: F3 goes to the next match");
            Press(view, Key.F3); await Until(() => Count(find) == "3 de 3", "HTML: and to one far down");
            Check(await Ask(place) == "true", "HTML: which is left in the middle");
            Check(await Ask("document.querySelectorAll('mark').length===0&&document.getElementById('fin').innerHTML==='Última MEDICIÓN del día.'") == "true", "HTML: the page itself is not changed");
            Save((FrameworkElement)view.Parent, "HTML-herramientas");

            Choose(view, "HtmlPartHost", 1);
            var text = (RichTextBox)view.FindName("Text");
            await Until(() => text.IsVisible && find.IsVisible && find.Term == "medición", "HTML: its code is read like any other code, with the same search");
            await Settle();
            Check(Strong(text.Document) >= 1 && !html.IsVisible, "HTML: with its matches in amber too, " + Count(find));
            Save((FrameworkElement)view.Parent, "HTML-codigo");
            Choose(view, "HtmlPartHost", 0);
            await Until(() => html.IsVisible && Count(find) == "3 de 3", "HTML: the page comes back at the match that was being read");
            await Write(find, "tarde"); await Until(() => Count(find) == "1 de 1", "HTML: another word is looked for in the page");
            await Write(find, "zzz"); await Until(() => Count(find) == "0", "HTML: a word that is not there says 0");

            await Write(find, "medición"); await Until(() => Count(find) == "1 de 3", "HTML: the first search comes back");
            await Ask("document.getElementById('ir').click()");
            await Until(() => Count(find) == "1", "HTML: a link is searched too, without leaving where it goes, " + Count(find));
            Check(((UIElement)view.FindName("HtmlBackButton")).IsVisible, "HTML: and there is a way back");
            Click(view, "HtmlBackButton");
            await Until(() => Count(find) == "3", "HTML: which returns to the page");
        });
    }

    /// <summary>A saved page asks for everything a page can ask for, and nothing goes out.</summary>
    static async Task Offline(string root)
    {
        string library = Path.Combine(root, "library"), page = Path.Combine(library, "conectada.html");
        int calls = 0;
        var net = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        net.Start();
        _ = Task.Run(async () =>
        {
            try { while (true) { using var call = await net.AcceptTcpClientAsync(); Interlocked.Increment(ref calls); } }
            catch (Exception error) when (error is System.Net.Sockets.SocketException or ObjectDisposedException) { }
        });
        string outside = "127.0.0.1:" + ((System.Net.IPEndPoint)net.LocalEndpoint).Port;
        File.WriteAllText(Path.Combine(library, "obrero.js"), $"new WebSocket('ws://{outside}/obrero')");
        File.WriteAllText(page, $"<!doctype html><meta charset=utf-8><link rel=preconnect href='http://{outside}'><link rel=stylesheet href='http://{outside}/a.css'><h1>Página con enlaces</h1><p>Una medición.</p><a id=fuera href='http://{outside}/enlace'>afuera</a>" +
            $"<img src='http://{outside}/foto.png'><iframe src='http://{outside}/marco'></iframe><script>fetch('http://{outside}/datos',{{mode:'no-cors'}}).catch(()=>0);new WebSocket('ws://{outside}/canal');new Worker('obrero.js')</script>");

        // The same page in a browser that is not closed, so that silence below means something.
        using (var open = new Microsoft.Web.WebView2.Wpf.WebView2())
        {
            var window = new Window { Content = open, Width = 400, Height = 300, ShowActivated = false, ShowInTaskbar = false };
            window.Show();
            await open.EnsureCoreWebView2Async(await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null, Path.Combine(root, "abierto")));
            open.CoreWebView2.SetVirtualHostNameToFolderMapping("abierto.invalid", library, Microsoft.Web.WebView2.Core.CoreWebView2HostResourceAccessKind.DenyCors);
            open.CoreWebView2.Navigate("https://abierto.invalid/conectada.html");
            await Until(() => Volatile.Read(ref calls) >= 3, "Offline: this page does go out in an open browser");
            Console.WriteLine($"  {Volatile.Read(ref calls)} calls");
            window.Close();
        }
        await Task.Delay(1000);
        Volatile.Write(ref calls, 0);

        var store = new IndexStore(Path.Combine(root, "scout.db"));
        store.ConfigureAccess([library]);
        await store.UpdatePathsAsync([page], [library]);
        await With(store, page, "medición", "HTML-sin-conexion", async (view, find) =>
        {
            var html = (HtmlPreview)((Grid)view.FindName("HtmlHost")).Children[0];
            await Until(() => Count(find) == "1 de 1", "Offline: the page is seen and searched");
            await html.Browser.CoreWebView2.ExecuteScriptAsync("document.getElementById('fuera').click()");
            await Until(() => Visuals(html).OfType<TextBlock>().Any(t => t.IsVisible && t.Text.Contains("sin conexión")), "Offline: a link to the web says why it does not open");
            await Task.Delay(2000);
            Check(Count(find) == "1 de 1" && html.Browser.CoreWebView2.Source.EndsWith("conectada.html"), "Offline: and the page stays");
            Check(Volatile.Read(ref calls) == 0, "Offline: nothing goes out in the preview, " + Volatile.Read(ref calls));
        });
        net.Stop();
    }

    static void WritePicture(string path)
    {
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
        {
            dc.DrawEllipse(Brushes.SteelBlue, null, new Point(700, 450), 380, 380);
            dc.DrawRoundedRectangle(Brushes.DarkOrange, null, new Rect(1150, 200, 650, 500), 60, 60);
        }
        var bitmap = new RenderTargetBitmap(2000, 900, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    static void WriteSound(string path)
    {
        const int rate = 8000, seconds = 4;
        using var file = new BinaryWriter(File.Create(path));
        file.Write("RIFF"u8); file.Write(36 + rate * seconds * 2); file.Write("WAVEfmt "u8);
        file.Write(16); file.Write((short)1); file.Write((short)1); file.Write(rate); file.Write(rate * 2); file.Write((short)2); file.Write((short)16);
        file.Write("data"u8); file.Write(rate * seconds * 2);
        file.Write(new byte[rate * seconds * 2]);
    }

    static async Task Until(Func<bool> done, string message)
    {
        for (int i = 0; i < 150 && !done(); i++) await Task.Delay(100);
        Check(done(), message);
    }

    static Window Host(PreviewView view)
    {
        var stage = new Border { Child = view, Background = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x16)) };
        stage.Resources.MergedDictionaries.Add(ThemePalette.Glass);
        var window = new Window { Content = stage, Width = 860, Height = 640, WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false };
        window.SetResourceReference(Control.FontFamilyProperty, "UiFont");
        window.SetResourceReference(TextElement.ForegroundProperty, "Ink");
        ScrollEdge.SetSize(window, 24);
        window.Show();
        return window;
    }

    static async Task With(IndexStore store, string path, string query, string name, Func<PreviewView, FindBar, Task> look, string excerpt = "")
    {
        using var view = new PreviewView();
        var window = Host(view);
        await view.Load(new Hit(Path.GetFileName(path), path, "", excerpt, HitKinds.File), store, query);
        await Settle();
        var find = (FindBar)((ContentControl)view.FindName("FindHost")).Content;
        Check(find.IsVisible && find.Term == query, name + ": the search is in the tools with the word already written");
        try { await look(view, find); }
        finally { Save((FrameworkElement)view.Parent, name); }
        window.Close();
    }

    // The searches wait 220 ms for the typing to stop, and the marks of the scroll bar are drawn at Background.
    static async Task Settle() => await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

    static async Task Write(FindBar find, string word)
    {
        Visuals(find).OfType<TextBox>().Single().Text = word;
        await Task.Delay(700);
        await Settle();
    }

    static void Press(UIElement target, Key key) => target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(target)!, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
    static Button[] Arrows(FindBar find) => Visuals(find).OfType<Button>().ToArray();
    static void Click(FindBar find, int arrow) => Arrows(find)[arrow].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    /// <summary>As a person does it: pressed in the middle of the option and let go.</summary>
    static void Choose(PreviewView view, string host, int option)
    {
        var row = (Scout.Glass.LiquidSegments)((Border)view.FindName(host)).Child;
        row.Press((option + 0.5) * row.PartWidth); row.Release();
    }
    static void Click(PreviewView view, string button) => ((Button)view.FindName(button)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    static void Call(PreviewView view, string method, params object?[] with) => typeof(PreviewView).GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(view, with);
    static string Count(FindBar find) => Visuals(find).OfType<TextBlock>().First(t => t.MinWidth > 0).Text;

    static bool IsAmber(Brush? brush, byte alpha) => brush is SolidColorBrush solid && solid.Color == Color.FromArgb(alpha, 0xFF, 0xB9, 0x28);
    static int Strong(FlowDocument document) => Runs(document).Count(r => IsAmber(r.Background, 0xD9));
    static int Soft(FlowDocument document) => Runs(document).Count(r => IsAmber(r.Background, 0x59));
    static IEnumerable<Run> Runs(FlowDocument document) => document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines.OfType<Run>());

    static bool InMiddle(RichTextBox box)
    {
        var place = Runs(box.Document).First(r => IsAmber(r.Background, 0xD9)).ContentStart.GetCharacterRect(LogicalDirection.Forward);
        double middle = place.Top + place.Height / 2;
        Console.WriteLine($"  match at {middle:0} of {box.ActualHeight:0}");
        return Math.Abs(middle - box.ActualHeight / 2) < 30;
    }

    static IEnumerable<DependencyObject> Visuals(DependencyObject root)
    {
        yield return root;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var inside in Visuals(VisualTreeHelper.GetChild(root, i))) yield return inside;
    }

    static void Save(FrameworkElement element, string name)
    {
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)element.ActualWidth * 2, (int)element.ActualHeight * 2, 192, 192, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(renders, "preview-" + name + ".png"));
        encoder.Save(file);
    }

    static void Zip(string path, params (string Name, string Content)[] parts)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in parts)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
            writer.Write(content);
        }
    }

    static void WriteWord(string path)
    {
        static string P(string text, string style = "") => $"<w:p>{(style.Length > 0 ? $"<w:pPr><w:pStyle w:val=\"{style}\"/></w:pPr>" : "")}<w:r><w:t xml:space=\"preserve\">{text}</w:t></w:r></w:p>";
        var body = new StringBuilder(P("Informe del laboratorio", "Heading1") + P("El equipo se revisó antes de empezar y no hubo cambios."));
        body.Append(P("Primera medición", "Heading2")).Append(P("La medición se tomó tres veces con el tanque lleno."));
        for (int i = 0; i < 30; i++) body.Append(P("Después de cada prueba se anotó la hora, la temperatura del agua y el nombre de quien estaba a cargo del turno."));
        body.Append(P("Resultados", "Heading2")).Append(P("La última medición salió dentro de lo esperado."));
        body.Append("<w:tbl><w:tr><w:tc>" + P("Prueba") + "</w:tc><w:tc>" + P("Medición") + "</w:tc></w:tr><w:tr><w:tc>" + P("A") + "</w:tc><w:tc>" + P("12.4") + "</w:tc></w:tr></w:tbl>");
        Zip(path, ("word/document.xml", $"<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>{body}</w:body></w:document>"));
    }

    static void WritePdf(string path)
    {
        var writer = new PdfDocumentBuilder();
        var font = writer.AddStandard14Font(Standard14Font.Helvetica);
        var said = new Dictionary<int, string[]>
        {
            [1] = ["Esta guia explica como usar la bomba."], [4] = ["Revisar la bomba antes de encender."],
            [7] = ["Primero se llena la bomba con agua limpia.", "Despues se cierra la valvula.", "", "", "Al final la bomba se seca y se guarda."],
            [10] = ["La bomba no enciende: revisar el cable."], [12] = ["Garantia de la bomba."]
        };
        for (int number = 1; number <= 12; number++)
        {
            var page = writer.AddPage(PageSize.A4);
            page.AddText("Capitulo " + number, 22, new PdfPoint(60, 760), font);
            double y = 700;
            foreach (string line in Enumerable.Repeat("Texto de relleno para que la pagina se parezca a un manual.", 9).Concat(said.GetValueOrDefault(number, [])).Concat(Enumerable.Repeat("Mas texto de relleno.", 6)))
            {
                if (line.Length > 0) page.AddText(line, 13, new PdfPoint(60, y), font);
                y -= 26;
            }
        }
        File.WriteAllBytes(path, writer.Build());
    }

    static void WriteSlides(string path)
    {
        static string Slide(string title, params string[] lines) => "<p:sld xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><p:cSld><p:spTree>"
            + $"<p:sp><p:nvSpPr><p:nvPr><p:ph type=\"title\"/></p:nvPr></p:nvSpPr><p:txBody><a:p><a:r><a:t>{title}</a:t></a:r></a:p></p:txBody></p:sp>"
            + $"<p:sp><p:txBody>{string.Concat(lines.Select(l => $"<a:p><a:r><a:t>{l}</a:t></a:r></a:p>"))}</p:txBody></p:sp></p:spTree></p:cSld></p:sld>";
        string[] filler = ["Lo que ya se entregó", "Lo que falta por revisar", "Quién se encarga de cada parte", "Fecha de la siguiente reunión", "Dudas del equipo"];
        Zip(path,
            ("ppt/slides/slide1.xml", Slide("Avance del proyecto", ["Primera medición terminada, segunda medición en curso", .. filler])),
            ("ppt/slides/slide2.xml", Slide("Calendario", filler)), ("ppt/slides/slide3.xml", Slide("Equipo", filler)), ("ppt/slides/slide4.xml", Slide("Costos", filler)),
            ("ppt/slides/slide5.xml", Slide("Medición final", filler)), ("ppt/slides/slide6.xml", Slide("Cierre", filler)));
    }

    static void WriteSheets(string path)
    {
        static string Cell(int column, int row, string value) => $"<c r=\"{(char)('A' + column)}{row}\" t=\"inlineStr\"><is><t>{value}</t></is></c>";
        static string Sheet(int rows, Func<int, int, string> value) => "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>"
            + string.Concat(Enumerable.Range(1, rows).Select(r => $"<row r=\"{r}\">{string.Concat(Enumerable.Range(0, 12).Select(c => Cell(c, r, value(c, r))))}</row>")) + "</sheetData></worksheet>";
        Zip(path,
            ("xl/workbook.xml", "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Gastos\" sheetId=\"1\" r:id=\"rId1\"/><sheet name=\"Equipo\" sheetId=\"2\" r:id=\"rId2\"/></sheets></workbook>"),
            ("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/><Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet2.xml\"/></Relationships>"),
            ("xl/worksheets/sheet1.xml", Sheet(120, (c, r) => (c, r) switch { (1, 4) => "Medición del agua", (10, 90) => "Otra medición", _ => r == 1 ? "Columna " + (c + 1) : $"{r * (c + 1)}" })),
            ("xl/worksheets/sheet2.xml", Sheet(20, (c, r) => c == 0 && r == 7 ? "Equipo de medición" : $"{r + c}")));
    }
}
