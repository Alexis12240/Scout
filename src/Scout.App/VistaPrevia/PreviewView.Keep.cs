using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Scout;

// What was found stays in sight when the document changes its size: big from the side of the list, back there, or with the window.
// Another width puts everything at another height, so keeping how far down the document was loses it.
public partial class PreviewView
{
    /// <summary>Leaves what was found in the middle again. Null when the document is not at a place that was looked for.</summary>
    Action? keep;
    PreviewSurface keepSurface;
    /// <summary>How far down the document was when somebody began to move it. Null while nobody has.</summary>
    double? leftAt;
    /// <summary>Times that somebody has moved the document.</summary>
    int moves;
    bool keepAsked;

    void InitializeKeep()
    {
        AddHandler(PreviewMouseWheelEvent, new MouseWheelEventHandler((_, _) => MovedByHand()), true);
        AddHandler(PreviewMouseDownEvent, new MouseButtonEventHandler((_, e) => { if (IsDocument(e.OriginalSource)) MovedByHand(); }), true);
        AddHandler(PreviewKeyDownEvent, new KeyEventHandler((_, e) =>
        {
            if (e.OriginalSource is not TextBox && e.Key is Key.Up or Key.Down or Key.Left or Key.Right or Key.PageUp or Key.PageDown or Key.Home or Key.End or Key.Space) MovedByHand();
        }), true);
        foreach (var part in new FrameworkElement[] { Text, PaperHost, SlidesScroller, SheetGridHost }) part.SizeChanged += (_, e) => { if (Matters(e)) KeepInSight(); };
    }

    /// <summary>What was found is in the middle: a line more or less under the document does not take it out of sight.</summary>
    static bool Matters(SizeChangedEventArgs e) => Math.Abs(e.NewSize.Width - e.PreviousSize.Width) >= 1 || Math.Abs(e.NewSize.Height - e.PreviousSize.Height) > 40;

    // The buttons over the document do not move it.
    bool IsDocument(object source) => source is Visual at && new FrameworkElement[] { PdfPanel, TextPanel, PaperHost, OfficePanel }.Any(part => part.IsAncestorOf(at));

    /// <summary>The document is now at a place that was looked for.</summary>
    /// <param name="again">Goes to the same place, with the size that it has then.</param>
    void Keep(Action again)
    {
        keep = again;
        keepSurface = currentSurface;
        leftAt = null;
    }

    void MovedByHand()
    {
        moves++;
        if (keep is not null) leftAt ??= Reader()?.VerticalOffset;
    }

    /// <summary>What was found is still being read: nobody has moved the document, or so little that it is still in sight.</summary>
    bool Keeps => keep is not null && keepSurface == currentSurface && (leftAt is not { } at || Reader() is { } view && Math.Abs(view.VerticalOffset - at) < view.ViewportHeight * .4);

    ScrollViewer? Reader() => currentSurface switch
    {
        PreviewSurface.Pdf => pdfViewer,
        PreviewSurface.Text => ScrollerOf(Text),
        PreviewSurface.Paper => PaperHost.Children.OfType<ScrollViewer>().FirstOrDefault(),
        PreviewSurface.Office => ScrollerOf(officeIsPowerPoint ? SlidesScroller : activeSheetList is { } list ? list : SheetGridHost),
        _ => null
    };

    void KeepInSight()
    {
        if (keepAsked || !Keeps) return;
        keepAsked = true;
        leftAt = null;
        // Nothing has a place until the new size is laid out.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            keepAsked = false;
            if (!cancellation.IsCancellationRequested && Keeps) keep!();
        });
    }
}
