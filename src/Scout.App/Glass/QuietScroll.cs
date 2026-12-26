using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace Scout.Glass;

/// <summary>
/// Scroll bars are seen only while they are used: here they learn that their list is moving, and that it stopped.
/// Everything else, such as growing under the pointer, is in the style of the bar, which looks at its Tag.
/// </summary>
internal static class QuietScroll
{
    /// <summary>What the style of the bar waits for in its Tag.</summary>
    internal const string Moving = "Moving";
    static readonly TimeSpan Rest = TimeSpan.FromSeconds(1);
    static readonly DependencyProperty TimerProperty = DependencyProperty.RegisterAttached("Timer", typeof(DispatcherTimer), typeof(QuietScroll));
    static bool attached;

    internal static void Attach()
    {
        if (attached)
            return;
        attached = true;
        EventManager.RegisterClassHandler(typeof(ScrollViewer), ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((sender, e) =>
        {
            // The event bubbles: a list inside a page must not wake the bar of the page.
            if (!ReferenceEquals(sender, e.OriginalSource) || sender is not ScrollViewer viewer)
                return;
            if (e.VerticalChange != 0)
                Wake(viewer, "PART_VerticalScrollBar");
            if (e.HorizontalChange != 0)
                Wake(viewer, "PART_HorizontalScrollBar");
        }), handledEventsToo: true);
    }

    static void Wake(ScrollViewer viewer, string part)
    {
        if (viewer.Template?.FindName(part, viewer) is not ScrollBar { IsVisible: true } bar)
            return;
        if (bar.GetValue(TimerProperty) is not DispatcherTimer timer)
        {
            timer = new DispatcherTimer(DispatcherPriority.Background, bar.Dispatcher) { Interval = Rest };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                bar.ClearValue(FrameworkElement.TagProperty);
            };
            bar.SetValue(TimerProperty, timer);
        }
        bar.Tag = Moving;
        timer.Stop();
        timer.Start();
    }
}
