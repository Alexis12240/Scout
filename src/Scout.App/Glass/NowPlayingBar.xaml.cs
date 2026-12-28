using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scout.Core;

namespace Scout.Glass;

/// <summary>Detached 410×64 Now Playing capsule. Displays round 46×46 album art, track title &amp; artist,
/// and 40×40 SMTC Prev / Play-Pause / Next controls.</summary>
public partial class NowPlayingBar : UserControl
{
    public const double BarWidth = 410.0;
    public const double BarHeight = 64.0;
    public const double IslandGap = LiquidIslandMotion.Gap;
    public const double CornerRadiusDip = LiquidIslandMotion.PlayerCornerRadius;

    readonly TranslateTransform contentShift = new();
    StillFade fade => field ??= new(this);
    double contentStrength = 1.0;

    SystemMediaWidgetService? mediaService;

    bool isExpanded;
    bool isPlaying;
    double expandPos;

    byte[]? lastThumbnailBytes;

    NowPlayingSnapshot track = NowPlayingSnapshot.Empty;
    NowPlayingSnapshot? lastTrack;

    /// <summary>There is a song to show, even if its application is already closed.</summary>
    internal bool HasTrack => lastTrack is not null;
    TrackLine line;
    readonly DispatcherTimer lineClock = new(DispatcherPriority.Background);

    // How far the color of the cover reaches along the island, and how much of it is left there.
    static readonly (double At, double Left)[] ArtFall = [(0, 1), (.14, .5), (.28, .2), (.45, 0)];
    const double ArtStrength = 0.30, ArtBlendSeconds = 0.4;
    readonly GradientStop[] artStops = [.. ArtFall.Select(fall => new GradientStop(Colors.Transparent, fall.At))];

    /// <summary>Raised when the island must start moving towards <see cref="IsExpanded"/>. The owner moves every island
    /// with one clock and reports back through <see cref="ShowProgress"/>; without an owner, or with
    /// animations off, the island is already in place when this is raised.</summary>
    public event Action? MotionRequested;

    /// <summary>Current normalized expand progress in [0, 1].</summary>
    public double ExpandProgress => expandPos;

    /// <summary>Backdrop refraction lens border for attaching to <see cref="LiquidBackdropCapture"/>.</summary>
    public Border BackdropLensBorder => BackdropLens;

    /// <summary>Shows or hides the backdrop refraction lens inside this island.</summary>
    public void SetBackdropLensVisible(bool visible)
    {
        if (BackdropLens is not null)
            BackdropLens.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Gets or sets whether the 64 DIP floating pill is currently expanded.</summary>
    public bool IsExpanded
    {
        get => isExpanded;
        set => SetExpanded(value);
    }

    public NowPlayingBar()
    {
        InitializeComponent();
        RootHost.RenderTransform = contentShift;

        ArtLight.Background = new LinearGradientBrush(new GradientStopCollection(artStops), new Point(0, 0), new Point(1, 0));
        lineClock.Tick += (_, _) => ShowLine();
        PrepareSeek();

        BackdropLensMask.SizeChanged += OnLensMaskSizeChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ThemePalette.Changed += OnThemeChanged;
        RefreshTheme();
    }

    void OnLensMaskSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var clip = new RectangleGeometry(new Rect(e.NewSize), CornerRadiusDip, CornerRadiusDip);
        clip.Freeze();
        BackdropLensMask.Clip = clip;
    }

    /// <summary>Wires the pill to a live <see cref="SystemMediaWidgetService"/> instance.</summary>
    internal void AttachServices(SystemMediaWidgetService media)
    {
        ArgumentNullException.ThrowIfNull(media);

        DetachServices();

        mediaService = media;
        mediaService.SnapshotChanged += OnMediaSnapshotChanged;
        ApplyMediaSnapshot(mediaService.CurrentSnapshot);
    }

    /// <summary>Unsubscribes from the media service.</summary>
    public void DetachServices()
    {
        if (mediaService is not null)
        {
            mediaService.SnapshotChanged -= OnMediaSnapshotChanged;
            mediaService = null;
        }
    }

    /// <summary>Expands or collapses the 64 DIP pill using <see cref="LiquidSpring"/> (or snaps when Reduced Motion is active).</summary>
    internal event Action? OpenSource;
    void OnSourceClick(object sender,System.Windows.Input.MouseButtonEventArgs e)
    {
        if(mediaService?.CurrentSnapshot.IsAvailable!=true)return;
        e.Handled=true;
        OpenSource?.Invoke();
    }
    internal void ShowEdge(double opacity)=>Rim.Show(opacity);
    internal GlassRim Edge=>Rim;
    internal GlassLayers Glass=>field??=new(BackdropLens,GlassTint,Rim,ContactShadowLayer){Sides=GlassLayers.CapsuleSides};

    public void SetExpanded(bool expanded)
    {
        if (isExpanded == expanded)
            return;

        isExpanded = expanded;
        if (!LiquidSpring.MotionEnabled && MotionRequested is not null)
        {
            // Nothing moves: it fades in its place.
            if (expanded)
            {
                ShowProgress(1.0, IslandPose.None, 0.0);
                fade.Come();
                MotionRequested();
            }
            else fade.Leave(() =>
            {
                ShowProgress(0.0, IslandPose.None, 0.0);
                MotionRequested?.Invoke();
            });
            return;
        }
        fade.Stop();
        if (MotionRequested is null)
        {
            ShowProgress(expanded ? 1.0 : 0.0, IslandPose.None, 0.0);
            return;
        }
        if (expanded && Visibility != Visibility.Visible)
            ShowProgress(0.0001, IslandPose.None, 0.0);
        MotionRequested();
    }

    /// <summary>Places the content for one frame. The glass itself is drawn by the fusion while <paramref name="t"/> is moving.</summary>
    internal void ShowProgress(double t, in IslandPose pose, double restTop)
    {
        double before = expandPos;
        expandPos = LiquidSpring.Sat(t);
        bool resting = expandPos >= 1.0;
        Height = BarHeight;
        Margin = new Thickness(0, IslandGap, 0, 0);
        Visibility = expandPos <= 0.0 ? Visibility.Collapsed : Visibility.Visible;
        IsHitTestVisible = expandPos > 0.6;
        RootHost.Opacity = 1.0;
        contentShown = resting ? 1.0 : pose.Content;
        MediaRow.Opacity = Track.Opacity = contentShown * contentStrength;
        if (lineClock.IsEnabled != LineMoves)
            ShowLine();
        contentShift.Y = resting || !pose.Visible ? 0.0 : pose.Box.Top - restTop;
        if (expandPos <= 0.0 || resting)
            GlassStack.Opacity = 1.0;
        else if (!pose.Visible)
            GlassStack.Opacity = 0.0;
        // The buttons come in with the text, once the neck has broken.
        if (isExpanded && before < LiquidIslandMotion.Break && expandPos >= LiquidIslandMotion.Break)
            foreach (var button in new[] { PrevButton, PlayPauseButton, NextButton })
                IconBend.Appear(button);
    }

    double contentShown = 1.0;

    /// <summary>Text, cover and buttons go down to half while another application has the focus.</summary>
    internal double ContentStrength
    {
        set
        {
            if (contentStrength == value)
                return;
            contentStrength = value;
            MediaRow.Opacity = Track.Opacity = contentShown * value;
        }
    }

    /// <summary>Opacity of the island's own glass; zero while the fusion draws it.</summary>
    internal void SetGlassOpacity(double opacity) => GlassStack.Opacity = opacity;

    /// <summary>The page of Scout behind the music. Windows only knows that a browser is playing.</summary>
    internal (string AppId, string Name)? Page
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            if (mediaService is not null)
                ApplyMediaSnapshot(mediaService.CurrentSnapshot);
        }
    }

    /// <summary>Applies a <see cref="NowPlayingSnapshot"/> to the pill UI. Safe to call from any thread.</summary>
    public void ApplyMediaSnapshot(NowPlayingSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted)
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => ApplyMediaSnapshot(snapshot)));
            return;
        }

        if (Page is { } page && snapshot.IsAvailable && snapshot.SourceAppId == page.AppId)
            snapshot = snapshot with { SourceDisplayName = page.Name };

        // When its application closes, the last song stays here in pause; there is nothing left to control.
        if (snapshot is { IsAvailable: true, HasTrackMetadata: true })
            lastTrack = snapshot;
        else if (!snapshot.IsAvailable && lastTrack is { } last)
            snapshot = last with { IsAvailable = false, CanPlayPause = false, CanNext = false, CanPrevious = false, CanSeek = false, Position = line.At(Environment.TickCount64) * last.Duration };

        isPlaying = snapshot.IsPlaying;
        string title = !string.IsNullOrWhiteSpace(snapshot.Title)
            ? snapshot.Title
            : (!string.IsNullOrWhiteSpace(snapshot.SourceDisplayName) ? snapshot.SourceDisplayName : UiText.Get(UiStrings.NowPlayingSystem));
        string artist = !string.IsNullOrWhiteSpace(snapshot.Artist)
            ? snapshot.Artist
            : (isPlaying ? "Reproduciendo" : (snapshot.SourceDisplayName.Length > 0 ? snapshot.SourceDisplayName : "Windows"));

        TitleText.Text = title;
        artistShown = string.IsNullOrWhiteSpace(artist) ? "Windows" : artist;
        string progress=snapshot.Duration>TimeSpan.Zero?$"  {WidgetMath.FormatMediaTime(snapshot.Position)} / {WidgetMath.FormatMediaTime(snapshot.Duration)}":"";
        TrackText.ToolTip=ArtFrame.ToolTip=snapshot.IsAvailable?snapshot.SourceDisplayName+progress:null;

        line = TrackLine.Follow(line, track, snapshot, Environment.TickCount64, DateTimeOffset.UtcNow);
        FollowSeek(track, snapshot);
        track = snapshot;
        ShowLine();

        RefreshMediaIcons();
        PlayPauseButton.IsEnabled = snapshot.IsAvailable && (snapshot.CanPlayPause || isPlaying);
        PrevButton.IsEnabled = snapshot.IsAvailable && snapshot.CanPrevious;
        NextButton.IsEnabled = snapshot.IsAvailable && snapshot.CanNext;

        UpdateThumbnail(snapshot.ThumbnailBytes);
    }

    double LineWidth => BarWidth - Track.Margin.Left - Track.Margin.Right;
    bool LineMoves => expandPos > 0.0 && line.Step(LineWidth) is not null;

    /// <summary>Puts the line where the song is. It never runs backwards: a new song starts from zero at once.</summary>
    void ShowLine()
    {
        Track.Visibility = line.Visible ? Visibility.Visible : Visibility.Collapsed;
        ShowSeek(seeking ? wanted : line.At(Environment.TickCount64));
        Elapsed.Opacity = isPlaying ? 1.0 : 0.65;
        // Closed or in pause there is nothing to draw, so the clock stops too.
        if (LineMoves && line.Step(LineWidth * VisualTreeHelper.GetDpi(this).DpiScaleX) is { } step)
        {
            // While the time is written next to it, it also has to be right to the second.
            lineClock.Interval = SeekShown && step > SeekStep ? SeekStep : step;
            lineClock.Start();
        }
        else lineClock.Stop();
    }

    /// <summary>Lets the average color of the cover reach the glass next to it, or takes it away.</summary>
    void ShowArtLight(BitmapSource? cover)
    {
        Color color = cover is null || LiquidBrushes.IsHighContrast ? Colors.Transparent : CoverColor;
        for (int i = 0; i < artStops.Length; i++)
        {
            var target = cover is null || LiquidBrushes.IsHighContrast
                ? Color.FromArgb(0, artStops[i].Color.R, artStops[i].Color.G, artStops[i].Color.B)
                : Color.FromArgb((byte)Math.Round(255 * ArtStrength * ArtFall[i].Left), color.R, color.G, color.B);
            // From nothing the color fades in; it does not come up through black.
            if (artStops[i].Color.A == 0)
                artStops[i].Color = Color.FromArgb(0, target.R, target.G, target.B);
            if (LiquidSpring.MotionEnabled && expandPos > 0.0)
                artStops[i].BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(target, TimeSpan.FromSeconds(ArtBlendSeconds)));
            else
            {
                artStops[i].BeginAnimation(GradientStop.ColorProperty, null);
                artStops[i].Color = target;
            }
        }
    }

    internal const double CoverSize = 46.0;

    /// <summary>Where the cover is right now, moving with the island. Null before the island has been laid out.</summary>
    internal Point? CoverCentreIn(UIElement place) =>
        ArtFrame.ActualWidth > 0.0 ? ArtFrame.TranslatePoint(new Point(CoverSize / 2, CoverSize / 2), place) : null;

    /// <summary>The cover of what plays, once it is read, and its average colour.</summary>
    internal ImageBrush? Cover { get; private set; }
    internal Color CoverColor { get; private set; }
    internal event Action? CoverChanged;

    /// <summary>The cover is on its way between the button and here, drawn by the window.</summary>
    internal bool CoverIsAway { set => ArtFrame.Opacity = value ? 0.0 : 1.0; }

    void ShowCover(ImageBrush? brush, BitmapSource? cover)
    {
        Cover = brush;
        CoverColor = cover is null ? Colors.Transparent : Average(cover);
        ShowArtLight(cover);
        CoverChanged?.Invoke();
    }

    static Color Average(BitmapSource cover)
    {
        var small = new FormatConvertedBitmap(new TransformedBitmap(cover, new ScaleTransform(8.0 / cover.PixelWidth, 8.0 / cover.PixelHeight)), PixelFormats.Bgr32, null, 0);
        int stride = small.PixelWidth * 4, count = small.PixelWidth * small.PixelHeight;
        var pixels = new byte[stride * small.PixelHeight];
        small.CopyPixels(pixels, stride, 0);
        long b = 0, g = 0, r = 0;
        for (int i = 0; i < pixels.Length; i += 4) { b += pixels[i]; g += pixels[i + 1]; r += pixels[i + 2]; }
        return Color.FromRgb((byte)(r / count), (byte)(g / count), (byte)(b / count));
    }

    /// <summary>Refreshes Liquid Glass brushes and edge relief after a theme or High Contrast change.</summary>
    bool? playingShown;
    void RefreshMediaIcons()
    {
        void Assign(Button button,string key)
        {
            string selected=UiIcons.PreferredKey(key);
            button.SetResourceReference(ContentProperty,selected);
            if(UiIcons.IsMaterialSymbol(selected))button.SetResourceReference(ContentTemplateProperty,"MaterialSymbolIconTemplate");
            else button.ClearValue(ContentTemplateProperty);
        }
        void Play()=>Assign(PlayPauseButton,isPlaying?"PauseIcon":"PlayIcon");
        if(playingShown is {} before&&before!=isPlaying)IconSwap.Turn(PlayPauseButton,Play);else Play();
        playingShown=isPlaying;
        Assign(PrevButton,"SkipBackIcon");
        Assign(NextButton,"SkipForwardIcon");
    }

    public void RefreshTheme()
    {
        RefreshMediaIcons();
        bool highContrast = LiquidBrushes.IsHighContrast;
        GlassTint.Background = LiquidBrushes.CreatePanelGlass(LiquidBrushes.ActiveBackdropTint);
        GlassTint.BorderThickness = highContrast ? new Thickness(2) : new Thickness(0);
        GlassTint.BorderBrush = LiquidBrushes.CreateGlassBorder();
    }

    void OnLoaded(object sender, RoutedEventArgs e)
    {
        RefreshTheme();
        if (expandPos is <= 0.0 or >= 1.0)
            ShowProgress(expandPos, IslandPose.None, 0.0);
    }

    void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ThemePalette.Changed -= OnThemeChanged;
        lineClock.Stop();
        DetachServices();
    }

    void OnThemeChanged()
    {
        if (Dispatcher.HasShutdownStarted)
            return;
        if(Dispatcher.CheckAccess())RefreshTheme();
        else Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(RefreshTheme));
    }

    void OnMediaSnapshotChanged(NowPlayingSnapshot snapshot) => ApplyMediaSnapshot(snapshot);

    void UpdateThumbnail(byte[]? bytes)
    {
        if (BytesEqual(lastThumbnailBytes, bytes))
            return;
        lastThumbnailBytes = bytes;

        if (bytes is null || bytes.Length == 0)
        {
            ArtFrame.SetResourceReference(Border.BackgroundProperty, "IconSurfaceBrush");
            ArtFallback.Visibility = Visibility.Visible;
            ShowCover(null, null);
            return;
        }

        byte[] copy = bytes;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            BitmapSource? decoded = DecodeArt(copy, 96);
            if (Dispatcher.HasShutdownStarted)
                return;

            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (!ReferenceEquals(lastThumbnailBytes, copy))
                    return;

                if (decoded is null)
                {
                    ArtFrame.SetResourceReference(Border.BackgroundProperty, "IconSurfaceBrush");
                    ArtFallback.Visibility = Visibility.Visible;
                    ShowCover(null, null);
                    return;
                }

                var brush = new ImageBrush(decoded) { Stretch = Stretch.UniformToFill };
                brush.Freeze();
                ArtFrame.Background = brush;
                ArtFallback.Visibility = Visibility.Collapsed;
                ShowCover(brush, decoded);
            }));
        });
    }

    internal static BitmapSource? DecodeArt(byte[] bytes, int width)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.StreamSource = stream;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = width;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    static bool BytesEqual(byte[]? a, byte[]? b)
    {
        if (ReferenceEquals(a, b))
            return true;
        if (a is null || b is null || a.Length != b.Length)
            return false;
        return a.AsSpan().SequenceEqual(b);
    }

    void OnPrevClick(object sender, RoutedEventArgs e)
    {
        IconBend.Tap(PrevButton);
        var svc = mediaService;
        if (svc is not null)
            _ = Task.Run(() => svc.TryPreviousAsync());
    }

    void OnPlayPauseClick(object sender, RoutedEventArgs e)
    {
        IconBend.Tap(PlayPauseButton);
        var svc = mediaService;
        if (svc is not null)
            PlayPause(svc).Observe("island-play");
    }

    /// <summary>Some pages leave without answer what Windows asks of them; then the page itself is asked.</summary>
    internal Func<Task<bool>>? AskPage { get; set; }

    async Task PlayPause(SystemMediaWidgetService svc)
    {
        if (!await Task.Run(() => svc.TryTogglePlayPauseAsync()) && AskPage is { } ask)
            await ask();
    }

    void OnNextClick(object sender, RoutedEventArgs e)
    {
        IconBend.Tap(NextButton);
        var svc = mediaService;
        if (svc is not null)
            _ = Task.Run(() => svc.TryNextAsync());
    }
}
