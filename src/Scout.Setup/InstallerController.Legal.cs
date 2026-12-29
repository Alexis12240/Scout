using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Scout.Core;

namespace Scout.Setup;

/// <summary>The terms, the privacy and the licenses. They are read in a panel of the same window: there is no page more before
/// installing, and the line that leads to them is always in sight beside Install.</summary>
internal sealed partial class InstallerController
{
    static readonly string[] legalTabs = { "LegalTab0", "LegalTab1", "LegalTab2" };

    /// <summary>The texts travel with the package, or are already where Scout is installed.</summary>
    string LicensesFolder => new[] { Path.Combine(Path.GetDirectoryName(Path.GetFullPath(options.ManifestPath)) ?? "", "licenses"), Path.Combine(AppContext.BaseDirectory, "licenses") }.FirstOrDefault(Directory.Exists);

    void WireLegal()
    {
        for (int i = 0; i < legalTabs.Length; i++) { int page = i; Get<RadioButton>(legalTabs[i]).Checked += (_, _) => FillLegal(page); }
        Click("LegalDone", HideLegal);
        Click("LegalTexts", () =>
        {
            try { Process.Start(new ProcessStartInfo(LicensesFolder) { UseShellExecute = true })?.Dispose(); }
            catch (Exception error) { Failed(UiStrings.LegalTextsFailed, error); }
        });
    }

    void WriteLegal()
    {
        var line = Get<TextBlock>("LegalLine"); line.Inlines.Clear();
        UiString[] names = { UiStrings.LegalAgreeTerms, UiStrings.LegalAgreePrivacy, UiStrings.LegalAgreeLicenses };
        // The sentence keeps its three places in every language.
        string rest = ScoutLocalization.Text(UiStrings.LegalAgree, LanguageCode);
        for (int i = 0; i < names.Length; i++)
        {
            int page = i; string mark = "{" + i + "}"; int at = rest.IndexOf(mark, StringComparison.Ordinal);
            line.Inlines.Add(new Run(rest[..at])); rest = rest[(at + mark.Length)..];
            var link = new Hyperlink(new Run(Tr(names[i]))); link.SetResourceReference(TextElement.ForegroundProperty, "TextBrush");
            link.Click += (_, _) => ShowLegal(page); line.Inlines.Add(link);
        }
        line.Inlines.Add(new Run(rest));
        for (int i = 0; i < legalTabs.Length; i++) Get<RadioButton>(legalTabs[i]).Content = Tr(LegalText.Pages[i].Name);
        Content("LegalDone", UiStrings.AboutDone); Content("LegalTexts", UiStrings.LegalTexts);
        System.Windows.Automation.AutomationProperties.SetName(Get<Border>("LegalPanel"), Tr(UiStrings.LegalTitle));
    }

    void ShowLegal(int page)
    {
        var tab = Get<RadioButton>(legalTabs[page]);
        if (tab.IsChecked == true) FillLegal(page); else tab.IsChecked = true;
        // Behind the panel nothing answers, so Tab, Enter and Esc stay in it.
        Get<Grid>("PageHost").IsEnabled = false;
        Get<Grid>("LegalLayer").Visibility = Visibility.Visible; window.UpdateLayout(); tab.Focus();
    }

    void HideLegal()
    {
        if (Get<Grid>("LegalLayer").Visibility != Visibility.Visible) return;
        Get<Grid>("LegalLayer").Visibility = Visibility.Collapsed; Get<Grid>("PageHost").IsEnabled = true; FocusPage();
    }

    void FillLegal(int page)
    {
        var list = Get<StackPanel>("LegalList"); list.Children.Clear();
        foreach (var part in LegalText.Pages[page].Parts)
        {
            list.Children.Add(Words(part.Title, "RowTitle", new Thickness(0, list.Children.Count == 0 ? 0 : 16, 0, 4)));
            list.Children.Add(Words(part.Text, "Body", new Thickness(0)));
        }
        Get<ScrollViewer>("LegalScroll").ScrollToTop();
        Get<Button>("LegalTexts").Visibility = page == LegalText.Licenses && LicensesFolder is not null ? Visibility.Visible : Visibility.Collapsed;
        TextBlock Words(UiString text, string style, Thickness margin)
        {
            var words = new TextBlock { Text = Tr(text), Style = (Style)window.FindResource(style), Margin = margin };
            if (style == "Body") words.FontSize = 13.5;
            words.FontSize *= textScale; return words;
        }
    }
}
