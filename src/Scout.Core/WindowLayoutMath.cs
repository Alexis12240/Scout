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
