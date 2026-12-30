using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Scout.Core;
namespace Scout;

/// <summary>What a result is, when there is nothing of it to preview: its icon, its name, its details and what can be done with it.</summary>
internal static class ResultSheet
{
    internal static FrameworkElement Build(ImageSource? icon, string title, string kind, string about, IEnumerable<(UiString Label, string Value)> details, Action open, Action? reveal, Action close)
    {
        var panel = new StackPanel { Margin = new Thickness(16) };
        var back = new Button { Content = ButtonContent.WithKey(UiText.Get(UiStrings.WindowBack), "Esc"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, 0, 0, 0) };
        back.SetResourceReference(FrameworkElement.StyleProperty, "QuietButton"); System.Windows.Automation.AutomationProperties.SetName(back, UiText.Get(UiStrings.WindowBack)); back.Click += (_, _) => close();
        var picture = new Image { Source = icon, Width = 48, Height = 48, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Top };
        var name = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = {
            new TextBlock { Text = title, FontSize = 20, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap },
            new TextBlock { Text = kind, FontSize = 12.5, Margin = new Thickness(0, 2, 0, 0) }.UseTheme(TextBlock.ForegroundProperty, "Muted") } };
        DockPanel.SetDock(back, Dock.Right); DockPanel.SetDock(picture, Dock.Left);
        panel.Children.Add(new DockPanel { Children = { back, picture, name } });
        if (!string.IsNullOrWhiteSpace(about)) panel.Children.Add(new TextBlock { Text = about, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 16, 0, 0) });

        var actions = new WrapPanel { Margin = new Thickness(0, 20, 0, 0) }; panel.Children.Add(actions);
        void Add(UiString label, string style, Action run)
        {
            var button = new Button { Content = UiText.Get(label), Margin = new Thickness(0, 0, 8, 8) }; button.SetResourceReference(FrameworkElement.StyleProperty, style); button.Click += (_, _) => run(); actions.Children.Add(button);
        }
        Add(UiStrings.ActionOpen, "PrimaryButton", open);
        if (reveal is not null) Add(UiStrings.ShowLocation, "SecondaryButton", reveal);

        var rows = new StackPanel();
        foreach (var (label, value) in details)
        {
            if (string.IsNullOrWhiteSpace(value)) continue;
            rows.Children.Add(new TextBlock { Text = UiText.Get(label), FontSize = 12.5, Margin = new Thickness(0, rows.Children.Count == 0 ? 0 : 12, 0, 2) }.UseTheme(TextBlock.ForegroundProperty, "Muted"));
            var text = new TextBox { Text = value, IsReadOnly = true, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Background = Brushes.Transparent, Padding = new Thickness(0), BorderThickness = new Thickness(0), MinHeight = 0, Margin = new Thickness(-2, 0, 0, 0) };
            System.Windows.Automation.AutomationProperties.SetName(text, UiText.Get(label)); rows.Children.Add(text);
        }
        if (rows.Children.Count > 0) panel.Children.Add(new Border { CornerRadius = new CornerRadius(13), Padding = new Thickness(16, 14, 16, 16), Margin = new Thickness(0, 12, 0, 0), Child = rows }.UseTheme(Border.BackgroundProperty, "GlassControlFill"));
        return PageCard.Page(panel);
    }
}
