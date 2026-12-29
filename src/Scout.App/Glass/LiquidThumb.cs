using System;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace Scout.Glass;

/// <summary>Analytic local-coordinate refracting glass thumb (<see cref="WriteableBitmap"/>, zero screen capture)
/// for WPF <see cref="Slider"/> and <see cref="CheckBox"/> toggles, with drag-velocity stretch (<c>flow</c>)
/// and edge caustics (<c>prism</c>).</summary>
public sealed class LiquidThumb : IDisposable
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled",
        typeof(bool),
        typeof(LiquidThumb),
        new PropertyMetadata(false, OnIsEnabledChanged));

    static readonly DependencyProperty InstanceProperty = DependencyProperty.RegisterAttached(
        "Instance",
        typeof(LiquidThumb),
        typeof(LiquidThumb),
        new PropertyMetadata(null));

    static readonly DependencyProperty DeferredHookProperty = DependencyProperty.RegisterAttached(
        "DeferredHook",
        typeof(DeferredAttachment),
        typeof(LiquidThumb),
        new PropertyMetadata(null));

    const int BitmapWidth = 88;
    const int BitmapHeight = 60;

    /// <summary>What the rail gives in when it is dragged past its end.</summary>
    const double MaxGive = 6.0;

    static readonly Stopwatch Clock = Stopwatch.StartNew();

    readonly Control control;
    readonly Slider? slider;
    readonly CheckBox? toggle;
    readonly Image image;
    readonly MatrixTransform transform = new();
    DropShadowEffect? shadow;
    WriteableBitmap? surface;
    int[]? rgba;

    double pos;
    double velocity;
    double lift;
    double liftVel;
    double previousTime;
    double downX;
    double dragValue;
    double lastTarget;
    double stretch;
    double flow;
    /// <summary>How far the rail has given in at an end, in DIPs.</summary>
    double give;
    double giveVel;
    double pull;
    readonly TranslateTransform? yield;
    bool pressed;
    bool dragging;
    bool running;
    bool disposed;

    /// <summary>Refraction intensity percentage [0..100].</summary>
    public double RefractionPower { get; set; } = 90.0;

    /// <summary>Enables subtle chromatic edge caustics during press/drag.</summary>
    public bool PrismEnabled { get; set; } = true;

    public static bool GetIsEnabled(DependencyObject obj) => (bool)obj.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject obj, bool value) => obj.SetValue(IsEnabledProperty, value);

    static bool attached;

    /// <summary>Every switch and slider drawn for it gets its knob, wherever it is. One that already says yes or no keeps its answer.</summary>
    internal static void AttachToAll()
    {
        if (attached)
            return;
        attached = true;
        // Loaded does not reach a class unless the element itself listens to it; every one that is seen gets a size.
        var sized = new SizeChangedEventHandler((sender, _) =>
        {
            var control = (Control)sender;
            if (LiquidBrushes.IsHighContrast || DependencyPropertyHelper.GetValueSource(control, IsEnabledProperty).BaseValueSource != BaseValueSource.Default)
                return;
            control.ApplyTemplate();
            if (FindGlassImage(control) is not null)
                SetIsEnabled(control, true);
        });
        EventManager.RegisterClassHandler(typeof(CheckBox), FrameworkElement.SizeChangedEvent, sized);
        EventManager.RegisterClassHandler(typeof(Slider), FrameworkElement.SizeChangedEvent, sized);
    }

    static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Control control)
            return;

        DetachDeferredHook(control);

        if (control.GetValue(InstanceProperty) is LiquidThumb existing)
        {
            existing.Dispose();
            control.ClearValue(InstanceProperty);
        }

        if (e.NewValue is true)
        {
            if (control.IsLoaded && control.IsVisible)
            {
                TryAttachToControl(control);
            }
            else
            {
                var hook = new DeferredAttachment(control);
                control.SetValue(DeferredHookProperty, hook);
            }
        }
    }

    static void DetachDeferredHook(Control control)
    {
        if (control.GetValue(DeferredHookProperty) is DeferredAttachment hook)
        {
            hook.Dispose();
            control.ClearValue(DeferredHookProperty);
        }
    }

    sealed class DeferredAttachment : IDisposable
    {
        readonly Control control;
        bool disposed;

        public DeferredAttachment(Control control)
        {
            this.control = control;
            control.Loaded += OnLoaded;
            control.IsVisibleChanged += OnVisibleChanged;
        }

        void OnLoaded(object sender, RoutedEventArgs e) => TryComplete();

        void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => TryComplete();

        void TryComplete()
        {
            if (disposed || !control.IsLoaded || !control.IsVisible)
                return;

            Dispose();
            control.ClearValue(DeferredHookProperty);

            if (GetIsEnabled(control) && control.GetValue(InstanceProperty) is null)
                TryAttachToControl(control);
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            control.Loaded -= OnLoaded;
            control.IsVisibleChanged -= OnVisibleChanged;
        }
    }

    static void TryAttachToControl(Control control)
    {
        try
        {
            var instance = Attach(control);
            control.SetValue(InstanceProperty, instance);
        }
        catch (InvalidOperationException)
        {
            // Template lacks a Glass image host; leave control untouched.
        }
    }

    /// <summary>Attaches a <see cref="LiquidThumb"/> to a <see cref="Slider"/> or <see cref="CheckBox"/>.
    /// If the control's template does not contain a <c>PART_Glass</c> or <c>Glass</c> <see cref="Image"/>,
    /// a compatible Liquid Glass template is applied automatically.</summary>
    public static LiquidThumb Attach(Control control, bool prism = true, double power = 90.0)
    {
        ArgumentNullException.ThrowIfNull(control);
        if (control is not Slider && control is not CheckBox)
            throw new ArgumentException("LiquidThumb supports Slider and CheckBox controls.", nameof(control));

        control.ApplyTemplate();
        var glassImage = FindGlassImage(control);
        if (glassImage is null)
        {
            if (control is Slider)
                control.Template = CreateSliderTemplate();
            else
                control.Template = CreateToggleTemplate();
            control.ApplyTemplate();
            glassImage = FindGlassImage(control)
                ?? throw new InvalidOperationException("LiquidThumb template did not produce a Glass image.");
        }

        return new LiquidThumb(control, glassImage)
        {
            PrismEnabled = prism,
            RefractionPower = Math.Clamp(power, 0.0, 100.0)
        };
    }

    /// <summary>Creates a compact or standard Liquid Glass <see cref="Slider"/> <see cref="ControlTemplate"/>
    /// using Scout's <c>DynamicResource Accent</c> and <c>ControlTrackBrush</c>.</summary>
    public static ControlTemplate CreateSliderTemplate(double trackHeight = 6.0, double thumbWidth = 28.0, double thumbHeight = 18.0)
    {
        string th = trackHeight.ToString("0.##", CultureInfo.InvariantCulture);
        string tr = (trackHeight * 0.5).ToString("0.##", CultureInfo.InvariantCulture);
        string tw = thumbWidth.ToString("0.##", CultureInfo.InvariantCulture);
        string tHeight = thumbHeight.ToString("0.##", CultureInfo.InvariantCulture);
        string negHalf = (-thumbWidth * 0.5).ToString("0.##", CultureInfo.InvariantCulture);

        string xaml = $@"
<ControlTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
                 xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml""
                 TargetType=""Slider"">
  <Grid Background=""Transparent"" Margin=""4,0"">
    <Border Background=""{{DynamicResource ControlTrackBrush}}"" CornerRadius=""{tr}"" Height=""{th}"" VerticalAlignment=""Center""/>
    <Track x:Name=""PART_Track"" Orientation=""Horizontal"">
      <Track.DecreaseRepeatButton>
        <RepeatButton Focusable=""False"" Command=""{{x:Static Slider.DecreaseLarge}}"">
          <RepeatButton.Template>
            <ControlTemplate TargetType=""RepeatButton"">
              <Border Height=""{th}"" Margin=""0,0,{negHalf},0"" CornerRadius=""{tr}"" Background=""{{DynamicResource Accent}}""/>
            </ControlTemplate>
          </RepeatButton.Template>
        </RepeatButton>
      </Track.DecreaseRepeatButton>
      <Track.Thumb>
        <Thumb Width=""{tw}"" Height=""{tHeight}"" Opacity=""0"" Focusable=""False""/>
      </Track.Thumb>
      <Track.IncreaseRepeatButton>
        <RepeatButton Focusable=""False"" Command=""{{x:Static Slider.IncreaseLarge}}"">
          <RepeatButton.Template>
            <ControlTemplate TargetType=""RepeatButton"">
              <Border Background=""Transparent""/>
            </ControlTemplate>
          </RepeatButton.Template>
        </RepeatButton>
      </Track.IncreaseRepeatButton>
    </Track>
    <Image x:Name=""PART_Glass"" HorizontalAlignment=""Left"" VerticalAlignment=""Center"" Width=""{tw}"" Height=""{tHeight}"" Stretch=""Fill"" RenderTransformOrigin=""0.5,0.5"" IsHitTestVisible=""False""/>
  </Grid>
</ControlTemplate>";

        return (ControlTemplate)XamlReader.Parse(xaml);
    }

    /// <summary>Creates a Liquid Glass <see cref="CheckBox"/> toggle <see cref="ControlTemplate"/>.</summary>
    public static ControlTemplate CreateToggleTemplate()
    {
        var template = new ControlTemplate(typeof(CheckBox));

        var panel = new FrameworkElementFactory(typeof(StackPanel));
        panel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        panel.SetValue(Panel.BackgroundProperty, Brushes.Transparent);

        var host = new FrameworkElementFactory(typeof(Grid));
        host.SetValue(FrameworkElement.WidthProperty, 54.0);
        host.SetValue(FrameworkElement.HeightProperty, 32.0);

        var rail = new FrameworkElementFactory(typeof(Border), "Rail");
        rail.SetValue(FrameworkElement.WidthProperty, 46.0);
        rail.SetValue(FrameworkElement.HeightProperty, 24.0);
        rail.SetValue(Border.CornerRadiusProperty, new CornerRadius(12.0));
        rail.SetResourceReference(Border.BackgroundProperty, "ControlTrackBrush");
        host.AppendChild(rail);

        var glass = new FrameworkElementFactory(typeof(Image), "PART_Glass");
        glass.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        glass.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        glass.SetValue(FrameworkElement.WidthProperty, 26.0);
        glass.SetValue(FrameworkElement.HeightProperty, 20.0);
        glass.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 0, 0, 0));
        glass.SetValue(Image.StretchProperty, Stretch.Fill);
        glass.SetValue(UIElement.RenderTransformOriginProperty, new Point(0.5, 0.5));
        glass.SetValue(UIElement.IsHitTestVisibleProperty, false);
        host.AppendChild(glass);

        panel.AppendChild(host);

        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.MarginProperty, new Thickness(9, 0, 0, 0));
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        panel.AppendChild(presenter);

        template.VisualTree = panel;

        var checkedTrigger = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
        checkedTrigger.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("Accent"), "Rail"));
        template.Triggers.Add(checkedTrigger);

        var focusTrigger = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        focusTrigger.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(1), "Rail"));
        focusTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension("Ink"), "Rail"));
        template.Triggers.Add(focusTrigger);

        return template;
    }

    static Image? FindGlassImage(Control control)
    {
        if (control.Template is null)
            return null;
        return control.Template.FindName("PART_Glass", control) as Image
            ?? control.Template.FindName("Glass", control) as Image;
    }

    LiquidThumb(Control control, Image image)
    {
        this.control = control;
        slider = control as Slider;
        toggle = control as CheckBox;
        this.image = image;

        image.RenderTransform = transform;
        if (slider?.Template?.FindName("Root", slider) is FrameworkElement root)
            root.RenderTransform = yield = new TranslateTransform();

        pos = lastTarget = ReadNormalizedTarget();

        control.SizeChanged += OnWakeEvent;
        control.MouseEnter += OnWakeEvent;
        control.MouseLeave += OnWakeEvent;
        control.PreviewMouseLeftButtonDown += OnPreviewMouseDown;
        control.PreviewMouseMove += OnPreviewMouseMove;
        control.PreviewMouseLeftButtonUp += OnPreviewMouseUp;
        control.LostMouseCapture += OnLostMouseCapture;
        control.IsVisibleChanged += OnVisibleChanged;
        control.Unloaded += OnUnloaded;
        ThemePalette.Changed += OnThemeChanged;

        if (slider is not null)
        {
            slider.ValueChanged += OnSliderValueChanged;
        }
        else if (toggle is not null)
        {
            toggle.Checked += OnWakeEvent;
            toggle.Unchecked += OnWakeEvent;
        }

        if (control.IsVisible)
        {
            Paint(0.0, 0.0);
            Wake();
        }
    }

    void EnsureVisualSurface()
    {
        if (surface is null)
        {
            surface = new WriteableBitmap(BitmapWidth, BitmapHeight, 96, 96, PixelFormats.Bgra32, null);
            rgba = new int[BitmapWidth * BitmapHeight];
            image.Source = surface;
        }

        if (LiquidBrushes.IsHighContrast)
        {
            image.Effect = null;
        }
        else
        {
            shadow ??= new DropShadowEffect { Direction = 270, Color = Colors.Black, BlurRadius = 4, ShadowDepth = 1, Opacity = 0.25 };
            if (!ReferenceEquals(image.Effect, shadow))
                image.Effect = shadow;
        }
    }

    double ThumbWidth => image.Width > 1.0 ? image.Width : (slider is null ? 26.0 : 28.0);
    double ThumbHeight => image.Height > 1.0 ? image.Height : 18.0;
    /// <summary>The rail seen through the glass is as thick as the one outside.</summary>
    double RailHeight => slider?.Template?.FindName("Rail", slider) is FrameworkElement { Height: > 0.0 } rail ? rail.Height : 6.0;

    double Range()
    {
        if (slider is null)
            return 16.0;
        double pad = ThumbWidth + 16.0;
        return Math.Max(1.0, slider.ActualWidth - pad);
    }

    double ReadNormalizedTarget()
    {
        if (slider is null)
            return toggle?.IsChecked == true ? 1.0 : 0.0;

        double span = slider.Maximum - slider.Minimum;
        if (span <= 1e-9)
            return 0.0;
        return LiquidSpring.Sat((slider.Value - slider.Minimum) / span);
    }

    void WriteNormalizedValue(double normalized)
    {
        if (slider is null)
            return;
        double clamped = LiquidSpring.Sat(normalized);
        double delta = clamped * (slider.Maximum - slider.Minimum);
        if(slider.IsSnapToTickEnabled && slider.TickFrequency > 0 && slider.Ticks.Count == 0)
            delta=Math.Round(delta / slider.TickFrequency)*slider.TickFrequency;
        slider.SetCurrentValue(Slider.ValueProperty,Math.Clamp(slider.Minimum+delta,slider.Minimum,slider.Maximum));
    }

    void OnWakeEvent(object? sender, EventArgs e) => Wake();
    void OnSliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => Wake();

    void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (control.IsVisible)
            Wake();
        else
            StopLoop();
    }

    void OnUnloaded(object sender, RoutedEventArgs e) => StopLoop();

    void OnThemeChanged()
    {
        if (disposed || control.Dispatcher.HasShutdownStarted)
            return;
        control.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (disposed || !control.IsVisible)
                return;
            EnsureVisualSurface();
            Paint(LiquidSpring.Sat(lift), stretch);
        }));
    }

    void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (disposed || !control.IsEnabled || !control.CaptureMouse())
            return;

        control.Focus();
        pressed = true;
        pull = 0.0;
        dragging = false;
        downX = e.GetPosition(control).X;
        dragValue = ReadNormalizedTarget();

        if (slider is not null)
        {
            double halfThumb = ThumbWidth * 0.5 + 8.0;
            WriteNormalizedValue((downX - halfThumb) / Range());
        }

        Wake();
        e.Handled = true;
    }

    void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (disposed || !pressed)
            return;

        double x = e.GetPosition(control).X;
        if (slider is not null)
        {
            double halfThumb = ThumbWidth * 0.5 + 8.0;
            WriteNormalizedValue((x - halfThumb) / Range());
            // The further it is pulled, the less it gives.
            double past = x < halfThumb ? x - halfThumb : Math.Max(0.0, x - halfThumb - Range());
            pull = Math.Sign(past) * MaxGive * (1.0 - Math.Exp(-Math.Abs(past) / 60.0));
        }
        else if (dragging || Math.Abs(x - downX) > 3.0)
        {
            dragging = true;
            dragValue = LiquidSpring.Sat((x - 20.0) / 16.0);
        }

        Wake();
        e.Handled = true;
    }

    void OnPreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (disposed || !pressed)
            return;

        pressed = false;
        control.ReleaseMouseCapture();

        if (toggle is not null)
        {
            bool next = dragging ? dragValue >= 0.5 : toggle.IsChecked != true;
            if (next != (toggle.IsChecked == true))
            {
                toggle.IsChecked = next;
                toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, toggle));
            }
        }

        dragging = false;
        Wake();
        e.Handled = true;
    }

    void OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!pressed)
            return;
        pressed = false;
        dragging = false;
        Wake();
    }

    void Wake()
    {
        if (disposed || running)
            return;
        previousTime = Clock.Elapsed.TotalSeconds;
        running = true;
        CompositionTarget.Rendering += Tick;
    }

    void StopLoop()
    {
        if (!running)
            return;
        CompositionTarget.Rendering -= Tick;
        running = false;
    }

    void Tick(object? sender, EventArgs e)
    {
        if (disposed)
        {
            StopLoop();
            return;
        }

        double now = Clock.Elapsed.TotalSeconds;
        double dt = Math.Min(0.045, Math.Max(0.001, now - previousTime));
        previousTime = now;

        double target = pressed && dragging ? dragValue : ReadNormalizedTarget();
        double goalGive = pressed && yield is not null && LiquidSpring.MotionEnabled ? pull : 0.0;
        double goalLift = pressed ? 1.0 : (control.IsMouseOver ? 0.25 : 0.0);

        if (!control.IsVisible || !LiquidSpring.MotionEnabled)
        {
            pos = target;
            lift = goalLift;
            velocity = liftVel = flow = stretch = give = giveVel = 0.0;
        }
        else
        {
            LiquidSpring.Step(ref pos, ref velocity, target, pressed ? Spring.Response : Spring.Shape, dt);
            LiquidSpring.Step(ref lift, ref liftVel, goalLift, Spring.Shape, dt);
            LiquidSpring.Step(ref give, ref giveVel, goalGive, pressed ? Spring.Response : Spring.Shape, dt);
            double rawFlow = Math.Clamp((target - lastTarget) * Range() / (dt * 710.0), -1.0, 1.0);
            flow += (rawFlow - flow) * (1.0 - Math.Exp(-dt * 24.0));
            stretch = Math.Abs(flow);
        }

        lastTarget = target;
        if (yield is not null)
            yield.X = give;
        if (control.IsVisible)
            Paint(LiquidSpring.Sat(lift), stretch);

        if (pos == target && lift == goalLift && give == goalGive && stretch < 0.005)
            StopLoop();
    }

    void Paint(double f, double motion)
    {
        EnsureVisualSurface();
        WriteableBitmap targetSurface = surface!;
        int[] pixels = rgba!;

        double length = Range();
        double cx = Math.Clamp(pos * length, -2.0, length + 2.0);
        bool isSwitch = toggle is not null;

        double sx = 1.0 + f * (isSwitch ? 0.58 : 0.42) + motion * (isSwitch ? 0.10 : 0.19);
        double sy = 1.0 + f * (isSwitch ? 0.60 : 0.44) - motion * 0.045;
        transform.Matrix = new Matrix(sx, 0.0, flow * 0.065, sy, cx, -1.1 * f);

        if (!LiquidBrushes.IsHighContrast && shadow is not null)
        {
            shadow.BlurRadius = 4.0 + 8.0 * f;
            shadow.ShadowDepth = 1.0 + 3.0 * f;
            shadow.Opacity = 0.25 + 0.14 * f;
        }

        double rx = (ThumbWidth * 0.5) * sx;
        double ry = (ThumbHeight * 0.5) * sy;
        double end = ReadNormalizedTarget() * length - cx;
        double power = LiquidBrushes.IsHighContrast ? 0.0 : RefractionPower;
        double halfRail = RailHeight * 0.5;

        Color accent = LiquidBrushes.GetAccentColor();
        double accR = accent.R / 255.0;
        double accG = accent.G / 255.0;
        double accB = accent.B / 255.0;

        bool highContrast = LiquidBrushes.IsHighContrast;
        Color hcFill = highContrast ? SystemColors.HighlightTextColor : Colors.White;

        for (int y = 0; y < BitmapHeight; y++)
        {
            double v = ((y + 0.5) / BitmapHeight * 2.0 - 1.0) * ry;
            double normY = v / ry;
            int row = y * BitmapWidth;

            for (int x = 0; x < BitmapWidth; x++)
            {
                double u = ((x + 0.5) / BitmapWidth * 2.0 - 1.0) * rx;
                double rad = LiquidSpring.LensRadius(u, v, rx, ry, out double spec, flow);
                double alpha = LiquidSpring.Sat((1.0 - rad) * 32.0);
                int index = row + x;
                if (alpha <= 0.0)
                {
                    pixels[index] = 0;
                    continue;
                }

                if (highContrast)
                {
                    pixels[index] = ((int)(255.0 * alpha) << 24) | (hcFill.R << 16) | (hcFill.G << 8) | hcFill.B;
                    continue;
                }

                double edgePower = rad * rad * rad * rad;
                double depth = f * power * 0.01;
                double bend = 1.0 - depth * (0.10 + (isSwitch ? 0.11 : 0.39) * edgePower);
                double px = u * bend + 2.4 * flow * (1.0 - rad) * depth;
                double py = (v - 1.1 * f) * (isSwitch ? (1.0 - 0.055 * depth) : (1.0 - 0.22 * depth - 0.20 * depth * edgePower))
                    - depth * (1.6 * edgePower + 0.85 * flow * u / rx);

                double band;
                if (!isSwitch)
                {
                    double halfTrack = halfRail + depth * (0.15 + 2.1 * edgePower);
                    band = LiquidSpring.Sat(halfTrack + 0.5 - Math.Abs(py))
                        * LiquidSpring.Sat(px + cx + ThumbWidth * 0.5)
                        * LiquidSpring.Sat(length + ThumbWidth * 0.5 - px - cx);
                }
                else
                {
                    double dx = Math.Max(0.0, Math.Abs(px + cx - 8.0) - 11.0);
                    band = LiquidSpring.Sat(13.45 - Math.Sqrt(dx * dx + py * py));
                }

                double tip = Math.Max(0.0, px - end + 2.6);
                double active = isSwitch ? LiquidSpring.Sat(pos) : LiquidSpring.Sat(3.1 - Math.Sqrt(tip * tip + py * py));
                double rim = LiquidSpring.Sat((rad - 0.88) * 9.0);
                double stripe = LiquidSpring.Sat((Math.Abs(normY) - 0.62) * 6.0) * LiquidSpring.Sat((0.98 - rad) * 11.0);
                double glint = f * ((0.10 + 0.47 * spec) * rim * rim + 0.16 * stripe + (normY < 0.0 ? 0.035 : 0.065));
                double trackWeight = f * band * (isSwitch ? 0.56 : 0.97);
                double baseTone = 1.0 - 0.31 * f;

                double railR = 0.314 + (accR - 0.314) * active;
                double railG = 0.325 + (accG - 0.325) * active;
                double railB = 0.357 + (accB - 0.357) * active;

                double red = baseTone * (1.0 - trackWeight) + trackWeight * railR + glint;
                double green = baseTone * (1.0 - trackWeight) + trackWeight * railG + glint;
                double blue = baseTone * (1.0 - trackWeight) + trackWeight * railB + glint;

                double caustic = (PrismEnabled ? depth : 0.0) * rim * rim * LiquidSpring.Sat(0.55 - 0.52 * normY - 0.24 * u / rx);
                red -= caustic * 0.68;
                green -= caustic * 0.19;
                blue += caustic * 0.15;

                double opacity = alpha * (1.0 - f * (0.38 + 0.0062 * power) * LiquidSpring.Sat(0.96 - (isSwitch ? 0.22 : 0.83) * band - 0.84 * rim - 0.40 * stripe));
                pixels[index] = ((int)(255.0 * opacity) << 24)
                    | ((int)(255.0 * LiquidSpring.Sat(red)) << 16)
                    | ((int)(255.0 * LiquidSpring.Sat(green)) << 8)
                    | (int)(255.0 * LiquidSpring.Sat(blue));
            }
        }

        targetSurface.WritePixels(new Int32Rect(0, 0, BitmapWidth, BitmapHeight), pixels, BitmapWidth * 4, 0);
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        StopLoop();

        control.SizeChanged -= OnWakeEvent;
        control.MouseEnter -= OnWakeEvent;
        control.MouseLeave -= OnWakeEvent;
        control.PreviewMouseLeftButtonDown -= OnPreviewMouseDown;
        control.PreviewMouseMove -= OnPreviewMouseMove;
        control.PreviewMouseLeftButtonUp -= OnPreviewMouseUp;
        control.LostMouseCapture -= OnLostMouseCapture;
        control.IsVisibleChanged -= OnVisibleChanged;
        control.Unloaded -= OnUnloaded;
        ThemePalette.Changed -= OnThemeChanged;

        if (slider is not null)
        {
            slider.ValueChanged -= OnSliderValueChanged;
        }
        else if (toggle is not null)
        {
            toggle.Checked -= OnWakeEvent;
            toggle.Unchecked -= OnWakeEvent;
        }
    }
}
