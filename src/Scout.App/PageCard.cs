using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Scout.Core;
namespace Scout;

/// <summary>The pieces of a page that says how something is: a card with its ring, what happens, why, and the one thing to do at the end.</summary>
internal sealed class PageCard : Border
{
    internal StatusRing Ring { get; } = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
    internal TextBlock Headline { get; } = new() { FontSize = 14.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    internal TextBlock Detail { get; } = new() { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    internal StackPanel Actions { get; } = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

    internal PageCard(params Button[] actions)
    {
        CornerRadius = new CornerRadius(13); Padding = new Thickness(16, 14, 16, 16); SetResourceReference(BackgroundProperty, "GlassControlFill");
        Detail.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        foreach (var action in actions) { action.Margin = new Thickness(12, 0, 0, 0); Actions.Children.Add(action); }
        if (Glass.TextScale.IsLarge) { Actions.HorizontalAlignment = HorizontalAlignment.Right; Actions.Margin = new Thickness(0, 12, 0, 0); }
        DockPanel.SetDock(Actions, Glass.TextScale.IsLarge ? Dock.Bottom : Dock.Right); DockPanel.SetDock(Ring, Dock.Left);
        Child = new DockPanel { Children = { Actions, Ring, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Headline, Detail } } } };
    }

    /// <summary>A headline is read out when it changes, because the page stays where it is.</summary>
    internal void Say(string headline, string detail, double share = -1, bool working = false, bool quiet = false, string symbol = "InfoMaterialIcon")
    {
        Headline.Text = headline; Detail.Text = detail; Detail.Visibility = detail.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Ring.Symbol = symbol; Ring.Fraction = share; Ring.IsActive = working; Ring.IsDimmed = quiet;
        AutomationProperties.SetLiveSetting(Headline, AutomationLiveSetting.Polite);
    }

    /// <summary>Where the words inside a card start, and so do those outside it.</summary>
    internal const double TextLine = 16;
    /// <summary>What a button without fill keeps around its words: it moves back that much to start on the same line.</summary>
    internal const double QuietPadding = 14;

    /// <summary>What only helps to look for a fault: folded, and ready to be selected and copied.</summary>
    internal static Expander Technical(out TextBox text)
    {
        text = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 260, FontSize = 12, Margin = new Thickness(0, 12, 0, 0), Background = System.Windows.Media.Brushes.Transparent, BorderThickness = new Thickness(0) };
        AutomationProperties.SetName(text, UiText.Get(UiStrings.TechnicalDetails));
        return new Expander { Header = UiText.Get(UiStrings.TechnicalDetails), Content = text, IsExpanded = false, Margin = new Thickness(0, 12, 0, 8) }.UseTheme(Control.ForegroundProperty, "Ink");
    }

    internal static ScrollViewer Page(UIElement content) => new() { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
}
