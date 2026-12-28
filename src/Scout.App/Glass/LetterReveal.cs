using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace Scout.Glass;

/// <summary>A short phrase that comes into focus letter by letter, each one in the place it already has in the line. Only for a moment that
/// happens once. The phrase itself is there from the beginning for whoever listens to the screen.</summary>
internal sealed class LetterReveal : Adorner
{
    internal static readonly TimeSpan Letter = TimeSpan.FromMilliseconds(400), Whole = TimeSpan.FromMilliseconds(900);
    static readonly TimeSpan most = TimeSpan.FromMilliseconds(31);
    const double Blur = 6.0, Below = 9.0;

    readonly TextBlock phrase;
    readonly AdornerLayer layer;
    readonly Canvas letters = new() { IsHitTestVisible = false };
    bool gone;

    LetterReveal(TextBlock phrase, AdornerLayer layer) : base(phrase)
    {
        this.phrase = phrase;
        this.layer = layer;
        IsHitTestVisible = false;
        AddVisualChild(letters);
    }

    /// <summary>How long after the one before each letter starts, so that a long phrase does not take longer than a short one.</summary>
    internal static TimeSpan Between(int count) =>
        count < 2 ? TimeSpan.Zero : TimeSpan.FromTicks(Math.Min(most.Ticks, (Whole - Letter).Ticks / (count - 1)));

    /// <returns>What is running, to cut it short, or null when nothing may move.</returns>
    internal static LetterReveal? Play(TextBlock phrase, TimeSpan wait)
    {
        if (!Motion.Enabled || !phrase.IsVisible || phrase.Text.Length == 0 || AdornerLayer.GetAdornerLayer(phrase) is not { } layer) return null;
        phrase.UpdateLayout();
        var places = Places(phrase);
        if (places.Count == 0) return null;
        var reveal = new LetterReveal(phrase, layer);
        var step = Between(places.Count);
        for (int i = 0; i < places.Count; i++) reveal.Add(places[i].Text, places[i].At, wait + step * i, last: i == places.Count - 1);
        phrase.Opacity = 0;
        layer.Add(reveal);
        phrase.Unloaded += reveal.Leave;
        return reveal;
    }

    static List<(string Text, Rect At)> Places(TextBlock phrase)
    {
        var places = new List<(string, Rect)>();
        for (var at = phrase.ContentStart.GetInsertionPosition(LogicalDirection.Forward); at is not null && at.CompareTo(phrase.ContentEnd) < 0;)
        {
            if (at.GetNextInsertionPosition(LogicalDirection.Forward) is not { } next) break;
            // An accent that is written apart goes with its letter.
            string text = new TextRange(at, next).Text;
            if (!string.IsNullOrWhiteSpace(text)) places.Add((text, at.GetCharacterRect(LogicalDirection.Forward)));
            at = next;
        }
        return places;
    }

    void Add(string text, Rect at, TimeSpan wait, bool last)
    {
        var haze = new BlurEffect { Radius = Blur, RenderingBias = RenderingBias.Performance };
        var rise = new TranslateTransform(0, Below);
        var letter = new TextBlock
        {
            Text = text, Opacity = 0, Effect = haze, RenderTransform = rise,
            FontFamily = phrase.FontFamily, FontSize = phrase.FontSize, FontWeight = phrase.FontWeight, FontStyle = phrase.FontStyle, Foreground = phrase.Foreground,
            UseLayoutRounding = false
        };
        Canvas.SetLeft(letter, at.X); Canvas.SetTop(letter, at.Y);
        letters.Children.Add(letter);
        var clear = new DoubleAnimation(Blur, 0, Letter) { BeginTime = wait };
        clear.Completed += (_, _) => { letter.Effect = null; if (last) Leave(); };
        haze.BeginAnimation(BlurEffect.RadiusProperty, clear);
        letter.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Letter) { BeginTime = wait });
        var up = Motion.To(0, Spring.Page, Below);
        up.BeginTime = wait;
        rise.BeginAnimation(TranslateTransform.YProperty, up);
    }

    void Leave(object sender, RoutedEventArgs e) => Leave();

    /// <summary>The phrase stays, whole.</summary>
    internal void Leave()
    {
        if (gone) return;
        gone = true;
        phrase.Unloaded -= Leave;
        phrase.ClearValue(OpacityProperty);
        layer.Remove(this);
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => letters;
    protected override Size MeasureOverride(Size constraint) { letters.Measure(AdornedElement.RenderSize); return AdornedElement.RenderSize; }
    protected override Size ArrangeOverride(Size size) { letters.Arrange(new Rect(size)); return size; }
}
