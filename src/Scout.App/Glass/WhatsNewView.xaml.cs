using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Scout.Core;

namespace Scout.Glass;

/// <summary>
/// Post-update Liquid Glass "What's New" card (<c>MaxWidth="520"</c>, <c>CornerRadius="16"</c>)
/// displaying a categorized <see cref="ReleaseNotesDocument"/> alongside <see cref="MascotView"/>.
/// </summary>
public partial class WhatsNewView : UserControl
{
    static readonly SolidColorBrush NewPillBackground = Freeze(Color.FromArgb(44, 66, 156, 255));
    static readonly SolidColorBrush NewPillBorder = Freeze(Color.FromArgb(140, 66, 156, 255));
    static readonly SolidColorBrush NewDotBrush = Freeze(Color.FromRgb(66, 156, 255));

    static readonly SolidColorBrush ImprovedPillBackground = Freeze(Color.FromArgb(44, 46, 204, 148));
    static readonly SolidColorBrush ImprovedPillBorder = Freeze(Color.FromArgb(140, 46, 204, 148));
    static readonly SolidColorBrush ImprovedDotBrush = Freeze(Color.FromRgb(46, 204, 148));

    static readonly SolidColorBrush FixedPillBackground = Freeze(Color.FromArgb(44, 245, 166, 35));
    static readonly SolidColorBrush FixedPillBorder = Freeze(Color.FromArgb(140, 245, 166, 35));
    static readonly SolidColorBrush FixedDotBrush = Freeze(Color.FromRgb(245, 166, 35));

    static readonly SolidColorBrush OtherPillBackground = Freeze(Color.FromArgb(44, 168, 132, 255));
    static readonly SolidColorBrush OtherPillBorder = Freeze(Color.FromArgb(140, 168, 132, 255));
    static readonly SolidColorBrush OtherDotBrush = Freeze(Color.FromRgb(168, 132, 255));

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

    IDisposable? reliefAttachment;
    IDisposable? shineAttachment;

    /// <summary>Raised when the user dismisses the "What's New" card.</summary>
    public event Action? Dismissed;

    public WhatsNewView()
    {
        InitializeComponent();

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

        bool en = language == "en-US";
        VersionBadgeText.Text = string.IsNullOrWhiteSpace(releaseNotes.Version)
            ? ReleaseNotesCatalog.CurrentBuiltInVersion
            : releaseNotes.Version;
        TitleText.Text = releaseNotes.Title;
        SummaryText.Text = releaseNotes.Summary;
        SummaryText.Visibility = string.IsNullOrWhiteSpace(releaseNotes.Summary) ? Visibility.Collapsed : Visibility.Visible;

        ContinueButton.Content = en ? "Continue" : "Continuar";
        CloseButton.ToolTip = en ? "Close" : "Cerrar";

        RenderSections();
    }

    /// <summary>Syncs the embedded <see cref="MascotView"/> with the active Scout brand color.</summary>
    public void SetMascotColor(string brandColor)
    {
        if (!string.IsNullOrWhiteSpace(brandColor))
            Mascot.SetColor(brandColor);
    }

    /// <summary>Refreshes Liquid Glass chrome brushes and High Contrast accents.</summary>
    public void RefreshTheme()
    {
        CardBackdrop.Background = LiquidBrushes.CreatePanelTint();
        CardBackdrop.BorderBrush = LiquidBrushes.CreateGlassBorder();
        CardPolish.Background = LiquidBrushes.CreatePolish();
        RenderSections();
    }

    void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!themeSubscribed)
        {
            ThemePalette.Changed += OnThemeChanged;
            themeSubscribed = true;
        }

        RefreshTheme();
        reliefAttachment ??= LiquidRelief.Attach(CardRelief, cornerRadius: 16.0, opacity: 0.70);
        shineAttachment ??= LiquidBrushes.AttachCursorShine(CardRoot, CardShine);
        Mascot.Greet();
    }

    void OnUnloaded(object sender, RoutedEventArgs e)
    {
        reliefAttachment?.Dispose();
        reliefAttachment = null;
        shineAttachment?.Dispose();
        shineAttachment = null;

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
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(RefreshTheme));
    }

    void RenderSections()
    {
        SectionsHost.Children.Clear();
        if (document is null)
            return;

        bool highContrast = SystemParameters.HighContrast;

        foreach (ReleaseNoteCategory category in CategoryOrder)
        {
            List<ReleaseNoteEntry> items = document.Entries.Where(entry => entry.Category == category).ToList();
            if (items.Count == 0)
                continue;

            var sectionPanel = new StackPanel
            {
                Margin = new Thickness(0, SectionsHost.Children.Count == 0 ? 0 : 12, 0, 0)
            };

            var heading = new TextBlock
            {
                Text = ReleaseNotesCatalog.CategoryLabel(category,language),
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Margin=new Thickness(0,0,0,6)
            };
            heading.SetResourceReference(TextBlock.ForegroundProperty,"Ink");
            sectionPanel.Children.Add(heading);

            // Entries list
            var (_, _, dotBrush) = GetCategoryBrushes(category);
            foreach (ReleaseNoteEntry entry in items)
            {
                var row = new Grid { Margin = new Thickness(2, 0, 4, 6) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var dot = new Ellipse
                {
                    Width = 5.5,
                    Height = 5.5,
                    VerticalAlignment = VerticalAlignment.Top,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(1, 6, 0, 0)
                };
                if (highContrast)
                    dot.SetResourceReference(Shape.FillProperty, "Accent");
                else
                    dot.Fill = dotBrush;

                var text = new TextBlock
                {
                    Text = entry.Text,
                    FontSize = 12.5,
                    TextWrapping = TextWrapping.Wrap,
                    LineHeight = 18
                };
                text.SetResourceReference(TextBlock.ForegroundProperty, "Ink");

                Grid.SetColumn(dot, 0);
                Grid.SetColumn(text, 1);
                row.Children.Add(dot);
                row.Children.Add(text);
                sectionPanel.Children.Add(row);
            }

            SectionsHost.Children.Add(sectionPanel);
        }
        if(fullNotes is {} details&&details.Version==document.Version)
        {
            var text=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,12,6),
                Text=string.Join("\n\n",details.Entries.Select(e=>e.Text))};
            text.SetResourceReference(TextBlock.ForegroundProperty,"Ink");
            SectionsHost.Children.Add(new Expander{Header=language=="en-US"?"Technical details":"Detalles técnicos",Content=text,Margin=new Thickness(0,9,0,0)});
        }
    }

    static (SolidColorBrush Background, SolidColorBrush Border, SolidColorBrush Dot) GetCategoryBrushes(ReleaseNoteCategory category) => category switch
    {
        ReleaseNoteCategory.New => (NewPillBackground, NewPillBorder, NewDotBrush),
        ReleaseNoteCategory.Improved => (ImprovedPillBackground, ImprovedPillBorder, ImprovedDotBrush),
        ReleaseNoteCategory.Fixed => (FixedPillBackground, FixedPillBorder, FixedDotBrush),
        _ => (OtherPillBackground, OtherPillBorder, OtherDotBrush)
    };

    static SolidColorBrush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    void OnDismissClick(object sender, RoutedEventArgs e)
    {
        Mascot.Launch();
        Dismissed?.Invoke();
    }
}
