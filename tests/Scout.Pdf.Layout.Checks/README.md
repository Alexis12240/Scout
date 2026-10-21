# PDF outline layout check

Run `dotnet run --project tests/Scout.Pdf.Layout.Checks -c Release` from the repository root.

This loads the actual `PreviewView.xaml` with the actual `App.xaml` resources in WPF, removes event handlers for isolated rendering, and supplies representative long headings at five outline depths. It does not load a PDF, start Scout, touch preferences, or test page rasterization. At sidebar widths of 180 and 250 DIP it verifies wrapped titles, page labels, absent horizontal scrollbar/offset, selectable rows, and vertical navigation to a later entry. PNG captures are written under the test output directory as `pdf-outline-180.png` and `pdf-outline-250.png`.

The sidebar uses the existing application row/tab/scrollbar styles, gives root entries semibold titles, separates page numbers, limits indentation to four levels, and disables horizontal scrolling for both outline and thumbnails. The PDF raster viewport remains unchanged. Full real-document click-to-page behavior remains covered by the existing bookmark extraction and navigation logic; this test specifically checks the visual regression reported in the long PJKbook outline.
