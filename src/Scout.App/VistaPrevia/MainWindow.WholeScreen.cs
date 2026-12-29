using System;
using System.Windows;
using System.Windows.Media;
using Scout.Glass;
namespace Scout;

/// <summary>The big preview takes the whole screen, and goes back. The window changes its size once, before the first frame or
/// after the last, and what is inside is laid out once with it: in between only the glass and a picture of its content move.</summary>
public partial class MainWindow
{
    bool screenMoving, screenGrows;
    /// <summary>From 0, the window as it was, to 1, the whole screen.</summary>
    double screenPart, screenSpeed;
    /// <summary>The islands when the window is not the whole screen, in pixels of the screen. Empty: not seen, or not known.</summary>
    Rect smallBar = Rect.Empty, smallPlayer = Rect.Empty, smallPanel = Rect.Empty;
    readonly TranslateTransform barRise = new(), playerRise = new();
    readonly MatrixTransform panelZoom = new();

    void ToggleWholeScreen()
    {
        // Asked for again on the way, it turns round from where it is.
        if (screenMoving) { screenGrows = !screenGrows; return; }
        bool grows = WindowState != WindowState.Maximized;
        if (grows) (smallBar, smallPlayer, smallPanel) = (OnScreen(BarIsland), OnScreen(NowPlayingStrip), OnScreen(ResultsIsland));
        // A page of the web is a window of its own: it cannot change size with the glass. Without its small places there is nowhere to go.
        bool moves = Motion.Enabled && IsVisible && !exiting && leaving == 0 && !islandsTicking && preview is not { IsWindow: true }
            && !smallBar.IsEmpty && !smallPanel.IsEmpty && smallPlayer.IsEmpty != PlayerShown && PanelShown && Fusion.Prepare();
        if (!moves)
        {
            WindowState = grows ? WindowState.Maximized : WindowState.Normal;
            if (IsVisible) { UpdateLayout(); Motion.Reveal(ResultsSurface); }
            return;
        }
        BarGlow.Cancel();
        screenMoving = true;
        screenGrows = grows;
        screenPart = grows ? 0 : 1;
        screenSpeed = 0;
        ownGlass = 0;
        // The islands are told where to be before the window changes: its first frame already has them where they were.
        StartIslandMotion();
        if (grows) WindowState = WindowState.Maximized;
    }

    static Rect OnScreen(FrameworkElement island) => island.IsVisible && PresentationSource.FromVisual(island) is not null
        ? new(island.PointToScreen(new Point()), island.PointToScreen(new Point(island.ActualWidth, island.ActualHeight))) : Rect.Empty;

    void MoveWholeScreen(double dt)
    {
        if (!screenMoving) return;
        double target = screenGrows ? 1 : 0;
        if (dt >= 1) screenPart = target;
        else LiquidSpring.Step(ref screenPart, ref screenSpeed, target, screenGrows ? Spring.Page : Spring.Page.Exit, dt);
        if (dt < 1 && (Math.Abs(screenPart - target) > 0.0008 || Math.Abs(screenSpeed) > 0.02)) return;
        screenPart = target;
        if (!screenGrows) WindowState = WindowState.Normal;
        screenMoving = false;
        Surface.ClearValue(MarginProperty);
        Surface.ClearValue(RenderTransformProperty);
        NowPlayingStrip.ClearValue(RenderTransformProperty);
        ResultsSurface.ClearValue(RenderTransformProperty);
        ResultsSurface.Opacity = 1;
        if (!panelMoving) { ResultsIsland.Clip = null; ResultsIsland.ClipToBounds = true; }
        // Back in its small size its content was laid out again, and it was out of sight.
        if (!screenGrows && IsVisible) { UpdateLayout(); ResultsSurface.BeginAnimation(OpacityProperty, Arriving()); }

        static System.Windows.Media.Animation.DoubleAnimation Arriving()
        {
            var fade = Motion.Fade(1, 0);
            fade.FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop;
            return fade;
        }
    }

    /// <summary>Between its place in the small window and the one it has now.</summary>
    Rect OnTheWay(Rect small, Rect whole)
    {
        if (small.IsEmpty) return whole;
        var from = new Rect(IslandsGrid.PointFromScreen(small.TopLeft), IslandsGrid.PointFromScreen(small.BottomRight));
        double part = Math.Clamp(screenPart, 0, 1);
        double At(double a, double b) => a + (b - a) * part;
        return new(At(from.X, whole.X), At(from.Y, whole.Y), Math.Max(1, At(from.Width, whole.Width)), Math.Max(1, At(from.Height, whole.Height)));
    }

    /// <summary>One frame: the glass is drawn in these places by whoever calls it, and what is on it goes along.</summary>
    void PoseWholeScreen(ref IslandPose bar, ref IslandPose player, ref IslandPose panel)
    {
        var box = OnTheWay(smallBar, bar.Box);
        Surface.Margin = new Thickness(box.X, 0, Math.Max(0, bar.Box.Width - box.Right), 0);
        barRise.Y = box.Y;
        if (!ReferenceEquals(Surface.RenderTransform, barRise)) Surface.RenderTransform = barRise;
        bar = bar with { Box = box };
        if (player.Visible)
        {
            box = OnTheWay(smallPlayer, player.Box);
            playerRise.X = box.X - player.Box.X;
            playerRise.Y = box.Y - player.Box.Y;
            if (!ReferenceEquals(NowPlayingStrip.RenderTransform, playerRise)) NowPlayingStrip.RenderTransform = playerRise;
            player = player with { Box = box };
        }
        if (!panel.Visible || panelMoving) return;
        var rest = panel.Box;
        box = OnTheWay(smallPanel, rest);
        resultsRevealClip.Rect = new Rect(box.X - rest.X, box.Y - rest.Y, box.Width, box.Height);
        resultsRevealClip.RadiusX = resultsRevealClip.RadiusY = panel.Radius;
        if (!ReferenceEquals(ResultsIsland.Clip, resultsRevealClip))
        {
            ResultsIsland.ClipToBounds = false;
            ResultsIsland.Clip = resultsRevealClip;
        }
        // Its middle stays in the middle of the glass, always covering all of it.
        double scale = Math.Max(box.Width / rest.Width, box.Height / rest.Height);
        panelZoom.Matrix = new Matrix(scale, 0, 0, scale, box.X - rest.X + (box.Width - rest.Width * scale) / 2, box.Y - rest.Y);
        if (!ReferenceEquals(ResultsSurface.RenderTransform, panelZoom)) ResultsSurface.RenderTransform = panelZoom;
        ResultsSurface.Opacity = LiquidSpring.Sat((screenPart - 0.05) / 0.4);
        panel = panel with { Box = box };
    }
}
