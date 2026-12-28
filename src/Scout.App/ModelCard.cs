using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Scout.Core;
namespace Scout;

internal enum ModelState { Missing, Partial, Downloading, Installed, InUse, Failed }

/// <summary>A model: what it does, what it weighs, how it is and the one thing to do with it.</summary>
internal sealed class ModelCard : Border
{
    static readonly Geometry Check = Frozen("M 5,12.5 L 10,17.5 L 19,7");
    static Geometry Frozen(string data) { var shape = Geometry.Parse(data); shape.Freeze(); return shape; }

    internal Button Download { get; } = new() { MinWidth = 120, Margin = new Thickness(0, 0, 8, 0) };
    internal Button Use { get; } = new() { MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
    internal Button Remove { get; } = new() { MinWidth = 90, Margin = new Thickness(0) };
    readonly TextBlock status = new() { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    readonly Grid mark = new() { Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly Border done;
    readonly Ellipse failed = new() { Width = 8, Height = 8 };
    readonly StatusRing ring = new() { Margin = new Thickness(0, 0, 4, 0) };
    readonly WrapPanel buttons = new() { Margin = new Thickness(0, 12, 0, 0) };

    internal ModelCard(string name, long bytes, params string[] details)
    {
        CornerRadius = new CornerRadius(13); Padding = new Thickness(16, 14, 16, 16); Margin = new Thickness(0, 0, 0, 8);
        SetResourceReference(BackgroundProperty, "GlassControlFill");
        var body = new StackPanel(); Child = body;
        body.Children.Add(new TextBlock { Text = bytes > 0 ? name + " · " + StorageUsage.FormatBytes(bytes) : name, FontSize = 14.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        foreach (string detail in details)
            body.Children.Add(new TextBlock { Text = detail, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) }.UseTheme(TextBlock.ForegroundProperty, "Muted"));
        // The check is drawn over a green circle, so it is told apart without the color.
        var tick = new Path { Data = Check, StrokeThickness = 3, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, Stroke = Brushes.Black };
        done = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = Green, Child = new Viewbox { Width = 14, Height = 14, Child = new Canvas { Width = 24, Height = 24, Children = { tick } } } };
        failed.SetResourceReference(Shape.FillProperty, "WarningBrush");
        mark.Children.Add(done); mark.Children.Add(failed); mark.Children.Add(ring);
        var line = new DockPanel { Margin = new Thickness(0, 12, 0, 0) }; DockPanel.SetDock(mark, Dock.Left); line.Children.Add(mark); line.Children.Add(status); body.Children.Add(line);
        Use.Content = UiText.Get(UiStrings.ModelsUse); Use.SetResourceReference(StyleProperty, "PrimaryButton");
        Remove.Content = ButtonContent.WithTrash(UiText.Get(UiStrings.ModelsRemove)); Remove.SetResourceReference(StyleProperty, "DestroyButton");
        AutomationProperties.SetName(Use, UiText.Get(UiStrings.ModelsUse) + " " + name); AutomationProperties.SetName(Remove, UiText.Get(UiStrings.ModelsRemove) + " " + name);
        buttons.Children.Add(Download); buttons.Children.Add(Use); buttons.Children.Add(Remove); body.Children.Add(buttons);
        Tag = name;
    }

    static readonly Brush Green = MakeGreen();
    static Brush MakeGreen() { var brush = new SolidColorBrush(Color.FromRgb(0x6F, 0xD6, 0x8A)); brush.Freeze(); return brush; }

    /// <param name="share">What is already downloaded, from 0 to 1.</param>
    /// <param name="removable">The ones that come with Scout stay.</param>
    internal void Show(ModelState state, string text, double share, bool removable, bool canUse = true)
    {
        status.Text = text;
        done.Visibility = state is ModelState.Installed or ModelState.InUse ? Visibility.Visible : Visibility.Collapsed;
        failed.Visibility = state == ModelState.Failed ? Visibility.Visible : Visibility.Collapsed;
        ring.Visibility = state == ModelState.Downloading ? Visibility.Visible : Visibility.Collapsed; ring.Fraction = share; ring.IsActive = state == ModelState.Downloading;
        mark.Visibility = state is ModelState.Missing or ModelState.Partial ? Visibility.Collapsed : Visibility.Visible;
        bool have = state is ModelState.Installed or ModelState.InUse;
        Download.Visibility = have ? Visibility.Collapsed : Visibility.Visible;
        // A list full of tinted buttons has no main one: only what is ready to use is tinted.
        Download.SetResourceReference(StyleProperty, "SecondaryButton");
        Download.Content = UiText.Get(state == ModelState.Downloading ? UiStrings.ModelsCancel : share > 0 ? UiStrings.ModelsResume : UiStrings.ModelsDownload);
        AutomationProperties.SetName(Download, (string)Download.Content + " " + Tag);
        // The one in use has no button: the check and the words say it.
        Use.Visibility = state == ModelState.Installed ? Visibility.Visible : Visibility.Collapsed; Use.IsEnabled = canUse;
        Remove.Visibility = removable && state != ModelState.Downloading && (have || share > 0) ? Visibility.Visible : Visibility.Collapsed;
        buttons.Visibility = state == ModelState.InUse && !removable ? Visibility.Collapsed : Visibility.Visible;
    }

    internal static bool AskToRemove(Window owner, CatalogModel model) => ConfirmDialog.Ask(owner, new Question(UiText.Get(UiStrings.AskRemoveModel, model.Name), UiText.Get(UiStrings.AskRemoveModelAfter, StorageUsage.FormatBytes(model.TotalBytes)), UiText.Get(UiStrings.AskRemoveModelAction), Destroys: true));
}
