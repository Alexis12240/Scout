using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Scout.Core;
namespace Scout;

/// <summary>The same terms, privacy and licenses that the installer shows, to read them again later.</summary>
internal static class LegalPage
{
    internal static string LicensesFolder => Path.Combine(AppContext.BaseDirectory, "licenses");

    internal static FrameworkElement Build()
    {
        var pages = new TabControl { FontSize = 12.5 }.UseTheme(Control.ForegroundProperty, "Ink");
        for (int i = 0; i < LegalText.Pages.Length; i++)
        {
            var words = new StackPanel { Margin = new Thickness(PageCard.TextLine, 12, PageCard.TextLine, 16), MaxWidth = 600 * Glass.TextScale.Row, HorizontalAlignment = HorizontalAlignment.Left };
            foreach (var part in LegalText.Pages[i].Parts)
            {
                words.Children.Add(new TextBlock { Text = UiText.Get(part.Title), FontSize = 14.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, words.Children.Count == 0 ? 0 : 18, 0, 4) }.UseTheme(TextBlock.ForegroundProperty, "Ink"));
                words.Children.Add(new TextBlock { Text = UiText.Get(part.Text), FontSize = 13, LineHeight = 19, TextWrapping = TextWrapping.Wrap }.UseTheme(TextBlock.ForegroundProperty, "Muted"));
            }
            if (i == LegalText.Licenses && Directory.Exists(LicensesFolder))
            {
                var texts = new Button { Content = UiText.Get(UiStrings.LegalTexts), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 18, 0, 0) };
                texts.Click += (_, _) => OffWindow.OpenAside(() => Process.Start(new ProcessStartInfo(LicensesFolder) { UseShellExecute = true })?.Dispose(), "legal-licenses");
                words.Children.Add(texts);
            }
            pages.Items.Add(new TabItem { Header = UiText.Get(LegalText.Pages[i].Name), Content = PageCard.Page(words) });
        }
        return PageSegments.Dress(pages);
    }
}
