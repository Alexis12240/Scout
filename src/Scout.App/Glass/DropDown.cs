using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Scout.Glass;

/// <summary>The list of a drop-down is one more menu of Scout: it grows out of its button and goes back into it. WPF takes its
/// window away as soon as it is closed, so here the window waits until the list has folded.</summary>
internal sealed class DropDown
{
    static readonly DependencyProperty InstanceProperty = DependencyProperty.RegisterAttached("Instance", typeof(DropDown), typeof(DropDown));
    static readonly DependencyProperty OpenProperty = DependencyProperty.RegisterAttached("Open", typeof(bool), typeof(DropDown),
        new PropertyMetadata(false, (d, e) => ((DropDown?)d.GetValue(InstanceProperty))?.Changed((bool)e.NewValue)));

    readonly ComboBox box;
    readonly Popup popup;
    readonly FrameworkElement button, whole;
    readonly Border surface;
    readonly StillFade still;
    LiquidMenuMorph? morph;
    object? before;
    bool folding;

    /// <summary>Every drop-down of Scout, wherever it is.</summary>
    internal static void Attach() =>
        EventManager.RegisterClassHandler(typeof(ComboBox), FrameworkElement.SizeChangedEvent, new SizeChangedEventHandler((sender, e) =>
        {
            var box = (ComboBox)sender;
            if (box.GetValue(InstanceProperty) is null && box.Template?.FindName("PART_Popup", box) is Popup { IsOpen: false, Child: FrameworkElement whole } popup
                && box.Template.FindName("DropSurface", box) is Border surface && box.Template.FindName("DropToggle", box) is FrameworkElement button)
                _ = new DropDown(box, popup, button, whole, surface);
        }));

    DropDown(ComboBox box, Popup popup, FrameworkElement button, FrameworkElement whole, Border surface)
    {
        (this.box, this.popup, this.button, this.whole, this.surface) = (box, popup, button, whole, surface);
        still = new StillFade(whole) { Menu = true };
        PerPixelAlpha.Prepare(popup, whole);
        // From here on it is this that opens and closes it, and not the template.
        popup.IsOpen = false;
        popup.Opened += (_, _) =>
        {
            if (PresentationSource.FromVisual(whole) is HwndSource window)
                (Window.GetWindow(box) as MainWindow)?.FollowCapture(window.Handle);
        };
        box.SetValue(InstanceProperty, this);
        box.SetBinding(OpenProperty, new Binding(nameof(ComboBox.IsDropDownOpen)) { Source = box, Mode = BindingMode.OneWay });
        box.IsVisibleChanged += (_, _) => { if (!box.IsVisible) Gone(); };
    }

    static bool WithKeys => InputManager.Current.MostRecentInputDevice is KeyboardDevice;

    void Changed(bool open)
    {
        if (open)
            Open();
        else
            Close();
    }

    void Open()
    {
        Rest();
        before = box.SelectedItem;
        whole.IsHitTestVisible = true;
        popup.IsOpen = true;
        morph = LiquidMenuMorph.Open(surface, button, surface.CornerRadius.TopLeft, WithKeys, surface.Child, Shadow(), keepButton: true);
        if (morph is null)
            still.Come();
    }

    ContactShadow? Shadow()
    {
        if (((Panel)whole).Children[0] is not Control cast)
            return null;
        cast.ApplyTemplate();
        return VisualTreeHelper.GetChildrenCount(cast) > 0 ? VisualTreeHelper.GetChild(cast, 0) as ContactShadow : null;
    }

    void Close()
    {
        if (!popup.IsOpen || folding)
            return;
        whole.IsHitTestVisible = false;
        if (Motion.Level == MotionLevel.None || !box.IsVisible)
        {
            Gone();
            return;
        }
        folding = true;
        // After a choice it does not go back to its button: nobody is looking there any more.
        if (Equals(before, box.SelectedItem) && morph?.Close(Gone, WithKeys) == true)
            return;
        morph?.Release();
        still.Leave(Gone);
    }

    void Gone()
    {
        popup.IsOpen = false;
        Rest();
    }

    /// <summary>The whole list in sight, ready for the next time.</summary>
    void Rest()
    {
        folding = false;
        morph?.Release();
        morph = null;
        still.Stop();
        surface.Visibility = Visibility.Visible;
        foreach (UIElement piece in ((Panel)whole).Children)
            piece.Visibility = Visibility.Visible;
    }
}
