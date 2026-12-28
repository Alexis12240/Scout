using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Scout.Core;

namespace Scout.Glass;

/// <summary>What Scout says the first time it opens after an update: hello, which version it is, and at most three things
/// worth trying. A version without its own three says only hello.</summary>
internal sealed class UpdateGreeting : UserControl
{
    static readonly Dictionary<string, (string Icon, UiString Title, UiString Note)[]> worthTrying = new()
    {
        ["0.14.0"] =
        [
            ("AppsMaterialIcon", UiStrings.Greeting0140Widgets, UiStrings.Greeting0140WidgetsNote),
            ("MicMaterialIcon", UiStrings.Greeting0140Voice, UiStrings.Greeting0140VoiceNote),
            ("ImageMaterialIcon", UiStrings.Greeting0140Look, UiStrings.Greeting0140LookNote)
        ]
    };

    readonly MascotView mascot = new() { Width = 64, Height = 64, HorizontalAlignment = HorizontalAlignment.Center };
    readonly TextBlock version = new() { FontSize = 13, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    LetterReveal? greeting;

    internal TextBlock Title { get; } = new() { FontSize = 26, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) };
    internal StackPanel News { get; } = new();
    internal Button Start { get; } = new() { IsDefault = true, Margin = new Thickness(12, 0, 0, 0) };
    internal Button Everything { get; } = new();

    internal event Action? Started, EverythingWanted;

    internal UpdateGreeting(string current, string? uiLanguage = null)
    {
        string language = ScoutLocalization.NormalizeLanguage(string.IsNullOrWhiteSpace(uiLanguage) ? ScoutLocalization.CurrentLanguage : uiLanguage);
        // A trial build is named after the version it is going to be.
        string number = current.Split('-', '+')[0].TrimStart('v', 'V');
        MaxWidth = 480 * TextScale.Row; VerticalAlignment = VerticalAlignment.Center; UseLayoutRounding = true;

        Title.UseTheme(TextBlock.ForegroundProperty, "Ink"); version.UseTheme(TextBlock.ForegroundProperty, "Muted");
        Title.Text = ScoutLocalization.Text(UiStrings.GreetingTitle, language);
        version.Text = ScoutLocalization.Get(UiStrings.GreetingVersion, language, number);
        AutomationProperties.SetHeadingLevel(Title, AutomationHeadingLevel.Level1); AutomationProperties.SetAutomationId(Start, "GreetingStart");

        Start.Content = ScoutLocalization.Text(UiStrings.GreetingStart, language); Start.SetResourceReference(StyleProperty, "LargePrimaryButton");
        Everything.Content = ScoutLocalization.Text(UiStrings.GreetingEverything, language); Everything.SetResourceReference(StyleProperty, "LargeButton");
        Start.Click += (_, _) => { mascot.Launch(); Started?.Invoke(); };
        Everything.Click += (_, _) => EverythingWanted?.Invoke();
        // The keyboard starts on what almost everyone presses.
        KeyboardNavigation.SetTabIndex(Start, 0); KeyboardNavigation.SetTabIndex(Everything, 1);

        if (worthTrying.TryGetValue(number, out var three))
            foreach (var (icon, title, note) in three) News.Children.Add(Row(icon, ScoutLocalization.Text(title, language), ScoutLocalization.Text(note, language)));
        var card = new Border { CornerRadius = new CornerRadius(13), Padding = new Thickness(PageCard.TextLine, 2, PageCard.TextLine, 14), Margin = new Thickness(0, 22, 0, 0), Child = News }.UseTheme(Border.BackgroundProperty, "GlassControlFill");
        card.Visibility = News.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        Content = new StackPanel
        {
            Margin = new Thickness(8),
            Children = { mascot, Title, version, card, new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 22, 0, 0), Children = { Everything, Start } } }
        };
        Loaded += (_, _) => { mascot.Greet(); Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => { if (IsVisible) Start.Focus(); })); Greet(); };
        Unloaded += (_, _) => greeting?.Leave();
    }

    internal void SetMascotColor(string color) { if (!string.IsNullOrWhiteSpace(color)) mascot.SetColor(color); }

    static FrameworkElement Row(string symbol, string title, string note)
    {
        var icon = UiIcons.CreateMaterialIcon(symbol, 22); icon.Margin = new Thickness(0, 1, 14, 0); icon.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(icon, Dock.Left);
        return new DockPanel
        {
            Margin = new Thickness(0, 12, 0, 0),
            Children =
            {
                icon,
                new StackPanel { Children =
                {
                    new TextBlock { Text = title, FontSize = 14.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap }.UseTheme(TextBlock.ForegroundProperty, "Ink"),
                    new TextBlock { Text = note, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) }.UseTheme(TextBlock.ForegroundProperty, "Muted")
                } }
            }
        };
    }

    /// <summary>The same entrance as the welcome of the first time.</summary>
    void Greet()
    {
        if (greeting is not null) return;
        greeting = LetterReveal.Play(Title, Motion.BesidePhraseTime);
        if (greeting is null) return;
        version.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Motion.BesidePhraseTime) { FillBehavior = FillBehavior.Stop });
    }
}
