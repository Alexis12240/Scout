using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Scout.Core;

namespace Scout;

public partial class PreviewView
{
    // Only seen in passing: it does not count as the place where the reading was left.
    bool beside, glance;
    string factOfDocument = "", factOfFile = "";

    /// <summary>
    /// The small form, at the side of the results: the name, one fact below it and the document. The tools wait for the big one.
    /// </summary>
    internal bool Beside
    {
        get => beside;
        set
        {
            if (beside == value) return;
            beside = value;
            glance = value && (glance || pdfItems.Count == 0);
            Frame.Margin = value ? new Thickness(18, 12, 8, 10) : new Thickness(14);
            HeaderRow.Margin = new Thickness(0, 0, 0, value ? 10 : 12);
            CloseButton.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            MaximizeButton.Margin = value ? new Thickness(8, 0, 0, 0) : new Thickness(8, 0, 8, 0);
            DockPanel.SetDock(Fact, value ? Dock.Bottom : Dock.Right);
            Fact.Margin = value ? new Thickness(0, 3, 0, 0) : new Thickness(12, 2, 16, 0);
            if (value) Note.Visibility = Visibility.Collapsed; else Note.ClearValue(VisibilityProperty);
            ShowMaximize(!value && stateSource is { WindowState: WindowState.Maximized });
            ShowTools();
            PaintFact();
            if (pdfItems.Count > 0) LayoutPdf(true);
        }
    }

    /// <summary>Beside the list, what the file is, to tell it from the others; big, how long the document is.</summary>
    void PaintFact()
    {
        Fact.Text = beside && factOfFile.Length > 0 ? factOfFile : factOfDocument;
        Fact.Visibility = Fact.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    async Task ReadFileFactAsync(string path)
    {
        var token = cancellation.Token;
        string read = await Task.Run(() =>
        {
            try
            {
                var file = new FileInfo(path);
                string kind = file.Extension.TrimStart('.').ToUpperInvariant();
                return (kind.Length > 0 ? kind + " · " : "") + $"{StorageUsage.FormatBytes(file.Length)} · {WhenText(file.LastWriteTime, DateTime.Now)}";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return ""; }
        }, token);
        if (token.IsCancellationRequested) return;
        factOfFile = read;
        PaintFact();
    }
}
