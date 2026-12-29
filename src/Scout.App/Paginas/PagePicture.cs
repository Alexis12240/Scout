using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scout.Glass;

namespace Scout;

/// <summary>What a page looked like for a moment, and the same so small that it is only its colours. It never leaves the memory.</summary>
sealed record PagePhoto(BitmapSource Page, BitmapSource Haze)
{
    /// <summary>Large enough to tell where each thing is, too small to read it.</summary>
    const int HazeWidth = 40;

    internal static PagePhoto Read(byte[] file)
    {
        return new(Decode(0), Decode(HazeWidth));

        BitmapSource Decode(int width)
        {
            var picture = new BitmapImage();
            picture.BeginInit();
            picture.CacheOption = BitmapCacheOption.OnLoad;
            if (width > 0) picture.DecodePixelWidth = width;
            picture.StreamSource = new MemoryStream(file);
            picture.EndInit();
            picture.Freeze();
            return picture;
        }
    }
}

/// <summary>Takes the place of the page while its glass changes size. Nothing in it is stretched: the page keeps the size it had,
/// what the glass uncovers is a haze of its colours, and the page as it is in its new size comes in over both.</summary>
sealed class PagePicture : FrameworkElement
{
    const double HazeSeconds = 0.08, ComesSeconds = 0.12, LeavesSeconds = 0.2;
    /// <summary>A page that takes longer than the movement stops being seen in its old size.</summary>
    const double OldLasts = 0.35;
    /// <summary>The one Windows gives to the window of the page.</summary>
    const double Corner = 8;

    IslandFrameClock clock;
    PagePhoto? before, after;
    double haze, comes, since;
    bool ticking;

    internal PagePicture()
    {
        IsHitTestVisible = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
    }

    /// <summary>The new one is all that is seen.</summary>
    internal bool Settled => after is not null && comes >= 1;
    /// <summary>Nothing is kept of the page.</summary>
    internal bool Clean => before is null && after is null;
    internal bool Coming => after is not null;
    internal event Action? Arrived;

    internal void Begin(PagePhoto photo)
    {
        before = photo;
        after = null;
        haze = comes = since = 0;
        Tick();
    }

    /// <summary>In its new size. If it changes size again on the way, this one goes over what is seen.</summary>
    internal void Come(PagePhoto photo)
    {
        if (after is not null) { before = after; since = 0; }
        after = photo;
        comes = 0;
        Tick();
    }

    internal void Clear()
    {
        before = after = null;
        Stop();
        InvalidateVisual();
    }

    void Tick()
    {
        InvalidateVisual();
        if (ticking) return;
        ticking = true;
        clock.Reset();
        CompositionTarget.Rendering += OnFrame;
    }

    void Stop()
    {
        if (!ticking) return;
        ticking = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    void OnFrame(object? sender, EventArgs e)
    {
        double dt = clock.Advance(e);
        if (dt <= 0) return;
        since += dt;
        haze = Math.Min(1, haze + dt / HazeSeconds);
        if (after is not null) comes = Math.Min(1, comes + dt / ComesSeconds);
        InvalidateVisual();
        if (!Settled) return;
        Stop();
        Arrived?.Invoke();
    }

    protected override void OnRender(DrawingContext to)
    {
        double width = ActualWidth, height = ActualHeight;
        if (before is null || width < 1 || height < 1) return;
        var whole = new Rect(0, 0, width, height);
        to.PushClip(new RectangleGeometry(whole, Corner, Corner));
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX, old = Math.Clamp(1 - (since - OldLasts) / LeavesSeconds, 0, 1);
        Draw(before.Haze, whole, haze);
        if (comes < 1) Draw(before.Page, Own(before.Page), old);
        if (after is not null)
        {
            Draw(after.Haze, whole, comes);
            Draw(after.Page, Own(after.Page), comes);
        }
        to.Pop();

        Rect Own(BitmapSource page) => new(0, 0, page.PixelWidth / scale, page.PixelHeight / scale);
        void Draw(ImageSource page, Rect at, double strength)
        {
            if (strength <= 0) return;
            if (strength < 1) to.PushOpacity(strength);
            to.DrawImage(page, at);
            if (strength < 1) to.Pop();
        }
    }
}
