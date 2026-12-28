using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Scout.Core;

namespace Scout.Glass;

/// <summary>
/// The rest of the word in gray, on the same line as what is being typed. Tab and the Right arrow take it;
/// typing on ignores it. It only shows where the arrow has nothing else to do: with the caret at the end.
/// </summary>
sealed class QueryCompletion : StackPanel
{
    readonly TextBox box;
    readonly Func<string, string> rest;
    readonly TextBlock ghost = new() { FontSize = 20, VerticalAlignment = VerticalAlignment.Center };
    readonly Border key = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
    bool queued;

    /// <param name="rest">What continues the text, or nothing.</param>
    public QueryCompletion(TextBox box, Func<string, string> rest)
    {
        this.box = box; this.rest = rest;
        Orientation = Orientation.Horizontal; HorizontalAlignment = HorizontalAlignment.Left; VerticalAlignment = VerticalAlignment.Center;
        IsHitTestVisible = false; Visibility = Visibility.Collapsed;
        ghost.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
        ghost.SetResourceReference(TextBlock.ForegroundProperty, "PlaceholderBrush");
        var arrow = new TextBlock { Text = "Tab", FontSize = 12 };
        arrow.SetResourceReference(TextBlock.ForegroundProperty, "PlaceholderBrush");
        key.Child = arrow; key.SetResourceReference(StyleProperty, "KeyChip");
        Children.Add(ghost); Children.Add(key);
        box.TextChanged += (_, _) => Queue();
        box.SelectionChanged += (_, _) => Queue();
        box.IsKeyboardFocusedChanged += (_, _) => Queue();
        box.PreviewKeyDown += (_, e) => { if (e.Key == Key.Right && Keyboard.Modifiers == ModifierKeys.None && Take()) e.Handled = true; };
    }

    /// <summary>What Tab or the arrow would write now.</summary>
    public string Offered => Visibility == Visibility.Visible ? ghost.Text : "";

    /// <summary>More names arrived. What is already offered stays: it must not change under the finger.</summary>
    public void Refresh() { if (Offered.Length == 0) Queue(); }

    /// <summary>Writes the rest as if it had been typed, so Ctrl+Z also takes it back.</summary>
    public bool Take()
    {
        string more = Offered;
        if (more.Length == 0 || !AtTheEnd) return false;
        box.SelectedText = more;
        box.Select(box.Text.Length, 0);
        return true;
    }

    bool AtTheEnd => box.SelectionLength == 0 && box.CaretIndex == box.Text.Length;

    // After the change is whole and before it is drawn, so the gray never lags one letter behind.
    void Queue()
    {
        if (queued) return;
        queued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(() => { queued = false; Show(); }));
    }

    void Show()
    {
        string more = AtTheEnd ? rest(box.Text) : "";
        if (more.Length > 0) box.UpdateLayout();
        var caret = more.Length > 0 && box.HorizontalOffset == 0 ? box.GetRectFromCharacterIndex(box.Text.Length) : Rect.Empty;
        if (caret.IsEmpty || Parent is not FrameworkElement line) { Leave(); return; }
        ghost.Text = more;
        Visibility = Visibility.Visible;
        double x = box.TranslatePoint(caret.TopRight, line).X;
        Margin = new Thickness(x, 0, 0, 0);
        Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        // Half a word would say something else.
        if (DesiredSize.Width > line.ActualWidth) { Leave(); return; }
        AutomationProperties.SetHelpText(box, UiText.Get(UiStrings.SearchCompletion, box.Text + more));
    }

    void Leave()
    {
        if (Visibility != Visibility.Visible) return;
        Visibility = Visibility.Collapsed; ghost.Text = "";
        box.ClearValue(AutomationProperties.HelpTextProperty);
    }
}
