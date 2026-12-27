using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Scout.Core;

namespace Scout.Glass;

/// <summary>What changed in this version: one card for each kind of change, said in plain words.</summary>
public partial class WhatsNewView : UserControl
{
    static readonly ReleaseNoteCategory[] CategoryOrder =
    [
        ReleaseNoteCategory.New,
        ReleaseNoteCategory.Improved,
        ReleaseNoteCategory.Fixed,
        ReleaseNoteCategory.Other
    ];

    ReleaseNotesDocument? document;
    string language = "es-MX";
    bool themeSubscribed;

    /// <summary>Raised when the user dismisses the page.</summary>
    public event Action? Dismissed;

    public WhatsNewView()
    {
        InitializeComponent();
        MaxWidth = 660 * TextScale.Row;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

        SetDocument(ReleaseNotesCatalog.BuiltInForVersion(ReleaseNotesCatalog.CurrentBuiltInVersion, ScoutLocalization.CurrentLanguage), ScoutLocalization.CurrentLanguage);
    }

    /// <summary>Loads and renders release notes for <paramref name="version"/> (parsing <paramref name="rawNotes"/> if provided).</summary>
    ReleaseNotesDocument? fullNotes;
    public void LoadForVersion(string version, string? rawNotes = null, string? uiLanguage = null)
    {
        string lang = ScoutLocalization.NormalizeLanguage(string.IsNullOrWhiteSpace(uiLanguage) ? ScoutLocalization.CurrentLanguage : uiLanguage);
        ReleaseNotesDocument doc = ReleaseNotesCatalog.Parse(version, rawNotes, lang);
        fullNotes=null;
        if(string.IsNullOrWhiteSpace(rawNotes)&&doc.Version==ReleaseNotesCatalog.CurrentBuiltInVersion)
        {
            fullNotes=doc;
            doc=lang=="en-US"?ReleaseNotesCatalog.Summary0140English(doc.Version):ReleaseNotesCatalog.Summary0140Spanish(doc.Version);
        }
        SetDocument(doc, lang);
    }

    /// <summary>Renders a pre-parsed <see cref="ReleaseNotesDocument"/>.</summary>
    public void SetDocument(ReleaseNotesDocument releaseNotes, string? uiLanguage = null)
    {
        ArgumentNullException.ThrowIfNull(releaseNotes);
        document = releaseNotes;
        language = ScoutLocalization.NormalizeLanguage(string.IsNullOrWhiteSpace(uiLanguage) ? ScoutLocalization.CurrentLanguage : uiLanguage);

        TitleText.Text = releaseNotes.Title;
        SummaryText.Text = releaseNotes.Summary;
        SummaryText.Visibility = string.IsNullOrWhiteSpace(releaseNotes.Summary) ? Visibility.Collapsed : Visibility.Visible;

        ContinueButton.Content = ScoutLocalization.Text(UiStrings.AboutDone, language);

        RenderSections();
    }

    /// <summary>Syncs the embedded <see cref="MascotView"/> with the active Scout brand color.</summary>
    public void SetMascotColor(string brandColor)
    {
        if (!string.IsNullOrWhiteSpace(brandColor))
            Mascot.SetColor(brandColor);
    }

    void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!themeSubscribed)
        {
            ThemePalette.Changed += OnThemeChanged;
            themeSubscribed = true;
        }

        Mascot.Greet();
    }

    void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (themeSubscribed)
        {
            ThemePalette.Changed -= OnThemeChanged;
            themeSubscribed = false;
        }
    }

    void OnThemeChanged()
    {
        if (Dispatcher.HasShutdownStarted)
            return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(RenderSections));
    }

    void RenderSections()
    {
        SectionsHost.Children.Clear();
        if (document is null)
            return;

        foreach (ReleaseNoteCategory category in CategoryOrder)
        {
            List<ReleaseNoteEntry> items = document.Entries.Where(entry => entry.Category == category).ToList();
            if (items.Count == 0)
                continue;

            var section = new StackPanel();
            var heading = new TextBlock { Text = ReleaseNotesCatalog.CategoryLabel(category, language), FontSize = 14.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center }.UseTheme(TextBlock.ForegroundProperty, "Ink");
            var icon = UiIcons.CreateMaterialIcon(CategoryIcon(category), 20); icon.Margin = new Thickness(0, 0, 10, 0);
            section.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, heading } });
            foreach (ReleaseNoteEntry entry in items)
                section.Children.Add(new TextBlock { Text = entry.Text, FontSize = 12.5, LineHeight = 19, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(30, 8, 0, 0) }.UseTheme(TextBlock.ForegroundProperty, "Ink"));
            SectionsHost.Children.Add(new Border { CornerRadius = new CornerRadius(13), Padding = new Thickness(16, 14, 16, 16), Margin = new Thickness(0, SectionsHost.Children.Count == 0 ? 0 : 8, 0, 0), Child = section }.UseTheme(Border.BackgroundProperty, "GlassControlFill"));
        }
        if(fullNotes is {} details&&details.Version==document.Version)
        {
            var text = new TextBlock { Text = string.Join("\n\n", details.Entries.Select(e => e.Text)), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) }.UseTheme(TextBlock.ForegroundProperty, "Muted");
            SectionsHost.Children.Add(new Expander { Header = ScoutLocalization.Text(UiStrings.TechnicalDetails, language), Content = text, IsExpanded = false, Margin = new Thickness(0, 12, 0, 0) }.UseTheme(Control.ForegroundProperty, "Ink"));
        }
    }

    static string CategoryIcon(ReleaseNoteCategory category) => category switch
    {
        ReleaseNoteCategory.New => "AddMaterialIcon",
        ReleaseNoteCategory.Improved => "ArrowUpMaterialIcon",
        ReleaseNoteCategory.Fixed => "RefreshMaterialIcon",
        _ => "InfoMaterialIcon"
    };

    void OnDismissClick(object sender, RoutedEventArgs e)
    {
        Mascot.Launch();
        Dismissed?.Invoke();
    }
}
