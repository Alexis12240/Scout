using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Scout.Core;

namespace Scout;

/// <summary>
/// Lets the text of a drawn slide be chosen with the mouse and copied: a drag, two clicks for a word, three for a paragraph and Ctrl A for all.
/// Its lines are those that <see cref="SlideArt"/> marks with what separates them from the next one.
/// </summary>
internal sealed class SlideSelection
{
    static readonly Brush Wash = Frozen(Color.FromArgb(0x66, 0x3B, 0x82, 0xF6));

    readonly Canvas slide;
    readonly Action<SlideSelection> taken;
    readonly List<TextBlock> lines = [];
    readonly Path wash = new() { Fill = Wash, IsHitTestVisible = false };
    (int Line, TextPointer At)? anchor, head;

    internal static Action<string> Copied = text => Clipboard.SetDataObject(text, true);

    public SlideSelection(Canvas slide, Action<SlideSelection> taken)
    {
        this.slide = slide;
        this.taken = taken;
        Collect(slide);
        if (lines.Count == 0) return;
        slide.Children.Add(wash);
        slide.Focusable = true;
        slide.FocusVisualStyle = null;
        slide.Background ??= Brushes.Transparent;
        // Taking the keys must not move what is being read.
        slide.RequestBringIntoView += (_, e) => e.Handled = true;
        slide.MouseLeftButtonDown += Pressed;
        slide.MouseMove += Moved;
        slide.MouseLeftButtonUp += (_, _) => { if (slide.IsMouseCaptured) slide.ReleaseMouseCapture(); };
        slide.PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            if (e.Key == Key.C && Text.Length > 0) { Copy(); e.Handled = true; }
            else if (e.Key == Key.A) { All(); e.Handled = true; }
        };
        var copy = new MenuItem { Header = UiText.Get(UiStrings.PdfCopySelection), InputGestureText = "Ctrl C" };
        copy.Click += (_, _) => Copy();
        var menu = new ContextMenu();
        menu.Items.Add(copy);
        menu.Opened += (_, _) => copy.IsEnabled = Text.Length > 0;
        slide.ContextMenu = menu;
    }

    public string Text
    {
        get
        {
            if (Range() is not var (from, to)) return "";
            var text = new StringBuilder();
            for (int i = from.Line; i <= to.Line; i++)
            {
                var line = lines[i];
                text.Append(new TextRange(i == from.Line ? from.At : line.ContentStart, i == to.Line ? to.At : line.ContentEnd).Text);
                if (i < to.Line) text.Append((string)line.Tag);
            }
            return text.ToString().Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
        }
    }

    public void All()
    {
        if (lines.Count == 0) return;
        Take();
        anchor = (0, lines[0].ContentStart);
        head = (lines.Count - 1, lines[^1].ContentEnd);
        Show();
    }

    /// <summary>From a letter of a line to a letter of another one.</summary>
    internal void Choose(TextBlock from, int first, TextBlock to, int last)
    {
        anchor = (lines.IndexOf(from), Letter(from, first));
        head = (lines.IndexOf(to), Letter(to, last));
        Show();

        static TextPointer Letter(TextBlock line, int index)
        {
            var at = line.ContentStart.GetInsertionPosition(LogicalDirection.Forward);
            while (index-- > 0 && at.GetNextInsertionPosition(LogicalDirection.Forward) is { } next) at = next;
            return at;
        }
    }

    public void Clear()
    {
        anchor = head = null;
        wash.Data = null;
    }

    void Copy()
    {
        // Another program may have the clipboard open; what was chosen stays, to try again.
        try { if (Text is { Length: > 0 } text) Copied(text); }
        catch (ExternalException) { }
    }

    void Take()
    {
        slide.Focus();
        taken(this);
    }

    void Collect(DependencyObject from)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(from).OfType<UIElement>())
            if (child is TextBlock { Tag: string } line) lines.Add(line);
            else if (child is Panel or Decorator) Collect(child);
    }

    void Pressed(object sender, MouseButtonEventArgs e)
    {
        Take();
        if (Nearest(e) is not var (line, at, distance)) return;
        if (distance > 24) { Clear(); e.Handled = true; return; }
        if (e.ClickCount == 2) (anchor, head) = ((line, Edge(at, -1)), (line, Edge(at, 1)));
        else if (e.ClickCount >= 3) (anchor, head) = ((line, lines[line].ContentStart), (line, lines[line].ContentEnd));
        else
        {
            if (Keyboard.Modifiers != ModifierKeys.Shift || anchor is null) anchor = (line, at);
            head = (line, at);
            slide.CaptureMouse();
        }
        Show();
        e.Handled = true;
    }

    void Moved(object sender, MouseEventArgs e)
    {
        if (Nearest(e) is not var (line, at, distance)) return;
        slide.Cursor = distance <= 0 || slide.IsMouseCaptured ? Cursors.IBeam : null;
        if (!slide.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
        head = (line, at);
        Show();
    }

    (int Line, TextPointer At, double Distance)? Nearest(MouseEventArgs e)
    {
        (int, TextPointer, double)? best = null;
        double least = double.MaxValue;
        for (int i = 0; i < lines.Count; i++)
        {
            var point = e.GetPosition(lines[i]);
            double x = Math.Max(0, Math.Max(-point.X, point.X - lines[i].ActualWidth)), y = Math.Max(0, Math.Max(-point.Y, point.Y - lines[i].ActualHeight)), distance = Math.Sqrt(x * x + y * y);
            if (distance >= least || lines[i].GetPositionFromPoint(point, true) is not { } at) continue;
            least = distance;
            best = (i, at.GetInsertionPosition(LogicalDirection.Forward), distance);
        }
        return best;
    }

    // To where the word ends on one side: the letters and numbers that are together.
    static TextPointer Edge(TextPointer from, int way)
    {
        var at = from;
        while (at.GetNextInsertionPosition(way > 0 ? LogicalDirection.Forward : LogicalDirection.Backward) is { } next)
        {
            string letter = way > 0 ? new TextRange(at, next).Text : new TextRange(next, at).Text;
            if (letter.Length == 0 || !char.IsLetterOrDigit(letter[0])) break;
            at = next;
        }
        return at;
    }

    ((int Line, TextPointer At) From, (int Line, TextPointer At) To)? Range()
    {
        if (anchor is not { } a || head is not { } b) return null;
        return a.Line < b.Line || a.Line == b.Line && a.At.CompareTo(b.At) <= 0 ? (a, b) : (b, a);
    }

    void Show()
    {
        if (Range() is not var (from, to)) { wash.Data = null; return; }
        var all = new GeometryGroup { FillRule = FillRule.Nonzero };
        for (int i = from.Line; i <= to.Line; i++)
        {
            var line = lines[i];
            if (!line.IsArrangeValid || !slide.IsAncestorOf(line)) continue;
            var move = line.TransformToAncestor(slide);
            Point origin = move.Transform(new Point()), across = move.Transform(new Point(1, 0)), down = move.Transform(new Point(0, 1));
            var place = new MatrixTransform(across.X - origin.X, across.Y - origin.Y, down.X - origin.X, down.Y - origin.Y, origin.X, origin.Y);
            TextPointer at = i == from.Line ? from.At : line.ContentStart, end = i == to.Line ? to.At : line.ContentEnd;
            var row = Rect.Empty;
            at = at.GetInsertionPosition(LogicalDirection.Forward);
            while (at.CompareTo(end) < 0 && at.GetNextInsertionPosition(LogicalDirection.Forward) is { } next)
            {
                Rect left = at.GetCharacterRect(LogicalDirection.Forward), right = next.GetCharacterRect(LogicalDirection.Backward);
                at = next;
                if (left.IsEmpty || right.IsEmpty) continue;
                // A letter that starts another row gives its own edge on the row above.
                if (right.Top >= left.Bottom - 1) continue;
                var letter = new Rect(new Point(Math.Min(left.X, right.X), left.Top), new Point(Math.Max(left.X, right.X), left.Bottom));
                if (row.IsEmpty) row = letter;
                else if (letter.Top < row.Bottom - 1 && letter.Bottom > row.Top + 1) row.Union(letter);
                else { Add(row); row = letter; }
            }
            if (!row.IsEmpty) Add(row);
            void Add(Rect one) => all.Children.Add(new RectangleGeometry(one) { Transform = place });
        }
        wash.Data = all;
    }

    static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
