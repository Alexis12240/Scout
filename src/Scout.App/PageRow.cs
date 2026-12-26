using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Scout.Core;
namespace Scout;

/// <summary>A row of Favorites or Folders: icon, text and, at the end, what can be done with it.</summary>
internal static class PageRow
{
    internal const double Height=44;
    static readonly Geometry Handle=Frozen("M 5,9 L 19,9 M 5,15 L 19,15"),Plus=Frozen("M 12,5 L 12,19 M 5,12 L 19,12");
    static Geometry Frozen(string data){var shape=Geometry.Parse(data);shape.Freeze();return shape;}

    /// <param name="actions">They show in the chosen row and under the pointer. The others stay quiet.</param>
    internal static ListBoxItem Create(object value,FrameworkElement icon,string title,string? note,params FrameworkElement[] actions)
    {
        var row=new Grid{MinHeight=Height,Margin=new Thickness(10,0,6,0),Background=Brushes.Transparent};
        row.ColumnDefinitions.Add(new(){Width=new GridLength(36)});row.ColumnDefinitions.Add(new());row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        icon.HorizontalAlignment=HorizontalAlignment.Left;icon.VerticalAlignment=VerticalAlignment.Center;row.Children.Add(icon);
        var text=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,4,8,4)};Grid.SetColumn(text,1);row.Children.Add(text);
        text.Children.Add(new TextBlock{Text=title,FontSize=14.5,FontWeight=FontWeights.Medium,TextTrimming=TextTrimming.CharacterEllipsis}.UseTheme(TextBlock.ForegroundProperty,"Ink"));
        if(note is {Length:>0})text.Children.Add(new TextBlock{Text=note,FontSize=12.5,TextTrimming=TextTrimming.CharacterEllipsis}.UseTheme(TextBlock.ForegroundProperty,"Muted"));
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};Grid.SetColumn(buttons,2);row.Children.Add(buttons);
        foreach(var action in actions)buttons.Children.Add(action);
        var item=new ListBoxItem{Tag=value,Content=row};AutomationProperties.SetName(item,note is {Length:>0}?title+", "+note:title);
        void Show()=>buttons.Visibility=item.IsSelected||item.IsMouseOver||item.IsKeyboardFocusWithin?Visibility.Visible:Visibility.Hidden;
        item.Selected+=(_,_)=>Show();item.Unselected+=(_,_)=>Show();item.MouseEnter+=(_,_)=>Show();item.MouseLeave+=(_,_)=>Show();item.IsKeyboardFocusWithinChanged+=(_,_)=>Show();Show();
        return item;
    }
    internal static Button Action(string name,FrameworkElement icon,Action run)
    {
        var button=new Button{Content=icon,ToolTip=name,Width=32,Height=32,MinHeight=32,Padding=new Thickness(0),Margin=new Thickness(2,0,2,0)};
        button.SetResourceReference(FrameworkElement.StyleProperty,"QuietButton");AutomationProperties.SetName(button,name);
        button.Click+=(_,e)=>{e.Handled=true;run();};return button;
    }
    /// <summary>What the row is dragged by. Moving with Alt and the arrows does the same.</summary>
    internal static Border Grip(string help)
    {
        var grip=new Border{Child=Line(Handle,20,"Muted"),Width=32,Height=32,Background=Brushes.Transparent,Cursor=System.Windows.Input.Cursors.SizeNS,ToolTip=help,Margin=new Thickness(2,0,0,0)};
        AutomationProperties.SetName(grip,help);return grip;
    }
    internal static FrameworkElement Add(string text)=>new StackPanel{Orientation=Orientation.Horizontal,Children={new Border{Child=Line(Plus,18,"Ink"),Margin=new Thickness(0,0,8,0)},new TextBlock{Text=text,VerticalAlignment=VerticalAlignment.Center}}};
    static Viewbox Line(Geometry shape,double size,string brush)=>new(){Width=size,Height=size,IsHitTestVisible=false,Child=new Canvas{Width=24,Height=24,Children={new System.Windows.Shapes.Path{Data=shape,StrokeThickness=1.75,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round}.UseTheme(System.Windows.Shapes.Shape.StrokeProperty,brush)}}};

    /// <summary>The icon Windows gives to it. Until it arrives, or if there is none, the one Scout has for its kind.</summary>
    internal static FrameworkElement Icon(Hit hit,CommandSpec? command=null)
    {
        var frame=new Border{Width=24,Height=24,Child=UiIcons.CreateIcon(UiIcons.KeyForHit(hit,command),20)};
        if(command is null&&!hit.Path.StartsWith("cmd:",StringComparison.Ordinal))Load(frame,hit.Path);
        return frame;
    }
    static async void Load(Border frame,string path)
    {
        try
        {
            if((FileIcons.TryGetCached(path)??await FileIcons.GetAsync(path)) is not {} image)return;
            void Put()=>frame.Child=new Image{Source=image,Width=24,Height=24};
            if(frame.CheckAccess())Put();else _=frame.Dispatcher.BeginInvoke(new Action(Put));
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or ArgumentException){}
    }

    /// <summary>Cuts a long path through the middle, so the folder that matters is always read.</summary>
    internal sealed class ShortPath:IValueConverter
    {
        public object Convert(object value,Type target,object parameter,System.Globalization.CultureInfo culture)=>Of(value as string??"");
        public object ConvertBack(object value,Type target,object parameter,System.Globalization.CultureInfo culture)=>throw new NotSupportedException();
        internal static string Of(string path,int most=58)
        {
            if(path.Length<=most)return path;
            var parts=path.Split('\\',StringSplitOptions.RemoveEmptyEntries);if(parts.Length<3)return path;
            string start=path.StartsWith(@"\\",StringComparison.Ordinal)?@"\\"+parts[0]:parts[0],end=parts[^1];
            for(int i=parts.Length-2;i>0&&start.Length+end.Length+parts[i].Length+4<=most;i--)end=parts[i]+@"\"+end;
            return start+@"\…\"+end;
        }
    }
}
