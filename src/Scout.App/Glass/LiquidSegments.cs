using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace Scout.Glass;

/// <summary>One choice out of two to four short options. The chosen one is a flat piece that slides from one to another. While it
/// is held it grows, turns to glass and bends the letters under it, as the knob of <see cref="LiquidThumb"/> does, and it can be
/// dragged. It chooses when it is let go.</summary>
public sealed class LiquidSegments : Border
{
    public static readonly DependencyProperty SelectedKeyProperty = DependencyProperty.Register(
        nameof(SelectedKey),
        typeof(string),
        typeof(LiquidSegments),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnSelectedKeyChanged));

    const double PieceHeight = 28.0;
    /// <summary>What the held piece grows, as the knob of a slider. The same points are added to its width.</summary>
    const double Growth = 0.4;
    const double LetterSize = 12.5;
    const double LetterRoom = 26.0;
    const double NarrowestPart = 64.0;
    const double RestingLetter = 0.68;
    /// <summary>The most the row gives in when it is pulled past an end, in DIPs.</summary>
    const double MaxGive = 6.0;
    /// <summary>Pixels per DIP of the letters under the glass.</summary>
    const int Detail = 2;

    static readonly Stopwatch Clock = Stopwatch.StartNew();

    readonly Grid row = new() { Background = Brushes.Transparent, Height = PieceHeight };
    readonly UniformGrid words = new() { Rows = 1 };
    readonly Border piece = new() { Height = PieceHeight, CornerRadius = new CornerRadius(PieceHeight / 2.0), HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false };
    readonly Image lens = new() { Height = PieceHeight, Stretch = Stretch.Fill, HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    readonly ScaleTransform size = new();
    readonly TranslateTransform place = new();
    readonly TranslateTransform yield = new();
    readonly DropShadowEffect shadow = new() { Direction = 270, Color = Colors.Black, Opacity = 0.25, BlurRadius = 4, ShadowDepth = 1 };
    readonly List<Part> parts = [];

    byte[] ink = [];
    int inkWidth, inkHeight;
    int[] pixels = [];
    WriteableBitmap? surface;
    double partWidth = NarrowestPart;

    int selected;
    double pos, velocity, lift, liftVel, give, giveVel, pull;
    double held, grab, downX, previousTime;
    bool pressed, dragging, arriving, running, syncing;

    /// <summary>Raised when another option is chosen, by the person or through <see cref="SelectedKey"/>.</summary>
    public event EventHandler<string>? SelectionChanged;
    /// <summary>Raised when the person presses the option that was already chosen.</summary>
    internal event Action? ChosenAgain;

    public string SelectedKey
    {
        get => (string)GetValue(SelectedKeyProperty);
        set => SetValue(SelectedKeyProperty, value);
    }

    public int SelectedIndex => selected;

    /// <summary>Where the piece is, counted in options, and how far it has grown, from 0 to 1.</summary>
    internal double Position => pos;
    internal double Lift => lift;
    internal bool ShowsGlass => lens.Visibility == Visibility.Visible;
    internal double PartWidth => partWidth;

    public LiquidSegments()
    {
        Height = PieceHeight + 4.0;
        CornerRadius = new CornerRadius(Height / 2.0);
        Padding = new Thickness(2.0);
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Center;
        UseLayoutRounding = true;
        Cursor = Cursors.Hand;
        Focusable = true;
        SetResourceReference(FocusVisualStyleProperty, "ButtonFocus");
        RenderTransform = yield;

        var move = new TransformGroup { Children = { size, place } };
        foreach (FrameworkElement moving in new FrameworkElement[] { piece, lens })
        {
            moving.RenderTransformOrigin = new Point(0.5, 0.5);
            moving.RenderTransform = move;
        }
        row.Children.Add(piece);
        row.Children.Add(words);
        row.Children.Add(lens);
        Child = row;

        MouseLeftButtonDown += OnMouseDown;
        MouseMove += OnMouseMove;
        MouseLeave += (_, _) => Light(-1);
        MouseLeftButtonUp += OnMouseUp;
        LostMouseCapture += (_, _) => Cancel();
        KeyDown += OnKeyDown;
        IsEnabledChanged += (_, _) => Opacity = IsEnabled ? 1.0 : 0.45;
        Loaded += (_, _) => { ThemePalette.Changed -= OnThemeChanged; ThemePalette.Changed += OnThemeChanged; RefreshTheme(); };
        Unloaded += (_, _) => { ThemePalette.Changed -= OnThemeChanged; StopLoop(); Settle(); };
        PaintTrack();
    }

    static bool HighContrast => LiquidBrushes.IsHighContrast;
    static bool Glass => !HighContrast && !ThemePalette.Plain;

    public void SetItems(IReadOnlyList<(string Key, string Label)> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (parts.Count > 0 && items.SequenceEqual(parts.Select(part => (part.Key, part.Label)))) return;
        parts.Clear();
        words.Children.Clear();
        foreach (var (key, label) in items)
        {
            var part = new Part(this, key, string.IsNullOrEmpty(label) ? key : label);
            parts.Add(part);
            words.Children.Add(part);
        }
        words.Columns = Math.Max(1, parts.Count);
        selected = Math.Max(0, Find(SelectedKey));
        if (parts.Count > 0) Tell(parts[selected].Key);
        ink = [];
        StopLoop();
        Settle();
        InvalidateMeasure();
    }

    public void RefreshTheme()
    {
        ink = [];
        PaintTrack();
        Paint();
    }

    /// <summary>Every option is as wide as the longest one needs, or less where there is no room for that.</summary>
    protected override Size MeasureOverride(Size constraint)
    {
        double wide = NarrowestPart;
        foreach (var part in parts) wide = Math.Max(wide, Letters(part.Label, LetterSize).Width + LetterRoom);
        wide = Math.Ceiling(wide);
        int count = Math.Max(1, parts.Count);
        double room = constraint.Width - 4.0;
        if (room > 0.0 && wide * count > room) wide = Math.Floor(room / count);
        if (wide != partWidth || row.Width != wide * count)
        {
            partWidth = wide;
            row.Width = wide * count;
            piece.Width = lens.Width = wide;
            ink = [];
            Paint();
        }
        return base.MeasureOverride(constraint);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    FormattedText Letters(string label, double emSize) => new(
        label,
        CultureInfo.CurrentUICulture,
        FlowDirection.LeftToRight,
        new Typeface(TextElement.GetFontFamily(this), FontStyles.Normal, FontWeights.Medium, FontStretches.Normal),
        emSize,
        Brushes.White,
        VisualTreeHelper.GetDpi(this).PixelsPerDip);

    int Find(string? key) => parts.FindIndex(part => string.Equals(part.Key, key, StringComparison.OrdinalIgnoreCase));

    static void OnSelectedKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var row = (LiquidSegments)d;
        if (!row.syncing && row.Find(e.NewValue as string) is >= 0 and var index)
            row.Select(index);
    }

    void Tell(string key)
    {
        syncing = true;
        try { SelectedKey = key; }
        finally { syncing = false; }
        AutomationProperties.SetItemStatus(this, parts[selected].Label);
    }

    void Select(int index)
    {
        if (parts.Count == 0) return;
        index = Math.Clamp(index, 0, parts.Count - 1);
        bool changed = index != selected;
        selected = index;
        Tell(parts[index].Key);
        Wake();
        if (!changed) return;
        if (AutomationPeer.ListenerExists(AutomationEvents.SelectionItemPatternOnElementSelected))
            UIElementAutomationPeer.CreatePeerForElement(parts[index])?.RaiseAutomationEvent(AutomationEvents.SelectionItemPatternOnElementSelected);
        SelectionChanged?.Invoke(this, parts[index].Key);
    }

    // The row moves when it gives in, so its movement is taken out of where the pointer is.
    double PointerX(MouseEventArgs e) => e.GetPosition(row).X + yield.X;
    int PartAt(double x) => Math.Clamp((int)Math.Floor(x / partWidth), 0, parts.Count - 1);

    void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (parts.Count == 0 || !CaptureMouse()) return;
        Focus();
        Press(PointerX(e));
        e.Handled = true;
    }

    void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (parts.Count == 0) return;
        double x = PointerX(e);
        if (pressed) Drag(x);
        else Light(PartAt(x));
    }

    void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!pressed) return;
        Release();
        ReleaseMouseCapture();
        e.Handled = true;
    }

    /// <summary>The piece goes to the option that was pressed. Taken by the piece itself, it stays under the pointer.</summary>
    internal void Press(double x)
    {
        int at = PartAt(x);
        pressed = true;
        dragging = false;
        downX = x;
        pull = 0.0;
        held = at;
        grab = at == selected ? x - (at + 0.5) * partWidth : 0.0;
        Light(-1);
        Wake();
    }

    internal void Drag(double x)
    {
        if (!pressed || !dragging && Math.Abs(x - downX) <= 3.0) return;
        dragging = true;
        double wanted = (x - grab) / partWidth - 0.5;
        held = Math.Clamp(wanted, 0.0, parts.Count - 1.0);
        // The further it is pulled, the less it gives.
        double past = (wanted - held) * partWidth;
        pull = Math.Sign(past) * MaxGive * (1.0 - Math.Exp(-Math.Abs(past) / 60.0));
        Wake();
    }

    internal void Release()
    {
        if (!pressed) return;
        int wanted = (int)Math.Round(held, MidpointRounding.AwayFromZero);
        bool again = !dragging && wanted == selected;
        pressed = dragging = false;
        arriving = true;
        pull = 0.0;
        Select(wanted);
        if (again) ChosenAgain?.Invoke();
    }

    /// <summary>Lets go without choosing: the piece goes back to where it was.</summary>
    internal bool Cancel()
    {
        if (!pressed) return false;
        pressed = dragging = false;
        arriving = true;
        pull = 0.0;
        Wake();
        return true;
    }

    void OnKeyDown(object sender, KeyEventArgs e)
    {
        int? next = e.Key switch
        {
            Key.Left => selected - 1,
            Key.Right => selected + 1,
            Key.Home => 0,
            Key.End => parts.Count - 1,
            _ => null
        };
        if (e.Key == Key.Escape && Cancel())
        {
            ReleaseMouseCapture();
            e.Handled = true;
        }
        else if (next is { } index && !pressed && parts.Count > 0)
        {
            Select(index);
            e.Handled = true;
        }
    }

    void Wake()
    {
        if (running || !IsVisible)
        {
            if (!IsVisible) Settle();
            return;
        }
        // The first frame already shows a change.
        previousTime = Clock.Elapsed.TotalSeconds - 1.0 / 60.0;
        running = true;
        CompositionTarget.Rendering += Tick;
    }

    internal void StopLoop()
    {
        if (!running) return;
        CompositionTarget.Rendering -= Tick;
        running = false;
    }

    void Settle()
    {
        pos = selected;
        velocity = lift = liftVel = give = giveVel = pull = 0.0;
        pressed = dragging = arriving = false;
        Paint();
    }

    void Tick(object? sender, EventArgs e)
    {
        double now = Clock.Elapsed.TotalSeconds, dt = now - previousTime;
        previousTime = now;
        if (!IsVisible) { StopLoop(); Settle(); }
        else if (!Advance(dt)) StopLoop();
    }

    /// <summary>Moves everything some seconds on. False when nothing is left to move.</summary>
    internal bool Advance(double dt)
    {
        double goal = pressed ? held : selected;
        // After a quick click it stays glass until it is nearly there.
        if (arriving && (pressed || Math.Abs(goal - pos) < 0.08)) arriving = false;
        bool up = pressed || arriving;
        LiquidSpring.Step(ref pos, ref velocity, goal, pressed ? Spring.Response : Spring.Shape, dt);
        LiquidSpring.Step(ref lift, ref liftVel, up ? 1.0 : 0.0, Spring.Shape, dt);
        LiquidSpring.Step(ref give, ref giveVel, LiquidSpring.MotionEnabled ? pull : 0.0, pressed ? Spring.Response : Spring.Shape, dt);
        Paint();
        return pos != goal || lift != (up ? 1.0 : 0.0) || give != pull && LiquidSpring.MotionEnabled || arriving;
    }

    void OnThemeChanged()
    {
        if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(RefreshTheme);
    }

    static Brush White(double part)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(255.0 * part), 0xFF, 0xFF, 0xFF));
        brush.Freeze();
        return brush;
    }

    static readonly Brush TrackFill = White(0.10), PieceFill = White(0.22);

    void PaintTrack()
    {
        Background = HighContrast ? SystemColors.WindowBrush : TrackFill;
        BorderBrush = HighContrast ? SystemColors.WindowTextBrush : null;
        BorderThickness = new Thickness(HighContrast ? 1.0 : 0.0);
        Padding = new Thickness(HighContrast ? 1.0 : 2.0);
        piece.Background = HighContrast ? SystemColors.HighlightBrush : PieceFill;
        lens.Effect = HighContrast ? null : shadow;
    }

    void Light(int over)
    {
        for (int i = 0; i < parts.Count; i++) parts[i].Over = i == over && IsEnabled;
        PaintLetters();
    }

    void PaintLetters()
    {
        for (int i = 0; i < parts.Count; i++)
        {
            double near = LiquidSpring.Sat(1.0 - Math.Abs(i - pos));
            double rest = parts[i].Over ? 0.9 : RestingLetter;
            parts[i].Show(HighContrast ? 1.0 : rest + (1.0 - rest) * near, HighContrast && near > 0.5);
        }
    }

    void Paint()
    {
        if (parts.Count == 0) return;
        bool moves = LiquidSpring.MotionEnabled;
        double raised = LiquidSpring.Sat(lift), grown = moves ? raised : 0.0;
        double speed = moves ? Math.Clamp(velocity * partWidth / 710.0, -1.0, 1.0) : 0.0, stretch = Math.Abs(speed);
        double slack = 2.0 / partWidth, at = Math.Clamp(pos, -slack, parts.Count - 1.0 + slack);

        double halfWidth = partWidth * 0.5, halfHeight = PieceHeight * 0.5;
        double ry = halfHeight * (1.0 + Growth * grown - 0.045 * stretch);
        double rx = halfWidth * (1.0 + 0.10 * stretch) + halfHeight * Growth * grown;
        size.ScaleX = rx / halfWidth;
        size.ScaleY = ry / halfHeight;
        // It reaches towards where it goes.
        double lead = halfWidth * 0.05 * speed;
        place.X = partWidth * at + lead;
        yield.X = give;
        PaintLetters();

        double glass = Glass ? raised : 0.0;
        piece.Opacity = HighContrast ? 1.0 : 1.0 - 0.8 * glass;
        if (glass <= 0.001)
        {
            lens.Visibility = Visibility.Collapsed;
            words.Clip = null;
            return;
        }
        lens.Visibility = Visibility.Visible;
        double centre = halfWidth + place.X;
        var under = new RectangleGeometry(new Rect(centre - rx, halfHeight - ry, rx * 2.0, ry * 2.0), ry, ry);
        var clip = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0.0, 0.0, row.Width, PieceHeight)), under);
        clip.Freeze();
        words.Clip = clip;
        shadow.BlurRadius = 4.0 + 8.0 * glass;
        shadow.ShadowDepth = 1.0 + 3.0 * glass;
        shadow.Opacity = 0.39 * glass;
        PaintLens(centre, rx, ry, glass, speed);
    }

    /// <summary>The letters of the whole row, larger than on screen, for the glass to bend.</summary>
    void DrawInk()
    {
        inkWidth = Math.Max(2, (int)Math.Ceiling(partWidth * parts.Count) * Detail);
        inkHeight = (int)PieceHeight * Detail;
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
            for (int i = 0; i < parts.Count; i++)
            {
                var text = Letters(parts[i].Label, LetterSize * Detail);
                text.MaxTextWidth = partWidth * Detail;
                text.MaxLineCount = 1;
                text.Trimming = TextTrimming.CharacterEllipsis;
                text.TextAlignment = TextAlignment.Center;
                dc.DrawText(text, new Point(partWidth * Detail * i, (inkHeight - text.Height) * 0.5));
            }
        var bitmap = new RenderTargetBitmap(inkWidth, inkHeight, 96.0, 96.0, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        var drawn = new byte[inkWidth * inkHeight * 4];
        bitmap.CopyPixels(drawn, inkWidth * 4, 0);
        ink = new byte[inkWidth * inkHeight];
        for (int i = 0; i < ink.Length; i++) ink[i] = drawn[i * 4 + 3];

        int wide = Math.Max(32, (int)Math.Ceiling(partWidth) * Detail), high = (int)Math.Ceiling(PieceHeight * (1.0 + Growth)) * Detail;
        if (surface is null || surface.PixelWidth != wide || surface.PixelHeight != high)
        {
            surface = new WriteableBitmap(wide, high, 96.0, 96.0, PixelFormats.Bgra32, null);
            pixels = new int[wide * high];
            lens.Source = surface;
        }
    }

    double InkAt(double x, double y)
    {
        double sx = x * Detail - 0.5, sy = y * Detail - 0.5;
        int ix = (int)Math.Floor(sx), iy = (int)Math.Floor(sy);
        if (ix < 0 || iy < 0 || ix >= inkWidth - 1 || iy >= inkHeight - 1) return 0.0;
        double fx = sx - ix, fy = sy - iy;
        int i = iy * inkWidth + ix;
        return ((ink[i] * (1.0 - fx) + ink[i + 1] * fx) * (1.0 - fy) + (ink[i + inkWidth] * (1.0 - fx) + ink[i + inkWidth + 1] * fx) * fy) / 255.0;
    }

    void PaintLens(double centre, double rx, double ry, double glass, double speed)
    {
        if (ink.Length == 0) DrawInk();
        int wide = surface!.PixelWidth, high = surface.PixelHeight;
        for (int y = 0; y < high; y++)
        {
            double v = ((y + 0.5) / high * 2.0 - 1.0) * ry, normY = v / ry;
            for (int x = 0; x < wide; x++)
            {
                int n = y * wide + x;
                double u = ((x + 0.5) / wide * 2.0 - 1.0) * rx;
                double r = LiquidSpring.LensRadius(u, v, rx, ry, out double spec, speed);
                double inside = LiquidSpring.Sat((1.0 - r) * ry);
                if (inside <= 0.0)
                {
                    pixels[n] = 0;
                    continue;
                }
                // Nearly flat in the middle, so the word is read. The edge bends as much at the ends as above and below.
                double edge = r * r * r * r, side = Math.Max(0.0, Math.Abs(u) - rx + ry);
                double near = 1.0 - 0.05 * glass, bend = 0.35 * glass * edge / Math.Max(0.001, r);
                double sx = centre + u * near - Math.Sign(u) * side * bend + 2.4 * speed * (1.0 - r) * glass, sy = PieceHeight * 0.5 + v * (near - bend);
                double letter = InkAt(sx, sy);

                double rim = LiquidSpring.Sat((r - 0.88) * 9.0);
                double stripe = LiquidSpring.Sat((Math.Abs(normY) - 0.62) * 6.0) * LiquidSpring.Sat((0.98 - r) * 11.0);
                double shine = glass * ((0.10 + 0.62 * spec) * rim * rim + 0.10 * stripe + (normY < 0.0 ? 0.035 : 0.065));
                double tint = glass * rim * rim * LiquidSpring.Sat(0.55 - 0.52 * normY - 0.24 * u / rx);
                double alpha = LiquidSpring.Sat(letter + (1.0 - letter) * shine);
                double cool = 1.0 - letter;
                pixels[n] = ((int)(255.0 * inside * alpha) << 24)
                    | ((int)(255.0 * (1.0 - 0.34 * tint * cool)) << 16)
                    | ((int)(255.0 * (1.0 - 0.10 * tint * cool)) << 8)
                    | 255;
            }
        }
        surface.WritePixels(new Int32Rect(0, 0, wide, high), pixels, wide * 4, 0);
    }

    /// <summary>One option: its word, and what a screen reader is told about it.</summary>
    sealed class Part : Border
    {
        readonly LiquidSegments owner;
        readonly TextBlock text;
        bool marked;
        internal string Key { get; }
        internal string Label { get; }
        internal bool Over { get; set; }

        internal Part(LiquidSegments owner, string key, string label)
        {
            this.owner = owner; Key = key; Label = label;
            Child = text = new TextBlock
            {
                Text = label,
                FontSize = LetterSize,
                FontWeight = FontWeights.Medium,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Opacity = RestingLetter
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        }

        internal void Show(double opacity, bool mark)
        {
            text.Opacity = opacity;
            if (mark == marked) return;
            marked = mark;
            if (mark) text.Foreground = SystemColors.HighlightTextBrush;
            else text.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new PartPeer(this);

        sealed class PartPeer(Part part) : FrameworkElementAutomationPeer(part), ISelectionItemProvider
        {
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.RadioButton;
            protected override string GetNameCore() => part.Label;
            protected override string GetClassNameCore() => nameof(LiquidSegments);
            protected override List<AutomationPeer> GetChildrenCore() => [];
            public override object? GetPattern(PatternInterface pattern) => pattern == PatternInterface.SelectionItem ? this : base.GetPattern(pattern);
            public bool IsSelected => part.owner.parts.IndexOf(part) == part.owner.selected;
            public IRawElementProviderSimple SelectionContainer => ProviderFromPeer(CreatePeerForElement(part.owner));
            public void AddToSelection() => Select();
            public void RemoveFromSelection() => throw new InvalidOperationException();
            public void Select()
            {
                if (!part.owner.IsEnabled) throw new ElementNotEnabledException();
                part.owner.Select(part.owner.parts.IndexOf(part));
            }
        }
    }

    sealed class Peer(LiquidSegments row) : FrameworkElementAutomationPeer(row), ISelectionProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
        protected override string GetClassNameCore() => nameof(LiquidSegments);
        protected override bool IsControlElementCore() => true;
        protected override List<AutomationPeer> GetChildrenCore() => row.parts.Select(CreatePeerForElement).ToList();
        public override object? GetPattern(PatternInterface pattern) => pattern == PatternInterface.Selection ? this : base.GetPattern(pattern);
        public bool CanSelectMultiple => false;
        public bool IsSelectionRequired => true;
        public IRawElementProviderSimple[] GetSelection() => row.parts.Count == 0 ? [] : [ProviderFromPeer(CreatePeerForElement(row.parts[row.selected]))];
    }
}
