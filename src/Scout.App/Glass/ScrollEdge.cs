using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Scout.Glass;

/// <summary>
/// Dissolves whatever scrolls as it reaches the edge, so no letter is cut against the glass, and takes it out of focus on the
/// way where the machine can.
/// <c>glass:ScrollEdge.Size</c> is inherited: set on a window it covers every list inside, and any
/// of them can ask for another size, or for none with 0. The mask goes on the content only: the
/// scroll bar keeps its full strength.
/// </summary>
public static class ScrollEdge
{
    /// <summary>Height of the band that dissolves, in DIPs.</summary>
    public static readonly DependencyProperty SizeProperty = DependencyProperty.RegisterAttached(
        "Size", typeof(double), typeof(ScrollEdge),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.Inherits, OnChanged));
    public static double GetSize(DependencyObject o) => (double)o.GetValue(SizeProperty);
    public static void SetSize(DependencyObject o, double value) => o.SetValue(SizeProperty, value);

    /// <summary>The list ends at the top against its own fixed header, where a clean cut reads better.</summary>
    public static readonly DependencyProperty HardTopProperty = DependencyProperty.RegisterAttached(
        "HardTop", typeof(bool), typeof(ScrollEdge),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits, OnChanged));
    public static bool GetHardTop(DependencyObject o) => (bool)o.GetValue(HardTopProperty);
    public static void SetHardTop(DependencyObject o, bool value) => o.SetValue(HardTopProperty, value);

    /// <summary>What the mask of a presenter was built for, so it is only rebuilt when that changes.</summary>
    sealed record Drawn(double Start, double End, double Length, double Size, bool Sideways, Size Whole, Rect Content);
    static readonly DependencyProperty DrawnProperty = DependencyProperty.RegisterAttached("Drawn", typeof(Drawn), typeof(ScrollEdge));

    // How much is hidden, from the very edge (0) to the end of the band (1).
    static readonly (double At, double Veil)[] Curve = [(0, 1), (.25, .86), (.45, .62), (.60, .36), (.75, .14), (1, 0)];

    // Drop-downs are short: a band of 24 would take most of their first row.
    const double DropDownSize = 16;
    /// <summary>Radius of the blur at the very edge, as a part of the band.</summary>
    const double Blur = 0.2;
    const int Steps = 16;

    /// <summary>Null where the lists only dissolve: without a graphics card it would cost more than it gives.</summary>
    internal static PixelShader? Softness { get; set; } = ScrollSoftness.Program.TryGet(out _);

    static ScrollEdge()
    {
        EventManager.RegisterClassHandler(typeof(ScrollViewer), ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((sender, e) =>
        {
            if (ReferenceEquals(sender, e.OriginalSource)) Update((ScrollViewer)sender);
        }), handledEventsToo: true);
        EventManager.RegisterClassHandler(typeof(ListBox), Selector.SelectionChangedEvent, new SelectionChangedEventHandler((sender, e) =>
        {
            // With the button down the row would move away from under the pointer.
            if (ReferenceEquals(sender, e.OriginalSource) && sender is ListBox { SelectedItem: not null } list && GetSize(list) > 0 && Mouse.LeftButton != MouseButtonState.Pressed)
                list.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => ClearSelected(list)));
        }), handledEventsToo: true);
        EventManager.RegisterClassHandler(typeof(ListBoxItem), FrameworkElement.RequestBringIntoViewEvent, new RequestBringIntoViewEventHandler((sender, e) =>
        {
            if (!e.TargetRect.IsEmpty || !ReferenceEquals(sender, e.TargetObject) || sender is not ListBoxItem { IsSelected: true } row
                || ItemsControl.ItemsControlFromItemContainer(row) is not ListBox list || Mouse.LeftButton == MouseButtonState.Pressed
                || SmoothScroll.Find<ScrollViewer>(list) is not { } viewer || WithBand(viewer, row) is not { } room) return;
            e.Handled = true;
            row.BringIntoView(room);
        }));
    }

    /// <summary>The row and the band that it must clear, so the list arrives in one step and not in two.</summary>
    static Rect? WithBand(ScrollViewer viewer, ListBoxItem row)
    {
        double size = SizeOf(viewer);
        if (size <= 0 || viewer.ScrollableHeight <= 0 || row.ActualHeight <= 0 || SmoothScroll.Find<ScrollContentPresenter>(viewer) is not { } content
            || row.ActualHeight > content.ActualHeight - size * 2) return null;
        double head = GetHardTop(viewer) ? 0 : size;
        return new Rect(0, -head, row.ActualWidth, row.ActualHeight + head + size);
    }

    static void OnChanged(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        if (o is ScrollViewer { IsLoaded: true } viewer) Update(viewer);
    }

    static double SizeOf(ScrollViewer viewer)
    {
        double size = GetSize(viewer);
        return viewer.TemplatedParent is ComboBox ? Math.Min(size, DropDownSize) : size;
    }

    static void Update(ScrollViewer viewer)
    {
        if (SmoothScroll.Find<ScrollContentPresenter>(viewer) is not { } content || !ReferenceEquals(content.TemplatedParent, viewer)) return;
        double size = SizeOf(viewer);
        // A strip that only moves sideways, such as the sheet tabs or a field of one line, dissolves at its sides.
        bool sideways = viewer.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled
            || viewer.TemplatedParent is TextBox { AcceptsReturn: false, TextWrapping: TextWrapping.NoWrap };
        double length = sideways ? content.ActualWidth : content.ActualHeight;
        double viewport = sideways ? viewer.ViewportWidth : viewer.ViewportHeight;
        double offset = sideways ? viewer.HorizontalOffset : viewer.VerticalOffset;
        double beyond = (sideways ? viewer.ScrollableWidth : viewer.ScrollableHeight) - offset;
        if (size <= 0 || SystemParameters.HighContrast || ThemePalette.HighContrast || offset + beyond <= 0 || length < size * 3 || viewport <= 0)
        {
            if (content.GetValue(DrawnProperty) is null) return;
            content.ClearValue(DrawnProperty);
            Clear(content);
            return;
        }
        // Lists that scroll by rows count in rows; the band is measured in DIPs.
        double unit = Math.Max(1, length / viewport);
        double start = GetHardTop(viewer) ? 0 : Strength(offset * unit / size), end = Strength(beyond * unit / size);
        // Only what moves up and down goes out of focus. In a field or a strip of tabs it would be the text that is being used.
        var around = sideways || Softness is null ? null : Around(content);
        var drawn = new Drawn(start, end, length, size, sideways, around?.RenderSize ?? default,
            around is null ? default : new Rect(content.TranslatePoint(new Point(), around), content.RenderSize));
        if (Equals(content.GetValue(DrawnProperty), drawn)) return;
        content.SetValue(DrawnProperty, drawn);
        if (around is null)
        {
            Clear(content);
            content.OpacityMask = Mask(drawn);
            return;
        }
        content.ClearValue(UIElement.OpacityMaskProperty);
        if (around.Effect is not ScrollSoftness soft) around.Effect = soft = new ScrollSoftness(Softness!);
        soft.Show(drawn.Whole, drawn.Content, size, start, end, size * Blur);
    }

    /// <summary>What holds the content and its scroll bars. The content cannot carry the effect: with it goes all that is out of
    /// sight, which its own clip only cuts afterwards.</summary>
    static Panel? Around(ScrollContentPresenter content)
    {
        if (VisualTreeHelper.GetParent(content) is not Panel { Effect: null or ScrollSoftness } panel) return null;
        // An effect covers what is drawn: with a background that is the whole of it, whatever the rows leave empty.
        if (panel.Background is null) panel.SetCurrentValue(Panel.BackgroundProperty, Brushes.Transparent);
        return panel;
    }

    static void Clear(ScrollContentPresenter content)
    {
        content.ClearValue(UIElement.OpacityMaskProperty);
        if (VisualTreeHelper.GetParent(content) is Panel { Effect: ScrollSoftness } panel) panel.ClearValue(UIElement.EffectProperty);
    }

    static Brush Mask(Drawn drawn)
    {
        double band = drawn.Size / drawn.Length;
        var stops = new GradientStopCollection();
        foreach (var (at, veil) in Curve) stops.Add(new(Alpha(1 - veil * drawn.Start), at * band));
        foreach (var (at, veil) in Curve.Reverse()) stops.Add(new(Alpha(1 - veil * drawn.End), 1 - at * band));
        // Absolute, because the content reaches past the visible part and a relative brush would stretch with it.
        var mask = new LinearGradientBrush(stops)
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(),
            EndPoint = drawn.Sideways ? new Point(drawn.Length, 0) : new Point(0, drawn.Length)
        };
        mask.Freeze();
        return mask;
    }

    /// <summary>The chosen row is the one that matters: it never stays inside the band.</summary>
    static void ClearSelected(ListBox list)
    {
        if (list.SelectedItem is not { } item || list.ItemContainerGenerator.ContainerFromItem(item) is not FrameworkElement { IsVisible: true } row) return;
        if (SmoothScroll.Find<ScrollViewer>(list) is not { } viewer || SmoothScroll.Find<ScrollContentPresenter>(viewer) is not { } content) return;
        double size = SizeOf(viewer), height = content.ActualHeight;
        if (size <= 0 || viewer.ScrollableHeight <= 0 || viewer.ViewportHeight <= 0 || !content.IsAncestorOf(row)) return;
        double top = row.TransformToAncestor(content).Transform(new Point()).Y, bottom = top + row.ActualHeight;
        // Out of sight it was not the keyboard that brought it here, and a row this tall has no room to clear both ends.
        if (bottom <= 0 || top >= height || row.ActualHeight > height - size * 2) return;
        double head = GetHardTop(viewer) ? 0 : size;
        double move = top < head ? top - head : bottom > height - size ? bottom - (height - size) : 0;
        if (move == 0) return;
        bool byRows = height / viewer.ViewportHeight > 1.5;
        viewer.ScrollToVerticalOffset(viewer.VerticalOffset + (byRows ? Math.Sign(move) : move));
    }

    // Grows with what is already beyond the edge: at the very top there is nothing to hide.
    static double Strength(double value) => Math.Round(Math.Clamp(value, 0, 1) * Steps) / Steps;
    static Color Alpha(double value) => Color.FromArgb((byte)Math.Round(255 * Math.Clamp(value, 0, 1)), 255, 255, 255);
}
