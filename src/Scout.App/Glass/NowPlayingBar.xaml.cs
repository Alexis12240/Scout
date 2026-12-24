using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scout.Core;

namespace Scout.Glass;

/// <summary>Pure 410×64 detached Liquid Glass Now Playing pill (matching ScoutGlass-Lab-v15,
/// CornerRadius 17). Displays 46×46 album art, track title &amp; artist,
/// and 40×40 SMTC Prev / Play-Pause / Next controls.</summary>
public partial class NowPlayingBar : UserControl
{
    public const double BarWidth = 410.0;
    public const double BarHeight = 64.0;
    public const double IslandGap = LiquidIslandMotion.Gap;
    public const double CornerRadiusDip = 17.0;

    readonly TranslateTransform contentShift = new();

    SystemMediaWidgetService? mediaService;
    IDisposable? reliefAttachment;
    IDisposable? shineAttachment;

    bool isExpanded;
    bool isPlaying;
    double expandPos;

    byte[]? lastThumbnailBytes;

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
    internal void SetEdgeOpacity(double opacity)=>ReliefOverlay.Opacity=opacity;

    public void SetExpanded(bool expanded)
    {
        if (isExpanded == expanded)
            return;

        isExpanded = expanded;
        if (!LiquidSpring.MotionEnabled || MotionRequested is null)
        {
            ShowProgress(expanded ? 1.0 : 0.0, IslandPose.None, 0.0);
            MotionRequested?.Invoke();
            return;
        }
        if (expanded && Visibility != Visibility.Visible)
            ShowProgress(0.0001, IslandPose.None, 0.0);
        MotionRequested();
    }

    /// <summary>Places the content for one frame. The glass itself is drawn by the fusion while <paramref name="t"/> is moving.</summary>
    internal void ShowProgress(double t, in IslandPose pose, double restTop)
    {
        expandPos = LiquidSpring.Sat(t);
        bool resting = expandPos >= 1.0;
        Height = BarHeight;
        Margin = new Thickness(0, IslandGap, 0, 0);
        Visibility = expandPos <= 0.0 ? Visibility.Collapsed : Visibility.Visible;
        IsHitTestVisible = expandPos > 0.6;
        RootHost.Opacity = 1.0;
        MediaRow.Opacity = resting ? 1.0 : pose.Content;
        contentShift.Y = resting || !pose.Visible ? 0.0 : pose.Box.Top - restTop;
        if (expandPos <= 0.0 || resting)
            GlassStack.Opacity = 1.0;
        else if (!pose.Visible)
            GlassStack.Opacity = 0.0;
    }

    /// <summary>Opacity of the island's own glass; zero while the fusion draws it.</summary>
    internal void SetGlassOpacity(double opacity) => GlassStack.Opacity = opacity;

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

        isPlaying = snapshot.IsPlaying;
        string title = !string.IsNullOrWhiteSpace(snapshot.Title)
            ? snapshot.Title
            : (!string.IsNullOrWhiteSpace(snapshot.SourceDisplayName) ? snapshot.SourceDisplayName : "Audio del sistema");
        string artist = !string.IsNullOrWhiteSpace(snapshot.Artist)
            ? snapshot.Artist
            : (isPlaying ? "Reproduciendo" : (snapshot.IsAvailable ? snapshot.SourceDisplayName : "Windows"));

        TitleText.Text = title;
        ArtistText.Text = string.IsNullOrWhiteSpace(artist) ? "Windows" : artist;
        string progress=snapshot.Duration>TimeSpan.Zero?$"  {WidgetMath.FormatMediaTime(snapshot.Position)} / {WidgetMath.FormatMediaTime(snapshot.Duration)}":"";
        ArtistText.ToolTip=TitleText.ToolTip=ArtFrame.ToolTip=snapshot.IsAvailable?snapshot.SourceDisplayName+progress:null;

        RefreshMediaIcons();
        PlayPauseButton.IsEnabled = snapshot.IsAvailable && (snapshot.CanPlayPause || isPlaying);
        PrevButton.IsEnabled = snapshot.IsAvailable && snapshot.CanPrevious;
        NextButton.IsEnabled = snapshot.IsAvailable && snapshot.CanNext;

        UpdateThumbnail(snapshot.ThumbnailBytes);
    }

    /// <summary>Refreshes Liquid Glass brushes and edge relief after a theme or High Contrast change.</summary>
    void RefreshMediaIcons()
    {
        void Assign(Button button,string key)
        {
            string selected=UiIcons.PreferredKey(key);
            button.SetResourceReference(ContentProperty,selected);
            if(UiIcons.IsMaterialSymbol(selected))button.SetResourceReference(ContentTemplateProperty,"MaterialSymbolIconTemplate");
            else button.ClearValue(ContentTemplateProperty);
        }
        Assign(PlayPauseButton,isPlaying?"PauseIcon":"PlayIcon");
        Assign(PrevButton,"SkipBackIcon");
        Assign(NextButton,"SkipForwardIcon");
    }

    public void RefreshTheme()
    {
        RefreshMediaIcons();
        bool highContrast = LiquidBrushes.IsHighContrast;
        GlassTint.Background = highContrast && Application.Current?.TryFindResource("SurfaceBrush") is Brush hcSurface
            ? hcSurface
            : LiquidBrushes.CreateTint();
        GlassTint.BorderThickness = highContrast ? new Thickness(1) : new Thickness(0);
        GlassTint.BorderBrush = LiquidBrushes.CreateGlassBorder();
        PolishOverlay.Background = LiquidBrushes.CreatePolish();
    }

    void OnLoaded(object sender, RoutedEventArgs e)
    {
        RefreshTheme();
        reliefAttachment ??= LiquidRelief.Attach(ReliefOverlay, cornerRadius: CornerRadiusDip, opacity: 0.72);
        shineAttachment ??= LiquidBrushes.AttachCursorShine(RootHost, ShineOverlay);
        if (expandPos is <= 0.0 or >= 1.0)
            ShowProgress(expandPos, IslandPose.None, 0.0);
    }

    void OnUnloaded(object sender, RoutedEventArgs e)
    {
        reliefAttachment?.Dispose();
        reliefAttachment = null;
        shineAttachment?.Dispose();
        shineAttachment = null;
        ThemePalette.Changed -= OnThemeChanged;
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
            return;
        }

        byte[] copy = bytes;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            BitmapSource? decoded = TryDecodeFrozenThumbnail(copy);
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
                    return;
                }

                var brush = new ImageBrush(decoded) { Stretch = Stretch.UniformToFill };
                brush.Freeze();
                ArtFrame.Background = brush;
                ArtFallback.Visibility = Visibility.Collapsed;
            }));
        });
    }

    static BitmapSource? TryDecodeFrozenThumbnail(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.StreamSource = stream;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 96;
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
        var svc = mediaService;
        if (svc is not null)
            _ = Task.Run(() => svc.TryPreviousAsync());
    }

    void OnPlayPauseClick(object sender, RoutedEventArgs e)
    {
        var svc = mediaService;
        if (svc is not null)
            _ = Task.Run(() => svc.TryTogglePlayPauseAsync());
    }

    void OnNextClick(object sender, RoutedEventArgs e)
    {
        var svc = mediaService;
        if (svc is not null)
            _ = Task.Run(() => svc.TryNextAsync());
    }
}
