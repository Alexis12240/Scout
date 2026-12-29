using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace Scout.Glass;

/// <summary>
/// A row that is made when its turn comes. A search brings ten rows at once, and making them all in one frame stops everything
/// else that is moving: each frame makes the ones it has time for, from the top. Meanwhile the row already has its place,
/// its height and its selection.
/// </summary>
public sealed class RowInTurn : Decorator
{
    /// <summary>What a frame may spend on rows. At 144 Hz a frame lasts almost 7 ms and the glass needs the rest.</summary>
    internal const double FrameMs = 2.5;

    static readonly Queue<RowInTurn> waiting = new();
    static readonly Stopwatch spent = new();
    static bool attached;

    public static readonly DependencyProperty RowProperty = DependencyProperty.Register(nameof(Row), typeof(DataTemplate), typeof(RowInTurn),
        new PropertyMetadata(null, (sender, e) => { if (((RowInTurn)sender).Child is ContentPresenter made) made.ContentTemplate = (DataTemplate?)e.NewValue; }));
    public static readonly DependencyProperty RoomProperty = DependencyProperty.Register(nameof(Room), typeof(double), typeof(RowInTurn),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public DataTemplate? Row { get => (DataTemplate?)GetValue(RowProperty); set => SetValue(RowProperty, value); }
    /// <summary>The height of the row, which it has before it is made.</summary>
    public double Room { get => (double)GetValue(RoomProperty); set => SetValue(RoomProperty, value); }

    /// <summary>Rows still to be made.</summary>
    internal static int Waiting => waiting.Count;

    bool queued;
    Size asked;

    protected override Size MeasureOverride(Size available)
    {
        // Out of sight or without movement there is nothing to stop.
        if (Child is null && (!Motion.Enabled || !IsVisible || waiting.Count == 0 && spent.Elapsed.TotalMilliseconds < FrameMs)) Make(available);
        if (Child is not null) return base.MeasureOverride(available);
        asked = available;
        if (!queued) { queued = true; waiting.Enqueue(this); }
        Attach();
        return new Size(0, Room);
    }

    void Make(Size available)
    {
        // The first row of a frame starts its count, which the next frame clears.
        Attach();
        spent.Start();
        try
        {
            var made = new ContentPresenter { ContentTemplate = Row };
            made.SetBinding(ContentPresenter.ContentProperty, new Binding());
            Child = made;
            made.Measure(available);
        }
        finally { spent.Stop(); }
    }

    static void Attach()
    {
        if (attached) return;
        attached = true;
        CompositionTarget.Rendering += Turn;
    }

    static void Turn(object? sender, EventArgs e)
    {
        spent.Reset();
        if (waiting.Count == 0) { attached = false; CompositionTarget.Rendering -= Turn; return; }
        do
        {
            var next = waiting.Dequeue();
            next.queued = false;
            if (next.Child is not null) continue;
            // Taken away by the list before its turn, it asks again if it comes back.
            if (next.IsVisible) next.Make(next.asked);
            next.InvalidateMeasure();
        }
        while (waiting.Count > 0 && spent.Elapsed.TotalMilliseconds < FrameMs);
    }
}
