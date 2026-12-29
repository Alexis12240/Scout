using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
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

// What a result says is on screen when it is opened: in every kind of document, far from its start and with the same words before it.
internal static partial class Program
{
    static readonly string[] Procedure = ["para calibrar el sensor de presion se", "espera a que el agua este quieta y se", "anotan tres lecturas seguidas en la", "hoja azul del laboratorio central"];
    const string Decoy = "el sensor de repuesto llega el lunes";
    static readonly string[] Common = "agua tubo cable motor turno equipo revisar anotar cerrar abrir limpiar medir cambiar guardar pieza tanque puerta llave fecha nombre".Split(' ');

    static async Task Passages(string root)
    {
        var wrong = new List<string>();
        // Every kind is looked at, so that one that fails does not hide the others.
        async Task Try(string name, Func<Task> look)
        {
            try { await look(); }
            catch (Exception error) { wrong.Add(name + ": " + error.Message); Console.WriteLine("WRONG " + name + ": " + error.Message); }
        }

        string library = Directory.CreateDirectory(Path.Combine(root, "pasajes")).FullName;
        var random = new Random(11);
        string Filler(int words) => string.Join(' ', Enumerable.Range(0, words).Select(_ => Common[random.Next(Common.Length)]));
        List<string> Lines(int count, int at) { var lines = Enumerable.Range(0, count).Select(_ => Filler(9)).ToList(); lines[3] = Decoy; lines.InsertRange(at, Procedure); return lines; }
        string File_(string name) => Path.Combine(library, name);

        File.WriteAllLines(File_("notas.txt"), Lines(3000, 2100));
        File.WriteAllLines(File_("guia.md"), Lines(400, 300));
        File.WriteAllLines(File_("rutina.py"), Lines(300, 220).Select(l => "# " + l));
        File.WriteAllText(File_("seguido.txt"), string.Join(' ', Lines(900, 700)));
        const string names = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"";
        void Word(string name, List<string> lines, bool look)
        {
            string body = $"<w:document {names}><w:body>{string.Concat(lines.Select(l => $"<w:p><w:r><w:t>{l}</w:t></w:r></w:p>"))}</w:body></w:document>";
            if (!look) { Zip(File_(name), ("word/document.xml", body)); return; }
            Zip(File_(name), ("word/document.xml", body), ("word/_rels/document.xml.rels", OfficeLinks(("s", "styles", "styles.xml"))),
                ("word/styles.xml", $"<w:styles {names}><w:docDefaults><w:rPrDefault><w:rPr><w:sz w:val=\"22\"/></w:rPr></w:rPrDefault></w:docDefaults></w:styles>"));
        }
        Word("informe.docx", Lines(300, 220), true);
        Word("tesis.docx", Lines(4200, 3600), true);
        Word("sencillo.docx", Lines(900, 800), false);
        const string slideNames = "xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"";
        Zip(File_("curso.pptx"), Enumerable.Range(1, 18).Select(n => ($"ppt/slides/slide{n}.xml",
            $"<p:sld {slideNames}><p:cSld><p:spTree><p:sp><p:txBody>{string.Concat((n == 2 ? [Decoy, Filler(6)] : n == 14 ? Procedure : new[] { Filler(6), Filler(6), Filler(6) }).Select(l => $"<a:p><a:r><a:t>{l}</a:t></a:r></a:p>"))}</p:txBody></p:sp></p:spTree></p:cSld></p:sld>")).ToArray());
        string Sheet(int at) => "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>" + string.Concat(Enumerable.Range(1, 200).Select(r =>
            $"<row r=\"{r}\">{string.Concat(Enumerable.Range(0, 4).Select(c => $"<c r=\"{(char)('A' + c)}{r}\" t=\"inlineStr\"><is><t>{(r == 5 && c == 0 ? Decoy : r == at ? Procedure[c] : Filler(3))}</t></is></c>"))}</row>")) + "</sheetData></worksheet>";
        (string, string)[] book = [
            ("xl/workbook.xml", "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Enero\" sheetId=\"1\" r:id=\"rId1\"/><sheet name=\"Febrero\" sheetId=\"2\" r:id=\"rId2\"/></sheets></workbook>"),
            ("xl/_rels/workbook.xml.rels", OfficeLinks(("rId1", "worksheet", "worksheets/sheet1.xml"), ("rId2", "worksheet", "worksheets/sheet2.xml"))),
            ("xl/worksheets/sheet1.xml", Sheet(-1)), ("xl/worksheets/sheet2.xml", Sheet(150))];
        Zip(File_("registro.xlsx"), book);
        const string own = "xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"";
        book[1].Item2 = OfficeLinks(("rId1", "worksheet", "worksheets/sheet1.xml"), ("rId2", "worksheet", "worksheets/sheet2.xml"), ("s", "styles", "styles.xml"));
        Zip(File_("dibujado.xlsx"), [.. book, ("xl/styles.xml", $"<styleSheet {own}><fonts><font><sz val=\"11\"/><name val=\"Segoe UI\"/></font></fonts><fills><fill/></fills><borders><border/></borders><cellXfs><xf/></cellXfs></styleSheet>")]);
        File.WriteAllText(File_("pagina.html"), "<!doctype html><meta charset=utf-8><title>Guia</title>" + string.Concat(Lines(260, 200).Select(l => $"<p>{l}</p>")));
        var writer = new PdfDocumentBuilder();
        var font = writer.AddStandard14Font(Standard14Font.Helvetica);
        for (int number = 1; number <= 20; number++)
        {
            var page = writer.AddPage(PageSize.A4);
            for (int i = 0; i < 40; i++)
            {
                page.AddText(number == 3 && i == 2 ? Decoy : Filler(5), 9, new PdfPoint(50, 780 - i * 17), font);
                page.AddText(number == 14 && i is >= 28 and < 32 ? Procedure[i - 28] : Filler(5), 9, new PdfPoint(320, 780 - i * 17), font);
            }
        }
        File.WriteAllBytes(File_("columnas.pdf"), writer.Build());

        var store = new IndexStore(Path.Combine(root, "pasajes.db"));
        store.ConfigureAccess([library]);
        await store.UpdatePathsAsync(Directory.GetFiles(library), [library]);
        while (await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256, CancellationToken.None) > 0) { }
        var found = store.SearchContent("calibrar sensor").ToDictionary(h => Path.GetFileName(h.Path));

        // As the words are found, and as the meaning finds it: the text itself, for a question that has other words.
        async Task Both(string file, Func<PreviewView, FindBar, Task<bool>> there)
        {
            await Try(file + ", por palabras", () => Open(found.TryGetValue(file, out var hit) ? hit : throw new Exception("the search does not find it"), "calibrar sensor", "palabras"));
            await Try(file + ", por significado", () => Open(new Hit(file, File_(file), "", string.Join(' ', Procedure), HitKinds.File), "sensor manometro", "significado"));
            async Task Open(Hit hit, string query, string how)
            {
                using var view = new PreviewView();
                var window = Host(view);
                try
                {
                    await view.Load(hit, store, query);
                    await Settle();
                    var find = (FindBar)((ContentControl)view.FindName("FindHost")).Content;
                    bool seen = false;
                    for (int i = 0; i < 80 && !(seen = await there(view, find)); i++) await Task.Delay(100);
                    Check(seen, $"Passage: {file} opens where the result says, by {how}, {Count(find)}");
                }
                finally { Save((FrameworkElement)view.Parent, $"Pasaje-{Path.GetFileNameWithoutExtension(file)}-{how}"); window.Close(); }
            }
        }
        // At the side of the list and then big, as soon as it is chosen or after a while: what was found stays in sight.
        async Task Grows(string file, Func<PreviewView, FindBar, Task<bool>> there)
        {
            foreach (int wait in new[] { 0, 60, 250, 1500 })
                foreach (bool words in new[] { true, false })
                    await Try($"{file}, en grande a los {wait} ms, por {(words ? "palabras" : "significado")}", async () =>
                    {
                        var hit = words ? found[file] : new Hit(file, File_(file), "", string.Join(' ', Procedure), HitKinds.File);
                        using var view = new PreviewView { Width = 312, Height = 420, Beside = true };
                        var window = Host(view);
                        try
                        {
                            var loading = view.Load(hit, store, words ? "calibrar sensor" : "sensor manometro");
                            await Task.Delay(wait);
                            view.Beside = false;
                            view.Width = view.Height = double.NaN;
                            view.UpdateLayout();
                            await loading;
                            var find = (FindBar)((ContentControl)view.FindName("FindHost")).Content;
                            // It has to be there and to stay: a page that is still being laid out can pass by the place.
                            int seen = 0;
                            for (int i = 0; i < 80 && seen < 6; i++) { seen = await there(view, find) ? seen + 1 : 0; await Task.Delay(100); }
                            if (seen < 6 || wait == 1500 && words) Save((FrameworkElement)view.Parent, $"Agrandado-{Path.GetFileNameWithoutExtension(file)}-{wait}-{(words ? "palabras" : "significado")}");
                            Check(seen >= 6, $"Passage: {file} made big after {wait} ms keeps what was found in sight, {(words ? "by words" : "by meaning")}, {Count(find)}");
                        }
                        finally { window.Close(); }
                    });
        }
        Task<bool> Reads(PreviewView view, FindBar find) => Task.FromResult(Board(view) is null ? InSight((RichTextBox)view.FindName("Text"), "sensor de presion") : Placed(view, "sensor de presion"));

        foreach (string file in new[] { "notas.txt", "guia.md", "rutina.py", "seguido.txt", "informe.docx", "tesis.docx", "sencillo.docx" }) await Both(file, Reads);
        await Both("curso.pptx", (view, _) => Task.FromResult((string)((Button)view.FindName("SlideLabel")).Content == "Diapositiva 14 de 18"));
        await Both("dibujado.xlsx", (view, _) => Task.FromResult(Visuals((Grid)view.FindName("SheetGridHost")).OfType<SheetBoard>().FirstOrDefault()?.Lit.Current is (149, _)
            && ((StackPanel)view.FindName("SheetTabsPanel")).Children.OfType<Button>().Last().FontWeight == FontWeights.SemiBold));
        // Without its styles only the words are known, and they are shown in a plain list.
        await Both("registro.xlsx", (view, _) =>
        {
            var host = (Grid)view.FindName("SheetGridHost");
            return Task.FromResult(Visuals(host).OfType<TextBlock>().Any(t => t.IsVisible && new TextRange(t.ContentStart, t.ContentEnd).Text.Contains("sensor de presion")
                && t.TransformToAncestor(host).Transform(new Point()) is { Y: >= 0 } at && at.Y + t.ActualHeight <= host.ActualHeight));
        });
        await Both("pagina.html", async (view, _) => ((HtmlPreview)((Grid)view.FindName("HtmlHost")).Children[0]).Browser.CoreWebView2 is { } core
            && await core.ExecuteScriptAsync("[...document.querySelectorAll('p')].some(p=>{const r=p.getBoundingClientRect();return p.textContent.includes('sensor de presion')&&r.top>=0&&r.bottom<=innerHeight})") == "true");
        await Both("columnas.pdf", (view, _) => Task.FromResult(PdfPassage(view, 14, .60, .72)));

        foreach (string file in new[] { "notas.txt", "guia.md", "rutina.py", "seguido.txt", "informe.docx", "tesis.docx", "sencillo.docx" }) await Grows(file, Reads);
        await Grows("curso.pptx", (view, _) => Task.FromResult((string)((Button)view.FindName("SlideLabel")).Content == "Diapositiva 14 de 18"));
        await Grows("dibujado.xlsx", (view, _) => Task.FromResult(Visuals((Grid)view.FindName("SheetGridHost")).OfType<SheetBoard>().FirstOrDefault()?.Lit.Current is (149, _)));
        await Grows("pagina.html", async (view, _) => ((HtmlPreview)((Grid)view.FindName("HtmlHost")).Children[0]).Browser.CoreWebView2 is { } core
            && await core.ExecuteScriptAsync("[...document.querySelectorAll('p')].some(p=>{const r=p.getBoundingClientRect();return p.textContent.includes('sensor de presion')&&r.top>=0&&r.bottom<=innerHeight})") == "true");
        await Grows("columnas.pdf", (view, _) => Task.FromResult(PdfPassage(view, 14, .60, .72)));

        // A page is drawn even while the reader that works behind is busy with another file for a long time.
        await Try("PDF con el lector ocupado", async () =>
        {
            var busy = new TaskCompletionSource<int>();
            var behind = NativeMediaReader.RunUnderDecoderGateAsync(() => busy.Task, CancellationToken.None);
            try
            {
                using var view = new PreviewView();
                var window = Host(view);
                var loading = view.Load(new Hit("columnas.pdf", File_("columnas.pdf"), "", "", HitKinds.File), store, "");
                await Until(() => ((ListBox)view.FindName("PdfPages")).Items.OfType<PdfPageItem>().FirstOrDefault()?.Image is { } image && Inked(image), "Passage: the page being read does not wait for the reader that works behind");
                await loading;
                window.Close();
            }
            finally { busy.TrySetResult(0); await behind; }
        });

        // Word, Excel and the editors of PDF keep their file open for writing.
        foreach (string file in new[] { "notas.txt", "informe.docx", "sencillo.docx", "curso.pptx", "registro.xlsx", "dibujado.xlsx", "columnas.pdf" })
            await Try(file + ", abierto en otro programa", async () =>
            {
                using var editor = new FileStream(File_(file), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
                using var view = new PreviewView();
                var window = Host(view);
                await view.Load(new Hit(file, File_(file), "", "", HitKinds.File), store, "");
                await Until(() => file.EndsWith(".pdf") ? ((ListBox)view.FindName("PdfPages")).Items.OfType<PdfPageItem>().FirstOrDefault()?.Image is { } image && Inked(image)
                    : file.EndsWith("x") && file[^4] is 'x' or 'p' ? Visuals((Grid)view.FindName("OfficePanel")).OfType<TextBlock>().Any(t => t.IsVisible && t.Text.Length > 0) || Visuals((Grid)view.FindName("OfficePanel")).OfType<SheetBoard>().Any()
                    : Board(view) is { } board ? board.Paper.Pieces.Any(p => p.Text.Contains(Decoy)) && board.Drawn.Contains(0)
                    : new TextRange(((RichTextBox)view.FindName("Text")).Document.ContentStart, ((RichTextBox)view.FindName("Text")).Document.ContentEnd).Text.Contains(Decoy), $"Passage: {file} can be read while another program has it open");
                window.Close();
            });

        await Try("fotos", () => Photos(root));
        if (wrong.Count > 0) throw new Exception($"FAIL: {wrong.Count} passages\n  " + string.Join("\n  ", wrong));
    }

    /// <summary>The real window: a photo of the row under the results is seen big in Scout, whatever is selected in the list.</summary>
    static async Task Photos(string root)
    {
        const BindingFlags any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        string library = Directory.CreateDirectory(Path.Combine(root, "album")).FullName;
        string text = Path.Combine(library, "Viaje topacio.txt");
        File.WriteAllText(text, "El topacio quedó en la caja.");
        var photos = Enumerable.Range(1, 4).Select(i => Path.Combine(library, $"Foto topacio {i}.png")).ToArray();
        foreach (string photo in photos) WritePicture(photo);
        string inner = Directory.CreateDirectory(Path.Combine(library, "Guardado")).FullName, note = Path.Combine(inner, "Nota.txt");
        File.WriteAllText(note, "Aquí se guarda el topacio.");
        string report = Path.Combine(inner, "Residencia.docx");
        WriteReport(report);
        File.SetLastWriteTime(report, DateTime.Now.AddDays(-1));
        new ScoutSettings { Roots = [library], UILanguage = "es-MX", SemanticEnabled = false, StartWithWindows = false, UseWindowsKey = false, UseBackdrop = false, UseAnimations = false, CompactLauncher = false }.Save();
        var window = new MainWindow { ManualInitialization = true, ShowInTaskbar = false, Left = -25000, Top = -25000, Width = 730 };
        object? Get(string name) => typeof(MainWindow).GetField(name, any)!.GetValue(window);
        try
        {
            ((System.Windows.Forms.NotifyIcon)Get("tray")!).Visible = false;
            window.Show();
            await ((Task)typeof(MainWindow).GetMethod("InitializeIndex", any)!.Invoke(window, null)!).WaitAsync(TimeSpan.FromSeconds(20));
            var store = (IndexStore)Get("store")!;
            await store.IndexMetadataAsync([library], null, default);
            while (await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256, default) > 0) { }
            async Task Search()
            {
                window.QueryBox.Text = "topacio";
                ((DispatcherTimer)Get("searchTimer")!).Stop();
                await ((Task)typeof(MainWindow).GetMethod("RefreshResults", any)!.Invoke(window, [false])!).WaitAsync(TimeSpan.FromSeconds(20));
                await Settle();
            }
            await Search();
            var shelf = (PhotoShelf)Get("photoShelf")!;
            var row = Visuals(shelf).OfType<Button>().Where(b => photos.Any(p => System.Windows.Automation.AutomationProperties.GetName(b) == Path.GetFileName(p))).ToArray();
            Check(row.Length == 4, $"Photos: the four are in their row, {row.Length} of {shelf.Count}");
            foreach (string selected in new[] { "the text", "nothing" })
            {
                window.Results.SelectedItem = selected == "nothing" ? null : window.Results.Items.OfType<ResultItem>().First(r => r.Hit.Path == text);
                await Settle();
                string wanted = photos.Single(p => Path.GetFileName(p) == System.Windows.Automation.AutomationProperties.GetName(row[2]));
                row[2].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Until(() => (bool)Get("previewOpen")! && (string?)Get("previewPath") == wanted && window.PreviewHost.Children.OfType<PreviewView>().FirstOrDefault()?.FindName("Picture") is Image { IsVisible: true, Source: not null },
                    $"Photos: the one that is pressed is seen big in Scout, with {selected} selected in the list");
                Check(!window.LauncherPanel.IsVisible, "Photos: and it takes the whole panel");
                Save(window, "Foto-" + (selected == "nothing" ? "2" : "1"));
                typeof(MainWindow).GetMethod("ClosePreview", any)!.Invoke(window, null);
                await Settle();
            }

            // From a folder to one of its files, and back one step each time.
            var folder = new ResultItem(new Hit("Guardado", inner, library, "", HitKinds.Folder), ResultGroups.Documents);
            Check(MainWindow.PrimaryLabel(folder) == UiStrings.MenuPreview, "Photos: the button of a folder says what Enter does");
            await ((Task)typeof(MainWindow).GetMethod("ExecuteItem", any)!.Invoke(window, [folder])!).WaitAsync(TimeSpan.FromSeconds(20));
            PreviewView? Big() => window.PreviewHost.Children.OfType<PreviewView>().LastOrDefault();
            ListBox? Inside() => (ListBox?)Big()?.FindName("FolderItems");
            await Until(() => Inside()?.Items.Count > 0, "Photos: Enter on a folder shows it in Scout");
            var items = Inside()!;
            Save(window, "Carpeta-en-la-ventana");
            items.SelectedItem = items.Items.OfType<PreviewView.PlaceEntry>().First(r => r.Path == note);
            items.UpdateLayout();
            Send(items, System.Windows.Input.Key.Enter);
            await Until(() => (string?)Get("previewPath") == note && Big()?.FindName("Text") is RichTextBox box && InSight(box, "topacio"), "Photos: and what is in it too");
            typeof(MainWindow).GetMethod("BackFromPreview", any)!.Invoke(window, null);
            await Until(() => (string?)Get("previewPath") == inner && Inside()?.SelectedItem is PreviewView.PlaceEntry { } row && row.Path == note, "Photos: Esc goes back to the folder, at the file that was being seen");
            // A Word document is seen beside the list of the folder, and grows from there without being read again.
            items = Inside()!;
            items.SelectedItem = items.Items.OfType<PreviewView.PlaceEntry>().First(r => r.Path == report);
            await Until(() => Big()?.Inside is { } side && Board(side) is { IsVisible: true } board && board.Drawn.Any(), "Folder: a document of Word is drawn beside the list of its folder");
            await Task.Delay(400);
            Save(window, "Carpeta-con-documento");
            var beside = Big()!.Inside!;
            Scroller(beside).ScrollToVerticalOffset(Scroller(beside).ScrollableHeight); await Settle();
            int reading = Board(beside)!.Page;
            Click(beside, "MaximizeButton");
            await Until(() => (string?)Get("previewPath") == report && ReferenceEquals(Big(), beside) && !beside.Beside, "Folder: its button makes it big, and it is the same document");
            await Settle();
            Check(reading > 0 && Board(beside)!.Page == reading && !window.LauncherPanel.IsVisible, $"Folder: at the page that was being read, {reading + 1} and {Board(beside)!.Page + 1}");
            Save(window, "Carpeta-documento-grande");
            typeof(MainWindow).GetMethod("BackFromPreview", any)!.Invoke(window, null);
            await Until(() => (string?)Get("previewPath") == inner && Inside()?.SelectedItem is PreviewView.PlaceEntry { } row && row.Path == report && Big()?.Inside is not null, "Folder: and Esc goes back to its list, with it chosen");
            typeof(MainWindow).GetMethod("BackFromPreview", any)!.Invoke(window, null);
            await Settle();
            Check(!(bool)Get("previewOpen")! && window.LauncherPanel.IsVisible, "Photos: and then to the results");
        }
        finally { typeof(MainWindow).GetField("exiting", any)!.SetValue(window, true); window.Close(); }
    }

    static bool InSight(RichTextBox box, string words)
    {
        if (!box.IsVisible) return false;
        for (var at = box.Document.ContentStart; at is not null; at = at.GetNextContextPosition(LogicalDirection.Forward))
        {
            if (at.GetPointerContext(LogicalDirection.Forward) != TextPointerContext.ElementStart || at.GetAdjacentElement(LogicalDirection.Forward) is not Paragraph paragraph) continue;
            int start = new TextRange(paragraph.ContentStart, paragraph.ContentEnd).Text.IndexOf(words, StringComparison.Ordinal);
            if (start < 0) continue;
            for (var here = paragraph.ContentStart; here is not null && here.CompareTo(paragraph.ContentEnd) < 0; here = here.GetNextContextPosition(LogicalDirection.Forward))
            {
                if (here.GetPointerContext(LogicalDirection.Forward) != TextPointerContext.Text) continue;
                int run = here.GetTextRunLength(LogicalDirection.Forward);
                if (start >= run) { start -= run; continue; }
                var place = here.GetPositionAtOffset(start)!.GetCharacterRect(LogicalDirection.Forward);
                return place.Top >= 0 && place.Bottom <= box.ActualHeight;
            }
        }
        return false;
    }

    /// <summary>The page is drawn, and the part of it that has the passage is inside the reader.</summary>
    static bool PdfPassage(PreviewView view, int number, double from, double to)
    {
        var pages = (ListBox)view.FindName("PdfPages");
        if (pages.Items.Count < number || pages.ItemContainerGenerator.ContainerFromIndex(number - 1) is not FrameworkElement { IsVisible: true } card) return false;
        var item = (PdfPageItem)pages.Items[number - 1];
        if (item.Image is null || !Inked(item.Image)) return false;
        double top = card.TransformToAncestor(pages).Transform(new Point()).Y;
        return top + from * item.Height >= 0 && top + to * item.Height <= pages.ActualHeight;
    }

    /// <summary>It is a page with letters, not only its paper.</summary>
    static bool Inked(BitmapSource image)
    {
        var flat = new FormatConvertedBitmap(image, PixelFormats.Gray8, null, 0);
        var pixels = new byte[flat.PixelWidth * flat.PixelHeight];
        flat.CopyPixels(pixels, flat.PixelWidth, 0);
        return pixels.Count(p => p < 100) > pixels.Length / 1000;
    }
}
