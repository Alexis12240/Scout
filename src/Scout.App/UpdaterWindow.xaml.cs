using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Scout.Core;

namespace Scout;

/// <summary>Says what is new, shows the download and restarts when the user asks. The download itself lives in
/// <see cref="UpdateDownload"/>, so this window can be closed and opened again meanwhile. Nothing installs silently.</summary>
public partial class UpdaterWindow : Window
{
    readonly UpdateDownload download;
    readonly Func<Task> exitScout;
    bool applying;
    long revision;
    UpdateStep? shown;

    [DllImport("user32.dll", SetLastError = true)] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")] static extern IntPtr FrameDefWindowProc(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    internal UpdaterWindow(UpdateDownload download, string brandColor, Func<Task> exitScout)
    {
        this.download = download;
        this.exitScout = exitScout;
        InitializeComponent();
        Glass.TextScale.Fit(this, UpdaterSurface);
        Mascot.SetColor(brandColor);
        Title = "Scout · " + UiText.Get(UiStrings.UpdaterLabel);
        ChangelogHeader.Text = UiText.Get(UiStrings.UpdaterWhatsNew);
        AutomationProperties.SetName(CloseButton, UiText.Get(UiStrings.SetupClose));
        PopulateChangelog(download.Release.Notes);

        CloseButton.Click += (_, _) => Close();
        LaterButton.Click += (_, _) => { if (download.Step == UpdateStep.Ready) download.InstallOnExit = true; Close(); };
        ApplyButton.Click += async (_, _) => await ApplyAsync();
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed && !IsInteractiveSource(e.OriginalSource as DependencyObject))
                try { DragMove(); } catch (InvalidOperationException) { }
        };
        SourceInitialized += (_, _) => AttachFrame();
        download.Changed += Render;
        Closed += (_, _) => download.Changed -= Render;
        // The mascot only moves once it is on screen.
        ContentRendered += (_, _) => { shown = null; Render(); };
        Render();
    }

    static bool IsInteractiveSource(DependencyObject? node)
    {
        while (node is not null)
        {
            if (node is ButtonBase or ScrollBar or Thumb)
                return true;
            node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
        return false;
    }

    void Render()
    {
        UpdateStep step = download.Step;
        string version = download.Release.Version;
        if (step == UpdateStep.Downloading)
        {
            // Whole percents only: the ring is drawn again when the number changes.
            double share = Math.Floor(download.Share * 100) / 100;
            Detail.Text = Progress(download);
            Ring.Show(share, ScoutMotion.Enabled && IsVisible);
        }
        if (step == shown) return;
        shown = step;
        (Headline.Text, Detail.Text) = Describe(download);
        LaterButton.Content = UiText.Get(step == UpdateStep.Ready ? UiStrings.UpdaterOnExit : UiStrings.UpdaterLater);
        ApplyButton.Content = UiText.Get(step switch
        {
            UpdateStep.Ready => UiStrings.UpdaterApply,
            UpdateStep.Failed => UiStrings.UpdaterRetry,
            _ => UiStrings.UpdaterStart
        });
        ApplyButton.Visibility = step is UpdateStep.Downloading or UpdateStep.Verifying ? Visibility.Collapsed : Visibility.Visible;
        switch (step)
        {
            case UpdateStep.Offered: Ring.Show(0, false); break;
            case UpdateStep.Downloading: Mascot.SearchBegin(++revision); break;
            // There is nothing to measure here: a quarter of the ring goes round.
            case UpdateStep.Verifying: Ring.Turn(ScoutMotion.Enabled); break;
            case UpdateStep.Ready: Ring.Show(1, ScoutMotion.Enabled && IsVisible); Mascot.SearchPublished(revision, 1, false, true); break;
            case UpdateStep.Failed: Ring.Show(Math.Floor(download.Share * 100) / 100, false); Mascot.SearchFailed(revision); break;
        }
    }

    /// <summary>The step in words. The status page says the same.</summary>
    internal static (string Title, string Detail) Describe(UpdateDownload download)
    {
        string version = download.Release.Version;
        return download.Step switch
        {
            UpdateStep.Offered => (UiText.Get(UiStrings.UpdaterHeadline, version), UiText.Get(UiStrings.UpdaterOfferDetail, Size(download.Total))),
            UpdateStep.Downloading => (UiText.Get(UiStrings.UpdaterDownloadingTitle, version), Progress(download)),
            UpdateStep.Verifying => (UiText.Get(UiStrings.UpdaterDownloadingTitle, version), UiText.Get(UiStrings.UpdaterVerifying)),
            UpdateStep.Ready => (UiText.Get(UiStrings.UpdaterReadyTitle), UiText.Get(UiStrings.UpdaterReadySubtitle)),
            _ => (UiText.Get(UiStrings.UpdaterFailed), UiText.Get(download.Problem ?? UiStrings.UpdaterFailedDetail))
        };
    }

    internal static string Progress(UpdateDownload download)
    {
        string text = UiText.Get(UiStrings.UpdaterDownloading, Math.Floor(download.Share * 100).ToString("F0", CultureInfo.CurrentCulture), Size(download.Done), Size(download.Total));
        return download.Remaining is { } left ? text + " · " + Left(left) : text;
    }

    internal static string Left(TimeSpan left) => left < TimeSpan.FromMinutes(1)
        ? UiText.Get(UiStrings.UpdaterLessThanMinute)
        : UiText.Get(UiStrings.UpdaterMinutesLeft, Math.Ceiling(left.TotalMinutes + 0.001).ToString("F0", CultureInfo.CurrentCulture));

    sealed record ChangelogSection(string Title, List<string> Items);

    void PopulateChangelog(string? rawNotes)
    {
        ChangelogContent.Children.Clear();
        List<ChangelogSection> sections = ParseReleaseNotes(rawNotes);
        for (int s = 0; s < sections.Count; s++)
        {
            ChangelogSection section = sections[s];
            if (section.Title.Length > 0)
            {
                var heading = new TextBlock { Text = section.Title, FontSize = 13, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, s == 0 ? 0 : 12, 0, 6) };
                ChangelogContent.Children.Add(heading);
            }

            foreach (string item in section.Items)
            {
                var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var dot = new Ellipse { Width = 5, Height = 5, Opacity = 0.6, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(1, 9.5 * Glass.TextScale.Current - 2.5, 0, 0) };
                dot.SetResourceReference(Shape.FillProperty, "Ink");
                row.Children.Add(dot);
                var text = new TextBlock { FontSize = 13.5, LineHeight = 19, TextWrapping = TextWrapping.Wrap };
                AppendFormattedRuns(text.Inlines, item);
                Grid.SetColumn(text, 1);
                row.Children.Add(text);
                ChangelogContent.Children.Add(row);
            }
        }
    }

    static List<ChangelogSection> ParseReleaseNotes(string? rawNotes)
    {
        var sections = new List<ChangelogSection>();
        foreach (string rawLine in (rawNotes ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0)
                continue;
            if (TryParseHeading(line, out string title))
            {
                sections.Add(new(title, []));
                continue;
            }
            string item = StripListMarker(line);
            if (item.Length == 0)
                continue;
            if (sections.Count == 0) sections.Add(new("", []));
            sections[^1].Items.Add(item);
        }
        sections.RemoveAll(section => section.Items.Count == 0);
        if (sections.Count == 0) sections.Add(new("", [UiText.Get(UiStrings.UpdaterNoNotes)]));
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
        if (PresentationSource.FromVisual(this) is not HwndSource source) return;
        source.AddHook(FrameMessage);
        SetWindowPos(source.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0037);
    }

    IntPtr FrameMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == 0x0083) { handled = true; return IntPtr.Zero; } // WM_NCCALCSIZE
        if (message == 0x0086 && WindowState != WindowState.Minimized) { handled = true; return FrameDefWindowProc(hwnd, message, wParam, new IntPtr(-1)); }
        return IntPtr.Zero;
    }

    static string Size(long bytes) => bytes >= 1L << 30
        ? (bytes / (double)(1L << 30)).ToString("F2", CultureInfo.CurrentCulture) + " GB"
        : (bytes / (double)(1L << 20)).ToString("F0", CultureInfo.CurrentCulture) + " MB";

    async Task ApplyAsync()
    {
        if (download.Step is UpdateStep.Offered or UpdateStep.Failed) { await download.StartAsync(); return; }
        if (applying || download.Step != UpdateStep.Ready) return;
        applying = true;
        ApplyButton.IsEnabled = LaterButton.IsEnabled = false;
        Mascot.Launch();
        try
        {
            download.Launch(reopen: true);
            await exitScout();
        }
        catch (Exception error)
        {
            FailureLog.RecordTolerated(error, "updates-apply");
            applying = false;
            ApplyButton.IsEnabled = LaterButton.IsEnabled = true;
            Detail.Text = UiText.Get(UiStrings.UpdaterLaunchFailed);
        }
    }
}
