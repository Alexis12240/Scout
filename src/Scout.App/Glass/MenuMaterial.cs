using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Scout.Glass;

/// <summary>
/// What every right-click menu and every hint of Scout share when they open. They live in their own window, so
/// they do not inherit the colors of the launcher: here they take those of whatever they were opened from.
/// </summary>
internal static class MenuMaterial
{
    /// <summary>The first hint waits this long; with one already open, the next comes at once.</summary>
    internal const int HintDelay = 500;
    /// <summary>Menus are short: a taller band would take most of their first row.</summary>
    const double Edge = 16;
    static bool attached;

    internal static void Attach()
    {
        if (attached)
            return;
        attached = true;
        ToolTipService.InitialShowDelayProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(HintDelay));
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler((sender, _) =>
        {
            var menu = (ContextMenu)sender;
            ScrollEdge.SetSize(menu, Edge);
            Dress(menu, menu.PlacementTarget);
            // The rows learned what they can do before knowing which field the menu was opened from.
            CommandManager.InvalidateRequerySuggested();
        }));
        EventManager.RegisterClassHandler(typeof(ToolTip), ToolTip.OpenedEvent, new RoutedEventHandler((sender, _) =>
            Dress((ToolTip)sender, ((ToolTip)sender).PlacementTarget)));
    }

    internal static void Dress(Control popup, UIElement? target)
    {
        var glass = ThemePalette.Glass;
        bool onGlass = target is FrameworkElement owner && glass.Contains("MenuBrush") && ReferenceEquals(owner.TryFindResource("MenuBrush"), glass["MenuBrush"]);
        // The same menu can be opened from the launcher and from a window with another theme.
        var merged = popup.Resources.MergedDictionaries;
        if (onGlass && !merged.Contains(glass))
            merged.Add(glass);
        else if (!onGlass)
            merged.Remove(glass);
        TextScale.SetFactor(popup, TextScale.Current);
        Motion.Reveal(popup, menu: true);
    }
}
