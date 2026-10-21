using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.PageSegmenter;
using UglyToad.PdfPig.DocumentLayoutAnalysis.ReadingOrderDetector;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;
namespace Scout.Core;
public static class ContentReader
{
    // The Windows application installs optional local capabilities. Core remains usable without them.
    public static Func<string, CancellationToken, ContentExtraction?>? MediaReader { get; set; }
    public static Func<string, int>? MediaVersion { get; set; }
    public const long MaxFileBytes = 25 * 1024 * 1024;
    public const int MaxTextChars = 500_000;
    public const int MaxPdfPages = 500;
    static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    { ".txt", ".md", ".csv", ".log", ".json", ".xml", ".yaml", ".yml", ".toml", ".ini", ".cfg", ".c", ".h", ".cpp", ".hpp", ".cs", ".py", ".m", ".ps1", ".bat", ".js", ".ts", ".tsx", ".jsx", ".html", ".css", ".sql", ".ino", ".tex", ".rst", ".rs", ".go", ".java", ".kt", ".swift", ".rb", ".php", ".vue", ".svelte", ".ipynb", ".sh" };
    // Retain the PDF extraction identity introduced by local-16. HTML changes
    // invalidate only that format, not all text or every existing embedding.
    public static int CurrentVersion(string path)
    {
        if ((MediaFormats.IsImage(path) || MediaFormats.IsAudioVideo(path) || Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            && MediaVersion is { } media && media(path) is > 0 and var version) return version;
        return Path.GetExtension(path).ToLowerInvariant() switch
        { ".pdf" => 1, ".html" or ".htm" => 2, _ => 0 };
    }

    public static string Read(string path) => ReadDetailed(path).Text;

    public static ContentExtraction ReadDetailed(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var file = new FileInfo(path);
        var extension = file.Extension.ToLowerInvariant();
        string profile = extension switch { ".pdf" => "pdf-geometric-v1", ".html" or ".htm" => "html-passive-v2", ".docx" or ".odt" => "office-xml-v0", _ => "text-utf8-bom-v0" };
        // A digital PDF stays at its native text profile when OCR is configured.
        // The optional OCR fallback returns its own distinct media version.
        int version = extension == ".pdf" ? 1 : CurrentVersion(path);
        ContentExtraction Empty(ExtractionCoverage coverage, string reason) => new("", profile, version, coverage, reason, []);
        ContentExtraction Text(string text, string kind, bool partial, string reason = "")
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(text)) return Empty(partial ? ExtractionCoverage.Partial : ExtractionCoverage.Empty, partial ? reason : "no_text");
            int? lastLine = kind == "text_lines" ? text.Count(c => c == '\n') + 1 : null;
            return new(text, profile, version, partial ? ExtractionCoverage.Partial : ExtractionCoverage.Complete, reason,
                [new(kind, 0, text.Length, FirstLine: lastLine.HasValue ? 1 : null, LastLine: lastLine)]);
        }
        if (file.Length > MaxFileBytes) return Empty(ExtractionCoverage.Skipped, "file_limit");
        if (extension is ".html" or ".htm")
        {
            // Read the bounded source independently of the extracted-text quota:
            // large script/style blocks must not consume the readable text budget.
            using var reader = new StreamReader(path, Encoding.UTF8, true);
            var source = new StringBuilder(); var buffer = new char[16 * 1024];
            while (source.Length <= MaxFileBytes)
            {
                token.ThrowIfCancellationRequested();
                int read = reader.Read(buffer, 0, (int)Math.Min(buffer.Length, MaxFileBytes + 1 - source.Length));
                if (read == 0) break; source.Append(buffer, 0, read);
            }
            if (source.Length > MaxFileBytes) return Empty(ExtractionCoverage.Skipped, "file_limit");
            var htmlSource=source.ToString();
            if (htmlSource.Contains('\0')) return Empty(ExtractionCoverage.Empty, "binary");
            var html = HtmlTextExtractor.Extract(htmlSource, MaxTextChars, token);
            return Text(html.Text, "html_document", html.Truncated, html.Truncated ? "char_limit" : "");
        }
        if (TextExtensions.Contains(extension))
        {
            using var reader = new StreamReader(path, Encoding.UTF8, true);
            // Read in cancellable blocks; tiny files no longer clear a 1 MiB
            // pooled array, and large files remain bounded by the same text quota.
            var buffer = System.Buffers.ArrayPool<char>.Shared.Rent(16*1024);
            var builder = new StringBuilder((int)Math.Min(4096,file.Length));
            try
            {
                while(builder.Length<MaxTextChars)
                {
                    token.ThrowIfCancellationRequested();
                    int read=reader.ReadBlock(buffer,0,Math.Min(16*1024,MaxTextChars-builder.Length));
                    if(read==0)break;
                    if(buffer.AsSpan(0,read).Contains('\0'))return Empty(ExtractionCoverage.Empty,"binary");
                    builder.Append(buffer,0,read);
                }
            }
            finally { System.Buffers.ArrayPool<char>.Shared.Return(buffer,clearArray:true); }
            bool partial = !reader.EndOfStream;
            if(partial&&builder.Length>0&&char.IsHighSurrogate(builder[^1]))builder.Length--;
            return Text(builder.ToString(), "text_lines", partial, partial ? "char_limit" : "");
        }
        if (extension == ".pdf")
        {
            using var pdf = PdfDocument.Open(path);
            var output = new StringBuilder();
            var units = new List<ExtractionUnit>(); int pages = 0; bool hasText = false, charLimit = false;
            foreach (var page in pdf.GetPages().Take(MaxPdfPages))
            {
                token.ThrowIfCancellationRequested();
                int start = output.Length; pages++;
                output.AppendLine($"[Página {page.Number}]");
                // PDF operators often position every word/glyph without storing
                // literal spaces. page.Text concatenates that internal stream,
                // making visible "un error" become an unsearchable "unerror".
                // Recover words geometrically, then order blocks for reading.
                var words=page.GetWords(NearestNeighbourWordExtractor.Instance).ToArray();
                hasText |= words.Length > 0;
                try
                {
                    var blocks=DocstrumBoundingBoxes.Instance.GetBlocks(words);
                    foreach(var block in UnsupervisedReadingOrderDetector.Instance.Get(blocks))output.AppendLine(block.Text);
                }
                catch(Exception error) when(error is ArgumentException or InvalidOperationException)
                {
                    // Degenerate layout still keeps recovered word separators;
                    // never fall back to concatenated page.Text.
                    output.AppendLine(string.Join(" ",words.Select(word=>word.Text)));
                }
                if (output.Length > MaxTextChars)
                {
                    charLimit = true;
                    output.Length = MaxTextChars;
                    if (char.IsHighSurrogate(output[^1])) output.Length--;
                }
                units.Add(new("pdf_page", start, output.Length - start, page.Number));
                if (charLimit || (output.Length >= MaxTextChars && pages < pdf.NumberOfPages)) { charLimit = true; break; }
            }
            bool pageLimit = pages < pdf.NumberOfPages;
            token.ThrowIfCancellationRequested();
            // Native text wins. OCR fallback is limited to PDFs with no recovered text;
            // mixed digital/scanned pages remain explicitly outside this first adapter.
            if (!hasText && MediaReader is { } ocr && ocr(path, token) is { } recognized)
                return recognized;
            return new(output.ToString(), profile, version,
                charLimit || pageLimit ? ExtractionCoverage.Partial : hasText ? ExtractionCoverage.Complete : ExtractionCoverage.Empty,
                charLimit ? "char_limit" : pageLimit ? "page_limit" : hasText ? "" : "no_text", units, pdf.NumberOfPages, pages);
        }
        if (extension is ".docx" or ".odt")
        {
            using var zip = ZipFile.OpenRead(path);
            var entry = zip.GetEntry(extension == ".docx" ? "word/document.xml" : "content.xml");
            if (entry is null) return Empty(ExtractionCoverage.Empty, "office_entry_missing");
            if (entry.Length > 8 * 1024 * 1024) return Empty(ExtractionCoverage.Skipped, "office_entry_limit");
            using var stream = entry.Open();
            using var xml = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 8 * 1024 * 1024 });
            var document = XDocument.Load(xml);
            token.ThrowIfCancellationRequested();
            var output = string.Join("\n", document.Descendants().Where(e => e.Name.LocalName is "p" or "h").Select(e => e.Value));
            bool partial = output.Length > MaxTextChars;
            int end = Math.Min(output.Length, MaxTextChars);
            if (partial && char.IsHighSurrogate(output[end - 1])) end--;
            return Text(output[..end], "office_document", partial, partial ? "char_limit" : "");
        }
        if ((MediaFormats.IsImage(path) || MediaFormats.IsAudioVideo(path)) && MediaReader is { } mediaReader && mediaReader(path, token) is { } mediaResult)
            return mediaResult;
        return Empty(ExtractionCoverage.Unsupported, "format_unsupported"); // Names remain discoverable.
    }
}
