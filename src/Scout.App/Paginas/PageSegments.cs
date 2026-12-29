using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Markup;
using Scout.Glass;
namespace Scout;

/// <summary>The two or three parts of a page, chosen with the same selector as everywhere else.</summary>
internal static class PageSegments
{
    const string Names = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";
    static readonly ControlTemplate Track = (ControlTemplate)XamlReader.Parse($@"<ControlTemplate {Names} TargetType='TabControl'>
<Grid><Grid.RowDefinitions><RowDefinition Height='Auto'/><RowDefinition Height='*'/></Grid.RowDefinitions><Border x:Name='Row' Margin='4,4,4,0'/>
<ContentPresenter Grid.Row='1' x:Name='PART_SelectedContentHost' ContentSource='SelectedContent'/></Grid></ControlTemplate>");
    static readonly DependencyPropertyDescriptor Header = DependencyPropertyDescriptor.FromProperty(HeaderedContentControl.HeaderProperty, typeof(TabItem));

    internal static TabControl Create() => Dress(new TabControl { FontSize = 12.5 }.UseTheme(Control.ForegroundProperty, "Ink"));

    /// <summary>Gives these pages the selector. Their names are followed when the language changes.</summary>
    internal static TabControl Dress(TabControl pages)
    {
        var row = new LiquidSegments();
        bool filling = false;
        void Fill()
        {
            filling = true;
            // Without its own row of tabs, nothing else opens the first page.
            if (pages.SelectedIndex < 0 && pages.HasItems) pages.SelectedIndex = 0;
            row.SetItems(pages.Items.OfType<TabItem>().Select((page, index) => (index.ToString(), page.Header as string ?? "")).ToArray());
            row.SelectedKey = pages.SelectedIndex.ToString();
            filling = false;
        }
        void Renamed(object? sender, EventArgs e) => Fill();
        row.SelectionChanged += (_, key) => { if (!filling) pages.SelectedIndex = int.Parse(key); };
        pages.SelectionChanged += (_, e) => { if (e.OriginalSource == pages) row.SelectedKey = pages.SelectedIndex.ToString(); };
        pages.Loaded += (_, _) =>
        {
            foreach (var page in pages.Items.OfType<TabItem>()) { Header.RemoveValueChanged(page, Renamed); Header.AddValueChanged(page, Renamed); }
            Fill();
        };
        pages.Unloaded += (_, _) => { foreach (var page in pages.Items.OfType<TabItem>()) Header.RemoveValueChanged(page, Renamed); };
        pages.Template = Track;
        pages.ApplyTemplate();
        ((Border)pages.Template.FindName("Row", pages)).Child = row;
        return pages;
    }
}
