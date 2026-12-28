using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
namespace Scout;

/// <summary>What goes inside a button besides its text: the key that does the same, or the icon that says it deletes.</summary>
internal static class ButtonContent
{
    /// <summary>The key goes in its own chip, never inside the text.</summary>
    internal static FrameworkElement WithKey(string text,string key)
    {
        var chip=new Border{Child=new TextBlock{Text=key,FontSize=12},Margin=new Thickness(8,0,0,0),VerticalAlignment=VerticalAlignment.Center};
        chip.SetResourceReference(FrameworkElement.StyleProperty,"KeyChip");
        return Row(new TextBlock{Text=text,VerticalAlignment=VerticalAlignment.Center},chip);
    }
    /// <summary>For the buttons that delete. The icon has the color of the text.</summary>
    internal static FrameworkElement WithTrash(string text)
    {
        var icon=new Path{IsHitTestVisible=false};
        icon.SetResourceReference(Path.DataProperty,"TrashMaterialIcon");icon.SetBinding(Shape.FillProperty,new Binding{Path=new PropertyPath(TextElement.ForegroundProperty),RelativeSource=RelativeSource.Self});
        var box=new Viewbox{Width=16,Height=16,Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Center,Child=new Canvas{Width=24,Height=24,Children={icon}}};
        return Row(box,new TextBlock{Text=text,VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap});
    }
    static StackPanel Row(params UIElement[] parts)
    {
        var row=new StackPanel{Orientation=Orientation.Horizontal};
        foreach(var part in parts)row.Children.Add(part);
        return row;
    }
}
