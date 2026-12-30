using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Xml.Linq;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scout;
using Scout.Core;
using Scout.Glass;

// The windows and pages Scout opens apart from the bar, with invented data: no network, index, settings or tray.
// Each one is drawn over a wallpaper of colors, because the blur of Windows does not reach an offscreen drawing.
internal static class Program
{
    static int checks;
    static readonly string Renders = Path.Combine(AppContext.BaseDirectory, "renders");

    [STAThread]
    static void Main()
    {
        // A server without a screen comes with the animations of Windows off, and WPF asks only once.
        bool touches = Environment.GetCommandLineArgs().Contains("--touches");
        if (touches) TouchChecks.AllowAnimations();
        Directory.CreateDirectory(Renders);
        App.SuppressAutomaticStartup = true;
        var app = new App();
        app.InitializeComponent();
        ButtonCapsule.Attach(); LiquidThumb.AttachToAll();
        UiText.Configure("es-MX");
        ThemePalette.Apply(app.Resources, "Oscuro", "ShellViolet", new(false, false));
        UiIcons.PreferMaterial = true;
        if (touches)
        {
            Check(Motion.Enabled, "touches: Windows lets things move in this session");
            TouchChecks.Run(Check, Page, Pump, Draw);
            // And once more for whoever has the animations off.
            app.Resources["UseAnimations"] = false;
            Check(!Motion.Enabled, "touches: with the animations of Scout off nothing moves");
            TouchChecks.Run(Check, Page, Pump, Draw);
            Console.WriteLine($"{checks} touch checks passed.");
            Environment.Exit(0);
        }
        // The touches go on their own, with --touches: they need the animations on, and this run has a time limit.
        MotionChecks.Run(Check);
        Veil();
        Icons();
        Updater();
        Settings();
        Dialogs();
        Failures();
        Filters();
        Photos();
        Selector();
        FavoritesAndFolders();
        Status();
        Storage();
        Internals();
        Pages();
        Services();
        Tray();
        BrowserRow();
        Notices();
        NoticeOverDocument();
        NoticeWithoutScout(); WithoutFocus(); Thickness();
        Menus(); MenuRows(); Red();
        DropDowns();
        Levels();
        Nothing();
        Plain();
        ScrollBars();
        Music();
        Completion();
        Sample();
        LargeText();
        LargeWindows();
        Buttons();
        Pressed();
        Console.WriteLine($"{checks} screen checks passed.");
        Environment.Exit(0);
    }

    /// <summary>The text of Windows while the windows are drawn again. Their other checks were already done at 100 %.</summary>
    static double text = 1;
    static readonly List<string> cut = [];

    /// <summary>Every window and page of this suite with the text of Windows at 150 and at 225 %.</summary>
    static void LargeWindows()
    {
        // These drawings are for the text: the soft edge of the lists, already seen at 100 %, only makes them slower here.
        var soft = ScrollEdge.Softness; ScrollEdge.Softness = null;
        foreach (double size in new[] { 1.5, 2.25 })
        {
            TextScale.Pretend(text = size);
            Updater(); Settings(); Dialogs(); FavoritesAndFolders(); Status(); Storage(); Internals(); Pages(); Tray(); BrowserRow(); Permissions();
        }
        TextScale.Pretend(text = 1); ScrollEdge.Softness = soft;
        foreach (string line in cut) Console.WriteLine("CUT " + line);
        Check(cut.Count == 0, "text size: no window cuts its text at 150 or 225 %");
    }

    /// <summary>Text that is wider or taller than what holds it. What scrolls or ends in dots is not cut.</summary>
    static void LookForCuts(FrameworkElement content, string name)
    {
        foreach (var words in Tree(content).OfType<TextBlock>().Where(t => t.IsVisible && t.Text.Trim().Length > 0 && t.TextTrimming == TextTrimming.None))
            for (DependencyObject? at = words; at is FrameworkElement piece && at is not ScrollContentPresenter && at != content; at = VisualTreeHelper.GetParent(at))
                if (System.Windows.Controls.Primitives.LayoutInformation.GetLayoutClip(piece) is { } clip && !clip.Bounds.Contains(Rect.Inflate(new Rect(piece.RenderSize), -1.5, -1.5)))
                {
                    cut.Add($"{name}: «{words.Text[..Math.Min(40, words.Text.Length)]}» in {piece.GetType().Name} {piece.Name}");
                    break;
                }
    }

    static void Updater()
    {
        var source = new ScoutUpdateSource(new Uri("https://example.com/scout.json"), ["example.com"]);
        const string notes = "## Nuevo\n- Vista previa de PDF más rápida\n- Menús con submenús\n- El cristal se adapta al fondo\n## Correcciones\n- La búsqueda ya no pierde **la última letra**\n- Los accesos directos `.lnk` abren a la primera\n- El volumen responde al girar la rueda\n- La lista conserva su lugar al volver";
        var release = new ScoutUpdateRelease(1, "Scout", "win-x64", "0.14.1", new("https://example.com/scout.zip"), 61L << 20, new string('A', 64), new string('B', 64),
            new("https://example.com/"), DateTimeOffset.UnixEpoch, notes);
        var download = new UpdateDownload(release, source);
        void Set(string name, object? value) => typeof(UpdateDownload).GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(download, value);
        var window = new UpdaterWindow(download, "ShellViolet", () => Task.CompletedTask);
        Offscreen(window);
        T Find<T>(string name) where T : class => (T)window.FindName(name);
        var main = Find<Button>("ApplyButton"); var other = Find<Button>("LaterButton"); var title = Find<TextBlock>("Headline"); var detail = Find<TextBlock>("Detail");
        void Step(UpdateStep step) { Set("Step", step); ((Action?)typeof(UpdateDownload).GetField("Changed", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(download))?.Invoke(); Pump(450); }

        Check(title.Text == "Scout 0.14.1 está lista" && main.IsVisible && Equals(main.Content, "Actualizar") && detail.Text.StartsWith("61 MB"), "updater: the offer says the version and its size, and waits for the user");
        Draw(window, "updater-1-offer");
        Set("Done", 38L << 20); Set("Remaining", TimeSpan.FromSeconds(20)); Step(UpdateStep.Downloading);
        Check(!main.IsVisible && other.IsVisible && detail.Text == "62 % · 38 MB de 61 MB · falta menos de un minuto", "updater: while it downloads there is no main button and the time is rounded: " + detail.Text);
        Check(Math.Abs(Find<GlowRing>("Ring").Share - 0.62) < 0.001, "updater: the ring shows the same share as the text");
        Draw(window, "updater-2-downloading");
        Step(UpdateStep.Verifying);
        Check(Find<GlowRing>("Ring").Turning, "updater: checking the package has no percentage, so the ring turns");
        Step(UpdateStep.Ready);
        Check(title.Text == "Todo listo" && Equals(main.Content, "Reiniciar") && Equals(other.Content, "Al cerrar Scout") && Find<GlowRing>("Ring").Share == 1, "updater: ready offers to restart now or when Scout closes");
        Draw(window, "updater-3-ready");
        Set("Problem", UiStrings.UpdaterNoConnection); Step(UpdateStep.Failed);
        Check(Equals(main.Content, "Reintentar") && detail.Text.StartsWith("Se perdió la conexión"), "updater: a failure says what happened in one sentence");
        Draw(window, "updater-4-failed");
        window.Close();
        Step(UpdateStep.Ready);
        Check(!download.InstallOnExit, "updater: closing the window never installs by itself");
        var again = new UpdaterWindow(download, "ShellViolet", () => Task.CompletedTask);
        Offscreen(again);
        Check(((TextBlock)again.FindName("Headline")).Text == "Todo listo", "updater: opening it again finds the download where it was");
        bool closed = false; again.Closed += (_, _) => closed = true;
        ((Button)again.FindName("LaterButton")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Check(download.InstallOnExit && closed, "updater: 'when Scout closes' keeps the choice and closes the window");

        Check(UpdaterWindow.Left(TimeSpan.FromSeconds(59)) == "falta menos de un minuto" && UpdaterWindow.Left(TimeSpan.FromSeconds(61)) == "faltan unos 2 minutos", "updater: remaining time is rounded up");
        Check(UpdateDownload.Explain(new HttpRequestException("x"), false).Key == UiStrings.UpdaterNoConnection.Key
            && UpdateDownload.Explain(new InvalidDataException("x"), false).Key == UiStrings.UpdaterBadPackage.Key
            && UpdateDownload.Explain(new IOException("x", unchecked((int)0x80070070)), false).Key == UiStrings.UpdaterNoSpace.Key
            && UpdateDownload.Explain(new TaskCanceledException(), true).Key == UiStrings.UpdaterNoConnection.Key, "updater: connection, damaged package and full disk are told apart");
    }

    static void Settings()
    {
        // What the panel gives to the pages inside it: its colors, its width and 16 around.
        GlassPreview.Lens = false;
        var page = new PreferencesWindow(new ScoutSettings { BrandColor = "ShellViolet" }, PreferenceSection.Appearance, ["es-MX"], () => new TextBlock(), SampleStatus);
        var content = (FrameworkElement)page.Content; page.Content = null;
        var host = new Border { Child = content, Padding = new Thickness(12, 16, 12, 12) };
        host.Resources.MergedDictionaries.Add(ThemePalette.Glass);
        host.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Ink"); host.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "UiFont");
        ScrollEdge.SetSize(host, 24);
        var window = new Window { Content = host, Width = Wide(760), Height = 620, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize };
        TextScale.SetFactor(host, text);
        page.ApplyGlassStyle(Brushes.Transparent);
        Offscreen(window); Pump(400);
        Draw(window, "settings-1-appearance");
        var glass = Tree(window).OfType<CheckBox>().Single(box => System.Windows.Automation.AutomationProperties.GetName(box) == UiText.Get(UiStrings.SettingsTransparency));
        int sliders() => Tree(window).OfType<Slider>().Count(slider => slider.IsVisible);
        Check(sliders() == 3, "settings: with glass, its three sliders are at hand");
        var sample = Tree(window).OfType<GlassSample>().Single();
        Check(sample.IsVisible && sample.UseBackdrop && sample.BackdropTint == page.Tint && sample.LiquidGlassIntensity == page.LiquidGlassIntensity && sample.GlassRelief == page.GlassRelief, "settings: the sample shows the glass that is chosen");
        void Move(string name, double value) => Tree(content).OfType<Slider>().Single(slider => slider.Name == name).Value = value;
        int before = page.LiquidGlassIntensity;
        Move("LiquidGlassIntensity", 0); Pump(80); Check(sample.LiquidGlassIntensity == 0, "settings: the sample follows the slider while it moves"); Draw(window, "settings-1-no-lens");
        Move("LiquidGlassIntensity", before); Pump(80);
        glass.IsChecked = false; Pump(120);
        Check(sliders() == 0 && sample.IsVisible && !sample.UseBackdrop, "settings: without glass its sliders leave and the sample turns solid"); Draw(window, "settings-1-solid");
        glass.IsChecked = true; Pump(120); Check(sliders() == 3, "settings: they come back as they were");
        double[] Ends() => Tree(content).OfType<FrameworkElement>().Where(c => c is CheckBox or ComboBox or Scout.Glass.LiquidSegments && c.IsVisible).Select(c => Math.Round(c.TranslatePoint(new Point(c.ActualWidth - (c is CheckBox ? 4 : 0), 0), content).X)).Distinct().ToArray();
        Check(Ends().Length == 1, "settings: every control ends on the same line: " + string.Join(", ", Ends()));
        var tint = Tree(content).OfType<Slider>().Single(c => c.Name == "BackdropTint");
        tint.Value = 52; tint.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = System.Windows.Input.Mouse.LostMouseCaptureEvent }); Pump(50);
        Check(page.Tint == 60, "settings: letting go of the tint leaves it on the nearest of its three stops");
        page.SetSaveStatus(true); Draw(window, "settings-2-saved");
        if (text > 1) window.Height = 1500; // The whole section, to see that nothing in it is cut.
        var edges = new List<double>();
        foreach (var section in PreferenceSections.All.Where(value => value is not (PreferenceSection.Appearance or PreferenceSection.Storage)))
        {
            Tree(content).OfType<Button>().Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == UiText.Get(PreferenceSections.Label(section)) && b.Content is StackPanel).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            if (section is PreferenceSection.Status) Check(Tree(content).OfType<StatusView>().Single().IsVisible, "settings: the state of Scout is one of its sections");
            Pump(200); Check(Ends().Length <= (section is PreferenceSection.Widgets ? 3 : 1), $"settings: {section} keeps its controls on one line (Widgets, in its three columns): " + string.Join(", ", Ends())); Draw(window, "settings-3-" + section);
            var body = (FrameworkElement)Tree(content).OfType<ScrollViewer>().Single(one => one.Content is StackPanel { MaxWidth: < 2000 }).Content; edges.Add(Math.Round(body.TranslatePoint(new Point(body.ActualWidth, 0), content).X, 1));
        }
        Check(edges.Distinct().Count() == 1, "settings: the cards of every section end on the same line: " + string.Join(", ", edges));
        ShortcutPage(window, content, page);
        var filter = Tree(content).OfType<TextBox>().Single(c => c.Name == "SettingsFilter"); filter.Text = "diagnostico"; Pump(200);
        Check(Tree(content).OfType<StatusView>().Any(view => view.IsVisible), "settings: looking for diagnostics finds the state of Scout");
        filter.Text = "scout"; Pump(200);
        Draw(window, "settings-4-search");
        window.Close();
    }

    // Every shortcut in its line, with one that was already somebody else's and one added by the user.
    static void ShortcutPage(Window window, FrameworkElement content, PreferencesWindow page)
    {
        void Go(PreferenceSection section) => Tree(content).OfType<Button>().Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == UiText.Get(PreferenceSections.Label(section)) && b.Content is StackPanel).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        double height = window.Height;
        window.Height = 1500; Go(PreferenceSection.Shortcuts); Pump(200);
        ShortcutKeys[] Keys() => Tree(content).OfType<ShortcutKeys>().Where(keys => keys.IsVisible).ToArray();
        ShortcutKeys Of(string id) => Keys().Single(keys => keys.Chord == page.Shortcuts[id].Chord);
        double[] ends = Keys().Select(keys => Math.Round(keys.TranslatePoint(new Point(keys.ActualWidth, 0), content).X)).Distinct().ToArray();
        Check(Keys().Length == 1 + ShortcutMap.All.Count() && ends.Length == 1, $"shortcuts: every action has its line and they end together ({Keys().Length}: {string.Join(", ", ends)})");
        double line = Tree(content).OfType<CheckBox>().Where(c => c.IsVisible).Select(c => c.TranslatePoint(new Point(c.ActualWidth - 4, 0), content).X).First();
        Check(Math.Abs(ends[0] - line) <= 1, $"shortcuts: the keys end on the line of the other controls ({ends[0]}, {line:0.#})");
        Check(Keys().SelectMany(Tree).OfType<TextBlock>().All(t => t.FontSize >= 12) && Keys().All(keys => keys.ActualHeight >= 32), "shortcuts: no key is written under 12 nor is its button lower than 32");
        Of(ShortcutMap.Widgets).Pressed!(new(Hotkeys.Control, 'R')); Pump(80);
        Check(page.Shortcuts[ShortcutMap.Widgets].Key == 'G' && Tree(content).OfType<TextBlock>().Any(t => t.IsVisible && t.Text == UiText.Get(UiStrings.ShortcutTaken, "Ctrl R", UiText.Get(UiStrings.NowPlayingTitle))), "shortcuts: keys that belong to another are not taken, and it says whose they are");
        Draw(window, "settings-5-shortcut-taken");
        if (text == 1)
        {
            var ways = new[] { UiStrings.ShortcutSwap, UiStrings.Cancel }.Select(name => Tree(content).OfType<Button>().Single(b => b.IsVisible && Equals(b.Content, UiText.Get(name)))).Select(b => b.TranslatePoint(default, content).Y).ToArray();
            Check(Math.Abs(ways[0] - ways[1]) < 1, "shortcuts: swapping and leaving it are side by side");
        }
        Tree(content).OfType<Button>().Single(b => b.IsVisible && Equals(b.Content, UiText.Get(UiStrings.ShortcutSwap))).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Pump(80);
        Check(page.Shortcuts[ShortcutMap.Widgets].Key == 'R' && page.Shortcuts[ShortcutMap.NowPlaying].Key == 'G', "shortcuts: one press swaps them");
        Of(ShortcutMap.Preferences).Pressed!(new(0, 'P')); Pump(80);
        Check(page.Shortcuts[ShortcutMap.Preferences].Key != 'P' && Tree(content).OfType<TextBlock>().Any(t => t.IsVisible && t.Text == UiText.Get(UiStrings.ShortcutWrites)), "shortcuts: a letter alone is refused, and it says why");
        var add = Tree(content).OfType<ComboBox>().Single(c => c.Name == "ShortcutAdd");
        add.IsDropDownOpen = true; Pump(120);
        add.SelectedItem = add.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, ShortcutMap.CommandPrefix + "timer")); add.IsDropDownOpen = false; Pump(200);
        Check(page.Shortcuts.Commands.Single().Id == ShortcutMap.CommandPrefix + "timer", "shortcuts: choosing a command adds it");
        var mine = Keys().Single(keys => System.Windows.Automation.AutomationProperties.GetName(keys).StartsWith(UiText.Get(UiStrings.ShortcutTimer), StringComparison.Ordinal));
        Check(mine.Listening, "shortcuts: a new command asks for its keys right away");
        mine.Pressed!(new(Hotkeys.Control | Hotkeys.Shift, 'T')); Pump(80);
        var saved = new ScoutSettings(); page.SaveTo(saved);
        Check(saved.Shortcuts.Select(one => one.Id).Order().SequenceEqual(new[] { ShortcutMap.CommandPrefix + "timer", ShortcutMap.NowPlaying, ShortcutMap.Widgets }.Order()), "shortcuts: only what changed is kept: " + string.Join(", ", saved.Shortcuts.Select(one => one.Id)));
        Draw(window, "settings-6-shortcuts-changed");
        Tree(content).OfType<Button>().Single(b => b.IsVisible && Equals(b.Content, UiText.Get(UiStrings.ShortcutRestoreAction))).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Pump(80);
        Check(page.Shortcuts[ShortcutMap.Widgets].Key == 'G' && page.Shortcuts.Commands.Count() == 1, "shortcuts: starting over leaves the factory keys and the commands of the user");
        window.Height = height;
        Modes(page, content, window);
    }

    /// <summary>The modes of the user: what is written and, under it, what was understood.</summary>
    static void Modes(PreferencesWindow page, FrameworkElement content, Window window)
    {
        double height = window.Height; window.Height = 900;
        Tree(content).OfType<Button>().Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == UiText.Get(PreferenceSections.Label(PreferenceSection.Voice)) && b.Content is StackPanel).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Pump(300);
        var add = Tree(content).OfType<Button>().Single(b => b.Name == "ModeAdd");
        void Press(Button button) { button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Pump(120); }
        TextBox[] Fields(UiString name) => Tree(content).OfType<TextBox>().Where(box => System.Windows.Automation.AutomationProperties.GetName(box) == UiText.Get(name)).ToArray();
        bool Reads(string words) => Tree(content).OfType<TextBlock>().Any(t => t.IsVisible && t.Text.StartsWith(words, StringComparison.Ordinal));
        Press(add);
        Check(page.Modes is [{ Name.Length: > 0 }] && Reads(UiText.Get(UiStrings.ModeUnderstood, "")), "modes: the first one comes written, and says what it will do");
        Press(add); Press(add);
        Fields(UiStrings.ModeName)[2].Text = "Trabajo"; Fields(UiStrings.ModeDoes)[2].Text = "pon pausa y ordena mi vida"; Pump(120);
        Check(Reads(UiText.Get(UiStrings.ModeNotUnderstood, "ordena mi vida")), "modes: what is not an order is named under it");
        Check(Fields(UiStrings.ModeName).All(box => box.ActualHeight >= 36) && Fields(UiStrings.ModeDoes).All(box => box.ActualHeight >= 36), "modes: the fields are 36 high");
        add.BringIntoView(); Pump(200);
        Draw(window, "settings-7-modes");
        var saved = new ScoutSettings(); page.SaveTo(saved);
        Check(saved.Modes.Select(mode => mode.Name).SequenceEqual(new[] { UiText.Get(UiStrings.ModeStudy), UiText.Get(UiStrings.ModeSleep), "Trabajo" }), "modes: they are kept");
        Press(Tree(content).OfType<Button>().Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == UiText.Get(UiStrings.ShortcutRemove, "Trabajo")));
        Check(page.Modes.Count == 2, "modes: the X removes one");
        window.Height = height;
    }

    static void Dialogs()
    {
        var owner = new Window { Width = 700, Height = 420, WindowStyle = WindowStyle.None, Content = new Border { CornerRadius = new CornerRadius(20) } };
        Offscreen(owner);
        Question[] questions =
        [
            new(UiText.Get(UiStrings.AskRecycle, 14), UiText.Get(UiStrings.AskRecycleAfter, "2.4 GB"), UiText.Get(UiStrings.AskRecycleAction), Destroys: true),
            SystemActions.About(CommandCatalog.All.Single(command => command.Id == "shutdown")),
            new(UiText.Get(UiStrings.AskWindowsSearchOff), UiText.Get(UiStrings.AskWindowsSearchOffAfter), UiText.Get(UiStrings.AskWindowsSearchOffAction), Commands: "sc config WSearch start= disabled\nsc stop WSearch"),
            new(UiText.Get(UiStrings.AskForgetLearning), UiText.Get(UiStrings.AskForgetLearningAfter), UiText.Get(UiStrings.SettingsForget), Destroys: true),
            new(UiText.Get(UiStrings.AskPageOff, "WhatsApp Web"), UiText.Get(UiStrings.AskPageOffAfter), UiText.Get(UiStrings.AskPageOffAction)),
            new(UiText.Get(UiStrings.AskReplaceTimer, "10 min"), UiText.Get(UiStrings.AskReplaceTimerAfter, "25 min"), UiText.Get(UiStrings.AskReplaceTimerAction)),
            PagePermission.About(Microsoft.Web.WebView2.Core.CoreWebView2PermissionKind.ClipboardRead, "ejemplo.com"),
        ];
        for (int i = 0; i < questions.Length; i++)
        {
            var dialog = ConfirmDialog.Create(owner, questions[i]); Offscreen(dialog); Pump(100);
            var buttons = Tree(dialog).OfType<Button>().ToArray();
            Check(dialog.Surface.ActualWidth == 420 && dialog.Surface.CornerRadius.TopLeft == 23 && buttons.Length == 2 && buttons[0].IsCancel, "dialog: 420 wide, Cancel first and no second way to close: " + questions[i].Title);
            Check(System.Windows.Automation.AutomationProperties.GetName(buttons[1]) == questions[i].Action && !buttons[1].IsDefault, "dialog: the button says what it does: " + questions[i].Action);
            var enter = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(dialog)!, 0, System.Windows.Input.Key.Enter) { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
            buttons[1].RaiseEvent(enter);
            Check(enter.Handled == questions[i].Destroys, "dialog: Enter only fails to press what deletes something: " + questions[i].Action);
            dialog.SetMaterial(true, BlackGlass.DesignedTint); Pump(50); Draw(dialog, "dialog-" + (i + 1)); dialog.Close();
        }
        // With Windows in light it is the same: it opens over the bar, which is dark.
        try
        {
            ThemePalette.Apply(Application.Current.Resources, "Claro", "ShellViolet", new(false, false));
            var light = ConfirmDialog.Create(owner, questions[3]); Offscreen(light); light.SetMaterial(true, BlackGlass.DesignedTint); Pump(100); Draw(light, "dialog-light");
            Check(light.Surface.Background is LinearGradientBrush black && black.GradientStops.All(stop => stop.Color.A == 255), "dialog: over the bar it is dark with Windows in light, and nothing shows through"); light.Close();
            var exit = ConfirmDialog.Create(owner, new(UiText.Get(UiStrings.QuitScout), UiText.Get(UiStrings.AskQuitAfter), UiText.Get(UiStrings.AskQuit))); Offscreen(exit); exit.SetMaterial(true, BlackGlass.DesignedTint); Pump(100); Draw(exit, "dialog-exit"); exit.Close();
        }
        finally { ThemePalette.Apply(Application.Current.Resources, "Oscuro", "ShellViolet", new(false, false)); }
        var shades = ConfirmDialog.Shade.Over(owner);
        Check(shades.Count == 1, "dialog: what waits behind is darkened"); foreach (var shade in shades) shade.Remove();
        owner.Close();
    }

    static void Filters()
    {
        Check(SearchFilters.Step(SearchModes.All, false) == SearchModes.Documents && SearchFilters.Step(SearchModes.Documents, false) == SearchModes.Photos && SearchFilters.Step(SearchModes.Photos, false) == SearchModes.Apps, "filters: Tab walks them in order");
        Check(SearchFilters.Step(SearchModes.Web, false) is null && SearchFilters.Step(SearchModes.All, true) is null, "filters: past either end Tab goes on as usual");
        var filters = new SearchFilters(); var row = filters.Row; row.Margin = new Thickness(16); row.HorizontalAlignment = HorizontalAlignment.Left;
        string Parts() => string.Join("|", Tree(row).OfType<TextBlock>().Select(text => text.Text));
        var window = new Window { Width = 520, Height = 96, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Content = new Border { Child = row } }; window.SetResourceReference(Control.FontFamilyProperty, "UiFont");
        Offscreen(window); Pump(600);
        Check(row.SelectedIndex == 0 && Parts() == "Todo|Documentos|Fotos|Más ▾", "filters: four parts in sight and the rest in the last one: " + Parts());
        Draw(window, "filters");
        string? chosen = null; int times = 0; filters.Chosen += mode => { chosen = mode; times++; };
        row.SelectedKey = SearchModes.Photos; Pump(600);
        Check(chosen == SearchModes.Photos && filters.Selected == SearchModes.Photos && times == 1, "filters: pressing Photos searches photos, once"); Draw(window, "filters-photos");
        filters.Selected = SearchModes.Videos; Pump(100);
        Check(chosen == SearchModes.Videos && times == 2 && row.SelectedKey == SearchFilters.MoreKey && Parts() == "Todo|Documentos|Fotos|Videos ▾", "filters: the last part says what was chosen in its list: " + Parts()); Draw(window, "filters-more");
        filters.Selected = SearchModes.All; Pump(100);
        Check(times == 3 && row.SelectedIndex == 0 && Parts().EndsWith("Más ▾"), "filters: back to everything, the last part is again the rest");
        row.SelectedKey = SearchFilters.MoreKey; Pump(100);
        Check(filters.Rest.IsOpen && filters.Rest.Items.Count == SearchFilters.All.Length - SearchFilters.InSight && times == 3, "filters: the last part opens the list and searches nothing yet");
        filters.Rest.IsOpen = false; Pump(300);
        Check(row.SelectedIndex == 0 && filters.Selected == SearchModes.All, "filters: closing the list without choosing leaves things as they were");
        window.Close();
    }

    /// <summary>The photos as a grid and as the row under the results, with pictures made here.</summary>
    static void Photos()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ScoutPhotos-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        try
        {
            ResultItem Photo(int n)
            {
                string path = Path.Combine(folder, $"foto {n}.png");
                var drawing = new DrawingVisual();
                using (var canvas = drawing.RenderOpen())
                {
                    canvas.DrawRectangle(new LinearGradientBrush(Color.FromRgb((byte)(60 + n * 20), 140, 200), Color.FromRgb(240, (byte)(200 - n * 12), 120), 90), null, new Rect(0, 0, 640, 480));
                    canvas.DrawEllipse(Brushes.White, null, new Point(120 + n * 45, 130), 50, 50);
                }
                var bitmap = new RenderTargetBitmap(640, 480, 96, 96, PixelFormats.Pbgra32); bitmap.Render(drawing);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using (var file = File.Create(path)) encoder.Save(file);
                return new(new(Path.GetFileName(path), path, folder, "", HitKinds.File), ResultGroups.Photos);
            }
            var photos = Enumerable.Range(0, 8).Select(Photo).ToArray();
            var list = new ListBox { Width = 603, Height = 460, Background = Brushes.Transparent, BorderThickness = new Thickness(0), ItemTemplate = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(TextBlock)) } };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled); ScrollViewer.SetCanContentScroll(list, true);
            VirtualizingPanel.SetScrollUnit(list, ScrollUnit.Pixel); VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling); VirtualizingPanel.SetIsVirtualizingWhenGrouping(list, true);
            list.GroupStyle.Add(new GroupStyle());
            var view = new ListCollectionView(photos); view.GroupDescriptions.Add(new PropertyGroupDescription("Group")); list.ItemsSource = view;
            var (rowTemplate, rowPanel) = (list.ItemTemplate, list.ItemsPanel);
            var window = new Window { Width = 640, Height = 500, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Content = list }; window.SetResourceReference(Control.FontFamilyProperty, "UiFont");
            Offscreen(window); Pump(200);
            MainWindow.LayPhotos(list); list.SelectedIndex = 0; Pump(200);
            var tiles = Tree(list).OfType<PhotoTile>().ToArray();
            for (int wait = 0; wait < 40 && !tiles.All(tile => tile.ShowsPicture); wait++) Pump(100);
            Check(tiles.Length == 8 && tiles.All(tile => tile.ShowsPicture), "photos: every photo shows its picture: " + tiles.Count(tile => tile.ShowsPicture) + " of " + tiles.Length);
            Point At(int n) => tiles[n].TranslatePoint(new Point(), list);
            Check(At(1).Y == At(0).Y && At(2).X > At(1).X && At(3).Y > At(0).Y + PhotoTile.PictureHeight && Math.Abs(At(3).X - At(0).X) < 1, "photos: three in each row");
            Draw(window, "photos-grid");
            list.ScrollIntoView(photos[7]); Pump(200);
            Check(At(7).Y >= 0 && At(7).Y < list.ActualHeight, "photos: going down brings the last one into view");
            list.ItemTemplate = rowTemplate; list.ItemsPanel = rowPanel; ScrollViewer.SetCanContentScroll(list, true); Pump(200);
            Check(!Tree(list).OfType<PhotoTile>().Any() && list.SelectedIndex == 0, "photos: back to everything it is a list again, with the same one chosen");
            window.Close();
            Check(MainWindow.PhotoStep(0, 8, Key.Down) == 3 && MainWindow.PhotoStep(5, 8, Key.Down) == 7 && MainWindow.PhotoStep(7, 8, Key.Down) == 7 && MainWindow.PhotoStep(1, 8, Key.Up) == 1 && MainWindow.PhotoStep(4, 8, Key.Up) == 1 && MainWindow.PhotoStep(0, 8, Key.Left) == 0 && MainWindow.PhotoStep(7, 8, Key.Right) == 7 && MainWindow.PhotoStep(-1, 8, Key.Down) == 0 && MainWindow.PhotoStep(0, 8, Key.Enter) is null, "photos: the arrows move by rows and by columns, and stop at the edges");

            var letter = new ResultItem(new("carta.docx", Path.Combine(folder, "carta.docx"), folder, "", HitKinds.File), ResultGroups.Documents);
            ResultItem Found(ResultItem photo) => new(photo.Hit, ResultGroups.Documents);
            var mixed = photos.Select(Found).Prepend(letter).ToList(); var taken = PhotoShelf.Take(mixed);
            var few = photos.Take(2).Select(Found).Prepend(letter).ToList(); var alone = photos.Select(Found).ToList();
            Check(taken.Count == 8 && mixed.Count == 1 && PhotoShelf.Take(few).Count == 0 && few.Count == 3 && PhotoShelf.Take(alone).Count == 0 && alone.Count == 8, "photos: they get their own row only when there are several and something else to show");
            var shelf = new PhotoShelf { Width = 590 }; ResultItem? opened = null; bool asked = false; shelf.Opened += item => opened = item; shelf.AllAsked += () => asked = true; shelf.Show(taken);
            var below = new Window { Width = 620, Height = 140, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Content = shelf }; below.SetResourceReference(Control.FontFamilyProperty, "UiFont");
            Offscreen(below); Pump(300);
            var small = Tree(shelf).OfType<PhotoTile>().ToArray();
            for (int wait = 0; wait < 40 && !small.All(tile => tile.ShowsPicture); wait++) Pump(100);
            var buttons = Tree(shelf).OfType<Button>().ToArray();
            Check(small.Length == PhotoShelf.InSight && small.All(tile => tile.ShowsPicture) && buttons.Length == PhotoShelf.InSight + 1, "photos: the row shows the first five");
            Draw(below, "photos-shelf");
            foreach (var button in buttons) button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(asked && opened?.Hit.Path == photos[4].Hit.Path, "photos: each one opens and the title leads to all of them");
            below.Close();
        }
        finally { PhotoPictures.Forget(); try { Directory.Delete(folder, true); } catch (IOException) { } }
    }

    /// <summary>The selector, moved by hand frame by frame and drawn at each step.</summary>
    static void Selector()
    {
        // A machine without a screen has the animations of Windows off, and here the movement is what is looked at.
        bool still = !SystemParameters.ClientAreaAnimation;
        try
        {
            if (still) Animations(true);
            Check(Motion.Enabled, "selector: with animations on");
            MoveSelector();
        }
        finally { if (still) Animations(false); }
        var row = new LiquidSegments(); row.SetItems([("a", "Uno"), ("b", "Dos")]);
        if (!Motion.Enabled) { var window = Page(row, 300, 80); row.Press(0.5 * row.PartWidth); row.StopLoop(); row.Drag(1.5 * row.PartWidth); row.StopLoop(); row.Advance(1 / 60d); Check(row.Position == 1, "selector: with animations off it jumps to its place"); window.Close(); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SystemParametersInfo(uint action, uint number, IntPtr value, uint change);
    /// <summary>SPI_SETCLIENTAREAANIMATION, not saved. WPF keeps what it read before, so it is made to read again.</summary>
    static void Animations(bool on)
    {
        SystemParametersInfo(0x1043, 0, on ? 1 : 0, 0);
        typeof(SystemParameters).GetMethod("InvalidateCache", BindingFlags.Static | BindingFlags.NonPublic, Type.EmptyTypes)!.Invoke(null, null);
    }

    static void MoveSelector()
    {
        var row = new LiquidSegments { Margin = new Thickness(24), HorizontalAlignment = HorizontalAlignment.Center };
        row.SetItems([("a", "Todo"), ("b", "Apps"), ("c", "Archivos"), ("d", "Internet")]);
        var window = new Window { Width = 440, Height = 88, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Content = new Border { Child = row } }; window.SetResourceReference(Control.FontFamilyProperty, "UiFont");
        Offscreen(window);
        int chosen = 0; string last = ""; row.SelectionChanged += (_, key) => { chosen++; last = key; };
        void Go(double seconds) { row.StopLoop(); for (double t = 0; t < seconds; t += 1 / 120d) row.Advance(1 / 120d); row.UpdateLayout(); }
        double part = row.PartWidth;
        double At(double option) => (option + 0.5) * part;
        void Step(string name) => Draw(window, "selector-" + name);

        Check(!row.ShowsGlass && row.Position == 0, "selector: at rest the chosen one is flat"); Step("1-rest");
        row.Press(At(0)); Go(1 / 60d);
        Check(row.ShowsGlass && row.Lift > 0 && row.Position == 0, "selector: pressed and not moved, it changes within a frame or two");
        Go(0.4); Check(row.Lift > 0.99 && chosen == 0, "selector: held, it is glass and larger, and nothing is chosen yet"); Step("2-pressed");
        row.Drag(At(0) + 2); Go(0.2); Check(row.Position == 0, "selector: a hand that shakes does not move it");
        row.Drag(At(0.5)); Go(0.03); Check(row.Position is > 0 and < 0.5, "selector: it follows the hand"); Step("3-dragging");
        row.Drag(At(1.6)); Go(0.4); Check(Math.Abs(row.Position - 1.6) < 0.01 && chosen == 0, "selector: it stays under the pointer, also between two"); Step("4-between");
        row.Release(); Go(0.6);
        Check(chosen == 1 && last == "c" && row.Position == 2 && !row.ShowsGlass, "selector: let go, it takes the nearest one and is flat again"); Step("5-released");
        row.Press(At(0)); row.Release(); Go(0.05); Check(last == "a" && row.ShowsGlass && row.Position is > 0 and < 2, "selector: a click slides it there as glass");
        Go(0.8); Check(row.Position == 0 && !row.ShowsGlass, "selector: and it settles flat");
        row.Press(At(0)); row.Drag(At(-3)); Go(0.4); Check(row.RenderTransform.Value.OffsetX is < -4 and >= -6, "selector: past the end the row gives in, 6 at most"); Step("6-end");
        Check(row.Cancel() && chosen == 2, "selector: letting go of it another way chooses nothing"); Go(0.6);
        Check(row.RenderTransform.Value.OffsetX == 0 && row.SelectedKey == "a", "selector: and all is where it was");
        void Key(System.Windows.Input.Key key) => row.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(row)!, 0, key) { RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent });
        Key(System.Windows.Input.Key.End); Check(last == "d", "selector: End goes to the last one"); Go(0.05); Check(!row.ShowsGlass && row.Position > 0, "selector: with the keyboard it slides without glass");
        Key(System.Windows.Input.Key.Left); Check(last == "c", "selector: the arrows go one by one"); Key(System.Windows.Input.Key.Home); Key(System.Windows.Input.Key.Left); Check(last == "a", "selector: and stop at the end"); Go(0.8);
        int again = 0; row.ChosenAgain += () => again++; row.Press(At(0)); row.Release(); Check(again == 1, "selector: pressing the chosen one can mean something"); Go(0.8);

        var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(row);
        var options = peer.GetChildren();
        Check(options.Count == 4 && options[2].GetName() == "Archivos" && options.All(o => o.GetPattern(System.Windows.Automation.Peers.PatternInterface.SelectionItem) is not null), "selector: a screen reader finds its options");
        ((System.Windows.Automation.Provider.ISelectionItemProvider)options[2].GetPattern(System.Windows.Automation.Peers.PatternInterface.SelectionItem)).Select(); Check(row.SelectedKey == "c", "selector: and can choose one"); Go(0.8);
        ThemePalette.SetPlain(Application.Current.Resources, true); row.RefreshTheme(); row.Press(At(2)); Go(0.3);
        Check(!row.ShowsGlass && row.Lift > 0.99, "selector: without glass it grows and stays flat"); Step("7-plain"); row.Cancel(); Go(0.6);
        ThemePalette.SetPlain(Application.Current.Resources, false); row.RefreshTheme();
        window.Close();
    }

    static void Failures()
    {
        foreach (var language in new[] { "es-MX", "en-US" })
        {
            Exception Caught(Action run) { try { run(); } catch (Exception error) { return error; } throw new Exception("nothing failed"); }
            string missing = Path.Combine(Path.GetTempPath(), "screens-" + Guid.NewGuid().ToString("N") + ".txt");
            Check(PlainError.Reason(Caught(() => File.ReadAllText(missing))) == UiStrings.ErrorMissing, "errors: a file that left says so");
            using (var busy = File.Create(missing)) Check(PlainError.Reason(Caught(() => File.ReadAllText(missing))) == UiStrings.ErrorInUse, "errors: a busy file says who has it");
            File.Delete(missing);
            Check(PlainError.Reason(Caught(() => int.Parse("x"))) == UiStrings.ErrorUnknown, "errors: what .NET says in English is not shown");
            Check(PlainError.Text(Caught(() => throw new InvalidOperationException("Texto de Scout")), language) == "Texto de Scout", "errors: Scout's own sentence stays");
            var window = FailureWindow.Create(null, ScoutLocalization.Text(UiStrings.AppStartupFailedTitle, language), ScoutLocalization.Text(UiStrings.ErrorInUse, language), "IOException (0x80070020)", language);
            Offscreen(window); Pump(100);
            var buttons = Tree(window).OfType<Button>().ToArray();
            Check(buttons.Length == 2 && buttons[0].IsDefault && buttons[0].IsCancel, "errors: one main button, Enter and Esc close");
            if (language == "es-MX") Draw(window, "failure-1");
            buttons[1].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Pump(60);
            Check(Tree(window).OfType<TextBox>().Single().IsVisible, "errors: the technical part opens in place");
            if (language == "es-MX") Draw(window, "failure-2-technical"); window.Close();
        }
    }

    static StatusView SampleStatus()
    {
        var page = new StatusView();
        page.Phase.Text = UiText.Get(UiStrings.SemanticIndexingActive); page.Availability.Visibility = Visibility.Collapsed;
        void Area(TextBlock title, TextBlock headline, TextBlock detail, StatusRing ring, Button action, UiString name, UiString state, string note, double share, UiString does)
        { title.Text = UiText.Get(name); headline.Text = UiText.Get(state); detail.Text = note; ring.Fraction = share; action.Content = UiText.Get(does); action.Visibility = Visibility.Visible; }
        Area(page.FileTitle, page.FileHeadline, page.FileDetail, page.FileRing, page.FileAction, UiStrings.StatusTileFilesTitle, UiStrings.StatusTileUpToDate, UiText.Get(UiStrings.StatusTileFilesRead, 12480, 12480), 1, UiStrings.StatusUpdateFiles);
        Area(page.SemanticTitle, page.SemanticHeadline, page.SemanticDetail, page.SemanticRing, page.SemanticAction, UiStrings.StatusTileMeaningTitle, UiStrings.StatusTileProcessing, UiText.Get(UiStrings.StatusTileDocuments, 144, 214), 144 / 214d, UiStrings.Pause);
        Area(page.MediaTitle, page.MediaHeadline, page.MediaDetail, page.MediaRing, page.MediaAction, UiStrings.StatusTileMediaTitle, UiStrings.StatusTilePaused, UiText.Get(UiStrings.StatusTilePdfPages, "35%"), 0.35, UiStrings.Resume);
        page.MediaRing.IsDimmed = page.MediaRing.IsPaused = true; page.SemanticRing.IsActive = true;
        StatusDisk.Show(page, new(NtfsRuntimeState.Ready, 4, 0, 4, Service: NtfsServiceState.Running), false);
        page.HealthHeadline.Text = "Todo funciona"; page.EngineLine.Text = "Motor: CPU";
        var copy = new Button { Content = UiText.Get(UiStrings.StatusCopyReport), Margin = new Thickness(0) }; copy.SetResourceReference(FrameworkElement.StyleProperty, "QuietButton"); page.Actions.Children.Add(copy);
        return page;
    }

    static void Status()
    {
        var page = SampleStatus();
        var window = Page(new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, 560, 520); Pump(500); Draw(window, "status-1");
        double Right(Button button) => Math.Round(button.TranslatePoint(new Point(button.ActualWidth, 0), page).X);
        Check(Right(page.FileAction) == Right(page.SemanticAction) && Right(page.FileAction) == Right(page.MediaAction), "status: the actions end on the same line");
        Check(page.FileAction.ActualWidth > 0 && page.SemanticRing.ActualWidth == 60 && !page.EngineLine.IsVisible, "status: one card per area with its action, and the technical part stays folded");
        page.UpdateCard.Visibility = Visibility.Visible; page.UpdateHeadline.Text = "Descargando Scout 0.14.1"; page.UpdateDetail.Text = "62 % · 38 MB de 61 MB"; page.UpdateAction.Content = UiText.Get(UiStrings.UpdateSee); page.UpdateRing.Fraction = 0.62;
        Check(Equals(page.TechnicalDetails.Header, UiText.Get(UiStrings.All.Single(t => t.Key == "Surface.80"))), "status: the folded part has its name");
        page.TechnicalDetails.IsExpanded = true; Pump(500); Draw(window, "status-2-details");
        page.TechnicalDetails.BringIntoView(); page.Technical.BringIntoView(); Pump(300); Draw(window, "status-3-technical");
        page.TechnicalDetails.IsExpanded = false;
        void Disk(NtfsRuntimeState state, UiString says, UiString? does, bool preparing = false, bool component = false, bool brought = true)
        {
            StatusDisk.Show(page, new(state, 4, 0, state == NtfsRuntimeState.Ready ? 4 : 0, Service: component ? NtfsServiceState.Running : NtfsServiceState.Missing, PayloadAvailable: brought), preparing);
            Check(page.DiskHeadline.Text == UiText.Get(says) && (page.DiskAction.Visibility == Visibility.Visible) == (does is not null) && (does is null || Equals(page.DiskAction.Content, UiText.Get(does))), $"status: the disk says how it is and only offers what is missing: {state}");
        }
        Disk(NtfsRuntimeState.Ready, UiStrings.DiskReady, null, component: true); Check(page.DiskComponent.Visibility == Visibility.Collapsed, "status: the component is not offered twice");
        Disk(NtfsRuntimeState.Ready, UiStrings.DiskReady, null); Check(page.DiskComponent.Visibility == Visibility.Visible, "status: without the component it is offered with the technical details");
        StatusDisk.Show(page, new(NtfsRuntimeState.Ready, 4, 0, 4, Service: NtfsServiceState.Stopped), false); Check(page.DiskComponent.Visibility == Visibility.Collapsed, "status: a component at rest is not offered again");
        StatusDisk.Show(page, new(NtfsRuntimeState.Ready, 4, 0, 4, Service: NtfsServiceState.Running, AlwaysOn: true, PayloadAvailable: true), false); Check(page.DiskComponent.Visibility == Visibility.Visible && Equals(page.DiskComponent.Content, UiText.Get(UiStrings.DiskComponentUpdate)), "status: one that never closes can be brought up to date");
        Disk(NtfsRuntimeState.Ready, UiStrings.DiskReady, null, brought: false); Check(page.DiskComponent.Visibility == Visibility.Collapsed, "status: a download that does not bring the component does not offer it");
        Disk(NtfsRuntimeState.NoRoots, UiStrings.DiskNoFolders, null); Disk(NtfsRuntimeState.Compatible, UiStrings.DiskCompatible, null); Disk(NtfsRuntimeState.NotChecked, UiStrings.DiskChecking, null);
        Disk(NtfsRuntimeState.AuthorizationRequired, UiStrings.DiskPreparing, null, preparing: true); Disk(NtfsRuntimeState.Faulted, UiStrings.DiskRepair, UiStrings.DiskRepairAction);
        Disk(NtfsRuntimeState.AuthorizationRequired, UiStrings.DiskMissing, UiStrings.DiskPrepareAction); page.DiskCard.BringIntoView(); Pump(400); Draw(window, "status-4-disk");
        window.Close();
    }

    static void Storage()
    {
        const long GB = 1L << 30; const string drive = @"C:\";
        DiskStorageCategory Kind(string key, long size, int files) => new(key, size * GB, files, drive);
        var snapshot = new StorageSnapshot([new("Application", @"C:\Scout", GB / 2, 900, 0) { Key = "Application" }, new("Indexes", @"C:\Datos\Scout", 8 * GB, 12, 0) { Key = "Indexes" }])
        {
            Volumes = [new(drive, 476 * GB, 134 * GB, 9 * GB)],
            General = new DiskStorageAnalysis([Kind("Video", 148, 320), Kind("Programs", 86, 9000), Kind("Images", 30, 8200), Kind("Documents", 24, 5100), Kind("Caches", 12, 40000), Kind("Audio", 6, 700), Kind("Trash", 4, 31), Kind("Scout", 9, 912)], [new("Editor", "Ejemplo", "2.1", drive, GB)], [drive], 64000, 12, 3, false)
            { LargestFiles = [new("Video", @"C:\Datos\Videos\Clase de óptica.mp4", 4 * GB), new("Video", @"C:\Datos\Videos\Viaje.mov", 2 * GB)] }
        };
        var view = new StorageView(_ => snapshot);
        var window = Page(new ScrollViewer { Content = view, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, 560, 820); Pump(900); Draw(window, "storage-1");
        var tiles = (System.Windows.Controls.Primitives.UniformGrid)Field(view, "legend")!; var map = (StorageMap)Field(view, "map")!;
        Check(tiles.Children.Count == 6 && Equals(((Button)tiles.Children[0]).Tag, "Video"), "storage: six kinds, and first the one that takes the most");
        Check(Texts(view).Contains(UiText.Get(UiStrings.StorageLeft, StorageUsage.FormatBytes(134 * GB))), "storage: it starts with how much is left");
        ((Button)tiles.Children[0]).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Pump(500); Draw(window, "storage-2-kind");
        Check(map.SelectedKey == "Video" && Texts(view).Contains("Clase de óptica.mp4"), "storage: a kind opens its largest files");
        ((Button)tiles.Children[0]).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Pump(200);
        Check(map.SelectedKey is null && !Texts(view).Contains("Clase de óptica.mp4"), "storage: pressing it again closes them");
        Check(Tree(view).OfType<TextBlock>().All(t => t.FontSize >= 12), "storage: nothing is written under 12");
        window.Close();

        string folder = Path.Combine(Path.GetTempPath(), "screens-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        try
        {
            foreach (var (name, size) in new[] { ("instalador.tmp", 48000), ("captura vieja.png", 9000), ("registro.log", 1200) }) File.WriteAllBytes(Path.Combine(folder, name), new byte[size]);
            var policy = new StorageCleanupPolicy([folder], []);
            var cleanup = new StorageCleanupView(policy, token => policy.Review(Directory.GetFiles(folder), token), confirm: (_, _) => false, recycle: (_, _) => false);
            window = Page(Scrolled(cleanup), 560, 560); Pump(900); PumpUntil(() => Tree(cleanup).OfType<CheckBox>().Any());
            var boxes = Tree(cleanup).OfType<CheckBox>().ToArray(); Check(boxes.Length == 3 && boxes.All(b => b.IsChecked == false), "cleanup: every file is listed and none is chosen beforehand");
            Check(boxes.All(b => b.Template.FindName("Box", b) is Border { ActualWidth: 20 } box && box.TranslatePoint(new Point(), b).X == 0 && b.Template.FindName("PART_Glass", b) is null), "cleanup: what is chosen from a list has a box, not a switch");
            boxes[0].IsChecked = true; Pump(200); Draw(window, "storage-3-cleanup"); window.Close();
            // Two identical files, and one that nobody has touched for months.
            var same = new byte[90000]; Random.Shared.NextBytes(same); foreach (string name in new[] { "Recibo.pdf", "Recibo (1).pdf" }) File.WriteAllBytes(Path.Combine(folder, name), same);
            string old = Path.Combine(folder, "sesion.log"); File.WriteAllBytes(old, new byte[2 << 20]); File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-90));
            foreach (var (mode, draw, expected) in new[] { (StorageOptimizeMode.Duplicates, "storage-4-repeated", "Recibo"), (StorageOptimizeMode.Clutter, "storage-5-unused", "sesion.log") })
            {
                var optimize = new StorageOptimizeView(mode, [folder], policy); window = Page(optimize, 560, 520); Pump(1500); PumpUntil(() => Tree(optimize).OfType<CheckBox>().Any());
                var found = Tree(optimize).OfType<CheckBox>().ToArray(); Check(found.Length == 1 && found[0].IsChecked == false && Texts(optimize).Any(text => text.StartsWith(expected)), $"{draw}: it lists only what applies and chooses nothing beforehand");
                Check(Tree(optimize).OfType<TextBlock>().All(t => t.FontSize >= 12), $"{draw}: nothing is written under 12");
                found[0].IsChecked = true; Pump(200); Draw(window, draw); window.Close();
            }
            // For real, with files made here: what is sent away leaves its folder and is in the bin, not erased.
            string build = Path.Combine(folder, "obj"); Directory.CreateDirectory(build); File.WriteAllBytes(Path.Combine(build, "salida.bin"), new byte[5000]);
            int InBin() => StorageRecycle.Usage(Path.GetPathRoot(folder)!)?.Items ?? 0;
            int before = InBin();
            var folderSent = typeof(StorageOptimizeView).GetMethod("TryRecycleDirectory", BindingFlags.Static | BindingFlags.NonPublic)!;
            Check((bool)folderSent.Invoke(null, [build, IntPtr.Zero])! && !Directory.Exists(build) && InBin() == before + 1, "storage: a folder that is not empty goes to the Recycle Bin");
            var review = policy.Review([old], default);
            Check(StorageRecycle.Move(review.Files[0], policy) && !File.Exists(old) && InBin() == before + 2, "storage: a file goes to the Recycle Bin");
        }
        finally { Directory.Delete(folder, true); }
        object? Field(object owner, string name) => owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner);
        string[] Texts(DependencyObject root) => Tree(root).OfType<TextBlock>().Select(t => t.Text).ToArray();
    }

    static void Internals()
    {
        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        // Whether a file is read: every state has its sentence, and what the engine calls it stays folded.
        foreach (var state in Enum.GetValues<DocumentInspectionState>()) foreach (var text in Enum.GetValues<DocumentTextState>())
        {
            var (says, why, _) = DocumentStatusPage.Describe(new(state, text, "char_limit"));
            if (!UiText.Get(says).EndsWith('.') && UiText.Get(why).EndsWith('.')) continue;
            Check(false, $"file status: {state}, {text} has its two sentences");
        }
        var file = DocumentStatusPage.Build(new(DocumentInspectionState.Available, DocumentTextState.Partial, "page_limit") { Name = "Tesis de óptica.pdf" }, "Revisión: 3 · versión de extracción: 9");
        var window = Page(file, 700, 320); Draw(window, "page-file-status");
        Check(!Tree(file).OfType<Button>().Any(b => b.IsVisible && b.Content is string) && !Tree(file).OfType<Expander>().Single().IsExpanded, "file status: one sentence, no second way back, and the technical part folded");
        window.Close();

        ExtractionPendingItem Item(string name, string why) => new(@"C:\Datos\" + name, why, "code", 1, 1, 1, 2, 1, "available");
        var reading = PendingFilesPage.Read(["{\"path\":\"C:\\\\Datos\\\\Informe.docx\",\"phase\":\"lectura\",\"reason\":\"0x80\"}", "{\"path\":"],
            [Item("Plano.dwg", "PendingExtraction"), Item("Contrato.pdf", "AccessDenied"), .. Enumerable.Range(1, 15).Select(i => Item($"Foto {i}.png", "RetryBackoff"))], "C:\\Datos\\Contrato.pdf\nx\ny\n\nC:\\Datos\\Clase.mp4\nx\ny");
        Check(reading.Groups.Select(g => g.Paths.Count).SequenceEqual([1, 1, 16, 1]) && reading.Technical.Contains("0x80"), "pending files: each one is once, in the group that says why, and an unfinished line is left out");
        string? shown = null; var pending = new PendingFilesPage(path => shown = path); window = Page(pending, 700, 620); Draw(window, "page-pending-0-reading");
        pending.Show(reading); Pump(300); Draw(window, "page-pending-1");
        Click(Buttons(pending).First(b => b.IsVisible)); Check(shown == @"C:\Datos\Informe.docx", "pending files: each row shows where its file is");
        Check(Tree(pending).OfType<TextBlock>().Any(t => t.Text == UiText.Get(UiStrings.PendingMore, 4)), "pending files: a long group says how many more there are");
        pending.Show(new([], "")); Pump(300); Draw(window, "page-pending-2-none"); window.Close();

        var updates = new UpdatesPage("0.14.0"); window = Page(updates, 700, 300); Draw(window, "page-updates-1");
        Check(updates.Check.IsVisible && !updates.Install.IsVisible && !updates.Notes.IsVisible, "updates: until it looks there is one button");
        var offer = new ScoutUpdateRelease(1, "Scout", "win-x64", "0.14.1", new("https://example.com/scout.zip"), 61L << 20, new string('A', 64), new string('B', 64), new("https://example.com/"), DateTimeOffset.UnixEpoch, "");
        void Snapshot(ScoutUpdateState state, ScoutUpdateRelease? release, string name) { updates.Show(new(state, null, null, release), null); Pump(400); Draw(window, "page-updates-" + name); }
        Snapshot(ScoutUpdateState.UpToDate, null, "2-latest"); Check(updates.Card.Headline.Text == UiText.Get(UiStrings.UpdatesLatest) && updates.Card.Ring.Fraction == 1, "updates: the latest version has its check");
        Snapshot(ScoutUpdateState.Available, offer, "3-available"); Check(!updates.Check.IsVisible && updates.Install.IsVisible && updates.Notes.IsVisible, "updates: with a version to see that is the only main button");
        Snapshot(ScoutUpdateState.Failed, null, "4-failed"); Check(updates.Check.IsVisible && updates.Check.IsEnabled, "updates: a failure can be tried again");
        window.Close();

        bool closed = false; var sheet = ResultSheet.Build(BrandArt.Vector("ShellViolet"), "Bloc de notas", "Aplicación", "Aplicación del menú Inicio", [(UiStrings.Location, @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Notepad.lnk"), (UiStrings.Target, @"C:\Windows\notepad.exe")], () => { }, () => { }, () => closed = true);
        window = Page(sheet, 520, 460); Draw(window, "page-result");
        var buttons = Buttons(sheet); Click(buttons[0]); Check(closed && buttons.Length == 3, "result: back, open and show where it is"); window.Close();
    }

    static void Pages()
    {
        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

        var models = new StackPanel();
        ModelCard Model(ModelState state, UiString text, double share, bool removable)
        {
            var card = new ModelCard("EmbeddingGemma 2", 1_240_000_000, "768 dimensiones · texto e imagen", UiText.Get(UiStrings.ModelsHardwareAny)); card.Show(state, UiText.Get(text), share, removable); models.Children.Add(card); return card;
        }
        var use = Model(ModelState.InUse, UiStrings.ModelsInUseNow, 1, false); var installed = Model(ModelState.Installed, UiStrings.ModelsInstalled, 1, true);
        var loading = Model(ModelState.Downloading, UiStrings.ModelsInstalled, 0.4, true); var missing = Model(ModelState.Missing, UiStrings.ModelsNotInstalled, 0, true);
        var window = Page(Scrolled(models), 640, 760); Draw(window, "models");
        Check(!use.Use.IsVisible && !use.Remove.IsVisible && installed.Use.IsVisible && installed.Remove.IsVisible && !installed.Download.IsVisible && missing.Download.IsVisible && !missing.Remove.IsVisible && Equals(loading.Download.Content, UiText.Get(UiStrings.ModelsCancel)),
            "models: each one offers only what can be done with it, and the one in use says so without a button");
        window.Close();

        var voice = new VoiceEnrollmentView(); window = Page(Scrolled(voice), 720, 560); Draw(window, "voice");
        var record = (Button)voice.FindName("RecordButton"); var save = (Button)voice.FindName("SaveButton");
        Check(record.ActualWidth == 56 && record.ActualHeight == 56 && !save.IsEnabled && System.Windows.Automation.AutomationProperties.GetName(record).Length > 0, "voice: a round microphone in the middle, with its name, and saving waits for the three samples");
        window.Close();

        var wizard = new MascotWizardView(); wizard.LoadSettings(new ScoutSettings(), "es-MX"); window = Page(Scrolled(wizard), 720, 520);
        // The first time, its main phrase arrives one letter at a time.
        if (Motion.Enabled) Pump(1600);
        Check(((TextBlock)wizard.FindName("StepTitleText")).Opacity == 1, "wizard: its phrase ends whole"); Draw(window, "wizard-1");
        var back = (Button)wizard.FindName("BackButton"); Check(!back.IsVisible, "wizard: the first step has nothing to go back to");
        for (int step = 2; step <= 4; step++) { Click((Button)wizard.FindName("NextButton")); Pump(300); Draw(window, "wizard-" + step); Check(back.IsVisible && ((Border)wizard.FindName("StepPill" + step)).Width == 22, "wizard: the long dot is step " + step);
            Check(Tree(wizard).OfType<CheckBox>().Where(one => one.IsVisible).All(one => ((Image)one.Template.FindName("PART_Glass", one)).Source is not null), "wizard: its switches have the same knob as the settings, in step " + step); }
        var next = (Button)wizard.FindName("NextButton");
        Check(next.TranslatePoint(new Point(0, next.ActualHeight), window).Y < window.ActualHeight, "wizard: the last step fits without scrolling");
        window.Close();

        // After an update: hello, three things and one main button. A version without its own three says only hello.
        bool started = false, wanted = false;
        var hello = new UpdateGreeting("0.14.0", "es-MX"); hello.Started += () => started = true; hello.EverythingWanted += () => wanted = true;
        window = Page(PageCard.Page(hello), 720, 560); Pump(1200); Draw(window, "greeting-update");
        Check(hello.Title.Opacity == 1 && hello.News.Children.Count == 3 && Tree(hello).OfType<TextBlock>().All(t => t.FontSize >= 12), "greeting: its phrase ends whole, over three things to try and nothing under 12");
        Check(hello.Start.TranslatePoint(new Point(0, hello.Start.ActualHeight), window).Y < window.ActualHeight, "greeting: it fits without scrolling");
        Click(hello.Everything); Click(hello.Start); Check(wanted && started, "greeting: both buttons answer"); window.Close();
        hello = new UpdateGreeting("0.14.7-rc.1+abc", "es-MX"); window = Page(PageCard.Page(hello), 720, 560); Pump(1200); Draw(window, "greeting-only-hello");
        Check(hello.News.Children.Count == 0 && Tree(hello).OfType<TextBlock>().Any(t => t.Text.Contains("0.14.7.") && !t.Text.Contains("rc")), "greeting: another version says only hello, with its number"); window.Close();

        var news = new WhatsNewView(); news.LoadForVersion("0.14.0", null, "es-MX"); window = Page(new ScrollViewer { Content = news, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, 720, 760); Draw(window, "news");
        Check(Tree(news).OfType<TextBlock>().All(t => t.FontSize >= 12) && Tree(news).OfType<Button>().Count(b => b.IsVisible && b.Content is string) == 1, "news: nothing under 12 and one way to go on");
        window.Close();

        bool asked = false; var about = AboutPage.Build("ShellViolet", "0.14.0", () => { }, () => asked = true, () => { }); window = Page(about, 700, 560); Draw(window, "about-1");
        Click(Tree(about).OfType<Button>().Single(one => Equals(one.Content, UiText.Get(UiStrings.LegalTitle)))); Check(asked, "about: it leads to the terms, the privacy and the licenses"); window.Close();
        // The same three texts as the installer, one at a time.
        var legal = (TabControl)LegalPage.Build(); window = Page(legal, 700, 560);
        for (int page = 0; page < LegalText.Pages.Length; page++)
        {
            legal.SelectedIndex = page; Pump(400); Draw(window, "legal-" + (page + 1));
            Check(LegalText.Pages[page].Parts.All(part => Tree(legal).OfType<TextBlock>().Any(one => one.IsVisible && one.Text == UiText.Get(part.Text))), "legal: page " + (page + 1) + " shows all its text");
        }
        Check(System.IO.Directory.Exists(LegalPage.LicensesFolder) && System.IO.Directory.GetFiles(LegalPage.LicensesFolder).Length > 20, "legal: the full texts travel with Scout"); window.Close();
    }

    // The invitation after the wizard, and the same accounts in Settings.
    static void Services()
    {
        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        IEnumerable<string> Offered(DependencyObject root) => Tree(root).OfType<Button>().Where(b => b.IsVisible && b.Content is string).Select(b => (string)b.Content);
        var states = new Dictionary<string, WebAccount>(); WebAccount Of(string id) => states.GetValueOrDefault(id);
        // The last step of the wizard, at the height the window gives it.
        string? entered = null; bool done = false;
        var wizard = new MascotWizardView(); wizard.LoadSettings(new ScoutSettings { OnboardingCompleted = true }, "es-MX"); wizard.Completed += () => done = true;
        var list = new ServicesList(WebWidgetCatalog.Presets, _ => null, Of, page => entered = page.Id); wizard.ShowServices(list); wizard.GoTo(3);
        var window = Page(new ScrollViewer { Content = wizard, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, 720, 570); Draw(window, "services-1-step");
        Check(Offered(list).Count(text => text == UiText.Get(UiStrings.AccountSignIn)) == WebWidgetCatalog.Presets.Count, "services: one button for each page");
        var next = (Button)wizard.FindName("NextButton"); Check(next.TranslatePoint(new Point(0, next.ActualHeight), window).Y < window.ActualHeight, "services: with all six the last step fits without scrolling");
        Click(Tree(list).OfType<Button>().First()); Check(entered == WebWidgetCatalog.Presets[0].Id, "services: the button opens its own page");
        states["spotify-web"] = WebAccount.In; states["google-calendar"] = WebAccount.Refused; states["whatsapp-web"] = WebAccount.Opened; list.Refresh(); Pump(200); Draw(window, "services-2-some");
        Check(Offered(list).Order().SequenceEqual(new[] { UiStrings.AccountRetry, UiStrings.AccountOpen, UiStrings.AccountSignIn, UiStrings.AccountSignIn, UiStrings.AccountSignIn }.Select(text => UiText.Get(text)).Order()), "services: the one that is in has nothing left to press");
        Click(next); Check(done, "services: finishing does not ask to sign in"); window.Close();

        string? pressed = null;
        var page = new PreferencesWindow(new ScoutSettings { BrandColor = "ShellViolet", EnabledWebWidgets = ["spotify-web", "google-calendar", "whatsapp-web"] }, PreferenceSection.Widgets, ["es-MX"], () => new TextBlock(), SampleStatus) { AccountOf = Of, PressAccount = id => pressed = id };
        var content = (FrameworkElement)page.Content; page.Content = null; page.ApplyGlassStyle(Brushes.Transparent); page.RefreshAccounts();
        window = Page(content, 760, 1100); Pump(400);
        var table = Tree(content).OfType<WidgetSwitches>().Single(t => Tree(t).OfType<Button>().Any());
        table.BringIntoView(); Pump(600); Draw(window, "services-4-settings");
        Check(Offered(table).Order().SequenceEqual(new[] { UiStrings.AccountSignOut, UiStrings.AccountRetry, UiStrings.AccountOpen }.Select(text => UiText.Get(text)).Order()), "services: Settings has a button only for the pages that are on");
        Click(Tree(table).OfType<Button>().Single(b => Equals(b.Content, UiText.Get(UiStrings.AccountSignOut)))); Check(pressed == "spotify-web", "services: signing out is asked for its own page");
        window.Close();
        Permissions();
    }

    // What was answered to each page, seen and changed in Settings.
    static void Permissions()
    {
        var folder = Directory.CreateTempSubdirectory("scout-permissions-"); var kept = new PagePermissions(Path.Combine(folder.FullName, "permissions.json"));
        var page = new PreferencesWindow(new ScoutSettings { BrandColor = "ShellViolet" }, PreferenceSection.Widgets, ["es-MX"], () => new TextBlock(), SampleStatus) { PermissionsNow = () => kept.Shown([]), ChangePermission = kept.Change };
        kept.Changed += () => page.RefreshPermissions();
        var content = (FrameworkElement)page.Content; page.Content = null; page.ApplyGlassStyle(Brushes.Transparent); page.RefreshPermissions();
        var window = Page(content, 760, 700); Pump(400);
        // The timer: its tones, with the one that is chosen, and the file of the user.
        var played = new List<string>(); page.TryTone = (tone, _) => played.Add(tone);
        var tones = Tree(content).OfType<ComboBox>().Single(box => box.Items.Contains(TimerTones.Kalimba));
        ((FrameworkElement)tones.Parent).BringIntoView(new Rect(0, -150, 10, 420)); Pump(600); Draw(window, "settings-4-timer");
        Check(page.TimerTone == TimerTones.Wood && tones.Items.Count == 7, "timer: Wood is chosen and there are seven to choose from");
        tones.SelectedItem = TimerTones.Harp; Pump(80); Check(page.TimerTone == TimerTones.Harp && played.SequenceEqual([TimerTones.Harp]), "timer: choosing a tone keeps it and plays it once");
        var listen = ((Panel)tones.Parent).Children.OfType<Button>().Single();
        tones.SelectedItem = TimerTones.Silence; Pump(80); Check(!listen.IsEnabled, "timer: with silence there is nothing to listen to");
        tones.SelectedItem = TimerTones.Wood; Pump(80);
        var lines = Tree(content).OfType<PermissionLines>().Single(); lines.BringIntoView(); Pump(600); Draw(window, "permissions-1-none");
        Check(!Tree(lines).OfType<CheckBox>().Any() && Tree(lines).OfType<TextBlock>().Single().ActualHeight > 0, "permissions: it says that no page has asked yet");
        kept.Answered("https://documentos.example.com", PageAsk.Copied, false); kept.Answered("https://documentos.example.com", PageAsk.Notices, true); kept.Answered("https://noticias.example.org", PageAsk.Notices, false);
        Pump(300); lines.BringIntoView(); Pump(600); Draw(window, "permissions-2-some");
        CheckBox[] Switches() => Tree(lines).OfType<CheckBox>().ToArray(); var before = Switches();
        Check(before.Select(one => one.IsChecked == true).SequenceEqual(new[] { false, true, false }) && before.All(one => System.Windows.Automation.AutomationProperties.GetName(one).Contains("example")), "permissions: a switch only for what each page asked, with its name");
        before[0].IsChecked = true; Pump(100);
        Check(kept.Of("https://documentos.example.com", PageAsk.Copied) == true && ReferenceEquals(Switches()[0], before[0]), "permissions: a no can be turned into a yes, and the switch keeps its place");
        Tree(lines).OfType<Button>().First().RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Pump(100);
        Check(Switches().Length == 1 && kept.Waiting.Count == 2 && kept.Waiting.All(one => one.Allowed is null), "permissions: asking again takes the whole page off the list");
        window.Close(); folder.Delete(true);
    }

    static void Tray()
    {
        var owner = new Window(); var popup = new TrayPopup { Width = MainWindow.TrayWidth + 2 * MaterialWindow.Halo, SizeToContent = SizeToContent.Height, Style = (Style)Application.Current.FindResource("ScoutWindow") };
        var menu = new Menu { Background = Brushes.Transparent, ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(StackPanel))) };
        TextScale.SetFactor(popup.Surface, text);
        popup.Surface.Child = menu;
        void Row(UiString label, bool main = false) => menu.Items.Add(MainWindow.TrayRowItem(UiText.Get(label), main));
        Row(UiStrings.TrayOpen, true); Row(UiStrings.StatusPage); Row(UiStrings.TrayStorage); Row(UiStrings.TrayFavorites); Row(UiStrings.TrayAppearance); Row(UiStrings.TrayFolders);
        menu.Items.Add(MainWindow.TrayLine()); Row(UiStrings.TrayUpdate); menu.Items.Add(MainWindow.TrayLine());
        var count = MainWindow.TrayRowItem(UiText.Get(UiStrings.TrayCount, "0.14.0", 12480)); count.IsEnabled = false; menu.Items.Add(count);
        Row(UiStrings.AboutTitle); Row(UiStrings.TrayExit);
        Offscreen(popup); Pump(200); popup.SetMaterial(true, BlackGlass.DesignedTint); Pump(50); Draw(popup, "tray");
        Check(menu.Items.OfType<MenuItem>().All(row => row.ActualHeight == 36), "tray: every row is as tall as in the other menus");
        Check(menu.Items.OfType<MenuItem>().All(row => ((Border)row.Template.FindName("MenuChrome", row)).CornerRadius.TopLeft == popup.Surface.CornerRadius.TopLeft - popup.Surface.Padding.Left), "tray: the corner of its lines shares the centre of the menu's");
        popup.Dismiss(); owner.Close();
    }

    static void BrowserRow()
    {
        // The row is read from the window's own file, as Layout does: opening MainWindow would start the whole app.
        var file = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Scout.App/Ventana/MainWindow.xaml"));
        System.Xml.Linq.XNamespace w = "http://schemas.microsoft.com/winfx/2006/xaml/presentation", x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var markup = System.Xml.Linq.XDocument.Load(file).Descendants(w + "Grid").Single(e => (string?)e.Attribute(x + "Name") == "BrowserPanel");
        markup.SetAttributeValue(System.Xml.Linq.XNamespace.Xmlns + "x", x.NamespaceName); markup.SetAttributeValue("Visibility", null);
        foreach (var handler in markup.DescendantsAndSelf().Attributes().Where(a => a.Name.LocalName is "Click" or "KeyDown").ToList()) handler.Remove();
        var panel = (Grid)System.Windows.Markup.XamlReader.Parse(markup.ToString());
        foreach (var attached in new[] { Grid.RowProperty, Grid.ColumnSpanProperty }) panel.ClearValue(attached);
        var address = (TextBox)panel.FindName("Address"); address.Text = WebAddress.Domain("https://es.wikipedia.org/wiki/Vidrio?uselang=es");
        var window = Page(panel, 700, 300); Draw(window, "browser");
        var buttons = Tree(panel).OfType<Button>().ToArray();
        Check(address.Text == "es.wikipedia.org" && buttons.Length == 3 && buttons.All(b => b.ActualWidth == b.ActualHeight && b.ActualWidth >= 32 && System.Windows.Automation.AutomationProperties.GetName(b).Length > 0), "browser: back, reload and open outside, and only the domain between them");
        Check(WebAddress.IsSecure("https://a.mx") && !WebAddress.IsSecure("http://a.mx") && !WebAddress.IsSecure("") && WebAddress.Domain("https://pаypal.com/x").StartsWith("xn--"), "browser: the lock is only for https, and a lookalike domain shows itself");
        window.Close();
    }

    /// <summary>A named piece of the main window, read from its file: opening MainWindow would start the whole app.</summary>
    static T Piece<T>(string name) where T : FrameworkElement
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml", w = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var markup = XDocument.Load(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Scout.App/Ventana/MainWindow.xaml"))).Descendants().Single(e => (string?)e.Attribute(x + "Name") == name);
        foreach (var piece in markup.DescendantsAndSelf().Where(e => e.Name.NamespaceName == "clr-namespace:Scout.Glass").ToList()) piece.Name = XName.Get(piece.Name.LocalName, "clr-namespace:Scout.Glass;assembly=Scout");
        var root = new XElement(w + "Grid", new XAttribute(XNamespace.Xmlns + "x", x.NamespaceName), markup);
        root.Elements().Single().SetAttributeValue("Visibility", null);
        foreach (var handler in root.Descendants().Attributes().Where(a => a.Name.LocalName is "Click" or "KeyDown" or "PreviewKeyDown" or "IsKeyboardFocusWithinChanged" or "ValueChanged" or "MouseLeftButtonDown").ToList()) handler.Remove();
        var grid = (Grid)System.Windows.Markup.XamlReader.Parse(root.ToString());
        var result = (T)grid.Children[0];
        // The names belong to the grid that was read, so it stays as the parent.
        result.Tag = grid;
        return result;
    }

    static void Notices()
    {
        var shown = new StackPanel();
        (string Text, MainWindow.NoticeKind Kind, bool Offers)[] cases =
        [
            (UiText.Get(UiStrings.ClipboardPathCopied), MainWindow.NoticeKind.Done, true),
            ("No se pudo cambiar el nivel", MainWindow.NoticeKind.Failed, true),
            (UiText.Get(UiStrings.PauseIndexingWaitFinish), MainWindow.NoticeKind.Plain, false)
        ];
        foreach (var (text, kind, offers) in cases)
        {
            var notice = Piece<Grid>("ToastHost"); var names = (Grid)notice.Tag;
            var button = (Button)names.FindName("ToastButton"); var icon = (System.Windows.Shapes.Path)names.FindName("ToastIcon");
            ((TextBlock)names.FindName("Toast")).Text = text;
            MainWindow.DressNotice((Border)names.FindName("ToastSurface"), (GlassRim)names.FindName("ToastRim"), icon, button, kind, offers);
            shown.Children.Add(names);
        }
        var window = Page(shown, 620, 260); Draw(window, "common-1-notices");
        foreach (var (index, one) in cases.Index())
        {
            var names = (Grid)shown.Children[index]; var button = (Button)names.FindName("ToastButton"); var text = (TextBlock)names.FindName("Toast");
            Check(button.IsVisible == one.Offers && (!one.Offers || Equals(button.Content, one.Kind == MainWindow.NoticeKind.Failed ? "Reintentar" : "Deshacer")), "notices: undo after what was done and retry after what failed: " + one.Text);
            Check(((SolidColorBrush)text.Foreground).Color == ((SolidColorBrush)ThemePalette.OnGlass("Ink")!).Color, "notices: the text is never red");
            Check((((SolidColorBrush)((System.Windows.Shapes.Path)names.FindName("ToastIcon")).Fill).Color == ((SolidColorBrush)ThemePalette.OnGlass("DangerIcon")!).Color) == (one.Kind == MainWindow.NoticeKind.Failed), "notices: only a failure has a red icon");
        }
        window.Close();
    }

    static void Icons()
    {
        // One family on every screen: whatever Scout asks for by its line name has a filled drawing, inside its 24 by 24.
        var lines = new ResourceDictionary { Source = new Uri("pack://application:,,,/Assets/Controls/Lucide.xaml") };
        var sheet = new WrapPanel { Width = 480, Margin = new Thickness(20) };
        foreach (string key in lines.Keys.Cast<string>().Order(StringComparer.Ordinal))
        {
            string filled = UiIcons.PreferredKey(key);
            Check(UiIcons.IsMaterialSymbol(filled) && Application.Current.TryFindResource(filled) is Geometry { Bounds: { IsEmpty: false } } drawing
                && new Rect(-0.01, -0.01, 24.02, 24.02).Contains(drawing.Bounds), $"icons: {key} is drawn as {filled}");
            var icon = UiIcons.CreateIcon(key, 20); icon.Margin = new Thickness(10);
            sheet.Children.Add(icon);
        }
        var window = Page(sheet, 520, 440); Draw(window, "icons"); window.Close();
    }

    static void Menus()
    {
        MenuMaterial.Attach();
        var field = new TextBox { Text = "presupuesto", Width = 240, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        var window = Page(field, 420, 320);
        var glass = ((SolidColorBrush)ThemePalette.OnGlass("MenuBrush")!).Color;
        Check(glass == Color.FromArgb(246, 24, 24, 24), "menus: gray 24 at 96 %");
        T Open<T>(T popup, Action<bool> open) where T : Control
        {
            open(true); popup.UpdateLayout(); Pump(400);
            return popup;
        }
        var menu = field.ContextMenu!; menu.PlacementTarget = field; menu.StaysOpen = true;
        Open(menu, value => menu.IsOpen = value);
        var rows = menu.Items.OfType<MenuItem>().ToArray();
        Check(rows.Select(row => (string)row.Header).SequenceEqual(["Cortar", "Copiar", "Pegar", "Seleccionar todo"]), "menus: a field offers cut, copy, paste and select all");
        Check(rows.All(row => row.ActualHeight == 36 && row.InputGestureText.StartsWith("Ctrl ")), "menus: rows of 36, each with its key");
        Check(!rows[0].IsEnabled && rows[3].IsEnabled, "menus: without a selection there is nothing to cut, but everything can be selected");
        field.SelectAll(); System.Windows.Input.CommandManager.InvalidateRequerySuggested(); Pump(100);
        Check(rows[0].IsEnabled && rows[1].IsEnabled, "menus: with a selection it can be cut and copied");
        Surface(menu, 12); DrawPopup((FrameworkElement)VisualTreeHelper.GetChild(menu, 0), "common-2-field-menu");
        menu.IsOpen = false; Pump(100);

        var hint = new ToolTip { Content = "Dictar búsqueda por voz", PlacementTarget = field };
        Open(hint, value => hint.IsOpen = value);
        Surface(hint, 10); DrawPopup((FrameworkElement)VisualTreeHelper.GetChild(hint, 0), "common-3-hint");
        hint.IsOpen = false; Pump(100);
        Check(hint.FontSize == 12.5 && ToolTipService.GetInitialShowDelay(field) == 500, "menus: a hint waits 500 ms and is written at 12.5");
        window.Close();

        void Surface(Control popup, double corner)
        {
            var border = Tree(popup).OfType<Border>().Single(b => b.Name == "Surface");
            CheckShadow(popup, border);
            Check(((SolidColorBrush)border.Background).Color == glass && border.CornerRadius.TopLeft == corner, "menus: opened from the launcher they take its material, with a corner of " + corner);
        }
    }

    // The one of the glass, with the corner of the menu and no other effect.
    static void CheckShadow(DependencyObject popup, Border surface)
    {
        var shadow = Tree(popup).OfType<ContactShadow>().Single();
        Check(shadow.Radius == surface.CornerRadius.TopLeft && shadow.RenderSize == surface.RenderSize && Tree(popup).OfType<UIElement>().All(e => e.Effect is null), "menus: they cast the shadow of the glass, with a corner of " + shadow.Radius);
    }

    /// <summary>As the machine has the animations of Windows, and the other way round: the list folds or fades, and both have to end.</summary>
    static void DropDowns()
    {
        bool on = SystemParameters.ClientAreaAnimation;
        DropDown();
        try { Animations(!on); Check(Motion.Enabled != on, "drop-down: now with the animations " + (on ? "off" : "on")); DropDown(); }
        finally { Animations(on); }
    }

    static void DropDown()
    {
        var combo = new ComboBox { Width = 220, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, ItemsSource = new[] { "Como Windows", "Claro", "Oscuro" }, SelectedIndex = 2 };
        var window = Page(combo, 420, 320); Draw(window, "common-4-dropdown-closed");
        var popup = (System.Windows.Controls.Primitives.Popup)combo.Template.FindName("PART_Popup", combo);
        combo.IsDropDownOpen = true; Pump(60);
        if (Motion.Enabled) Check(popup.IsOpen && ((Border)combo.Template.FindName("DropSurface", combo)).Clip is not null, "drop-down: it grows out of its button");
        var surface = (Border)combo.Template.FindName("DropSurface", combo);
        void Open() { var watch = System.Diagnostics.Stopwatch.StartNew(); do Pump(20); while ((surface.Clip is not null || surface.ActualWidth == 0) && watch.ElapsedMilliseconds < 3000); }
        Open();
        Check(((SolidColorBrush)surface.Background).Color == ((SolidColorBrush)ThemePalette.OnGlass("MenuBrush")!).Color && surface.ActualWidth >= combo.ActualWidth, "drop-down: it opens a menu as wide as its button or more");
        CheckShadow((DependencyObject)surface.Parent, surface);
        var marks = Enumerable.Range(0, 3).Select(i => (ComboBoxItem)combo.ItemContainerGenerator.ContainerFromIndex(i)).Select(item => ((Viewbox)item.Template.FindName("Check", item)).IsVisible);
        Check(marks.SequenceEqual([false, false, true]), "drop-down: only the current choice has a check");
        DrawPopup((FrameworkElement)surface.Parent, "common-5-dropdown-open");
        Check(surface.Clip is null && surface.Opacity == 1 && ((UIElement)surface.Child).Effect is null, "drop-down: open, all of it is in sight");
        var tall = surface.ActualHeight;
        combo.IsDropDownOpen = false;
        if (Motion.Enabled)
        {
            Check(popup.IsOpen, "drop-down: closed, its window waits for the list");
            var folding = System.Diagnostics.Stopwatch.StartNew(); double least = tall;
            while (popup.IsOpen && folding.ElapsedMilliseconds < 3000) { Pump(15); if (popup.IsOpen && surface.Clip is RectangleGeometry seen) least = Math.Min(least, seen.Rect.Height); }
            Check(least < tall * 0.8, $"drop-down: the list goes back into its button ({least:F0} of {tall:F0})");
        }
        // Without movement it fades in 80 ms, and only then its window goes.
        var leaving = System.Diagnostics.Stopwatch.StartNew(); while (popup.IsOpen && leaving.ElapsedMilliseconds < 1000) Pump(15);
        Pump(20); Check(!popup.IsOpen && surface.Visibility == Visibility.Visible, "drop-down: and then its window goes");
        combo.IsDropDownOpen = true; Pump(120); combo.IsDropDownOpen = false; Pump(40); combo.IsDropDownOpen = true; Open();
        Check(popup.IsOpen && surface.Clip is null && surface.IsVisible, "drop-down: asked for again while it closes, it is all there");
        combo.SelectedIndex = 0; combo.IsDropDownOpen = false; Pump(250);
        Check(!popup.IsOpen && surface.Opacity == 1 && ((UIElement)surface.Parent).Opacity == 1, "drop-down: after a choice it fades in its place");
        window.Close();
    }

    // What covers the glass when transparency is turned off, and uncovers it when it comes back.
    static void Veil()
    {
        var host = new Grid { Width = 200, Height = 74 }; var tint = new Border { CornerRadius = new CornerRadius(37), Background = Brushes.Transparent }; host.Children.Add(tint);
        var window = Page(host, 260, 120);
        int gone = 0; var veil = GlassVeil.Over(tint, new SolidColorBrush(ThemePalette.PlainColor), 1)!;
        double Seen() => host.Children.Contains(veil) ? veil.Opacity : -1;
        Check(host.Children.IndexOf(veil) == 1 && Seen() == 0, "solid: it starts unseen, right over the tint");
        veil.Come(() => gone++); for (int i = 0; i < 100 && Seen() == 0; i++) Pump(5); double half = Seen();
        Check(half is > 0 and < 1 && gone == 0, $"solid: it blends little by little ({half:F2})");
        veil.Lift(); Pump(30); Check(Seen() is > -1 and < 1 && gone == 0, "solid: it can change its mind half way"); Pump(330);
        Check(Seen() == -1 && gone == 0 && host.Children.Count == 1, "solid: and leaves nothing behind");
        veil = GlassVeil.Over(tint, Brushes.Black, 1)!; veil.Come(() => { gone++; veil.Drop(); }); Pump(350);
        Check(gone == 1 && host.Children.Count == 1, "solid: once it covers the glass, the glass can go");
        window.Close();
    }

    static void Levels()
    {
        var shown = new StackPanel();
        (string Title, int Value, bool Muted, string Hint)[] cases = [("Volumen", 64, false, ""), ("Volumen", 25, false, "Enter para aplicar 40 %"), ("Volumen · Silenciado", 0, true, "")];
        foreach (var (title, value, muted, hint) in cases)
        {
            var panel = Piece<Border>("LevelPanel"); var names = (Grid)panel.Tag;
            T Find<T>(string name) where T : class => (T)names.FindName(name);
            Find<TextBlock>("LevelTitle").Text = title; Find<TextBlock>("LevelReadout").Text = value + " %"; Find<TextBlock>("LevelHint").Text = hint; Find<Slider>("LevelSlider").Value = value;
            var icon = Find<Button>("LevelIcon"); icon.SetResourceReference(ContentControl.ContentProperty, MainWindow.LevelIconKey(false, value, muted)); icon.Opacity = muted ? 0.55 : 1;
            foreach (var preset in Find<StackPanel>("LevelPresets").Children.OfType<Button>()) if ((string)preset.Tag == value.ToString()) preset.SetResourceReference(Control.BackgroundProperty, "ButtonCurrentFill");
            LiquidThumb.SetIsEnabled(Find<Slider>("LevelSlider"), true);
            shown.Children.Add(names);
        }
        var window = Page(shown, 740, 460); Pump(500); Draw(window, "common-6-levels");
        foreach (Grid names in shown.Children)
        {
            var slider = (Slider)names.FindName("LevelSlider"); var icon = (Button)names.FindName("LevelIcon");
            var glass = (Image)slider.Template.FindName("PART_Glass", slider); var rail = (Border)slider.Template.FindName("Rail", slider);
            Check(slider.ActualHeight == 44 && icon.ActualWidth == 40 && icon.ActualHeight == 36, "levels: 44 to press on the slider and an icon of 40 by 36");
            Check(glass.ActualWidth == 32 && glass.ActualHeight == 22 && rail.ActualHeight == 5 && rail.Opacity == 0.6, "levels: a thumb of 32 by 22 on a thin, soft rail of 5");
            double Middle(string name) { var e = (FrameworkElement)names.FindName(name); return Math.Round(e.TranslatePoint(new Point(0, e.ActualHeight / 2), names).Y); }
            Check(Math.Abs(Middle("LevelTitle") - Middle("LevelReadout")) <= 1 && Math.Abs(Middle("LevelIcon") - Middle("LevelSlider")) <= 1 && Middle("LevelTitle") < Middle("LevelSlider") && Middle("LevelSlider") < Middle("LevelPresets"), "levels: name and number above, icon and slider in the middle, buttons below");
        }
        var common = new Slider { Width = 200, Value = 5 }; var other = Page(common, 260, 60); Pump(50);
        Check(((Image)common.Template.FindName("PART_Glass", common)).ActualWidth == 28 && ((Border)common.Template.FindName("Rail", common)).ActualHeight == 6, "levels: the other sliders keep their own size"); other.Close();
        Check(MainWindow.LevelIconKey(false, 0, false) == "VolumeZeroMaterialIcon" && MainWindow.LevelIconKey(false, 50, false) == "VolumeLowMaterialIcon" && MainWindow.LevelIconKey(false, 51, false) == "VolumeMaterialIcon", "levels: the icon tells the level by itself");
        window.Close();
    }

    static void Nothing()
    {
        var empty = Piece<StackPanel>("EmptyState"); var names = (Grid)empty.Tag;
        ((TextBlock)names.FindName("EmptyStateTitle")).Text = UiText.Get(UiStrings.EmptyNothingWith, "presupesto");
        var meant = (Button)names.FindName("EmptyMeantButton"); meant.Content = UiText.Get(UiStrings.EmptyMeant, "presupuesto"); meant.Visibility = Visibility.Visible;
        ((TextBlock)names.FindName("EmptyStateDetail")).Text = UiText.Get(UiStrings.EmptyScopeHint);
        var window = Page(names, 700, 200); Draw(window, "common-7-nothing");
        Check(meant.IsVisible && ((Button)names.FindName("EmptyWebButton")).IsVisible, "nothing found: the word that was meant and the web are one click away");
        window.Close();
    }

    static void Plain()
    {
        var resources = Application.Current.Resources;
        ThemePalette.SetPlain(resources, true);
        foreach (var (name, brush) in new (string, Brush)[] { ("bar", LiquidBrushes.CreateBarGlass(60)), ("panel", LiquidBrushes.CreatePanelGlass(60)), ("widgets", LiquidBrushes.CreateWidgetsGlass(60)), ("frost", LiquidBrushes.CreateFrost(true)), ("menu", LiquidBrushes.CreateMenuGlass()) })
            Check(brush is SolidColorBrush { Color.A: 255 } solid && solid.Color.R < 64, "plain: without transparency nothing behind is seen and it stays dark: " + name);
        Check(((SolidColorBrush)ThemePalette.OnGlass("MenuBrush")!).Color.A == 255, "plain: menus are opaque too");
        ThemePalette.SetPlain(resources, false);
        Check(LiquidBrushes.CreateBarGlass(60) is not SolidColorBrush && ((SolidColorBrush)ThemePalette.OnGlass("MenuBrush")!).Color.A == 246, "plain: turning it on again brings the glass back");
    }

    static void ScrollBars()
    {
        QuietScroll.Attach();
        var list = new ListBox { Background = Brushes.Transparent, BorderThickness = new Thickness(0), ItemsSource = Enumerable.Range(1, 40).Select(i => "Documento " + i).ToArray() };
        var window = Page(list, 420, 320); Pump(400);
        var viewer = Tree(list).OfType<ScrollViewer>().First(); var bar = (System.Windows.Controls.Primitives.ScrollBar)viewer.Template.FindName("PART_VerticalScrollBar", viewer);
        var thumb = (FrameworkElement)bar.Template.FindName("ScrollThumb", bar);
        Check(bar.IsVisible && thumb.Opacity == 0, "scroll bar: not seen at rest");
        viewer.ScrollToVerticalOffset(8); Pump(350);
        Check(thumb.Opacity == 1 && Tree(thumb).OfType<Border>().Single(b => b.Name == "Bar").ActualWidth == 3, "scroll bar: a line of 3 while the list moves");
        Draw(window, "common-8-scroll-bar");
        Pump(1500);
        Check(thumb.Opacity == 0, "scroll bar: it leaves a second after the list stops");
        window.Close();
    }

    // What the gray offers and what the arrow writes, in a box like the one of the bar.
    static void Completion()
    {
        foreach (double size in new[] { 1, 2.25 })
        {
            var box = new TextBox { FontSize = 20, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
            box.SetResourceReference(Control.FontFamilyProperty, "UiFont"); box.SetResourceReference(Control.ForegroundProperty, "Ink");
            var line = new Grid { Width = 520, Height = 40 * size }; line.Children.Add(box);
            string[] names = ["Spotify", "Calendario", "Un documento con un nombre que de ninguna manera cabe en la barra.docx"];
            var gray = new QueryCompletion(box, typed => InlineCompletion.Rest(typed, [], names, [], [])); line.Children.Add(gray);
            var window = Page(line, 640, 60 + 40 * size); TextScale.SetFactor(line, size); Pump(100);
            void Type(string value) { box.Text = value; box.CaretIndex = value.Length; Pump(100); }
            Type("spo");
            Check(gray.Offered == "tify", "completion: the rest of the word is offered");
            var ghost = Tree(gray).OfType<TextBlock>().First(); var end = box.TranslatePoint(box.GetRectFromCharacterIndex(3).TopRight, line);
            Check(Math.Abs(ghost.TranslatePoint(new Point(), line).X - end.X) < 1.5, "completion: it starts where the caret is");
            // Each one measures its own letters: both baselines have to meet.
            double typedLine = end.Y + box.FontFamily.Baseline * box.FontSize, grayLine = ghost.TranslatePoint(new Point(0, ghost.BaselineOffset), line).Y;
            Check(Math.Abs(typedLine - grayLine) < 1.5 * size, $"completion: both parts rest on the same line ({typedLine:F1}, {grayLine:F1})");
            Draw(window, size == 1 ? "completion-1" : "completion-2-large");
            box.CaretIndex = 1; Pump(100); Check(gray.Offered == "" && !gray.Take(), "completion: with the caret inside the word the arrow is only an arrow");
            box.CaretIndex = 3; Pump(100); box.Select(0, 3); Pump(100); Check(gray.Offered == "", "completion: nor with something selected");
            Type("spo"); Check(gray.Take() && box.Text == "spotify" && box.CaretIndex == 7, "completion: the arrow writes the rest and leaves the caret at the end");
            Pump(100); Check(gray.Offered == "", "completion: a whole word needs nothing"); box.Undo(); Check(box.Text == "spo", "completion: and Ctrl+Z takes it back");
            Type("spx"); Check(gray.Offered == "", "completion: typing on ignores it");
            Type("un documento"); Check(gray.Offered == "", "completion: what does not fit is not offered in half");
            window.Close();
        }
    }

    static void Music()
    {
        var bar = new NowPlayingBar { VerticalAlignment = VerticalAlignment.Top };
        var window = Page(bar, 720, 150);
        Check(!bar.HasTrack, "music: nothing has played yet");
        bar.SetExpanded(true);
        var song = new NowPlayingSnapshot(true, "demo", "Reproductor", "Un título tan largo que no cabe entero en la isla de música por más ancha que sea la ventana de Scout", "Una orquesta con un nombre igual de largo, su coro invitado y tres solistas más que nadie conoce", "", MediaPlaybackState.Playing, true, true, true, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(200));
        bar.ApplyMediaSnapshot(song); Pump(700);
        var title = Tree(bar).OfType<TextBlock>().First(text => text.Text == song.Title);
        var strip = (ScrollViewer)title.Parent;
        Check(title.TextTrimming == TextTrimming.None && strip.ScrollableWidth > 0 && strip.HorizontalOffset == 0, "music: a long title is cut by the edge, without dots and without walking");
        Check(!strip.Focusable && !strip.IsHitTestVisible, "music: the text does not take the wheel or the focus");
        Draw(window, "common-9-music-long");
        bar.ApplyMediaSnapshot(NowPlayingSnapshot.Empty); Pump(300);
        Check(bar.HasTrack && title.Text == song.Title, "music: the last song stays when its application closes");
        Check(Tree(bar).OfType<Button>().Where(button => button.IsVisible).All(button => !button.IsEnabled), "music: and there is nothing left to press");
        Draw(window, "common-10-music-closed");

        // The line moves the song only where the application lets it.
        var seek = Tree(bar).OfType<Slider>().Single(); var rail = (FrameworkElement)bar.FindName("Rail"); var knob = (FrameworkElement)bar.FindName("Knob"); var artist = (TextBlock)bar.FindName("ArtistText");
        var paused = song with { Title = "Noche de verano", Artist = "Los Faroles", PlaybackState = MediaPlaybackState.Paused };
        bar.ApplyMediaSnapshot(paused); Pump(200);
        Check(!seek.IsEnabled && rail.ActualHeight == 3 && knob.Opacity == 0 && artist.Text == "Los Faroles", "music: where the song cannot be moved the line only shows");
        TimeSpan? asked = null; bool lets = true, refused = false; bar.MoveSong = to => { asked = to; return Task.FromResult(lets); }; bar.SeekRefused += () => refused = true;
        paused = paused with { CanSeek = true }; bar.ApplyMediaSnapshot(paused); Pump(200);
        Check(seek.IsEnabled && seek.Value == 60 && seek.Maximum == 200 && seek.ActualHeight == 14, "music: where it can, there is room to aim at the line and it says where the song is");
        double tall = bar.ActualHeight; seek.Value = 130; Pump(150);
        Check(asked is null && artist.Text == UiText.Get(UiStrings.NowPlayingTimeOf, "2:10", "3:20") && rail.ActualHeight > 3 && knob.Opacity > .9 && bar.ActualHeight == tall, "music: while it is moved the time is seen and the island keeps its size");
        Draw(window, "common-12-music-seek");
        Pump(500); Check(asked == TimeSpan.FromSeconds(130) && seek.Value == 130 && artist.Text == "Los Faroles", "music: it is asked once, when the movement stops, and the line goes there");
        bar.ApplyMediaSnapshot(paused with { ThumbnailBytes = [1] }); Pump(100); Check(seek.Value == 130, "music: an old report does not take the line back");
        lets = false; bar.Seek(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult(); Check(refused && seek.Value == 130, "music: if the application refuses, the line comes back and it is said");
        lets = true; seek.Value = 150; bar.ApplyMediaSnapshot(paused with { Title = "Otra", Position = TimeSpan.Zero }); asked = null; Pump(500); Check(asked is null && seek.Value == 0, "music: a movement half way does not reach the next song");
        bar.SeekBy(TimeSpan.FromSeconds(-30)).GetAwaiter().GetResult(); Check(asked == TimeSpan.Zero, "music: it never goes before the start");
        window.Close();
    }

    static void Sample()
    {
        static GlassLook Look(int intensity, bool transparency = true, bool frost = false, bool contrast = false, bool effects = true, bool unread = false)
            => new GlassChoice(60, intensity, 72, transparency, frost).Look(contrast, effects, unread);
        Check(Look(90) is { Live: true, Frosted: false, Power: 90, Edge: 1 }, "sample: glass as designed");
        Check(Look(10) is { Live: false, Frosted: true } && Look(10, frost: true) is { Live: true, Power: 0 }, "sample: too little intensity is solid, or only blurs");
        Check(Look(90, transparency: false) is { Live: false, Frosted: true } && Look(90, effects: false).Frosted && Look(90, contrast: true) is { Live: false, Frosted: false, Edge: 0 }, "sample: no glass without transparency or in high contrast");
        Check(Look(90, unread: true) is { Wanted: true, Live: false, Frosted: true }, "sample: a desktop that cannot be read is solid until it can");

        var rows = new StackPanel();
        foreach (var (tint, intensity, transparency, frost) in new[] { (60, 90, true, false), (10, 0, true, true), (100, 90, true, false), (60, 90, false, false) })
        {
            var scene = new System.Windows.Shapes.Rectangle { Width = 420, Height = 76, Fill = new LinearGradientBrush(Colors.OrangeRed, Colors.DeepSkyBlue, 0) };
            var sample = new GlassSample { Lens = false, Width = 340, Height = 48, Scene = scene, BackdropTint = tint, LiquidGlassIntensity = intensity, UseBackdrop = transparency, FrostFromDesktop = frost };
            rows.Children.Add(new Grid { Children = { scene, sample } });
        }
        var window = Page(rows, 460, 340); Pump(300);
        var first = Tree(rows).OfType<GlassSample>().First();
        first.BackdropTint = 0; first.GlassRelief = 0; Pump(100);
        Check(Tree(first).OfType<GlassRim>().Single().Opacity == 0, "sample: it follows the settings while they change");
        first.BackdropTint = 60; first.GlassRelief = 72; Pump(100);
        Draw(window, "common-11-glass-sample");
        window.Close();
        EdgeOverBlack();
        TintHeld();
    }

    // Passing over a white window on the way must not touch the tint; what is behind counts when the glass is let go.
    static void TintHeld()
    {
        var text = Color.FromRgb(0xB4, 0xB7, 0xC2);
        var tint = new Border { Background = new LinearGradientBrush(Color.FromArgb(240, 0, 0, 0), Color.FromArgb(158, 0, 0, 0), 90) };
        var legibility = new LiquidLegibility(tint, null) { Held = true }; legibility.SetBaseline(tint.Background, true, text);
        System.Threading.Thread.Sleep(350);
        void Over(double level) => legibility.Observe(new(level, level, 0, level));
        byte Foot() => ((LinearGradientBrush)tint.Background).GradientStops[^1].Color.A;

        Over(20);
        Check(Foot() == 158 && legibility.Settled, "tint held: the first look at the desktop is applied at once");
        foreach (double level in new[] { 255.0, 0, 255, 0, 255 }) { Over(level); legibility.Advance(1, false); }
        Check(Foot() == 158 && legibility.Settled, "tint held: nothing that goes by behind it changes it");
        legibility.Held = false;
        Check(!legibility.Settled, "tint held: let go, it has to answer to where it stopped");
        // The glass is already dark enough for a grey desktop, so the tint only starts to rise when it is nearly white.
        legibility.Advance(0.11, true); byte half = Foot(); legibility.Advance(1, false);
        Check(half > 158 && half < Foot() && Foot() > 175, $"tint held: it gets there little by little (158, {half}, {Foot()})");
        legibility.Held = true; legibility.Held = false;
        Check(legibility.Settled, "tint held: with nothing new behind it, letting go changes nothing");

        // Ten seconds from black to white: no jump, and the text always at 4.5 to 1.
        Over(0); legibility.Advance(1, false);
        double limit = GlassContrast.BackgroundLimit(text, true), before = Foot(), jump = 0, brightest = 0;
        for (int i = 0; i <= 200; i++)
        {
            double level = 255.0 * i / 200;
            Over(level);
            // The tint takes a few hundredths of a second to arrive: two levels are that wait.
            for (int frame = 0; frame < 3; frame++) legibility.Advance(1.0 / 60, true);
            jump = Math.Max(jump, Math.Abs(Foot() - before)); before = Foot();
            brightest = Math.Max(brightest, level * (1 - Foot() / 255.0));
        }
        Check(jump <= 6, $"tint: from black to white in ten seconds without a jump ({jump})");
        Check(brightest <= limit + 2, $"tint: and the text can be read all the way ({brightest:0} of {limit:0})");
        var still = tint.Background;
        for (int i = 0; i < 20; i++) { Over(i % 2 == 0 ? 251 : 255); legibility.Advance(1.0 / 60, true); }
        Check(ReferenceEquals(still, tint.Background), "tint: a blinking caret does not move it");

        // A white window behind the lowest sixth of a tall piece closes that sixth, and the rest stays as open as it was.
        Over(0); legibility.Advance(1, false);
        byte At(double y) => GlassRamp.Sample(tint.Background, y).A;
        byte middle = At(0.6);
        legibility.Observe(new(0, 255, 0, 40) { Strips = [(0, 0), (0, 0), (0, 0), (0, 0), (0, 0), (255, 255)] }); legibility.Advance(1, false);
        Check(Foot() > 175 && At(0.6) == middle, $"tint: a tall piece closes only the strip with white behind it ({Foot()}, {At(0.6)})");
    }

    // Over an almost black desktop the edge is all there is of an island, so it gets 30 % more light, and only there.
    static void EdgeOverBlack()
    {
        var rim = new GlassRim { Radius = 24, Top = GlassRim.BarTop }; var tint = new Border { Background = new LinearGradientBrush(Color.FromArgb(240, 0, 0, 0), Color.FromArgb(60, 0, 0, 0), 90) };
        var layers = new GlassLayers(new Border(), tint, rim); layers.Watch(true);
        int redrawn = 0; layers.Changed += () => redrawn++;
        var legibility = new LiquidLegibility(tint, null, rim: rim); legibility.SetBaseline(tint.Background, true, Colors.Gray);
        // A change of theme blends the glass by itself first, and for 300 ms what is behind does not count.
        System.Threading.Thread.Sleep(350);
        double Over(double level, bool still = true) { legibility.Observe(new(level, level, 0, level)); if (still) legibility.Advance(1, false); return rim.Boost; }
        double Light() => GlassFrame.Still(new(IslandPose.Rest(new Rect(0, 0, 300, 48), 24), layers.Material), new(0.9, 1), 1)[GlassFrame.Rims].Z;

        Check(Over(128) == 1 && Light() == 1 && Over(24) == 1, "edge: over any other desktop its light is the one it had");
        Check(Over(8) == GlassRim.OverBlack && Light() == GlassRim.OverBlack && redrawn > 0, "edge: over black the live glass gets 30 % more light and is drawn again");
        Check(Over(24) == GlassRim.OverBlack && Over(30) == 1, "edge: a desktop near the limit does not make it blink");
        Over(8, still: false); legibility.Advance(0.1, true);
        Check(rim.Boost is > 1.02 and < 1.28 && !legibility.Settled, "edge: the light rises little by little");
        Over(8); layers.Presence = GlassPresence.Unfocused;
        Check(Math.Abs(Light() - GlassPresence.Unfocused.Light * GlassRim.OverBlack) < 1e-9, "edge: without the focus it still dims");
        legibility.SetBaseline(null, true, Colors.Gray);
        Check(rim.Boost == 1, "edge: the solid material keeps its own line");
        layers.Watch(false);

        // The strokes, for the small windows: lighter on top, on the sides and at the bottom.
        int[] Lit(double boost)
        {
            var edge = new GlassRim { Radius = 24, Top = GlassRim.PanelTop, Boost = boost, Width = 300, Height = 48 };
            var black = new Border { Background = Brushes.Black, Child = edge, Width = 300, Height = 48 };
            black.Measure(new Size(300, 48)); black.Arrange(new Rect(0, 0, 300, 48)); black.UpdateLayout();
            var drawn = new RenderTargetBitmap(300, 48, 96, 96, PixelFormats.Pbgra32); drawn.Render(black);
            var pixels = new byte[300 * 48 * 4]; drawn.CopyPixels(pixels, 1200, 0);
            int Peak(IEnumerable<int> at) => at.Max(i => pixels[i * 4 + 1]);
            return [Peak(Enumerable.Range(0, 5).Select(y => y * 300 + 150)), Peak(Enumerable.Range(0, 5).Select(x => 24 * 300 + x)), Peak(Enumerable.Range(43, 5).Select(y => y * 300 + 150))];
        }
        int[] before = Lit(1), after = Lit(GlassRim.OverBlack);
        Check(before.Zip(after).All(pair => pair.Second > pair.First * 1.15), $"edge: the drawn line is lighter all around ({string.Join(", ", before)} to {string.Join(", ", after)})");
    }

    static void LargeText()
    {
        var rows = new StackPanel();
        FrameworkElement Row(double height, params (string Text, double Size)[] lines)
        {
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            foreach (var (line, size) in lines) text.Children.Add(new TextBlock { Text = line, FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis });
            var row = new Grid { Height = height, Margin = new Thickness(8, 0, 8, 0), Children = { text } };
            rows.Children.Add(row);
            return text;
        }
        // The heights and sizes of the rows of the launcher and of its menu.
        var texts = new[] { Row(70, ("Informe de residencia", 17), ("Documento de Word en Descargas", 12.5)), Row(43, ("Presupuesto.xlsx", 14.5), ("Descargas", 12.5)), Row(36, ("Abrir con…", 14)) };
        var field = new TextBox { FontSize = 20, Text = "informe", Padding = new Thickness(0), BorderThickness = new Thickness(0), FontFamily = (FontFamily)Application.Current.Resources["UiFont"] }; rows.Children.Add(field);
        var icon = new Grid { Width = 30, Height = 38 }; rows.Children.Add(icon);
        var preset = new Button { Width = 64, Content = "100 %", FontSize = 12 }; rows.Children.Add(preset);
        var footer = Piece<Border>("Footer"); ((Grid)footer.Tag).Children.Remove(footer); footer.Height = 38 * TextScale.RowOf(2.25); rows.Children.Add(footer);
        var window = Page(rows, 760, 520); Pump(200);
        double[] before = texts.Select(text => text.ActualHeight).ToArray();
        TextScale.SetFactor(rows, 2.25); Pump(200);
        Check(texts.Zip(before).All(pair => pair.First.ActualHeight > pair.Second * 2.1), "text size: the text of the rows follows Windows");
        Check(texts.All(text => ((FrameworkElement)text.Parent).ActualHeight >= text.DesiredSize.Height - 0.5 && text.ActualHeight <= ((FrameworkElement)text.Parent).ActualHeight), "text size: and at 225 % it still fits in its row");
        Check(field.FontSize == 45, "text size: the search field grows, " + field.FontSize);
        Check(field.ActualHeight <= 74, "text size: and still fits in the bar, " + field.ActualHeight);
        Check(icon.Height == 38 && preset.Width > 64, "text size: icons keep their size, buttons with words do not");
        Check(Tree(footer).OfType<Button>().Where(button => button.IsVisible).All(button => button.ActualHeight <= footer.ActualHeight), "text size: the buttons fit in the footer");
        var late = new TextBlock { Text = "tarde", FontSize = 14 }; rows.Children.Add(late); Pump(50);
        Check(late.LayoutTransform is ScaleTransform { ScaleX: 2.25 }, "text size: what is added later follows too");
        Draw(window, "common-12-large-text");
        TextScale.SetFactor(rows, 1); Pump(200);
        Check(texts.Zip(before).All(pair => Math.Abs(pair.First.ActualHeight - pair.Second) < 0.5) && field.FontSize == 20 && preset.Width == 64, "text size: and everything goes back");
        window.Close();
    }

    static Window Page(FrameworkElement content, double width, double height)
    {
        var host = new Border { Child = content, Padding = new Thickness(12, 16, 12, 12) };
        host.Resources.MergedDictionaries.Add(ThemePalette.Glass); ScrollEdge.SetSize(host, 24);
        host.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Ink"); host.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "UiFont");
        var window = new Window { Content = host, Width = Wide(width), Height = text > 1 ? (content is ScrollViewer ? 1400 : Math.Max(620, height)) : height, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize };
        TextScale.SetFactor(host, text);
        Offscreen(window); Pump(300); return window;
    }

    /// <summary>In Scout these pages move when they do not fit, which only happens with large text.</summary>
    static FrameworkElement Scrolled(FrameworkElement page) => text > 1 ? new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } : page;

    /// <summary>What a page gets with large text, on a screen of 1280.</summary>
    static double Wide(double width) => Math.Min(1240, width * TextScale.RowOf(text));

    static void FavoritesAndFolders()
    {
        Favorite Make(string title, string target, string kind, string alias = "") => new(Guid.NewGuid().ToString(), title, target, kind, "", alias);
        var page = new FavoritesWindow([Make("Bloc de notas", @"C:\Windows\notepad.exe", HitKinds.App, "notas"), Make("Residencia", @"C:\Windows", HitKinds.Folder), Make("Apagar equipo", "cmd:shutdown", HitKinds.Command)],
            [new UsageItem("Calculadora", @"C:\Windows\System32\calc.exe", HitKinds.App, "", 7, DateTime.UtcNow)], [], [], true);
        var content = (FrameworkElement)page.Content; page.Content = null;
        var window = Page(content, 700, 460);
        var list = Tree(content).OfType<ListBox>().First(); list.SelectedIndex = 1; Pump(100);
        var rows = list.Items.Cast<ListBoxItem>().ToArray();
        Check(Buttons(rows[1]).All(b => b.IsVisible) && Buttons(rows[0]).All(b => !b.IsVisible), "favorites: only the chosen row shows what can be done with it");
        Draw(window, "favorites-1-pinned");
        rows[1].Focus(); Pump(50);
        void Press(System.Windows.Input.Key key) { rows[1].RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, key) { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent }); Pump(50); }
        Press(System.Windows.Input.Key.Delete);
        Check(!rows[1].IsKeyboardFocused || page.Favorites.Count == 2, "favorites: Delete takes the chosen one out");
        if (page.Favorites.Count == 3) { Buttons(rows[1])[1].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Pump(50); }
        Check(page.Favorites.Count == 2 && page.Favorites.All(f => f.Title != "Residencia"), "favorites: the row's button takes it out");
        var tabs = Tree(content).OfType<TabControl>().Single(); tabs.SelectedIndex = 1; Pump(300); Draw(window, "favorites-2-frequent");
        tabs.SelectedIndex = 0; Pump(200); Buttons((ListBoxItem)list.Items[0]!)[0].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Pump(200);
        Draw(window, "favorites-3-edit");
        Check(Tree(window).OfType<TextBox>().Where(field => field.IsVisible).All(field => field.BorderThickness.Left == 1 && field.BorderBrush is SolidColorBrush { Color: { A: 51, R: 255 } } && field.Background is SolidColorBrush { Color.A: 20 }), "fields: their line tells them from a button");
        var bare = new TextBox { BorderThickness = new Thickness(0) }; var plain = new TextBox();
        var pair = Page(new StackPanel { Children = { bare, plain } }, 300, 120); Pump(100);
        Check(((Border)plain.Template.FindName("Chrome", plain)).ActualWidth == plain.ActualWidth && ((Border)bare.Template.FindName("Line", bare)).Visibility != Visibility.Visible, "fields: one without a line, as the search of the bar, gets none"); pair.Close();
        window.Close();

        var folders = new FoldersWindow([@"C:\Datos\Documentos", @"D:\Proyectos", @"C:\Datos\Universidad\Semestre de otoño\Laboratorio de óptica\Informes finales"], []);
        var second = (FrameworkElement)folders.Content; folders.Content = null;
        window = Page(second, 700, 420); Draw(window, "folders-1");
        var remove = Tree(second).OfType<Button>().First(b => b.DataContext is string); string gone = (string)remove.DataContext;
        remove.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Pump(100);
        Check(folders.Roots.Count == 2 && Tree(second).OfType<TextBlock>().Any(t => t.IsVisible && t.Text == UiText.Get(UiStrings.PageFolderRemoved, gone)), "folders: taking one out says its files stay");
        Draw(window, "folders-2-removed");
        Tree(second).OfType<Button>().Single(b => b.Content as string == UiText.Get(UiStrings.PageUndo)).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Pump(50);
        Check(folders.Roots.Count == 3 && folders.Roots[0] == gone, "folders: it can be put back in its place");
        window.Close();
        Check(PageRow.ShortPath.Of(@"C:\Datos\Universidad\Semestre de otoño\Laboratorio de óptica\Informes finales", 40) == @"C:\…\Informes finales", "folders: a long path is cut through the middle");
    }

    static Button[] Buttons(DependencyObject row) => Tree(row).OfType<Button>().ToArray();

    static IEnumerable<DependencyObject> Tree(DependencyObject root)
    {
        yield return root;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) foreach (var child in Tree(VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    static void Offscreen(Window window)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = window.Top = -10000; window.ShowActivated = false; window.ShowInTaskbar = false;
        window.Show(); window.UpdateLayout(); Pump(150);
    }

    static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start(); Dispatcher.PushFrame(frame);
    }

    static void Draw(Window window, string name) => Draw((FrameworkElement)window.Content, name, window is MaterialWindow ? MaterialWindow.Halo : 0);

    /// <summary>Without the room it keeps for its shadow, which would push the drawing off its canvas.</summary>
    static void DrawPopup(FrameworkElement content, string name)
    {
        content.Margin = new Thickness(0); content.UpdateLayout(); Pump(100);
        Draw(content, name);
    }

    static readonly List<string> Square = [];
    static readonly HashSet<string> Tall = [];
    static int buttonsSeen;

    /// <summary>Every button of every screen that is drawn here: a capsule, a label with its corner of 8, a row or a card.</summary>
    static void LookAtText(FrameworkElement content, string screen)
    {
        if (text != 1) return;
        foreach (var line in Tree(content).OfType<TextBlock>().Where(line => line.IsVisible && line.Text.Length > 0))
        {
            textsSeen++;
            if (line.FontSize < 12) Small.Add($"{screen}: {line.FontSize:0.#} {line.Text}");
        }
    }
    static readonly HashSet<string> Small = [];
    static int textsSeen;

    static void LookAtButtons(FrameworkElement content, string screen)
    {
        foreach (var button in Tree(content).OfType<Button>().Where(button => button.IsVisible && button.ActualHeight > 0))
        {
            if (button.Template?.FindName("Chrome", button) is not Border chrome) continue;
            buttonsSeen++;
            double corner = chrome.CornerRadius.TopLeft, half = Math.Min(chrome.ActualWidth, chrome.ActualHeight) / 2;
            if (text == 1) LookAtPress(button, screen);
            if (text == 1 && button.Content is string && chrome.ActualHeight is not (26 or 32 or 40)) Tall.Add($"{screen}: {button.Content} {chrome.ActualHeight:0.#}");
            bool row = button.HorizontalContentAlignment != HorizontalAlignment.Center || button.ActualHeight > ButtonCapsule.Tallest;
            if (corner == 8 || row) continue;
            // A medium button with words is a rectangle in a panel, and a capsule in a round piece like the large ones and the circles.
            bool rectangle = button.MinHeight < 40 && chrome.ActualWidth > chrome.ActualHeight * 1.25 && button.TryFindResource(ButtonCapsule.RoundPlace) is not true;
            if (rectangle) rectangles++; else capsules++;
            if (Math.Abs(corner - (rectangle ? chrome.ActualHeight * 9 / 32 : half)) < 0.5) continue;
            Square.Add($"{screen}: {button.Name} {System.Windows.Automation.AutomationProperties.GetName(button)} {button.Content} {chrome.ActualWidth:0}x{chrome.ActualHeight:0} corner {corner:0.#}");
        }
    }

    static int rectangles, capsules;

    /// <summary>As in Apple's guide of June 2026: every row of a group has its own icon. Only what deletes is red.</summary>
    static void MenuRows()
    {
        PanelAction Row(string label, string group, string icon, bool destroys = false) => new(label, group, icon, () => { }, label == "Copiar ruta" ? "Ctrl ⇧ C" : "", Destroys: destroys);
        PanelAction[] copy = [Row("Copiar ruta", "Copiar", "CopyIcon"), Row("Copiar archivo", "Copiar", "FileIcon"), Row("Copiar nombre", "Copiar", "TypeIcon")];
        PanelAction[] other = [Row("Información", "Detalles", "InfoIcon"), Row("Propiedades", "Detalles", "ListIcon"), Row("Quitar de favoritos", "Detalles", "TrashIcon", true)];
        var shown = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        var bodies = new List<ListBox>();
        foreach (var rows in new[] { copy, other })
        {
            var menu = new Submenu(); var body = (Grid)menu.Child; menu.Child = null;
            ((Border)body.Children[1]).Background = LiquidBrushes.CreateMenuGlass();
            var list = body.Children.OfType<ListBox>().Single(); list.ItemsSource = rows; bodies.Add(list);
            shown.Children.Add(body);
        }
        var window = Page(shown, 580, 180); Draw(window, "menus-submenus");
        var red = ((SolidColorBrush)Application.Current.FindResource("DangerInk")).Color;
        foreach (var list in bodies)
            foreach (PanelAction row in list.Items)
            {
                var holder = (FrameworkElement)list.ItemContainerGenerator.ContainerFromItem(row);
                var icon = Tree(holder).OfType<System.Windows.Shapes.Path>().First(); var label = Tree(holder).OfType<TextBlock>().First(t => t.Text == row.Label);
                Check(icon is { IsVisible: true, Data.Bounds.IsEmpty: false, ActualHeight: > 10 and < 17.5 }, "menus: every row of a submenu has its icon: " + row.Label);
                Check(((SolidColorBrush)label.Foreground).Color == red == row.Destroys && ((SolidColorBrush)icon.Fill).Color == red == row.Destroys, "menus: letters and icon are red only in what deletes: " + row.Label);
                Check(label.ActualWidth > 0 && label.DesiredSize.Width <= ((FrameworkElement)label.Parent).ActualWidth, "menus: its words fit: " + row.Label);
            }
        Check(bodies.All(list => list.Items.Cast<PanelAction>().Select(row => row.Icon.ToString()).Distinct().Count() == list.Items.Count), "menus: and no two rows of a group have the same one");
        window.Close();
    }

    /// <summary>The light red letters over their veil, on the lightest that the glass can get with a white window behind.</summary>
    static void Red()
    {
        Color On(string key) => ((SolidColorBrush)ThemePalette.OnGlass(key)!).Color;
        Color Over(Color front, Color back) { double a = front.A / 255.0; byte Mix(byte f, byte b) => (byte)Math.Round(f * a + b * (1 - a)); return Color.FromRgb(Mix(front.R, back.R), Mix(front.G, back.G), Mix(front.B, back.B)); }
        double Light(Color c) { double One(byte v) { double s = v / 255.0; return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); } return 0.2126 * One(c.R) + 0.7152 * One(c.G) + 0.0722 * One(c.B); }
        double Contrast(Color a, Color b) { double x = Light(a), y = Light(b); return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05); }
        Color Gray(byte level) => Color.FromRgb(level, level, level);
        foreach (var (place, back) in new[] { ("dark glass", Gray(8)), ("a card over a white window", Over(On("GlassControlFill"), Gray(59))), ("a panel over a white window", Gray(84)) })
        {
            double seen = Contrast(On("DangerInk"), Over(On("DangerFill"), back));
            Check(seen >= 4.5, $"red: the button that deletes is read on {place}: {seen:0.0} to 1");
        }
        double chosen = Contrast(On("DangerInk"), Over(On("SelectionBrush"), Color.FromRgb(24, 24, 24)));
        Check(chosen >= 4.5, $"red: and so is its row in a menu, also while it is chosen: {chosen:0.0} to 1");
    }

    static readonly List<string> Leaning = [], Cut = [];

    /// <summary>A button that is whole must stay whole while it is pressed.</summary>
    static void LookAtPress(Button button, string screen)
    {
        var free = LiquidPress.Room(button); free.Inflate(0.01, 0.01);
        double width = button.ActualWidth, height = button.ActualHeight;
        if (!free.Contains(new Rect(0, 0, width, height))) return;
        Rect Grown(double scale, Point from) => new(-(scale - 1) * width * from.X, -(scale - 1) * height * from.Y, width * scale, height * scale);
        string name = $"{screen}: {button.Name} {System.Windows.Automation.AutomationProperties.GetName(button)} {button.Content} {width:0}x{height:0}";
        if (!free.Contains(Grown(LiquidPress.Swell(button), new Point(0.5, 0.5)))) Leaning.Add(name);
        var (scale, origin) = LiquidPress.Growth(button);
        if (!free.Contains(Grown(scale, origin))) Cut.Add(name);
    }

    static void Pressed()
    {
        foreach (var one in Cut) Console.WriteLine("CUT " + one);
        Check(Cut.Count == 0, $"press: no button is cut while it is pressed; {Leaning.Count} would be if they grew from their centre");

        var edge = new Button { Content = "Vista previa", Width = 160, BorderThickness = new Thickness(0), Margin = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        var middle = new Button { Content = "Vista previa", Width = 160, BorderThickness = new Thickness(0), Margin = new Thickness(40, 20, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        var list = new StackPanel { Children = { edge, middle } };
        var layer = new System.Windows.Documents.AdornerDecorator { Child = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden } };
        var window = Page(layer, 320, 140);
        var (scale, origin) = LiquidPress.Growth(edge); var (free, centre) = LiquidPress.Growth(middle);
        Check(origin == new Point(0, 0) && scale == LiquidPress.Swell(edge), "press: against an edge it grows as much, towards the free side");
        Check(centre == new Point(0.5, 0.5) && free == LiquidPress.Swell(middle), "press: with room around, it grows from its centre");
        LiquidPress.Press(edge, new Point(80, 16)); LiquidPress.Press(middle, new Point(2, 16)); Pump(700);
        Draw(window, "common-14-pressed");
        var page = (FrameworkElement)window.Content;
        var picture = new RenderTargetBitmap((int)(page.ActualWidth * 2), (int)(page.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
        picture.Render(page);
        var at = middle.TransformToAncestor(page).Transform(new Point(0, 16));
        int Alpha(double x) { var one = new byte[4]; picture.CopyPixels(new Int32Rect((int)(x * 2), (int)(at.Y * 2), 1, 1), one, 4, 0); return one[3]; }
        // The transform of the button already counts its growth: this is its edge as it is drawn.
        int rim = Alpha(at.X + 1.5), inside = Alpha(at.X + 6);
        Check(((ScaleTransform)middle.RenderTransform).ScaleX > 1.03 && rim > 60 && Math.Abs(rim - inside) < 12, $"press: the light reaches the edge of the button that grew ({rim}, {inside})");
        window.Close();
    }

    static void NoticeWithoutScout()
    {
        var window = new NoticeWindow(new Notice("CheckGlyph", "Análisis semántico listo", "1,204 documentos", "Ver"), _ => new Point(-4000, -4000));
        window.Open(null, LiquidBrushes.CreateFrost(true), 1); Pump(1200);
        // What every window gets when it opens.
        DialogTheme.Paint(window, true, BlackGlass.DesignedTint); Pump(100);
        int width = (int)window.ActualWidth, height = (int)window.ActualHeight; var pixel = new byte[4];
        var picture = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); picture.Render(window);
        int Alpha(int x, int y) { picture.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0); return pixel[3]; }
        Draw(window, "common-17-notice-window");
        Check(new[] { Alpha(1, 1), Alpha(width - 2, 1), Alpha(1, height - 2), Alpha(width - 2, height - 2) }.All(a => a == 0) && Alpha(width / 2, 20) > 200, "notices: with Scout hidden only the capsule is seen, with nothing around it");
        window.Leave(atOnce: true);
        var plain = new Window { Width = 200, Height = 100 }; DialogTheme.Paint(plain, false, BlackGlass.DesignedTint);
        Check(plain.Background is not null && plain.Background != Brushes.Transparent, "windows: the others keep their material");
    }

    /// <summary>A pinned page while another application is in use: its glass and its header step back, the page does not.</summary>
    static void WithoutFocus()
    {
        var focus = new FocusFade(); int asked = 0; focus.Unsettled += () => asked++;
        focus.Aim(1); Check(asked == 0 && focus.Settled && focus.Content == 1, "focus: a piece opens with all of its light");
        focus.Aim(0); focus.Advance(FocusFade.Seconds / 2);
        Check(asked == 1 && !focus.Settled && Math.Abs(focus.Value - 0.5) < 0.01, "focus: it goes down little by little");
        focus.Advance(1); Check(focus.Settled && focus.Value == 0 && focus.Content == 0.5, "focus: text and icons stay at half");

        var plate = new GlassPlate(28, slim: false); var frame = new WebWidgetFrame();
        frame.ShowPage(new WebWidgetDescriptor("probe", "Apple Music", "https://scout-probe.invalid/", "music"), null); frame.ShowState(WebPageState.Opening);
        var body = new Grid { Margin = new Thickness(12), Children = { plate, frame } }; body.Resources.MergedDictionaries.Add(ThemePalette.Glass);
        plate.Show(null, LiquidBrushes.CreateFrost(true), 1);
        var window = Page(body, 380, 420); Pump(100);
        Draw(window, "common-18-focused");
        plate.Presence = GlassPresence.Focused(focus.Value); frame.ContentStrength = focus.Content; Pump(100);
        Draw(window, "common-19-unfocused");
        var rim = plate.Children.OfType<GlassRim>().Single(); var shadow = plate.Children.OfType<ContactShadow>().Single();
        Check(rim.Light == GlassPresence.Unfocused.Light && shadow.Presence == GlassPresence.Unfocused.Shadow, "focus: the edge and the shadow go down with the glass");
        Check(frame.Handle.Opacity == 0.5 && frame.Opacity == 1, "focus: the header goes to half, and the page keeps its strength");
        window.Close();
    }

    // A bar is thin and a panel is thick; what grows between them thickens without a jump.
    static void Thickness()
    {
        Check(GlassThickness.Of(64) == 0 && GlassThickness.Of(74) < 0.01 && GlassThickness.Of(182) == 0.5 && GlassThickness.Of(300) == 1 && GlassThickness.Of(900) == 1, "thickness: 0 a bar, 1 a panel, and nothing more above it");
        Check(Enumerable.Range(60, 260).All(h => GlassThickness.Of(h + 1) >= GlassThickness.Of(h)), "thickness: a taller piece is never thinner");
        double Dark(double thickness, double busy) => GlassMaterial.ShadowAtEdge * GlassThickness.Shadow(thickness, busy);
        Check(Dark(0, 0) is > 0.035 and < 0.05 && Dark(0, 1) is > 0.085 and < 0.105 && Dark(1, 0) is > 0.075 and < 0.095 && Dark(1, 1) is > 0.115 and < 0.135, "thickness: the shadow has the four strengths of the design");

        var tint = new Border { Background = new LinearGradientBrush(Color.FromArgb(240, 0, 0, 0), Color.FromArgb(158, 0, 0, 0), 90) }; var shadow = new ContactShadow { Radius = 23 };
        var piece = new Grid { Width = 340, Height = 64, VerticalAlignment = VerticalAlignment.Top, Children = { shadow, tint } };
        var window = Page(piece, 420, 440);
        var legibility = new LiquidLegibility(tint, shadow); legibility.SetBaseline(tint.Background, true, Colors.Gray); int asked = 0; legibility.Unsettled += () => asked++;
        System.Threading.Thread.Sleep(350);
        legibility.Observe(new(20, 20, 0, 20)); double thin = shadow.Strength;
        Check(legibility.Settled && Math.Abs(thin - GlassThickness.Shadow(0, 0)) < 0.04, $"thickness: a piece of one line casts little shadow ({thin})");
        piece.Height = 400; Pump(50);
        Check(asked > 0 && !legibility.Settled && shadow.Strength == thin, "thickness: it asks for frames when it grows, and does not jump");
        legibility.Advance(0.05, true); double half = shadow.Strength; legibility.Advance(0.2, true); double full = shadow.Strength;
        Check(half > thin && half < full && legibility.Settled && Math.Abs(full - GlassThickness.Shadow(1, 0)) < 0.04, $"thickness: it gets there in about 200 ms ({thin}, {half}, {full})");
        legibility.Joined = true; Check(shadow.Strength == thin, "thickness: joined to the bar it is as thin as the bar");
        legibility.Joined = false; Check(!legibility.Settled && shadow.Strength == thin, "thickness: and it thickens from there when it lets go");
        legibility.Advance(1, false); Check(shadow.Strength == full, "thickness: without animations it is there at once");
        legibility.SetBaseline(null, true, Colors.Gray); piece.Height = 64; Pump(50);
        Check(shadow.Strength == ContactShadow.SolidRest && legibility.Settled, "thickness: the solid material has one shadow for all");
        window.Close();
    }

    static void NoticeOverDocument()
    {
        var notice = Piece<Grid>("ToastHost"); var names = (Grid)notice.Tag; names.Children.Clear();
        MainWindow.DressNotice((Border)names.FindName("ToastSurface"), (GlassRim)names.FindName("ToastRim"), (System.Windows.Shapes.Path)names.FindName("ToastIcon"), (Button)names.FindName("ToastButton"), MainWindow.NoticeKind.Done, false);
        ((TextBlock)names.FindName("Toast")).Text = UiText.Get(UiStrings.ClipboardFileCopied);
        // The same columns and rows as the panel.
        var panel = new Grid { Margin = new Thickness(10, 9, 10, 7) };
        panel.ColumnDefinitions.Add(new()); panel.ColumnDefinitions.Add(new() { Width = new GridLength(MainWindow.BesideShare, GridUnitType.Star) });
        panel.RowDefinitions.Add(new()); panel.RowDefinitions.Add(new() { Height = new GridLength(38) });
        var document = new Border { Background = Brushes.White, Margin = new Thickness(0, 0, 6, 0) }; Grid.SetColumn(document, 1);
        panel.Children.Add(document); panel.Children.Add(notice);
        var window = Page(panel, 730, 420);
        Rect Place(FrameworkElement piece) => piece.TransformToAncestor(panel).TransformBounds(new Rect(piece.RenderSize));
        MainWindow.PutNotice(notice, MainWindow.NoticeSpot.List); Pump(100);
        Draw(window, "common-15-notice-beside");
        Check(!Place(notice).IntersectsWith(Place(document)) && Place(notice).Left >= 0, "notices: with a document at the side, the notice stays over the list");
        Grid.SetColumn(document, 0); Grid.SetColumnSpan(document, 2);
        MainWindow.PutNotice(notice, MainWindow.NoticeSpot.Footer); Pump(100);
        Draw(window, "common-16-notice-footer");
        Check(Place(notice).Top >= Place(document).Bottom - 2 && Place(notice).Bottom <= panel.ActualHeight + 2, "notices: with a page over all the panel, the notice takes the place of the footer");
        MainWindow.PutNotice(notice, MainWindow.NoticeSpot.Panel); Pump(100);
        Check(Grid.GetColumnSpan(notice) == 2 && Grid.GetRowSpan(notice) == 1 && notice.MaxWidth == 560, "notices: and then it goes back to its place");
        window.Close();
    }

    static void Buttons()
    {
        var rows = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left };
        foreach (double text in new[] { 1.0, 1.5, 2.25 })
        {
            var line = new WrapPanel { Margin = new Thickness(0, 6, 0, 6) };
            foreach (var (style, word) in new[] { ("QuietButton", "Cancelar"), ("SecondaryButton", "Vista previa"), ("DestroyButton", "Borrar"), ("PrimaryButton", "Abrir"), ("LabelButton", "Página 3 de 12"), ("LargePrimaryButton", "Confirmar") })
                line.Children.Add(new Button { Content = word, VerticalAlignment = VerticalAlignment.Center, Style = (Style)Application.Current.FindResource(style) });
            TextScale.SetFactor(line, text);
            rows.Children.Add(line);
        }
        var window = Page(rows, 1240, 300); Pump(200);
        Draw(window, "common-13-buttons");
        var first = Tree(rows).OfType<Button>().ToArray();
        Check(first[1].ActualHeight == 32 && first[5].ActualHeight == 40, "buttons: 32 and 40 high");
        Check(((Border)first[4].Template.FindName("Chrome", first[4])).CornerRadius.TopLeft == 8, "buttons: the label keeps its corner of 8");
        Check(first[13].ActualHeight > 40, "buttons: they grow with the text");
        window.Close();
        foreach (var tall in Tall) Console.WriteLine("HEIGHT " + tall);
        foreach (var small in Small) Console.WriteLine("SMALL TEXT " + small);
        Check(Small.Count == 0 && textsSeen > 300, $"text: none of the {textsSeen} lines that were drawn is under 12");
        foreach (var square in Square) Console.WriteLine("WRONG CORNER " + square);
        Check(Square.Count == 0 && buttonsSeen > 100 && rectangles > 20 && capsules > 20, $"buttons: of the {buttonsSeen} that were drawn, {capsules} are capsules and {rectangles} medium ones in panels have a corner of 9");
    }

    /// <param name="halo">Room around a piece that floats: it is drawn too, over the desktop and not over a window.</param>
    static void Draw(FrameworkElement content, string name, double halo = 0)
    {
        if (text > 1) { name += $"-{text * 100:0}"; content.UpdateLayout(); LookForCuts(content, name); }
        LookAtButtons(content, name); LookAtText(content, name);
        var size = new Rect(0, 0, content.ActualWidth + 2 * halo, content.ActualHeight + 2 * halo);
        var behind = new DrawingVisual();
        using (var dc = behind.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(new GradientStopCollection { new(Color.FromRgb(38, 84, 124), 0), new(Color.FromRgb(214, 132, 74), 0.45), new(Color.FromRgb(120, 74, 122), 0.75), new(Color.FromRgb(36, 40, 78), 1) }, 65), null, size);
            if (halo == 0) dc.DrawRectangle(BlackGlass.Window(BlackGlass.DesignedTint, size.Height), null, size);
        }
        var bitmap = new RenderTargetBitmap((int)(size.Width * 2), (int)(size.Height * 2), 192, 192, PixelFormats.Pbgra32);
        bitmap.Render(behind); bitmap.Render(content);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(Renders, name + ".png")); encoder.Save(file);
    }

    /// <summary>These pages read the disk in the background: a busy machine takes longer than the usual pause.</summary>
    static void PumpUntil(Func<bool> ready) { for (int i = 0; i < 40 && !ready(); i++) Pump(250); }

    static void Check(bool ok, string message) { if (text > 1) return; if (!ok) throw new Exception(message); checks++; Console.WriteLine("PASS " + message); }
}
