using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Scout;
using Scout.Core;
using Scout.Glass;

/// <summary>What answers the hand: the button that goes off, the icon that becomes another, the check that is drawn, the words that arrive one
/// letter at a time, the rings of the voice, the photo that grows and what is thrown.</summary>
static class TouchChecks
{
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    static extern bool SystemParametersInfo(uint action, uint number, nint value, uint notify);

    /// <summary>Only in the machine of the tests: at home it is a setting of the user.</summary>
    internal static void AllowAnimations()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true") SystemParametersInfo(0x1043, 0, 1, 0);
    }

    /// <summary>The whole window, also with what is drawn over its content while it moves.</summary>
    static void Picture(Window window, string name)
    {
        var picture = new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.ActualWidth * 2, (int)window.ActualHeight * 2, 192, 192, PixelFormats.Pbgra32);
        picture.Render(window);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(picture));
        using var file = System.IO.File.Create(System.IO.Path.Combine(AppContext.BaseDirectory, "touch-" + name + ".png")); encoder.Save(file);
    }

    internal static void Run(Action<bool, string> told, Func<FrameworkElement, double, double, Window> page, Action<int> pump, Action<Window, string> draw)
    {
        // A server without a screen may come with the animations of Windows off: then there is nothing to look at, only that all is in its place.
        Console.WriteLine("Touches: motion " + Motion.Level);
        LiquidPress.Register();
        // Every fault is told at once.
        var faults = new List<string>();
        void check(bool right, string what) { if (right) told(true, what); else { faults.Add(what); Console.WriteLine("FAIL " + what); } }
        SlidingOff(check, page, pump);
        Icons(check, page, pump, draw);
        Letters(check, page, pump, draw);
        Rings(check, page, pump, draw);
        Flight(check, page, pump);
        Places(check);
        Opened(check);
        Elsewhere(check);
        told(faults.Count == 0, "touches: all of them" + string.Concat(faults.Select(fault => Environment.NewLine + fault)));
    }

    static void SlidingOff(Action<bool, string> check, Func<FrameworkElement, double, double, Window> page, Action<int> pump)
    {
        var button = new Button { Content = "Vista previa", Width = 160, Margin = new Thickness(40, 20, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        var window = page(button, 320, 140);
        double Size() => (button.RenderTransform as ScaleTransform)?.ScaleX ?? 1;
        int changes = 0; void Changed() => changes++; LiquidPress.SlippedChanged += Changed;
        LiquidPress.Hold(button, new Point(20, 10)); pump(400);
        double pressed = Size();
        LiquidPress.Slide(new Point(-LiquidPress.Around + 1, 10));
        check(!LiquidPress.Slipped && changes == 0, "slide: a little past the edge it is still pressed");
        LiquidPress.Slide(new Point(-LiquidPress.Around - 2, 10)); pump(700);
        check(LiquidPress.Slipped && changes == 1 && Math.Abs(Size() - 1) < 0.002, $"slide: out of it, it goes off before the finger is lifted ({pressed:F3}, then {Size():F3})");
        LiquidPress.Slide(new Point(-4, 10));
        check(LiquidPress.Slipped, "slide: along the edge it does not blink");
        LiquidPress.Slide(new Point(20, 10)); pump(400);
        check(!LiquidPress.Slipped && changes == 2 && Math.Abs(Size() - pressed) < 0.005, $"slide: back in it, it is pressed again ({Size():F3})");
        button.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.LostMouseCaptureEvent }); pump(700);
        check(!LiquidPress.Slipped && Math.Abs(Size() - 1) < 0.002, "slide: let go, it rests");
        LiquidPress.SlippedChanged -= Changed; window.Close();
    }

    static void Icons(Action<bool, string> check, Func<FrameworkElement, double, double, Window> page, Action<int> pump, Action<Window, string> draw)
    {
        var icon = new TextBlock { Text = "A", FontSize = 24, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        var tick = new System.Windows.Shapes.Path { Width = 24, Height = 24, Stretch = Stretch.Uniform, Data = UiIcons.Resolve("check"), Fill = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left };
        var window = page(new StackPanel { Children = { icon, tick } }, 200, 160);
        var layer = AdornerLayer.GetAdornerLayer(icon)!;
        IconSwap.Turn(icon, () => icon.Text = "B");
        check(icon.Text == "B", "icon: the new one is there at once, whatever moves");
        check(!Motion.Enabled || layer.GetAdorners(icon)?.Length == 1, "icon: while the first one leaves over it");
        IconSwap.Turn(icon, () => icon.Text = "C");
        check(!Motion.Enabled || layer.GetAdorners(icon)?.Length == 1, "icon: turned again half way, only one leaves");
        pump(500);
        check(icon.Text == "C" && layer.GetAdorners(icon) is null && icon.Effect is null && icon.Opacity == 1 && icon.RenderTransform.Value.IsIdentity, "icon: and nothing of it stays behind");

        double Drawn(double part) => CheckTrace.Until(part, Matrix.Identity).Bounds.Right;
        check(Drawn(0.2) < Drawn(0.5) && Drawn(0.5) < Drawn(0.8) && Drawn(0.8) < Drawn(1), "check: it is drawn from its short side to its long one");
        CheckTrace.Draw(tick); pump(130); if (Motion.Enabled) Picture(window, "check-half"); pump(470);
        check(tick.Clip is null, "check: and it ends whole");
        window.Close();
    }

    static void Letters(Action<bool, string> check, Func<FrameworkElement, double, double, Window> page, Action<int> pump, Action<Window, string> draw)
    {
        check(LetterReveal.Between(1) >= TimeSpan.Zero && LetterReveal.Between(200) * 199 + LetterReveal.Letter <= LetterReveal.Whole + TimeSpan.FromMilliseconds(1), "letters: a long phrase does not take longer");
        var phrase = new TextBlock { Text = "Hola, soy Scout. Así empezamos.", FontSize = 26, TextWrapping = TextWrapping.Wrap, Width = 260, HorizontalAlignment = HorizontalAlignment.Left };
        var window = page(phrase, 320, 160);
        var size = phrase.RenderSize;
        var reveal = LetterReveal.Play(phrase, TimeSpan.Zero);
        check(reveal is not null == Motion.Enabled, "letters: they come only when things may move");
        if (reveal is not null)
        {
            check(phrase.Opacity == 0 && phrase.Text.Length > 0 && phrase.RenderSize == size, "letters: the phrase keeps its place, and its text for whoever has it read aloud");
            pump(450); Picture(window, "letters-half"); pump(1150);
            check(phrase.Opacity == 1 && AdornerLayer.GetAdornerLayer(phrase)!.GetAdorners(phrase) is null, "letters: at the end it is the phrase of always");
            var again = LetterReveal.Play(phrase, TimeSpan.Zero)!; pump(100); again.Leave();
            check(phrase.Opacity == 1, "letters: cut short, the phrase is whole at once");
        }
        window.Close();
    }

    static void Rings(Action<bool, string> check, Func<FrameworkElement, double, double, Window> page, Action<int> pump, Action<Window, string> draw)
    {
        var (near, far) = MicRings.Shape(32, 1); var still = MicRings.Shape(32, 0);
        check(near.Radius > 16 && far.Radius > near.Radius && far.Light < near.Light && still.Near.Light == 0 && still.Far.Light == 0, "rings: the far one is fainter, and in silence there is none");
        var button = new Button { Width = 32, Height = 32, Content = "" };
        var window = page(new Grid { Width = 80, Height = 80, Children = { button } }, 160, 160);
        var rings = MicRings.Around(button); window.UpdateLayout();
        check(!rings.IsHitTestVisible && ((Panel)button.Parent).Children.IndexOf(rings) < ((Panel)button.Parent).Children.IndexOf(button), "rings: they are under the button and never in the way");
        rings.Hear(0.4); pump(500); double low = rings.Open;
        rings.Hear(1); pump(500); double loud = rings.Open;
        if (Motion.Enabled) { check(Math.Abs(low - 0.4) < 0.02 && Math.Abs(loud - 1) < 0.02, $"rings: they open with the level that is heard ({low:F2}, {loud:F2})"); Picture(window, "mic-rings"); }
        else check(low == 0 && loud == 0, "rings: without motion they stay out");
        rings.Rest(); pump(900);
        check(rings.Open == 0, "rings: and when it stops listening they are gone");
        window.Close();
    }

    static void Flight(Action<bool, string> check, Func<FrameworkElement, double, double, Window> page, Action<int> pump)
    {
        var stage = new Grid();
        var window = page(stage, 400, 300);
        var flight = new PhotoFlight(stage); window.UpdateLayout();
        var picture = new DrawingImage(new GeometryDrawing(Brushes.Orange, null, new RectangleGeometry(new Rect(0, 0, 40, 30))));
        Rect from = new(10, 10, 80, 60), to = new(60, 20, 240, 180); int landed = 0; bool read = false;
        flight.Go(picture, from, 9, Spring.Page, () => (to, 0), () => read, () => landed++);
        check(flight.Flying && flight.At == from, "photo: it leaves from its place");
        pump(900);
        check(flight.Flying && landed == 0 && Math.Abs(flight.At.Width - to.Width) < 1 && Math.Abs(flight.At.X - to.X) < 1, $"photo: it arrives and waits for the full picture ({flight.At})");
        read = true; pump(200);
        check(!flight.Flying && landed == 1, "photo: then it gives way to it, once");
        flight.Go(picture, from, 9, Spring.Page, () => (to, 0), () => true, () => landed++); pump(100);
        var half = flight.At;
        flight.Go(picture, to, 0, Spring.Page.Exit, () => (from, 9), () => true, () => landed++);
        check(landed == 2 && flight.At == half, $"photo: sent back half way, it turns round from where it is ({half})");
        pump(900); check(!flight.Flying && landed == 3, "photo: and gets home");
        flight.Go(picture, from, 9, Spring.Page, () => null, () => true, () => landed++); pump(200);
        check(!flight.Flying && landed == 4, "photo: with nowhere to go it does not stay in the air");
        window.Close();
    }

    static void Places(Action<bool, string> check)
    {
        Rect window = new(100, 100, 700, 500), screen = new(0, 0, 1280, 720); var size = new Size(420, 180);
        Point From(Rect button) => QuestionBirth.Place(button, size, window, screen);
        check(From(new(120, 120, 90, 32)) == new Point(120, 120) && From(new(700, 560, 90, 32)) == new Point(790 - 420, 592 - 180), "question: it opens over its button, towards the middle");
        check(screen.Contains(new Rect(QuestionBirth.Place(new(1200, 10, 90, 32), size, new(1000, 0, 400, 100), screen), size)) && screen.Contains(new Rect(QuestionBirth.Place(new(2, 700, 60, 32), size, new(0, 0, 1280, 720), screen), size)), "question: and always whole on the screen");

        TimeSpan At(int ms) => TimeSpan.FromMilliseconds(ms);
        (TimeSpan, Point)[] path = [(At(0), new(0, 0)), (At(100), new(100, 0)), (At(120), new(120, 0)), (At(140), new(140, 0))];
        check(Math.Abs(TimerPlace.Speed(path, At(141)).X - 1000) < 40, $"throw: the speed is that of the end of the movement ({TimerPlace.Speed(path, At(141))})");
        check(TimerPlace.Speed(path, At(400)) == default, "throw: held still before letting go, it was put down");
        var drift = new Drift(); drift.Push(new Vector(900, 0)); drift.Step(1 / 144d, Spring.Floating);
        check(!drift.Moving && drift.Behind == default, "throw: with nowhere to go it stays");
        drift.Leave(new Vector(300, 0)); var slow = drift; drift.Push(new Vector(900, 0));
        check(drift.Behind == slow.Behind, "throw: letting go does not move it");
        for (int i = 0; i < 6; i++) { drift.Step(1 / 144d, Spring.Floating); slow.Step(1 / 144d, Spring.Floating); }
        check(drift.Behind.X > slow.Behind.X + 10, $"throw: and it goes on with the speed of the hand ({slow.Behind.X:F0} and {drift.Behind.X:F0})");
        for (int i = 0; i < 600 && drift.Moving; i++) drift.Step(1 / 144d, Spring.Floating);
        check(!drift.Moving && drift.Behind == default, "throw: until its place");
    }

    static void Opened(Action<bool, string> check)
    {
        var now = new DateTime(2026, 12, 28, 18, 0, 0, DateTimeKind.Utc);
        UsageItem Used(string name, string kind, double hours) => new(name, @"C:\a\" + name, kind, "", 1, now.AddHours(-hours));
        var history = new[] { Used("vieja.pdf", HitKinds.File, 90), Used("app.exe", HitKinds.App, 0.1), Used("nueva.pdf", HitKinds.File, 1), Used("carpeta", HitKinds.Folder, 2), Used("favorita.pdf", HitKinds.File, 0.5) };
        check(MainWindow.LastOpenedOf(history, [@"C:\A\FAVORITA.pdf"]).Select(one => one.Title).SequenceEqual(["nueva.pdf", "carpeta", "vieja.pdf"]), "opened: the newest first, without applications and without what is already in favorites");
        string Ago(TimeSpan past) => MainWindow.OpenedAgo(now - past, now);
        var noon = DateTime.SpecifyKind(new DateTime(2026, 12, 28, 12, 0, 0), DateTimeKind.Local).ToUniversalTime();
        check(Ago(TimeSpan.FromSeconds(20)) == UiText.Get(UiStrings.OpenedNow) && Ago(TimeSpan.FromMinutes(12)) == UiText.Get(UiStrings.OpenedMinutes, 12), "opened: minutes are said as minutes");
        check(MainWindow.OpenedAgo(noon.AddHours(-3), noon) == UiText.Get(UiStrings.OpenedHours, 3) && MainWindow.OpenedAgo(noon.AddHours(-14), noon) == UiText.Get(UiStrings.OpenedYesterday) && MainWindow.OpenedAgo(noon.AddDays(-3), noon) == UiText.Get(UiStrings.OpenedDays, 3), "opened: yesterday is the day before, not 24 hours");
    }

    static void Elsewhere(Action<bool, string> check)
    {
        MainWindow.Elsewhere? Best(string from, int apps, params (string Mode, int Count)[] files) => MainWindow.BestElsewhere(from, apps, kind => files.FirstOrDefault(one => one.Mode == kind).Count);
        check(Best(SearchModes.Photos, 1, (SearchModes.Documents, 3), (SearchModes.Photos, 9)) is { Mode: SearchModes.Documents, Count: 3 }, "elsewhere: it offers the kind with the most, never the one that is already chosen");
        check(Best(SearchModes.Photos, 0, (SearchModes.Files, 2)) is { Mode: SearchModes.Files, Count: 2 } && Best(SearchModes.Photos, 0) is null, "elsewhere: files of no kind are found too, and with nothing anywhere it offers nothing");
    }
}
