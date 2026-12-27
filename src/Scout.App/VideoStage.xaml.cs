using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Scout.Core;
using Scout.Glass;

namespace Scout;

/// <summary>The player of the preview. The video fills it; when the pointer moves, the picture goes dark and the glass controls
/// appear over it. It starts muted, because it is a preview.</summary>
public partial class VideoStage : UserControl
{
    /// <summary>How dark the picture gets under the controls. Clear glass hides very little, so white needs it to be read.</summary>
    const double Dimmed = 0.35;

    /// <summary>Half the thumb of the timeline, which is where its scale begins and ends.</summary>
    const double ThumbHalf = 7;

    /// <summary>How close the pointer has to be to a moment, in DIPs.</summary>
    const double Near = 8;

    static readonly TimeSpan FadeTime = TimeSpan.FromMilliseconds(200);
    static readonly Brush Amber = Frozen(Color.FromRgb(0xFF, 0xB9, 0x28));

    readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(100) };
    readonly DispatcherTimer rest = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly DispatcherTimer patience = new() { Interval = TimeSpan.FromMilliseconds(300) };
    IReadOnlyList<(double Seconds, string? Said)> moments = [];
    TimeSpan start;
    Point? pointer;
    bool opened, playing, resume, suspended, ended, dragging, following, still, keyboardInside, shown, fixedControls, full;
    long askedAt;

    internal event Action? FullScreenRequested;
    internal event Action? OutsideRequested;
    /// <summary>The file is open; carries a short fact about it for the header.</summary>
    internal event Action<string>? Opened;

    public VideoStage()
    {
        InitializeComponent();
        clock.Tick += (_, _) => Follow();
        // What keeps them there may end without the pointer moving, so it is asked again until they go.
        rest.Tick += (_, _) => { if (CanRest) Show(false); else if (!playing) rest.Stop(); };
        Controls.GotKeyboardFocus += (_, _) => keyboardInside = InputManager.Current.MostRecentInputDevice is KeyboardDevice;
        patience.Tick += (_, _) => { patience.Stop(); Wait(true); };
        SizeChanged += (_, _) => Arrange();
        MouseMove += Stage_Moved;
        MouseLeave += (_, _) => pointer = null;
        MouseLeftButtonUp += Stage_Clicked;
        PreviewMouseDown += (_, _) => keyboardInside = false;
        GotKeyboardFocus += (_, _) => { if (opened) Show(true); };
        ShowSound();
        ShowPlay();
        FullScreen = false;
    }

    static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    internal bool HasSource => Film.Source is not null;
    internal bool IsPlaying => playing;
    internal bool ControlsShown => shown;

    /// <summary>Opens a file at a moment, muted.</summary>
    /// <param name="play">False leaves it still at that moment, for when nobody asked to see it move.</param>
    internal void Open(Uri file, TimeSpan at, IReadOnlyList<(double Seconds, string? Said)> found, bool play = true)
    {
        Close();
        start = at;
        SetMoments(found);
        Opening.Visibility = Visibility.Visible;
        patience.Start();
        Film.IsMuted = true;
        ShowSound();
        playing = resume = play;
        still = !play;
        ShowPlay();
        try
        {
            Film.Source = file;
            if (suspended || !play) Film.Pause();
            else Film.Play();
        }
        catch (InvalidWmpVersionException error)
        {
            // A Windows without its media player, such as the N editions.
            Film.Source = null;
            Fail(error.Message);
        }
    }

    /// <summary>Plays what was opened still and nobody has touched yet.</summary>
    internal void Start()
    {
        if (!still || !HasSource) return;
        still = false;
        if (opened) SetPlaying(true);
        else
        {
            playing = resume = true;
            if (!suspended) Film.Play();
        }
    }

    /// <summary>Stops where it is, without going away.</summary>
    internal void Rest() { if (opened && playing) SetPlaying(false); }

    /// <summary>What the search found inside, in seconds, with what was said.</summary>
    internal void SetMoments(IReadOnlyList<(double Seconds, string? Said)> found)
    {
        moments = [.. found.OrderBy(m => m.Seconds)];
        PlaceMarks();
    }

    /// <summary>A picture of the file: the first frame while it opens, or the cover when it only has sound.</summary>
    internal void SetPicture(ImageSource picture)
    {
        Poster.Source = CoverArt.Source = picture;
        Arrange();
    }

    /// <summary>Stops when the preview goes away. It comes back muted, so nothing sounds without being asked.</summary>
    internal void Suspend()
    {
        if (!suspended) resume = playing;
        suspended = true;
        Film.Pause();
        clock.Stop();
        rest.Stop();
        Film.IsMuted = true;
        ShowSound();
    }

    internal void Resume()
    {
        suspended = false;
        if (opened) SetPlaying(resume);
        else if (HasSource && resume) Film.Play();
    }

    internal void Close()
    {
        clock.Stop();
        rest.Stop();
        patience.Stop();
        Wait(false);
        Film.Stop();
        Film.Close();
        Film.Source = null;
        opened = playing = ended = dragging = fixedControls = false;
        moments = [];
        Marks.Children.Clear();
        Said.Visibility = Visibility.Hidden;
        Controls.Visibility = Failure.Visibility = Cover.Visibility = CoverNote.Visibility = Opening.Visibility = Visibility.Collapsed;
        Poster.Source = CoverArt.Source = null;
        Cursor = null;
    }

    void Wait(bool waiting)
    {
        Waiting.Visibility = waiting ? Visibility.Visible : Visibility.Collapsed;
        Turning.RenderTransform.BeginAnimation(RotateTransform.AngleProperty,
            waiting && Motion.Enabled ? new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1)) { RepeatBehavior = RepeatBehavior.Forever } : null);
    }

    void Film_Opened(object sender, RoutedEventArgs e)
    {
        opened = true;
        patience.Stop();
        Wait(false);
        Opening.Visibility = Visibility.Collapsed;
        double length = Film.NaturalDuration.HasTimeSpan ? Film.NaturalDuration.TimeSpan.TotalSeconds : 0;
        Ready(length, Film.HasVideo, Film.HasAudio);
        Opened?.Invoke(Film.NaturalVideoHeight > 0 ? $"{Film.NaturalVideoHeight}p" : length > 0 ? MediaChannels.Clock(length) : "");
        if (length > 0 && start > TimeSpan.Zero && start.TotalSeconds < length) JumpTo(start.TotalSeconds);
        if (suspended) Film.Pause();
        else SetPlaying(resume);
    }

    /// <summary>Lays the controls out for what the file has: a button that does nothing is worse than none.</summary>
    internal void Ready(double length, bool picture, bool sound)
    {
        opened = true;
        following = true;
        Seek.Value = 0;
        Seek.Maximum = length;
        following = false;
        Capsule.Visibility = length > 0 ? Visibility.Visible : Visibility.Hidden;
        Total.Text = MediaChannels.Clock(length);
        MuteButton.Visibility = sound ? Visibility.Visible : Visibility.Collapsed;
        FullButton.Visibility = picture ? Visibility.Visible : Visibility.Collapsed;
        fixedControls = !picture;
        Cover.Visibility = picture ? Visibility.Collapsed : Visibility.Visible;
        bool expected = Film.Source is { IsFile: true } file && MainWindow.IsVideoExtension(file.LocalPath);
        CoverNote.Visibility = !picture && expected ? Visibility.Visible : Visibility.Collapsed;
        CoverShape.SetResourceReference(Path.DataProperty, expected ? "VideoMaterialIcon" : "MusicNoteIcon");
        Controls.Visibility = Visibility.Visible;
        shown = false;
        Arrange();
        PlaceMarks();
        Show(true);
    }

    void Film_Ended(object sender, RoutedEventArgs e)
    {
        SetPlaying(false);
        JumpTo(0);
        ended = true;
        ShowPlay();
    }

    void Film_Failed(object? sender, ExceptionRoutedEventArgs e) => Fail(e.ErrorException.Message);

    internal void Fail(string detail)
    {
        Close();
        FailureDetail.ToolTip = detail;
        Failure.Visibility = Visibility.Visible;
        if (IsKeyboardFocusWithin) OutsideButton.Focus();
    }

    void SetPlaying(bool value)
    {
        playing = resume = value;
        if (value)
        {
            still = false;
            ended = false;
            Film.Play();
            clock.Start();
        }
        else
        {
            Film.Pause();
            clock.Stop();
        }
        ShowPlay();
        Show(true);
    }

    static void Label(Button button, string icon, UiString text)
    {
        button.SetResourceReference(ContentProperty, icon);
        button.SetResourceReference(ToolTipProperty, "Ui." + text.Key);
        button.SetResourceReference(AutomationProperties.NameProperty, "Ui." + text.Key);
    }

    void ShowPlay()
    {
        if (playing) Label(PlayButton, "PauseMaterialIcon", UiStrings.Pause);
        else if (ended) Label(PlayButton, "ReplayMaterialIcon", UiStrings.VideoReplay);
        else Label(PlayButton, "PlayMaterialIcon", UiStrings.Play);
    }

    void ShowSound()
    {
        if (Film.IsMuted) Label(MuteButton, "VolumeMuteMaterialIcon", UiStrings.Unmute);
        else Label(MuteButton, "VolumeMaterialIcon", UiStrings.Mute);
    }

    /// <summary>What the button of the corner offers. Whoever holds the player decides how it grows.</summary>
    internal bool FullScreen
    {
        get => full;
        set
        {
            full = value;
            Label(FullButton, full ? "FullscreenExitMaterialIcon" : "FullscreenMaterialIcon", full ? UiStrings.VideoLeaveFullScreen : UiStrings.VideoFullScreen);
        }
    }

    // A pointer that stays still is not using them, even over a button: it is where it was left after pressing play.
    // With a screen reader, or when the keyboard went inside, nothing goes away.
    bool CanRest => playing && !dragging && !fixedControls && !(keyboardInside && Controls.IsKeyboardFocusWithin) && !ScreenReader.Running;

    /// <summary>The controls and the dark layer come and go together, without moving from their place.</summary>
    internal void Show(bool visible)
    {
        if (!opened) return;
        rest.Stop();
        if (visible && playing && !fixedControls) rest.Start();
        if (visible == shown) return;
        shown = visible;
        Controls.IsHitTestVisible = visible;
        Cursor = visible ? null : Cursors.None;
        if (!visible) Said.Visibility = Visibility.Hidden;
        Fade(Controls, visible ? 1 : 0);
        Fade(Dim, visible && !fixedControls ? Dimmed : 0);
        Fade(Trace, visible || Seek.Maximum <= 0 ? 0 : 1);
        if (!visible) return;
        foreach (var button in Middle.Children.OfType<Button>()) IconBend.Appear(button);

        static void Fade(UIElement element, double to) => element.BeginAnimation(OpacityProperty,
            new DoubleAnimation(to, Motion.Level == MotionLevel.None ? TimeSpan.Zero : FadeTime));
    }

    void Arrange()
    {
        double width = ActualWidth;
        if (width <= 0) return;
        Root.Clip = new RectangleGeometry(new Rect(RenderSize), full ? 0 : 14, full ? 0 : 14);
        bool wide = width >= 560;
        double scale = wide ? 1 : 0.72;
        foreach (var (button, size, room) in new[] { (BackButton, 50d, 12d), (PlayButton, 72d, 17d), (ForwardButton, 50d, 12d) })
        {
            button.Width = button.Height = size * scale;
            button.Padding = new Thickness(room * scale);
        }
        PlayButton.Margin = new Thickness(34 * scale, 0, 34 * scale, 0);
        BackButton.Visibility = ForwardButton.Visibility = width >= 360 ? Visibility.Visible : Visibility.Collapsed;
        double low = wide ? 44 : 36;
        Below.Height = low;
        foreach (var button in new[] { MuteButton, FullButton })
        {
            button.Width = low;
            button.Padding = new Thickness(low / 4);
        }
        // A cover stays above the controls instead of behind them.
        double above = Math.Max(0, ActualHeight - low - 14), middle = above / 2 - 36 * scale - 40;
        CoverArt.MaxHeight = Math.Max(0, middle);
        CoverIcon.Visibility = CoverArt.Source is null && middle >= 48 ? Visibility.Visible : Visibility.Collapsed;
        CoverIcon.Width = CoverIcon.Height = Math.Clamp(middle - 30, 24, 96);
        Cover.Padding = new Thickness(20, 20, 20, 0);
        ShowTrace();
    }

    void Follow()
    {
        // A jump takes an instant to arrive; until then the video still says where it was.
        if (dragging || Environment.TickCount64 - askedAt < 250) return;
        following = true;
        Seek.Value = Film.Position.TotalSeconds;
        following = false;
    }

    void JumpTo(double seconds)
    {
        if (ended)
        {
            ended = false;
            ShowPlay();
        }
        Seek.Value = Math.Clamp(seconds, 0, Seek.Maximum);
    }

    void JumpBy(double seconds) => JumpTo(Seek.Value + seconds);

    void Seek_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        Elapsed.Text = MediaChannels.Clock(e.NewValue);
        ShowTrace();
        if (following) return;
        askedAt = Environment.TickCount64;
        Film.Position = TimeSpan.FromSeconds(e.NewValue);
    }

    void ShowTrace() => TraceDone.Width = Seek.Maximum > 0 ? Math.Max(0, ActualWidth - Trace.Margin.Left - Trace.Margin.Right) * Seek.Value / Seek.Maximum : 0;

    double At(double seconds) => ThumbHalf + Math.Max(0, Marks.ActualWidth - ThumbHalf * 2) * (Seek.Maximum > 0 ? Math.Clamp(seconds / Seek.Maximum, 0, 1) : 0);
    double SecondsAt(double x) => Seek.Maximum * Math.Clamp((x - ThumbHalf) / Math.Max(1, Marks.ActualWidth - ThumbHalf * 2), 0, 1);

    void Marks_Resized(object sender, SizeChangedEventArgs e) => PlaceMarks();

    void PlaceMarks()
    {
        Marks.Children.Clear();
        if (Seek.Maximum <= 0) return;
        foreach (var (seconds, _) in moments.Where(m => m.Seconds <= Seek.Maximum))
        {
            var mark = new Rectangle { Width = 4, Height = 12, RadiusX = 2, RadiusY = 2, Fill = Amber };
            Canvas.SetLeft(mark, At(seconds) - 2);
            Canvas.SetTop(mark, Marks.ActualHeight / 2 - 6);
            Marks.Children.Add(mark);
        }
    }

    (double Seconds, string? Said)? MomentAt(double x)
    {
        var near = moments.Where(m => m.Seconds <= Seek.Maximum && Math.Abs(At(m.Seconds) - x) <= Near).OrderBy(m => Math.Abs(At(m.Seconds) - x)).ToArray();
        return near.Length > 0 ? near[0] : null;
    }

    void ShowSaid((double Seconds, string? Said)? moment)
    {
        if (moment is not { } found)
        {
            Said.Visibility = Visibility.Hidden;
            return;
        }
        SaidText.Text = MediaChannels.Clock(found.Seconds) + (string.IsNullOrWhiteSpace(found.Said) ? "" : $"  «{found.Said}»");
        Said.Measure(new Size(double.PositiveInfinity, Said.Height));
        double middle = Marks.TranslatePoint(new Point(At(found.Seconds), 0), Controls).X, width = Said.DesiredSize.Width;
        Said.Margin = new Thickness(Math.Clamp(middle - width / 2, 14, Math.Max(14, ActualWidth - 14 - width)), 0, 0, Below.Margin.Bottom + Below.Height + 10);
        Said.Visibility = Visibility.Visible;
    }

    /// <summary>Goes to the moment before or after, round the ends like the search inside a document.</summary>
    internal void StepMoment(int by)
    {
        var inside = moments.Where(m => m.Seconds <= Seek.Maximum).ToArray();
        if (!opened || inside.Length == 0) return;
        int next = by > 0 ? Array.FindIndex(inside, m => m.Seconds > Seek.Value + 0.5) : Array.FindLastIndex(inside, m => m.Seconds < Seek.Value - 1.5);
        var moment = inside[next >= 0 ? next : by > 0 ? 0 : inside.Length - 1];
        JumpTo(moment.Seconds);
        Show(true);
        ShowSaid(moment);
    }

    void Capsule_Down(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        dragging = Capsule.CaptureMouse();
        double x = e.GetPosition(Marks).X;
        JumpTo(MomentAt(x)?.Seconds ?? SecondsAt(x));
    }

    void Capsule_Moved(object sender, MouseEventArgs e)
    {
        double x = e.GetPosition(Marks).X;
        ShowSaid(MomentAt(x));
        // The frame of the video changes with the hand.
        if (dragging && MomentAt(x) is null) JumpTo(SecondsAt(x));
    }

    void Capsule_Up(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Capsule.ReleaseMouseCapture();
        Show(true);
    }

    void Capsule_Lost(object sender, MouseEventArgs e) => dragging = false;
    void Capsule_Left(object sender, MouseEventArgs e) { if (!dragging) ShowSaid(null); }

    void Play_Click(object sender, RoutedEventArgs e) => Toggle();
    void Toggle()
    {
        SetPlaying(!playing);
        IconBend.Tap(PlayButton);
    }
    void Back_Click(object sender, RoutedEventArgs e) { JumpBy(-10); Show(true); IconBend.Tap(BackButton); }
    void Forward_Click(object sender, RoutedEventArgs e) { JumpBy(10); Show(true); IconBend.Tap(ForwardButton); }
    void Mute_Click(object sender, RoutedEventArgs e) { Film.IsMuted = !Film.IsMuted; ShowSound(); Show(true); }
    void Full_Click(object sender, RoutedEventArgs e) => FullScreenRequested?.Invoke();
    void Outside_Click(object sender, RoutedEventArgs e) => OutsideRequested?.Invoke();

    void Stage_Moved(object sender, MouseEventArgs e)
    {
        // WPF also says the mouse moved when what is under it changes.
        var at = e.GetPosition(this);
        if (pointer == at) return;
        pointer = at;
        Show(true);
    }

    void Stage_Clicked(object sender, MouseButtonEventArgs e)
    {
        if (!opened) return;
        Focus();
        Toggle();
    }

    /// <summary>The keys of the player, wherever the focus is inside the preview.</summary>
    internal bool Press(Key key, ModifierKeys modifiers, object? on)
    {
        if (!opened) return false;
        if (key == Key.F3 && modifiers is ModifierKeys.None or ModifierKeys.Shift)
        {
            StepMoment(modifiers == ModifierKeys.Shift ? -1 : 1);
            return true;
        }
        if (modifiers != ModifierKeys.None) return false;
        switch (key)
        {
            // On a button, the space presses it.
            case Key.Space when on is not System.Windows.Controls.Primitives.ButtonBase:
            case Key.K: SetPlaying(!playing); break;
            case Key.Left: JumpBy(-5); break;
            case Key.Right: JumpBy(5); break;
            case Key.J: JumpBy(-10); break;
            case Key.L: JumpBy(10); break;
            case Key.M when MuteButton.Visibility == Visibility.Visible: Film.IsMuted = !Film.IsMuted; ShowSound(); break;
            case Key.F when FullButton.Visibility == Visibility.Visible: FullScreenRequested?.Invoke(); break;
            default: Show(true); return false;
        }
        Show(true);
        return true;
    }
}
