using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
namespace Scout;

/// <summary>The two or three parts of a page as one selector: a track with the chosen part lit, as in the preview.</summary>
internal static class PageSegments
{
    const string Names = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";
    static readonly ControlTemplate Track = (ControlTemplate)XamlReader.Parse($@"<ControlTemplate {Names} TargetType='TabControl'>
<Grid KeyboardNavigation.TabNavigation='Local'><Grid.RowDefinitions><RowDefinition Height='Auto'/><RowDefinition Height='*'/></Grid.RowDefinitions>
<Border HorizontalAlignment='Left' CornerRadius='18' Padding='2' Background='{{DynamicResource GlassControlFill}}'><StackPanel Orientation='Horizontal' IsItemsHost='True' KeyboardNavigation.TabIndex='1'/></Border>
<ContentPresenter Grid.Row='1' ContentSource='SelectedContent' KeyboardNavigation.TabIndex='2'/></Grid></ControlTemplate>");
    static readonly Style Part = (Style)XamlReader.Parse($@"<Style {Names} TargetType='TabItem'><Setter Property='FocusVisualStyle' Value='{{x:Null}}'/><Setter Property='Foreground' Value='{{DynamicResource Muted}}'/>
<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='TabItem'><Border x:Name='Fill' MinHeight='32' Padding='16,0' CornerRadius='16' Background='Transparent' BorderThickness='1.5' BorderBrush='Transparent'>
<ContentPresenter ContentSource='Header' VerticalAlignment='Center' TextElement.Foreground='{{TemplateBinding Foreground}}'/></Border><ControlTemplate.Triggers>
<Trigger Property='IsMouseOver' Value='True'><Setter Property='Foreground' Value='{{DynamicResource Ink}}'/></Trigger>
<Trigger Property='IsSelected' Value='True'><Setter TargetName='Fill' Property='Background' Value='{{DynamicResource SelectionBrush}}'/><Setter Property='Foreground' Value='{{DynamicResource Ink}}'/></Trigger>
<Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Fill' Property='BorderBrush' Value='{{DynamicResource Accent}}'/></Trigger>
</ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>");

    internal static TabControl Create() => new TabControl { Template = Track, ItemContainerStyle = Part, FontSize = 13 }.UseTheme(Control.ForegroundProperty, "Ink");
}
