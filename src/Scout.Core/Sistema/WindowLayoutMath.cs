namespace Scout.Core;

public readonly record struct WindowWorkRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

public readonly record struct WindowSnapPlacement(int X, int Y, int Width, int Height);

/// <summary>Computes target rectangles inside a monitor work area without Windows API dependencies.</summary>
public static class WindowLayoutMath
{
    /// <summary>The same window in another screen: in the same part of it, and smaller when it does not fit.</summary>
    public static WindowSnapPlacement ComputeMove(WindowWorkRect window, WindowWorkRect from, WindowWorkRect to)
    {
        int width = Math.Min(window.Width, to.Width), height = Math.Min(window.Height, to.Height);
        return new(to.Left + Along(window.Left - from.Left, from.Width - window.Width, to.Width - width), to.Top + Along(window.Top - from.Top, from.Height - window.Height, to.Height - height), width, height);

        static int Along(int at, int free, int room) => free <= 0 ? 0 : (int)Math.Round(Math.Clamp((double)at / free, 0, 1) * room);
    }

    public static WindowSnapPlacement ComputeHalfSnap(WindowWorkRect workArea, bool left)
    {
        if (workArea.Right <= workArea.Left)
        {
            throw new ArgumentOutOfRangeException(nameof(workArea), "Work area width must be positive.");
        }
        if (workArea.Bottom <= workArea.Top)
        {
            throw new ArgumentOutOfRangeException(nameof(workArea), "Work area height must be positive.");
        }

        int totalWidth = workArea.Right - workArea.Left;
        int totalHeight = workArea.Bottom - workArea.Top;
        int leftWidth = totalWidth / 2;
        if (left)
        {
            return new WindowSnapPlacement(workArea.Left, workArea.Top, leftWidth, totalHeight);
        }

        int rightWidth = totalWidth - leftWidth;
        return new WindowSnapPlacement(workArea.Left + leftWidth, workArea.Top, rightWidth, totalHeight);
    }
}
