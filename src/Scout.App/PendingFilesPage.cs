using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Scout.Core;
namespace Scout;

/// <summary>The files Scout has not read, in groups that say why. The words of the engine stay folded.</summary>
internal sealed class PendingFilesPage : UserControl
{
    internal const int PerGroup = 12;
    internal sealed record Group(UiString Title, IReadOnlyList<string> Paths);
    internal sealed record Reading(IReadOnlyList<Group> Groups, string Technical);

    readonly PageCard summary = new();
    readonly StackPanel groups = new();
    readonly Expander details;
    readonly TextBox technical;
    readonly Action<string> reveal;

    internal PendingFilesPage(Action<string> reveal)
    {
        this.reveal = reveal; details = PageCard.Technical(out technical); details.Visibility = Visibility.Collapsed;
        summary.Say(UiText.Get(UiStrings.PendingReading), "", working: true);
        Content = PageCard.Page(new StackPanel { Children = { summary, groups, details } });
    }

    internal void Fail(string technicalText)
    {
        summary.Say(UiText.Get(UiStrings.PendingFailed), UiText.Get(UiStrings.PendingFailedWhy), quiet: true);
        groups.Children.Clear(); ShowTechnical(technicalText);
    }

    internal void Show(Reading reading)
    {
        int count = reading.Groups.Sum(g => g.Paths.Count);
        if (count == 0) summary.Say(UiText.Get(UiStrings.PendingNone), UiText.Get(UiStrings.PendingNoneWhy), 1);
        else summary.Say(count == 1 ? UiText.Get(UiStrings.PendingOne) : UiText.Get(UiStrings.PendingMany, count), UiText.Get(UiStrings.PendingManyWhy), symbol: "DescriptionMaterialIcon");
        groups.Children.Clear();
        foreach (var group in reading.Groups.Where(g => g.Paths.Count > 0))
        {
            groups.Children.Add(new TextBlock { Text = $"{UiText.Get(group.Title)} · {group.Paths.Count}", FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 20, 4, 6) }.UseTheme(TextBlock.ForegroundProperty, "Muted"));
            // Only what can be looked through is drawn; the technical part has them all.
            foreach (string path in group.Paths.Take(PerGroup)) groups.Children.Add(Row(path));
            if (group.Paths.Count > PerGroup)
                groups.Children.Add(new TextBlock { Text = UiText.Get(UiStrings.PendingMore, group.Paths.Count - PerGroup), FontSize = 12.5, Margin = new Thickness(46, 4, 4, 0) }.UseTheme(TextBlock.ForegroundProperty, "Muted"));
        }
        ShowTechnical(reading.Technical);
    }

    void ShowTechnical(string text) { technical.Text = text; details.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed; }

    FrameworkElement Row(string path)
    {
        var row = new DockPanel { MinHeight = PageRow.Height, Margin = new Thickness(10, 0, 6, 0) };
        var show = PageRow.Action(UiText.Get(UiStrings.ShowLocation), UiIcons.CreateIcon("FolderIcon", 18), () => reveal(path));
        DockPanel.SetDock(show, Dock.Right); row.Children.Add(show);
        var icon = PageRow.Icon(new Hit(Path.GetFileName(path), path, "", "", HitKinds.File)); icon.Margin = new Thickness(0, 0, 12, 0); icon.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(icon);
        row.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 8, 4), ToolTip = path, Children = {
            new TextBlock { Text = Path.GetFileName(path), FontSize = 14.5, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis },
            new TextBlock { Text = PageRow.ShortPath.Of(Path.GetDirectoryName(path) ?? path), FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis }.UseTheme(TextBlock.ForegroundProperty, "Muted") } });
        return row;
    }

    /// <param name="issues">What failed in the last check, one JSON per line.</param>
    /// <param name="deferred">What the engine will try again: blocks of lines that start with the path.</param>
    internal static Reading Read(IEnumerable<string> issues, IReadOnlyList<ExtractionPendingItem> pending, string deferred)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var paths = new Dictionary<UiString, List<string>>();
        void Put(UiString group, string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !seen.Add(path)) return;
            if (!paths.TryGetValue(group, out var list)) paths.Add(group, list = []); list.Add(path);
        }
        var text = new StringBuilder();
        foreach (var item in pending)
        {
            Put(Cause(item.Classification), item.Path);
            text.AppendLine(item.Path).AppendLine($"[{item.Classification}] {item.Reason} (stamp={item.Stamp}, body_stamp={item.BodyStamp}, v={item.BodyVersion}->{item.ExpectedVersion}, epoch={item.ContentEpoch}, availability={item.Availability})").AppendLine();
        }
        foreach (string line in issues)
        {
            try
            {
                using var issue = JsonDocument.Parse(line); var root = issue.RootElement; string? path = root.GetProperty("path").GetString();
                Put(UiStrings.PendingGroupFailed, path);
                text.AppendLine(path).AppendLine(root.GetProperty("phase").GetString() + ": " + root.GetProperty("reason").GetString()).AppendLine();
            }
            catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException) { /* The last line may still be on its way. */ }
        }
        foreach (string block in deferred.Split("\n\n", StringSplitOptions.RemoveEmptyEntries)) Put(UiStrings.PendingGroupRetry, block.Split('\n')[0].Trim());
        text.Append(deferred);
        UiString[] order = [UiStrings.PendingGroupFailed, UiStrings.PendingGroupAccess, UiStrings.PendingGroupAway, UiStrings.PendingGroupRetry, UiStrings.PendingGroupWaiting, UiStrings.PendingGroupKept, UiStrings.PendingGroupExcluded];
        return new(order.Where(paths.ContainsKey).Select(g => new Group(g, paths[g])).ToList(), text.ToString().Trim());
    }

    static UiString Cause(string classification) => classification switch
    {
        "RetainedRepair" => UiStrings.PendingGroupKept,
        "Unavailable" => UiStrings.PendingGroupAway,
        "Excluded" => UiStrings.PendingGroupExcluded,
        "AccessDenied" => UiStrings.PendingGroupAccess,
        "DeadLetter" or "Blocked" => UiStrings.PendingGroupFailed,
        "RetryBackoff" => UiStrings.PendingGroupRetry,
        _ => UiStrings.PendingGroupWaiting
    };
}
