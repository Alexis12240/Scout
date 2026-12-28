using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Scout.Core;

namespace Scout.Glass;

/// <summary>Moving along the song from its own line. The island keeps its size: the line gets thicker, its end shows
/// a knob, and the time takes the place of the artist while it is in use.</summary>
public partial class NowPlayingBar
{
    const double RailAtRest = 3.0, RailInUse = 5.0;
    static readonly TimeSpan SeekStep = TimeSpan.FromSeconds(.5);

    // A held arrow key asks many times; the application is told once, when it stops.
    readonly DispatcherTimer seekSoon = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
    string artistShown = "";
    bool seeking, showingSeek;
    double wanted;

    /// <summary>The application said no, or did not answer.</summary>
    internal event Action? SeekRefused;

    /// <summary>Who moves the song. The checks answer here in place of Windows.</summary>
    internal Func<TimeSpan, Task<bool>>? MoveSong { get; set; }

    /// <summary>Live radio has no line, and some applications do not let the song be moved.</summary>
    bool CanSeek => track.CanSeek && line.Visible;
    internal bool LetsSeek => CanSeek;
    bool SeekShown => CanSeek && (seeking || SeekZone.IsMouseOver || SeekZone.IsKeyboardFocused);

    void PrepareSeek()
    {
        SeekZone.MouseEnter += (_, _) => ShowLine();
        SeekZone.MouseLeave += (_, _) => ShowLine();
        SeekZone.IsKeyboardFocusedChanged += (_, _) => ShowLine();
        SeekZone.PreviewMouseLeftButtonDown += (_, e) =>
        {
            // The keyboard stays where it was, usually in the search.
            e.Handled = true;
            if (!CanSeek || !SeekZone.CaptureMouse()) return;
            seekSoon.Stop();
            seeking = true;
            Aim(e);
        };
        SeekZone.PreviewMouseMove += (_, e) => { if (seeking && SeekZone.IsMouseCaptured) Aim(e); };
        SeekZone.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (!seeking || !SeekZone.IsMouseCaptured) return;
            e.Handled = true;
            Aim(e);
            Land();
            SeekZone.ReleaseMouseCapture();
        };
        // Interrupted half way, the song stays where it was.
        SeekZone.LostMouseCapture += (_, _) => { if (seeking) { seeking = false; ShowLine(); } };
        SeekZone.ValueChanged += (_, e) =>
        {
            // From the keyboard or a screen reader; what the clock writes is not a wish.
            if (showingSeek || SeekZone.IsMouseCaptured || !CanSeek) return;
            wanted = Math.Clamp(e.NewValue / line.Duration.TotalSeconds, 0, 1);
            seeking = true;
            seekSoon.Stop();
            seekSoon.Start();
            ShowLine();
        };
        seekSoon.Tick += (_, _) => { seekSoon.Stop(); if (seeking) Land(); };
        Unloaded += (_, _) => { seekSoon.Stop(); seeking = false; };
    }

    void Aim(MouseEventArgs e)
    {
        wanted = Math.Clamp(e.GetPosition(Track).X / LineWidth, 0, 1);
        ShowLine();
    }

    void Land()
    {
        seeking = false;
        if (CanSeek) Seek(wanted * line.Duration).Observe("island-seek");
        else ShowLine();
    }

    /// <summary>The line goes there at once, and comes back if the application refuses.</summary>
    internal async Task<bool> Seek(TimeSpan to)
    {
        if (!CanSeek) return false;
        var song = track;
        var before = line;
        to = to < TimeSpan.Zero ? TimeSpan.Zero : to > line.Duration ? line.Duration : to;
        var asked = line = new(to, line.Duration, Environment.TickCount64, line.Rate);
        ShowLine();
        var service = mediaService;
        bool moved = MoveSong is { } move ? await move(to) : service is not null && await Task.Run(() => service.TrySeekAsync(to));
        if (moved) return true;
        // Something newer may already be in its place.
        if (line == asked && SameSong(song, track)) { line = before; ShowLine(); }
        SeekRefused?.Invoke();
        return false;
    }

    /// <summary>Forwards or backwards from where it is.</summary>
    internal Task<bool> SeekBy(TimeSpan step) => Seek(line.At(Environment.TickCount64) * line.Duration + step);

    static bool SameSong(NowPlayingSnapshot a, NowPlayingSnapshot b) => a.Title == b.Title && a.Artist == b.Artist && a.SourceAppId == b.SourceAppId;

    /// <summary>A finger still on the line of the last song must not move the new one.</summary>
    void FollowSeek(NowPlayingSnapshot before, NowPlayingSnapshot next)
    {
        if (seeking && (!next.CanSeek || !SameSong(before, next)))
        {
            seeking = false;
            seekSoon.Stop();
            if (SeekZone.IsMouseCaptured) SeekZone.ReleaseMouseCapture();
        }
    }

    void ShowSeek(double at)
    {
        bool can = CanSeek, shown = SeekShown;
        double x = LineWidth * at;
        Elapsed.Width = x;
        Knob.Margin = new Thickness(x - Knob.Width / 2, 0, 0, 0);
        Track.IsHitTestVisible = SeekZone.IsEnabled = can;
        showingSeek = true;
        SeekZone.Maximum = Math.Max(1, line.Duration.TotalSeconds);
        SeekZone.Value = at * line.Duration.TotalSeconds;
        showingSeek = false;
        ArtistText.Text = shown ? UiText.Get(UiStrings.NowPlayingTimeOf, WidgetMath.FormatMediaTime(at * line.Duration), WidgetMath.FormatMediaTime(line.Duration)) : artistShown;
        ArtistText.Opacity = shown ? 1.0 : 0.74;
        if (shown == railInUse) return;
        railInUse = shown;
        double height = shown ? RailInUse : RailAtRest;
        if (Motion.Enabled) Rail.BeginAnimation(HeightProperty, Motion.To(height, Spring.Shape));
        else { Rail.BeginAnimation(HeightProperty, null); Rail.Height = height; }
        Knob.BeginAnimation(OpacityProperty, Motion.Fade(shown ? 1 : 0));
    }

    bool railInUse;
}
