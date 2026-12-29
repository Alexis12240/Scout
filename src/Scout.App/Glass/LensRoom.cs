using System;
using System.Windows;
using System.Windows.Controls;

namespace Scout.Glass;

/// <summary>Gives a lens a little more room than its glass has, in few sizes. WPF asks the graphics card for a surface of the size of the
/// lens in every frame and gives it back afterwards. A glass that grows was never twice the same size, so none could be used again and the
/// card had to make a new one each time: hundreds of megabytes in each opening of a page, although no more than a few are in use.</summary>
internal sealed class LensRoom : Panel
{
    const double Small = 64.0, Large = 128.0;

    /// <summary>Size of the glass, each time it takes its place.</summary>
    internal event Action<Size>? Fitted;

    internal static Size Room(Size glass) => new(Side(glass.Width), Side(glass.Height));

    static double Side(double length)
    {
        double step = length <= 2 * Large ? Small : Large;
        return Math.Max(Small, Math.Ceiling(length / step) * step);
    }

    protected override Size MeasureOverride(Size available)
    {
        foreach (UIElement lens in InternalChildren)
            lens.Measure(available);
        return new();
    }

    protected override Size ArrangeOverride(Size glass)
    {
        Fitted?.Invoke(glass);
        var room = new Rect(Room(glass));
        foreach (UIElement lens in InternalChildren)
            lens.Arrange(room);
        return glass;
    }
}
