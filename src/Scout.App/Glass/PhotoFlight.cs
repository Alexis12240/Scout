using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Scout.Glass;

/// <summary>One photo that goes from one place to another and changes size on the way, drawn over everything else of the panel. Told of another
/// place half way, it turns round from where it is.</summary>
internal sealed class PhotoFlight
{
    /// <summary>The full picture may take a while to be read. After this, whatever there is stays.</summary>
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);

    readonly Canvas sky = new() { IsHitTestVisible = false, ClipToBounds = true };
    readonly Border photo = new();
    readonly double[] now = new double[5];
    readonly SpringRun[] runs;
    Func<(Rect Place, double Corner)?> target = static () => null;
    Func<bool> ready = static () => true;
    Action? landed;
    Spring spring;
    TimeSpan began;

    /// <param name="stage">What it flies over. It is laid across all its rows and columns.</param>
    internal PhotoFlight(Panel stage)
    {
        Panel.SetZIndex(sky, 50);
        if (stage is Grid grid)
        {
            Grid.SetRowSpan(sky, Math.Max(1, grid.RowDefinitions.Count));
            Grid.SetColumnSpan(sky, Math.Max(1, grid.ColumnDefinitions.Count));
        }
        sky.Children.Add(photo);
        sky.Visibility = Visibility.Collapsed;
        stage.Children.Add(sky);
        RenderOptions.SetBitmapScalingMode(photo, BitmapScalingMode.HighQuality);
        runs = [.. Enumerable.Range(0, now.Length).Select(at => new SpringRun(value => { now[at] = value; }, near: 0.4))];
    }

    internal bool Flying { get; private set; }
    internal Rect At => new(now[0], now[1], Math.Max(1, now[2]), Math.Max(1, now[3]));
    /// <summary>The canvas it is measured in.</summary>
    internal UIElement Sky => sky;

    /// <param name="target">Where it goes, asked for on each frame because the panel may still be moving. Null when that place is gone.</param>
    /// <param name="ready">Whether what it turns into is already there, under it.</param>
    /// <param name="landed">Runs once, also when it is cut short.</param>
    internal void Go(ImageSource picture, Rect from, double corner, Spring spring, Func<(Rect Place, double Corner)?> target, Func<bool> ready, Action landed)
    {
        bool turns = Flying;
        Land(stay: turns);
        this.spring = spring; this.target = target; this.ready = ready; this.landed = landed;
        Show(picture);
        if (!turns) (now[0], now[1], now[2], now[3], now[4]) = (from.X, from.Y, from.Width, from.Height, corner);
        Flying = true;
        began = TimeSpan.FromMilliseconds(Environment.TickCount64);
        sky.Visibility = Visibility.Visible;
        Pose();
        CompositionTarget.Rendering += OnFrame;
    }

    /// <summary>A sharper copy of the same photo.</summary>
    internal void Show(ImageSource picture)
    {
        if (photo.Background is ImageBrush { ImageSource: { } shown } && ReferenceEquals(shown, picture)) return;
        photo.Background = new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
    }

    void OnFrame(object? sender, EventArgs e)
    {
        bool late = TimeSpan.FromMilliseconds(Environment.TickCount64) - began > Patience;
        if (late || !sky.IsVisible || target() is not { } there) { Land(); return; }
        double[] to = [there.Place.X, there.Place.Y, there.Place.Width, there.Place.Height, there.Corner];
        for (int i = 0; i < to.Length; i++)
            if (runs[i].Running || Math.Abs(to[i] - now[i]) > 0.4) runs[i].To(to[i], spring, now[i]);
        Pose();
        if (!runs.Any(run => run.Running) && ready()) Land();
    }

    void Pose()
    {
        var at = At;
        Canvas.SetLeft(photo, at.X); Canvas.SetTop(photo, at.Y);
        photo.Width = at.Width; photo.Height = at.Height;
        photo.CornerRadius = new CornerRadius(Math.Max(0, now[4]));
    }

    /// <summary>What it covered is seen again.</summary>
    internal void Land(bool stay = false)
    {
        if (!Flying) return;
        Flying = false;
        CompositionTarget.Rendering -= OnFrame;
        if (!stay)
        {
            foreach (var run in runs) run.Stop();
            sky.Visibility = Visibility.Collapsed;
            photo.Background = null;
        }
        var done = landed; landed = null;
        done?.Invoke();
    }
}
