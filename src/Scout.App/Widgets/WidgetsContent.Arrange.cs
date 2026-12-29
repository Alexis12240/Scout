using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Scout.Glass;
namespace Scout;

/// <summary>Changing the order of the cards. They become short rows, so all of them are in sight, also the ones with
/// nothing to say today.</summary>
public partial class WidgetsContent
{
    const double RowHeight=52,RowPitch=RowHeight+8;

    IReadOnlyList<string> order=OwnWidgets.DefaultOrder;
    Func<string,bool> listed=_=>true;
    Border? held;
    double grabbed;

    /// <summary>The whole order, each time a card lands in another place.</summary>
    internal event Action<IReadOnlyList<string>>? Arranged;
    internal bool IsArranging=>Arranging.Visibility==Visibility.Visible;
    /// <summary>The rows that move out of the way slide. Off when nothing may move.</summary>
    internal bool Slides{get;set;}

    (string Id,StackPanel Section,TextBlock Label,string Glyph)[] Arrangeable=>
    [
        ("agenda",AgendaSection,AgendaLabel,"CalendarGlyph"),("tasks",TaskSection,TaskLabel,"TaskGlyph"),("timer",TimerSection,TimerLabel,"TimerGlyph"),("notes",NotesSection,NotesLabel,"NoteGlyph"),
        ("reading",ReadingSection,ReadingLabel,"BookmarkGlyph"),("copied",CopiedSection,CopiedLabel,"ClipboardGlyph"),("machine",MachineSection,MachineLabel,"ComputerGlyph"),
        ("open",OpenSection,OpenLabel,"OpenGlyph")
    ];

    void PrepareArranging()
    {
        AutomationProperties.SetName(ArrangeButton,English?"Change the order":"Ordenar los widgets");
        ArrangeButton.ToolTip=English?"Change the order":"Ordenar";
        ArrangeDone.Content=English?"Done":"Listo";
        ArrangeRows.PreviewMouseMove+=(_,e)=>
        {
            if(held is null)return;
            e.Handled=true;
            if(e.LeftButton!=MouseButtonState.Pressed){ArrangeRows.ReleaseMouseCapture();return;}
            DragTo(e.GetPosition(ArrangeRows).Y-grabbed);
        };
        ArrangeRows.PreviewMouseLeftButtonUp+=(_,e)=>{if(held is null)return;e.Handled=true;ArrangeRows.ReleaseMouseCapture();};
        ArrangeRows.LostMouseCapture+=(_,_)=>Drop();
    }

    /// <param name="saved">What was kept, which may lack a widget or name one that no longer exists.</param>
    /// <param name="on">Whether a widget can show at all; the others keep their place and have no row.</param>
    internal void ShowOrder(IReadOnlyList<string> saved,Func<string,bool> on)
    {
        order=OwnWidgets.Order(saved);listed=on;
        var sections=Arrangeable.ToDictionary(a=>a.Id,a=>a.Section);
        var wanted=order.Select(id=>sections[id]).ToArray();
        if(Movable.Children.Cast<StackPanel>().SequenceEqual(wanted))return;
        Movable.Children.Clear();
        foreach(var section in wanted)Movable.Children.Add(section);
    }

    void Arrange_Click(object sender,RoutedEventArgs e)
    {
        ArrangeRows.Children.Clear();
        foreach(string id in order.Where(listed))ArrangeRows.Children.Add(Row(Arrangeable.First(a=>a.Id==id)));
        ShowArranging(true);
    }

    void ArrangeDone_Click(object sender,RoutedEventArgs e)=>ShowArranging(false);

    void ShowArranging(bool on)
    {
        Heading.Text=on?English?"Order":"Ordenar":"Widgets";
        Arranging.Visibility=ArrangeDone.Visibility=on?Visibility.Visible:Visibility.Collapsed;
        Cards.Visibility=ArrangeButton.Visibility=on?Visibility.Collapsed:Visibility.Visible;
        if(!on)ArrangeRows.Children.Clear();
    }

    Border Row((string Id,StackPanel Section,TextBlock Label,string Glyph) one)
    {
        string help=English?"Drag to change the order, or press Alt with the arrows":"Arrastra para cambiar el orden, o usa Alt con las flechas";
        System.Windows.Shapes.Path Drawing(string glyph,double size,string brush)
        {
            var path=new System.Windows.Shapes.Path{Data=(Geometry)Resources[glyph],Width=size,Height=size,Stretch=Stretch.Uniform,VerticalAlignment=VerticalAlignment.Center};
            path.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,brush);
            return path;
        }
        var icon=Drawing(one.Glyph,18,"Ink");icon.Margin=new Thickness(2,0,14,0);
        var grip=Drawing("GripGlyph",16,"Muted");DockPanel.SetDock(grip,Dock.Right);
        var row=new Border
        {
            Tag=one.Id,Style=(Style)Resources["Card"],Height=RowHeight,Padding=new Thickness(14,0,16,0),Margin=new Thickness(0,0,0,RowPitch-RowHeight),
            Focusable=true,Cursor=Cursors.SizeNS,ToolTip=help,RenderTransform=new TranslateTransform(),
            Child=new DockPanel{Children={icon,grip,new TextBlock{Text=one.Label.Text,FontSize=14.5,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis}}}
        };
        AutomationProperties.SetName(row,one.Label.Text+". "+help);
        row.MouseLeftButtonDown+=(_,e)=>
        {
            e.Handled=true;row.Focus();
            if(!ArrangeRows.CaptureMouse())return;
            Lift(row,e.GetPosition(row).Y);
        };
        row.KeyDown+=(_,e)=>
        {
            var key=e.Key==Key.System?e.SystemKey:e.Key;
            if(Keyboard.Modifiers!=ModifierKeys.Alt||key is not(Key.Up or Key.Down)||held is not null)return;
            e.Handled=true;
            if(Step(row,key==Key.Up?-1:1))Tell();
        };
        return row;
    }

    internal void Lift(Border row,double at)
    {
        held=row;grabbed=at;
        Panel.SetZIndex(row,1);
        row.SetResourceReference(Border.BackgroundProperty,"RowHeld");
        if(slides.TryGetValue(row,out var run))run.Stop();
        Place(row).Y=0;
    }

    /// <summary>The row follows the hand, and its neighbours give way as it passes their middle.</summary>
    /// <param name="top">Where the top of the row would be, from the top of the list.</param>
    internal void DragTo(double top)
    {
        if(held is not {} row)return;
        int last=ArrangeRows.Children.Count-1;
        top=Math.Clamp(top,0,last*RowPitch);
        int target=(int)Math.Round(top/RowPitch);
        while(ArrangeRows.Children.IndexOf(row) is var at&&at!=target)Step(row,Math.Sign(target-at));
        Place(row).Y=top-target*RowPitch;
    }

    internal void Drop()
    {
        if(held is not {} row)return;
        held=null;
        Panel.SetZIndex(row,0);
        row.ClearValue(Border.BackgroundProperty);
        double left=Place(row).Y;
        Place(row).Y=0;
        Slide(row,left);
        Tell();
    }

    // The neighbour is the one taken out and put back, so the row in the hand keeps the pointer and the keyboard.
    bool Step(Border row,int delta)
    {
        int from=ArrangeRows.Children.IndexOf(row),to=from+delta;
        if(to<0||to>=ArrangeRows.Children.Count)return false;
        var other=(Border)ArrangeRows.Children[to];
        ArrangeRows.Children.RemoveAt(to);ArrangeRows.Children.Insert(from,other);
        Slide(other,delta*RowPitch);
        return true;
    }

    readonly System.Runtime.CompilerServices.ConditionalWeakTable<Border,SpringRun> slides=new();

    /// <param name="by">How far its new place is from where it was. One that was still on its way goes on from there.</param>
    void Slide(Border row,double by)
    {
        if(!Slides||by==0)return;
        var place=Place(row);
        var run=slides.GetValue(row,moved=>new(y=>place.Y=y,near:0.3));
        if(run.Running)run.Shift(by);
        run.To(0,Spring.Shape with{Bounce=0},by);
    }

    static TranslateTransform Place(Border row)=>(TranslateTransform)row.RenderTransform;

    void Tell()
    {
        var now=OwnWidgets.Arrange(order,[..ArrangeRows.Children.Cast<Border>().Select(row=>(string)row.Tag)]);
        if(now.SequenceEqual(order))return;
        ShowOrder(now,listed);
        Arranged?.Invoke(now);
    }
}
