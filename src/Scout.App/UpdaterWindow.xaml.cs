using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Scout.Core;
using Scout.Glass;
using Path = System.IO.Path;

namespace Scout;

/// <summary>The updater the user designed (Scout_Setup_Native v3.5, polished with Scout 0.14.0
/// Liquid Glass and full categorized release notes): it appears when the signed public channel
/// offers a newer version and the user chooses to update. It displays the release changelog,
/// checks the signed descriptor, downloads and verifies the package, and only at 100 % enables
/// "Restart and update", which opens the downloaded installer in update mode and closes Scout
/// normally. Nothing installs silently.</summary>
public partial class UpdaterWindow : Window
{
    readonly ScoutUpdateRelease release;
    readonly ScoutUpdateSource source;
    readonly Func<Task> exitScout;
    readonly CancellationTokenSource cancellation = new();
    readonly string work = Path.Combine(Path.GetTempPath(), "Scout-Update-" + Guid.NewGuid().ToString("N"));
    ScoutPreparedUpdate? prepared;
    bool applying;
    long revision;
    HwndSource? hwndSource;
    IDisposable? liquidReliefAttachment;
    IDisposable? scrollFadeAttachment;
    readonly ScaleTransform fillScale = new(0, 1);
    double lastProgressFraction;

    [DllImport("user32.dll", SetLastError = true)] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")] static extern IntPtr FrameDefWindowProc(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("dwmapi.dll", PreserveSig = true)] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    internal UpdaterWindow(ScoutUpdateRelease release, ScoutUpdateSource source, string brandColor, Func<Task> exitScout)
    {
        this.release = release;
        this.source = source;
        this.exitScout = exitScout;
        InitializeComponent();
        Fill.Width = double.NaN;
        Fill.HorizontalAlignment = HorizontalAlignment.Stretch;
        Fill.RenderTransformOrigin = new Point(0, 0.5);
        Fill.RenderTransform = fillScale;
        Mascot.SetColor(brandColor);
        HeaderMark.Source = BrandArt.Vector(brandColor);
        Title = "Scout · " + UiText.Get(UiStrings.UpdaterLabel);
        UpdaterLabel.Text = UiText.Get(UiStrings.UpdaterLabel);
        Headline.Text = UiText.Get(UiStrings.UpdaterHeadline, release.Version);
        Subtitle.Text = UiText.Get(UiStrings.UpdaterPreparingSubtitle);
        LaterButton.Content = UiText.Get(UiStrings.UpdaterLater);
        ApplyButton.Content = UiText.Get(UiStrings.UpdaterPreparingButton);

        bool spanish = IsSpanishUi();
        VersionBadge.Text = "v" + release.Version.TrimStart('v', 'V');
        ReleaseDateLabel.Text = release.PublishedAt == default
            ? ""
            : release.PublishedAt.ToLocalTime().ToString("d MMM yyyy", CultureInfo.CurrentUICulture);
        ChangelogHeader.Text = spanish ? "NOVEDADES DE ESTA VERSIÓN" : "WHAT'S NEW IN THIS RELEASE";

        PopulateChangelog(release.Notes, spanish);
        ApplyLiquidTheme();

        liquidReliefAttachment = LiquidRelief.Attach(LiquidReliefLayer, cornerRadius: 23, opacity: 0.20);
        scrollFadeAttachment = LiquidBrushes.AttachScrollFadeMask(ChangelogScroll, fadeBand: 0.06, rampPixels: 14.0);

        CloseButton.Click += (_, _) => Close();
        LaterButton.Click += (_, _) => Close();
        ApplyButton.Click += async (_, _) => await ApplyAsync();
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed && !IsInteractiveSource(e.OriginalSource as DependencyObject))
                try { DragMove(); } catch (InvalidOperationException) { }
        };
        SourceInitialized += (_, _) => AttachFrame();
        StateChanged += (_, _) => UpdateFrameCorners();
        UpdaterSurface.SizeChanged += (_, _) => UpdateClip();
        ThemePalette.Changed += OnThemeChanged;
        Closed += (_, _) =>
        {
            ThemePalette.Changed -= OnThemeChanged;
            liquidReliefAttachment?.Dispose();
            liquidReliefAttachment = null;
            scrollFadeAttachment?.Dispose();
            scrollFadeAttachment = null;
            hwndSource?.RemoveHook(FrameMessage);
            hwndSource = null;
            cancellation.Cancel();
            if (!applying)
            {
                Task.Run(() =>
                {
                    try { Directory.Delete(work, true); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                });
            }
        };
        ContentRendered += async (_, _) => await PrepareAsync();
    }

    static bool IsSpanishUi() =>
        UiText.Get(UiStrings.UpdaterLabel).Equals("Actualizador", StringComparison.OrdinalIgnoreCase);

    static bool IsInteractiveSource(DependencyObject? node)
    {
        while (node is not null)
        {
            if (node is ButtonBase or ScrollBar or Thumb or ScrollViewer)
                return true;
            node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
        return false;
    }

    void ApplyLiquidTheme()
    {
        bool highContrast = LiquidBrushes.IsHighContrast;
        if (highContrast)
        {
            UpdaterFrame.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
            UpdaterFrame.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            LiquidPolishLayer.Background = Brushes.Transparent;
            TopSpecularRim.Visibility = Visibility.Collapsed;
            ChangelogSpecular.Visibility = Visibility.Collapsed;
            ChangelogCard.SetResourceReference(Border.BackgroundProperty, "RaisedBrush");
            ChangelogCard.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            VersionPill.SetResourceReference(Border.BackgroundProperty, "RaisedBrush");
            VersionPill.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            return;
        }

        UpdaterFrame.Background = LiquidBrushes.CreatePanelTint(ThemePalette.IsDark);
        UpdaterFrame.BorderBrush = LiquidBrushes.CreateGlassBorder(ThemePalette.IsDark);
        LiquidPolishLayer.Background = LiquidBrushes.CreatePolish(ThemePalette.IsDark);
        TopSpecularRim.Visibility = Visibility.Visible;
        ChangelogSpecular.Visibility = Visibility.Visible;

        ChangelogCard.Background = VersionPill.Background = Brushes.Transparent;
    }

    static SolidColorBrush FreezeSolid(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    sealed record ChangelogSection(string Title, ChangelogKind Kind, List<string> Items);
    enum ChangelogKind { Features, Improvements, Fixes, General }

    void PopulateChangelog(string? rawNotes, bool spanish)
    {
        ChangelogContent.Children.Clear();
        List<ChangelogSection> sections = ParseReleaseNotes(rawNotes, spanish);
        for (int s = 0; s < sections.Count; s++)
        {
            ChangelogSection section = sections[s];
            if (!string.IsNullOrEmpty(section.Title))
            {
                var headerPanel = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Margin = new Thickness(0, s == 0 ? 0 : 10, 0, 5)
                };
                var dot = new Ellipse
                {
                    Width = 6,
                    Height = 6,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 1, 7, 0)
                };
                ApplyCategoryDotBrush(dot, section.Kind);
                headerPanel.Children.Add(dot);

                var heading = new TextBlock
                {
                    Text = section.Title,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                };
                heading.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
                headerPanel.Children.Add(heading);
                ChangelogContent.Children.Add(headerPanel);
            }

            foreach (string item in section.Items)
            {
                var row = new Grid { Margin = new Thickness(2, 0, 2, 4) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(13) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var bullet = new TextBlock
                {
                    Text = "•",
                    FontSize = 12,
                    Margin = new Thickness(0, 0, 4, 0),
                    VerticalAlignment = VerticalAlignment.Top
                };
                bullet.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
                Grid.SetColumn(bullet, 0);
                row.Children.Add(bullet);

                var textBlock = new TextBlock
                {
                    FontSize = 12.2,
                    LineHeight = 17.5,
                    TextWrapping = TextWrapping.Wrap
                };
                textBlock.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
                AppendFormattedRuns(textBlock.Inlines, item);
                Grid.SetColumn(textBlock, 1);
                row.Children.Add(textBlock);

                ChangelogContent.Children.Add(row);
            }
        }
    }

    static void ApplyCategoryDotBrush(Ellipse dot, ChangelogKind kind)
    {
        if (LiquidBrushes.IsHighContrast)
        {
            dot.SetResourceReference(Shape.FillProperty, "Accent");
            return;
        }

        switch (kind)
        {
            case ChangelogKind.Features:
                dot.SetResourceReference(Shape.FillProperty, "Accent");
                break;
            case ChangelogKind.Improvements:
                dot.Fill = FreezeSolid(Color.FromRgb(0x38, 0xBD, 0xF8));
                break;
            case ChangelogKind.Fixes:
                dot.Fill = FreezeSolid(Color.FromRgb(0x34, 0xD3, 0x99));
                break;
            default:
                dot.SetResourceReference(Shape.FillProperty, "Muted");
                break;
        }
    }

    static List<ChangelogSection> ParseReleaseNotes(string? rawNotes, bool spanish)
    {
        var sections = new List<ChangelogSection>();
        if (string.IsNullOrWhiteSpace(rawNotes))
        {
            sections.Add(new ChangelogSection(
                spanish ? "Resumen" : "Highlights",
                ChangelogKind.General,
                [spanish
                    ? "Mejoras de estabilidad, rendimiento y experiencia en esta versión."
                    : "Stability, performance, and experience improvements in this release."]));
            return sections;
        }

        ChangelogSection? current = null;
        string[] lines = rawNotes.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (line.Length == 0)
                continue;

            if (TryParseHeading(line, out string headingTitle))
            {
                current = new ChangelogSection(headingTitle, ClassifyCategory(headingTitle), []);
                sections.Add(current);
                continue;
            }

            string itemText = StripListMarker(line);
            if (itemText.Length == 0)
                continue;

            if (current is null)
            {
                current = new ChangelogSection(
                    spanish ? "Cambios" : "Changes",
                    ChangelogKind.General,
                    []);
                sections.Add(current);
            }
            current.Items.Add(itemText);
        }

        sections.RemoveAll(s => s.Items.Count == 0);
        if (sections.Count == 0)
        {
            sections.Add(new ChangelogSection(
                spanish ? "Resumen" : "Highlights",
                ChangelogKind.General,
                [spanish
                    ? "Mejoras de estabilidad, rendimiento y experiencia en esta versión."
                    : "Stability, performance, and experience improvements in this release."]));
        }

        return sections;
    }

    static bool TryParseHeading(string line, out string title)
    {
        if (line.StartsWith('#'))
        {
            title = line.TrimStart('#', ' ', '\t').TrimEnd(':', ' ');
            return title.Length > 0;
        }

        if (line.EndsWith(':') && line.Length <= 48 && !line.StartsWith('-') && !line.StartsWith('*') && !line.StartsWith('•'))
        {
            title = line.TrimEnd(':', ' ').Trim('*');
            return title.Length > 0;
        }

        title = "";
        return false;
    }

    static ChangelogKind ClassifyCategory(string heading)
    {
        string lower = heading.ToLowerInvariant();
        if (lower.Contains("fix") || lower.Contains("correc") || lower.Contains("bug") || lower.Contains("arregl") || lower.Contains("secur") || lower.Contains("segur"))
            return ChangelogKind.Fixes;
        if (lower.Contains("improv") || lower.Contains("mejor") || lower.Contains("perf") || lower.Contains("rendim") || lower.Contains("polish") || lower.Contains("chang") || lower.Contains("cambi"))
            return ChangelogKind.Improvements;
        if (lower.Contains("new") || lower.Contains("add") || lower.Contains("feat") || lower.Contains("noved") || lower.Contains("nuev") || lower.Contains("añad"))
            return ChangelogKind.Features;
        return ChangelogKind.General;
    }

    static string StripListMarker(string line)
    {
        if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal) || line.StartsWith("• ", StringComparison.Ordinal))
            return line[2..].Trim();

        int dot = line.IndexOf(". ", StringComparison.Ordinal);
        if (dot is > 0 and <= 3 && int.TryParse(line[..dot], NumberStyles.None, CultureInfo.InvariantCulture, out _))
            return line[(dot + 2)..].Trim();

        return line;
    }

    static void AppendFormattedRuns(InlineCollection inlines, string text)
    {
        int index = 0;
        while (index < text.Length)
        {
            int boldStart = text.IndexOf("**", index, StringComparison.Ordinal);
            int codeStart = text.IndexOf('`', index);
            int next = -1;
            bool isBold = false;

            if (boldStart >= 0 && (codeStart < 0 || boldStart < codeStart))
            {
                next = boldStart;
                isBold = true;
            }
            else if (codeStart >= 0)
            {
                next = codeStart;
            }

            if (next < 0)
            {
                inlines.Add(new Run(text[index..]));
                break;
            }

            if (next > index)
                inlines.Add(new Run(text[index..next]));

            if (isBold)
            {
                int boldEnd = text.IndexOf("**", next + 2, StringComparison.Ordinal);
                if (boldEnd < 0)
                {
                    inlines.Add(new Run(text[next..]));
                    break;
                }
                inlines.Add(new Run(text[(next + 2)..boldEnd]) { FontWeight = FontWeights.SemiBold });
                index = boldEnd + 2;
            }
            else
            {
                int codeEnd = text.IndexOf('`', next + 1);
                if (codeEnd < 0)
                {
                    inlines.Add(new Run(text[next..]));
                    break;
                }
                var run = new Run(text[(next + 1)..codeEnd]) { FontWeight = FontWeights.Medium };
                inlines.Add(run);
                index = codeEnd + 1;
            }
        }
    }

    void AttachFrame()
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        hwndSource = HwndSource.FromHwnd(hwnd);
        hwndSource?.AddHook(FrameMessage);
        UpdateFrameCorners();
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0037);
    }

    void OnThemeChanged() => Dispatcher.BeginInvoke(new Action(() =>
    {
        ApplyLiquidTheme();
        UpdateFrameCorners();
    }));

    void UpdateFrameCorners()
    {
        bool maximized = WindowState == WindowState.Maximized;
        double radius = maximized ? 0 : 16;
        UpdaterFrame.CornerRadius = new CornerRadius(radius);
        UpdateClip();
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        try
        {
            int dark = ThemePalette.IsDark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
            int corners = maximized ? 1 : 2;
            DwmSetWindowAttribute(hwnd, 33, ref corners, sizeof(int));
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            {
                int caption = -1;
                DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int));
            }
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    void UpdateClip()
    {
        if (UpdaterSurface.ActualWidth <= 0 || UpdaterSurface.ActualHeight <= 0) return;
        double radius = WindowState == WindowState.Maximized ? 0 : 16;
        UpdaterClip.Rect = new Rect(0, 0, UpdaterSurface.ActualWidth, UpdaterSurface.ActualHeight);
        UpdaterClip.RadiusX = radius;
        UpdaterClip.RadiusY = radius;
    }

    IntPtr FrameMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == 0x0083) { handled = true; return IntPtr.Zero; } // WM_NCCALCSIZE
        if (message == 0x0086 && WindowState != WindowState.Minimized) { handled = true; return FrameDefWindowProc(hwnd, message, wParam, new IntPtr(-1)); }
        return IntPtr.Zero;
    }

    async Task PrepareAsync()
    {
        if (prepared is not null) return;
        lastProgressFraction = 0;
        fillScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        fillScale.ScaleX = 0;
        ApplyButton.IsEnabled = false;
        ApplyButton.Content = UiText.Get(UiStrings.UpdaterPreparingButton);
        Mascot.SearchBegin(++revision);
        var progress = new Progress<ScoutUpdateProgress>(Show);
        try
        {
            using var downloader = new ScoutUpdateDownloader(source);
            prepared = await downloader.PrepareAsync(release, work, progress, cancellation.Token);
            Status.Text = UiText.Get(UiStrings.UpdaterReadyStatus);
            Subtitle.Text = UiText.Get(UiStrings.UpdaterReadySubtitle);
            ApplyButton.Content = UiText.Get(UiStrings.UpdaterApply);
            ApplyButton.IsEnabled = true;
            ApplyButton.Focus();
            Mascot.SearchPublished(revision, 1, false, true);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            Mascot.SearchFailed(revision);
            Headline.Text = UiText.Get(UiStrings.UpdaterFailed);
            Subtitle.Text = error.Message;
            Status.Text = "";
            ApplyButton.Content = UiText.Get(UiStrings.UpdaterRetry);
            ApplyButton.IsEnabled = true;
            try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    void Show(ScoutUpdateProgress p)
    {
        Status.Text = p.Stage switch
        {
            ScoutUpdateStage.Checking => UiText.Get(UiStrings.UpdaterChecking),
            ScoutUpdateStage.Downloading => UiText.Get(UiStrings.UpdaterDownloading, Size(p.Done), Size(p.Total)),
            ScoutUpdateStage.Verifying => UiText.Get(UiStrings.UpdaterVerifying),
            _ => UiText.Get(UiStrings.UpdaterReadyStatus)
        };
        double fraction = Math.Clamp(p.Fraction, 0, 1);
        Percent.Text = ((int)Math.Floor(fraction * 100)).ToString(CultureInfo.CurrentCulture) + "%";
        if (fraction < lastProgressFraction) return;
        lastProgressFraction = fraction;
        if (ScoutMotion.Enabled)
            fillScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(fillScale.ScaleX, fraction, TimeSpan.FromMilliseconds(280)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        else
        {
            fillScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            fillScale.ScaleX = fraction;
        }
    }

    static string Size(long bytes) => bytes >= 1L << 30
        ? (bytes / (double)(1L << 30)).ToString("F2", CultureInfo.CurrentCulture) + " GB"
        : (bytes / (double)(1L << 20)).ToString("F0", CultureInfo.CurrentCulture) + " MB";

    async Task ApplyAsync()
    {
        if (prepared is null) { if (!applying) await PrepareAsync(); return; }
        if (applying) return;
        applying = true;
        ApplyButton.IsEnabled = false;
        LaterButton.IsEnabled = false;
        Mascot.Launch();
        try
        {
            // The downloaded installer verifies every payload file again while it
            // installs transactionally, keeps preferences, and reopens Scout.
            var start = new ProcessStartInfo(prepared.SetupExecutable) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(prepared.SetupExecutable)! };
            foreach (string value in new[] { "--payload", prepared.PayloadDirectory, "--update" }) start.ArgumentList.Add(value);
            // Owned Scout worker: the verified Scout installer of this update, run from its
            // own folder by design; not a user program, so it bypasses Launcher.
            using (Process.Start(start)) { }
            await exitScout();
        }
        catch (Exception error)
        {
            applying = false;
            LaterButton.IsEnabled = true;
            ApplyButton.IsEnabled = true;
            Headline.Text = UiText.Get(UiStrings.UpdaterFailed);
            Subtitle.Text = error.Message;
        }
    }
}
