using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace Scout.Glass;

/// <summary>Analytic refracting segmented pill control (e.g. <c>Todo | Archivos | Apps | Web</c>).
/// Renders a 2x oversampled glyph <c>inkMap</c> and refracts/magnifies text live under the springing
/// glass capsule with zero screen capture.</summary>
public sealed class LiquidSegments : Border
{
    public static readonly DependencyProperty SelectedKeyProperty = DependencyProperty.Register(
        nameof(SelectedKey),
        typeof(string),
        typeof(LiquidSegments),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnSelectedKeyChanged));

    public static readonly DependencyProperty RefractionPowerProperty = DependencyProperty.Register(
        nameof(RefractionPower),
        typeof(double),
        typeof(LiquidSegments),
        new PropertyMetadata(90.0, OnVisualOptionChanged));

    const double CapsuleHeight = 28.0;
    const double DefaultSlotWidth = 82.0;

    static readonly Stopwatch Clock = Stopwatch.StartNew();

    readonly Grid hostGrid;
    readonly UniformGrid wordsGrid;
    readonly Image capsuleImage;
    readonly TranslateTransform capsuleMove = new();
    readonly ScaleTransform capsuleScale = new();
    readonly DropShadowEffect capsuleShadow = new() { Direction = 270, Color = Colors.Black, Opacity = 0.22, BlurRadius = 4, ShadowDepth = 1 };

    readonly List<(string Key, string Label)> items = [];
    readonly List<TextBlock> labelBlocks = [];

    int[] inkMap = [];
    int inkWidth;
    int inkHeight;
    int[] capPixels = [];
    WriteableBitmap? capBitmap;
    int capW;
    int capH;
    double slotWidth = DefaultSlotWidth;

    int selectedIndex;
    double segmentPos;
    double segmentVel;
    double segmentLift;
    double liftVel;
    double segmentTarget;
    double lastTickTime;
    bool tracking;
    bool animating;
    bool suppressingSync;

    /// <summary>Raised when the user or caller changes the selected segment key.</summary>
    public event EventHandler<string>? SelectionChanged;

    /// <summary>Key of the currently selected segment.</summary>
    public string SelectedKey
    {
        get => (string)GetValue(SelectedKeyProperty);
        set => SetValue(SelectedKeyProperty, value);
    }

    /// <summary>Refraction intensity [0..100].</summary>
    public double RefractionPower
    {
        get => (double)GetValue(RefractionPowerProperty);
        set => SetValue(RefractionPowerProperty, Math.Clamp(value, 0.0, 100.0));
    }

    /// <summary>Zero-based index of the currently selected segment.</summary>
    public int SelectedIndex => selectedIndex;

    public LiquidSegments()
    {
        Height = 32.0;
        CornerRadius = new CornerRadius(16.0);
        Padding = new Thickness(2.0);
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Center;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        Cursor = Cursors.Hand;
        Focusable = true;
        FocusVisualStyle = null;

        hostGrid = new Grid
        {
            Background = Brushes.Transparent,
            Height = CapsuleHeight
        };

        wordsGrid = new UniformGrid
        {
            Rows = 1,
            IsHitTestVisible = false
        };

        var group = new TransformGroup();
        group.Children.Add(capsuleScale);
        group.Children.Add(capsuleMove);

        capsuleImage = new Image
        {
            Height = CapsuleHeight,
            Stretch = Stretch.Fill,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = group,
            Effect = LiquidBrushes.IsHighContrast ? null : capsuleShadow
        };
        RenderOptions.SetBitmapScalingMode(capsuleImage, BitmapScalingMode.Linear);

        hostGrid.Children.Add(wordsGrid);
        hostGrid.Children.Add(capsuleImage);
        Child = hostGrid;

        MouseLeftButtonDown += OnMouseDown;
        MouseMove += OnMouseMove;
        MouseLeftButtonUp += OnMouseUp;
        LostMouseCapture += OnLostCapture;
        KeyDown += OnKeyDown;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ThemePalette.Changed += OnThemeChanged;

        ApplyTrackTheme();
    }

    /// <summary>Populates the segmented pill with <paramref name="newItems"/> and rebuilds the 2x oversampled ink map.</summary>
    public void SetItems(IReadOnlyList<(string Key, string Label)> newItems)
    {
        ArgumentNullException.ThrowIfNull(newItems);

        items.Clear();
        labelBlocks.Clear();
        wordsGrid.Children.Clear();

        foreach (var entry in newItems)
        {
            if (string.IsNullOrWhiteSpace(entry.Key))
                continue;
            items.Add((entry.Key, entry.Label ?? entry.Key));
        }

        wordsGrid.Columns = Math.Max(1, items.Count);
        slotWidth = ComputeSlotWidth();
        double totalWidth = slotWidth * Math.Max(1, items.Count);
        hostGrid.Width = totalWidth;
        capsuleImage.Width = slotWidth;

        foreach (var (_, label) in items)
        {
            var tb = new TextBlock
            {
                Text = label,
                FontSize = 12.5,
                FontWeight = FontWeights.Medium,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Opacity = 0.68
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
            labelBlocks.Add(tb);
            wordsGrid.Children.Add(tb);
        }

        int resolvedIndex = FindIndexByKey(SelectedKey);
        if (resolvedIndex < 0 && items.Count > 0)
            resolvedIndex = 0;

        selectedIndex = Math.Max(0, resolvedIndex);
        segmentPos = segmentTarget = selectedIndex;
        segmentVel = 0.0;
        segmentLift = liftVel = 0.0;

        if (items.Count > 0)
        {
            suppressingSync = true;
            try
            {
                SelectedKey = items[selectedIndex].Key;
            }
            finally
            {
                suppressingSync = false;
            }
        }

        RebuildInkMap();
        PaintCapsule(segmentPos);
    }

    /// <summary>Refreshes brushes and rebuilds the oversampled glyph map after a theme or DPI change.</summary>
    public void RefreshTheme()
    {
        ApplyTrackTheme();
        capsuleImage.Effect = LiquidBrushes.IsHighContrast ? null : capsuleShadow;
        RebuildInkMap();
        PaintCapsule(segmentPos);
    }

    static void OnSelectedKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not LiquidSegments seg || seg.suppressingSync)
            return;
        string key = e.NewValue as string ?? string.Empty;
        int idx = seg.FindIndexByKey(key);
        if (idx >= 0 && idx != seg.selectedIndex)
            seg.SelectIndex(idx, raiseEvent: false);
    }

    static void OnVisualOptionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is LiquidSegments seg && seg.items.Count > 0)
            seg.PaintCapsule(seg.segmentPos);
    }

    void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplyTrackTheme();
        if (items.Count > 0)
        {
            RebuildInkMap();
            PaintCapsule(segmentPos);
        }
    }

    void OnUnloaded(object sender, RoutedEventArgs e)
    {
        StopLoop();
    }

    void OnThemeChanged()
    {
        if (Dispatcher.HasShutdownStarted)
            return;
        Dispatcher.BeginInvoke(new Action(RefreshTheme));
    }

    void ApplyTrackTheme()
    {
        if (LiquidBrushes.IsHighContrast)
        {
            Background = new SolidColorBrush(SystemColors.WindowColor);
            Background.Freeze();
            BorderBrush = new SolidColorBrush(SystemColors.WindowTextColor);
            BorderBrush.Freeze();
            BorderThickness = new Thickness(1);
            return;
        }

        var track = new SolidColorBrush(LiquidBrushes.IsDark
            ? Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x16, 0x1D, 0x26, 0x33));
        track.Freeze();
        Background = track;

        var border = new SolidColorBrush(LiquidBrushes.IsDark
            ? Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x22, 0x1D, 0x26, 0x33));
        border.Freeze();
        BorderBrush = border;
        BorderThickness = new Thickness(1);
    }

    double ComputeSlotWidth()
    {
        if (items.Count == 0)
            return DefaultSlotWidth;

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (dpi <= 0.0)
            dpi = 1.0;

        var fontFamily = TextElement.GetFontFamily(this) ?? new FontFamily("Segoe UI");
        var typeface = new Typeface(fontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        double widest = 64.0;
        foreach (var (_, label) in items)
        {
            var ft = new FormattedText(
                label,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                typeface,
                12.5,
                Brushes.White,
                dpi);
            widest = Math.Max(widest, ft.Width + 26.0);
        }

        return Math.Ceiling(Math.Clamp(widest, 68.0, 124.0));
    }

    int FindIndexByKey(string? key)
    {
        if (string.IsNullOrEmpty(key))
            return -1;
        for (int i = 0; i < items.Count; i++)
        {
            if (string.Equals(items[i].Key, key, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    void SelectIndex(int index, bool raiseEvent)
    {
        if (items.Count == 0)
            return;

        int clamped = Math.Clamp(index, 0, items.Count - 1);
        bool changed = clamped != selectedIndex;
        selectedIndex = clamped;
        segmentTarget = clamped;

        if (changed)
        {
            suppressingSync = true;
            try
            {
                SelectedKey = items[clamped].Key;
            }
            finally
            {
                suppressingSync = false;
            }
        }

        AutomationProperties.SetItemStatus(this, items[clamped].Label);
        StartLoop();

        if (changed && raiseEvent)
            SelectionChanged?.Invoke(this, items[clamped].Key);
    }

    void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (items.Count == 0 || !IsEnabled)
            return;
        if (!CaptureMouse())
            return;

        Focus();
        tracking = true;
        double x = e.GetPosition(hostGrid).X;
        segmentTarget = Math.Clamp((x - slotWidth * 0.5) / slotWidth, 0.0, items.Count - 1);
        StartLoop();
        e.Handled = true;
    }

    void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!tracking || items.Count == 0)
            return;
        double x = e.GetPosition(hostGrid).X;
        segmentTarget = Math.Clamp((x - slotWidth * 0.5) / slotWidth, 0.0, items.Count - 1);
    }

    void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!tracking)
            return;
        tracking = false;
        ReleaseMouseCapture();

        double x = e.GetPosition(hostGrid).X;
        int chosen = Math.Clamp((int)Math.Floor(x / slotWidth), 0, Math.Max(0, items.Count - 1));
        SelectIndex(chosen, raiseEvent: true);
        e.Handled = true;
    }

    void OnLostCapture(object sender, MouseEventArgs e)
    {
        if (!tracking)
            return;
        tracking = false;
        segmentTarget = selectedIndex;
        StartLoop();
    }

    void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (items.Count == 0)
            return;

        if (e.Key == Key.Left)
        {
            SelectIndex(selectedIndex - 1, raiseEvent: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Right)
        {
            SelectIndex(selectedIndex + 1, raiseEvent: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Home)
        {
            SelectIndex(0, raiseEvent: true);
            e.Handled = true;
        }
        else if (e.Key == Key.End)
        {
            SelectIndex(items.Count - 1, raiseEvent: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Space || e.Key == Key.Enter)
        {
            SelectIndex((selectedIndex + 1) % items.Count, raiseEvent: true);
            e.Handled = true;
        }
    }

    void StartLoop()
    {
        if (animating)
            return;
        lastTickTime = Clock.Elapsed.TotalSeconds;
        animating = true;
        CompositionTarget.Rendering += OnTick;
    }

    void StopLoop()
    {
        if (!animating)
            return;
        CompositionTarget.Rendering -= OnTick;
        animating = false;
    }

    void OnTick(object? sender, EventArgs e)
    {
        double now = Clock.Elapsed.TotalSeconds;
        double dt = Math.Min(0.045, Math.Max(0.001, now - lastTickTime));
        lastTickTime = now;

        double goal = tracking ? segmentTarget : selectedIndex;
        LiquidSpring.Step(ref segmentPos, ref segmentVel, goal, tracking ? Spring.Response : Spring.Shape, dt);
        LiquidSpring.Step(ref segmentLift, ref liftVel, tracking ? 1.0 : 0.0, Spring.Shape, dt);

        PaintCapsule(segmentPos);

        if (!tracking && segmentPos == goal && segmentLift == 0.0)
            StopLoop();
    }

    void RebuildInkMap()
    {
        if (items.Count == 0)
            return;

        int totalW = (int)Math.Ceiling(slotWidth * items.Count);
        inkWidth = Math.Max(2, totalW * 2);
        inkHeight = (int)(CapsuleHeight * 2);
        inkMap = new int[inkWidth * inkHeight];

        var fontFamily = TextElement.GetFontFamily(this) ?? new FontFamily("Segoe UI");
        var typeface = new Typeface(fontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
        {
            for (int i = 0; i < items.Count; i++)
            {
                var ft = new FormattedText(
                    items[i].Label,
                    CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,
                    typeface,
                    25.0,
                    Brushes.White,
                    1.0);
                double centerX = slotWidth + slotWidth * 2.0 * i;
                dc.DrawText(ft, new Point(centerX - ft.Width * 0.5, inkHeight * 0.5 - ft.Height * 0.5));
            }
        }

        var rtb = new RenderTargetBitmap(inkWidth, inkHeight, 96.0, 96.0, PixelFormats.Pbgra32);
        rtb.Render(drawing);
        rtb.CopyPixels(inkMap, inkWidth * 4, 0);

        int desiredCapW = Math.Max(32, (int)Math.Ceiling(slotWidth * 2.0));
        int desiredCapH = inkHeight;
        if (capBitmap is null || capW != desiredCapW || capH != desiredCapH)
        {
            capW = desiredCapW;
            capH = desiredCapH;
            capPixels = new int[capW * capH];
            capBitmap = new WriteableBitmap(capW, capH, 96.0, 96.0, PixelFormats.Bgra32, null);
            capsuleImage.Source = capBitmap;
        }
    }

    void PaintCapsule(double t)
    {
        if (items.Count == 0 || capBitmap is null || inkMap.Length == 0)
            return;

        double clampedT = Math.Clamp(t, 0.0, Math.Max(0, items.Count - 1));
        double gain = LiquidSpring.MotionEnabled ? LiquidSpring.Sat(Math.Abs(segmentVel) * 0.24) : 0.0;
        double lift = LiquidSpring.Sat(segmentLift + 0.68 * gain);

        double halfSlot = slotWidth * 0.5;
        double halfH = CapsuleHeight * 0.5;
        double cx = halfSlot + slotWidth * clampedT;
        double rx = halfSlot * (1.0 + 0.08 * gain + 0.035 * lift);
        double ry = halfH * (1.0 + 0.30 * lift);

        capsuleMove.X = slotWidth * clampedT;
        capsuleScale.ScaleX = rx / halfSlot;
        capsuleScale.ScaleY = ry / halfH;

        double totalW = slotWidth * items.Count;
        var fullRect = new RectangleGeometry(new Rect(0, 0, totalW, CapsuleHeight));
        var pillRect = new RectangleGeometry(new Rect(cx - rx, halfH - ry, rx * 2.0, ry * 2.0), ry, ry);
        var exclude = new CombinedGeometry(GeometryCombineMode.Exclude, fullRect, pillRect);
        exclude.Freeze();
        wordsGrid.Clip = exclude;

        for (int i = 0; i < labelBlocks.Count; i++)
            labelBlocks[i].Opacity = 0.62;

        double sway = Math.Tanh(segmentVel * 0.27);
        double power = LiquidBrushes.IsHighContrast ? 0.0 : RefractionPower;
        bool isDark = LiquidBrushes.IsDark;
        bool highContrast = LiquidBrushes.IsHighContrast;

        Color inkColor = highContrast ? SystemColors.HighlightTextColor : (isDark ? Color.FromRgb(0xF6, 0xFA, 0xFF) : Color.FromRgb(0x16, 0x20, 0x2E));
        Color glassColor = highContrast ? SystemColors.HighlightColor : (isDark ? Color.FromRgb(0xF6, 0xFA, 0xFF) : Color.FromRgb(0xFF, 0xFF, 0xFF));

        int maxIx = inkWidth - 2;
        int maxIy = inkHeight - 2;

        for (int y = 0; y < capH; y++)
        {
            double v = ((y + 0.5) / capH * 2.0 - 1.0) * ry;
            int row = y * capW;

            for (int x = 0; x < capW; x++)
            {
                double u = ((x + 0.5) / capW * 2.0 - 1.0) * rx;
                double r = LiquidSpring.LensRadius(u, v, rx, ry, out double spec, sway);
                int n = row + x;
                if (r >= 1.0)
                {
                    capPixels[n] = 0;
                    continue;
                }

                double edge = r * r * r * r;
                double rim = LiquidSpring.Sat((r - 0.91) * 12.0);
                double sampleX = cx + u * (1.0 - lift * power * 0.01 * (0.065 + 0.145 * edge)) + sway * edge * 0.018 * power;
                double sampleY = halfH + v * (1.0 - lift * power * 0.01 * (0.085 + 0.15 * edge));

                int ix = (int)(sampleX * 2.0);
                int iy = (int)(sampleY * 2.0);
                double ink = 0.0;
                if (ix >= 0 && ix <= maxIx && iy >= 0 && iy <= maxIy)
                {
                    int j = iy * inkWidth + ix;
                    double fx = sampleX * 2.0 - ix;
                    double fy = sampleY * 2.0 - iy;
                    double top = ((uint)inkMap[j] >> 24) * (1.0 - fx) + ((uint)inkMap[j + 1] >> 24) * fx;
                    double bottom = ((uint)inkMap[j + inkWidth] >> 24) * (1.0 - fx) + ((uint)inkMap[j + inkWidth + 1] >> 24) * fx;
                    ink = (top * (1.0 - fy) + bottom * fy) / 255.0;
                }

                double aa = LiquidSpring.Sat((1.0 - r) * 28.0);
                if (highContrast)
                {
                    byte cr = (byte)(glassColor.R + (inkColor.R - glassColor.R) * ink);
                    byte cg = (byte)(glassColor.G + (inkColor.G - glassColor.G) * ink);
                    byte cb = (byte)(glassColor.B + (inkColor.B - glassColor.B) * ink);
                    capPixels[n] = ((int)(255.0 * aa) << 24) | (cr << 16) | (cg << 8) | cb;
                    continue;
                }

                double gleam = rim * (0.26 + 0.73 * spec);
                double glass = isDark
                    ? 0.13 + 0.16 * (1.0 - power * 0.01) - 0.08 * lift + 0.08 * v / ry + 0.105 * edge + gleam
                    : 0.74 + 0.12 * (1.0 - power * 0.01) - 0.06 * lift + 0.05 * v / ry + 0.08 * edge + gleam * 0.5;
                double glassClamped = LiquidSpring.Sat(glass);

                double outAlpha = aa * LiquidSpring.Sat(ink + (1.0 - ink) * glassClamped);
                double inkBlend = outAlpha > 0.001 ? LiquidSpring.Sat(ink / Math.Max(ink, outAlpha)) : 0.0;
                byte rr = (byte)(glassColor.R + (inkColor.R - glassColor.R) * inkBlend);
                byte gg = (byte)(glassColor.G + (inkColor.G - glassColor.G) * inkBlend);
                byte bb = (byte)(glassColor.B + (inkColor.B - glassColor.B) * inkBlend);
                capPixels[n] = ((int)(255.0 * outAlpha) << 24) | (rr << 16) | (gg << 8) | bb;
            }
        }

        capBitmap.WritePixels(new Int32Rect(0, 0, capW, capH), capPixels, capW * 4, 0);
        if (!highContrast)
        {
            capsuleShadow.BlurRadius = 4.0 + lift * 9.0;
            capsuleShadow.ShadowDepth = 1.0 + lift * 3.0;
        }
    }
}
