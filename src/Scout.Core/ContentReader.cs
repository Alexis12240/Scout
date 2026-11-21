using System.Buffers;
using System.IO.Compression;
using System.Text;
using System.Xml;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.PageSegmenter;
using UglyToad.PdfPig.DocumentLayoutAnalysis.ReadingOrderDetector;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;
using UglyToad.PdfPig.Exceptions;
namespace Scout.Core;
public static class ContentReader
{
    // The Windows application installs optional local capabilities. Core remains usable without them.
    static readonly object mediaGate = new();
    static Func<string, CancellationToken, ContentExtraction?>? mediaReader;
    static Func<string, int>? mediaVersion;
    public static Func<string, CancellationToken, ContentExtraction?>? MediaReader
    { get { lock(mediaGate)return mediaReader; } set { lock(mediaGate)mediaReader=value; } }
    public static Func<string, int>? MediaVersion
    { get { lock(mediaGate)return mediaVersion; } set { lock(mediaGate)mediaVersion=value; } }
    public static void ConfigureMedia(Func<string,CancellationToken,ContentExtraction?>? reader,Func<string,int>? version)
    { lock(mediaGate){mediaReader=reader;mediaVersion=version;} }
    public static ContentReaderSnapshot Capture()
    {
        lock(mediaGate)
        {
            var reader=mediaReader;var version=mediaVersion;
            return new((path,token)=>ReadDetailed(path,reader,version,token),path=>CurrentVersion(path,version));
        }
    }
    public const long MaxFileBytes = 25 * 1024 * 1024;
    public const int MaxTextChars = 500_000;
    public const int MaxPdfPages = 500;
    static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    { ".txt", ".md", ".csv", ".log", ".json", ".xml", ".yaml", ".yml", ".toml", ".ini", ".cfg", ".c", ".h", ".cpp", ".hpp", ".cs", ".py", ".m", ".ps1", ".bat", ".js", ".ts", ".tsx", ".jsx", ".html", ".css", ".sql", ".ino", ".tex", ".rst", ".rs", ".go", ".java", ".kt", ".swift", ".rb", ".php", ".vue", ".svelte", ".ipynb", ".sh" };
    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> TextExtensionsSpan = TextExtensions.GetAlternateLookup<ReadOnlySpan<char>>();

    // Retain the PDF extraction identity introduced by local-16. HTML changes
    // invalidate only that format, not all text or every existing embedding.
    public static int CurrentVersion(string path)
    {
        Func<string, int>? version;
        lock (mediaGate)
        {
            version = mediaVersion;
        }
        return CurrentVersion(path, version);
    }

    static int CurrentVersion(string path, Func<string, int>? mediaVersion)
    {
        ReadOnlySpan<char> ext = Path.GetExtension(path.AsSpan());
        bool isPdf = ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase);
        if ((MediaFormats.IsImage(path) || MediaFormats.IsAudioVideo(path) || isPdf)
            && mediaVersion is { } media && media(path) is > 0 and var version)
        {
            return version;
        }
        if (isPdf)
        {
            return 1;
        }
        if (ext.Equals(".html", StringComparison.OrdinalIgnoreCase) || ext.Equals(".htm", StringComparison.OrdinalIgnoreCase))
        {
            return 2;
        }
        return 0;
    }

    public static string Read(string path) => ReadDetailed(path).Text;

    public static ContentExtraction ReadDetailed(string path, CancellationToken token = default)
    {
        Func<string, CancellationToken, ContentExtraction?>? reader;
        Func<string, int>? version;
        lock (mediaGate)
        {
            reader = mediaReader;
            version = mediaVersion;
        }
        return ReadDetailed(path, reader, version, token);
    }

    static ContentExtraction ReadDetailed(string path, Func<string, CancellationToken, ContentExtraction?>? optionalReader,
        Func<string, int>? optionalVersion, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var file = new FileInfo(path);
        ReadOnlySpan<char> extension = Path.GetExtension(path.AsSpan());
        bool isPdf = extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase);
        bool isHtml = !isPdf && (extension.Equals(".html", StringComparison.OrdinalIgnoreCase) || extension.Equals(".htm", StringComparison.OrdinalIgnoreCase));
        bool isOffice = !isPdf && !isHtml && (extension.Equals(".docx", StringComparison.OrdinalIgnoreCase) || extension.Equals(".odt", StringComparison.OrdinalIgnoreCase));
        string profile = isPdf ? "pdf-geometric-v1" : isHtml ? "html-passive-v2" : isOffice ? "office-xml-v0" : "text-utf8-bom-v0";
        // A digital PDF stays at its native text profile when OCR is configured.
        // The optional OCR fallback returns its own distinct media version.
        int version = isPdf ? 1 : CurrentVersion(path, optionalVersion);
        ContentExtraction Empty(ExtractionCoverage coverage, string reason) => new("", profile, version, coverage, reason, []);
        ContentExtraction Text(string text, string kind, bool partial, string reason = "")
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(text))
            {
                return Empty(partial ? ExtractionCoverage.Partial : ExtractionCoverage.Empty, partial ? reason : "no_text");
            }
            int? lastLine = kind == "text_lines" ? text.AsSpan().Count('\n') + 1 : null;
            return new(text, profile, version, partial ? ExtractionCoverage.Partial : ExtractionCoverage.Complete, reason,
                [new(kind, 0, text.Length, FirstLine: lastLine.HasValue ? 1 : null, LastLine: lastLine)]);
        }
        if (file.Length > MaxFileBytes)
        {
            return Empty(ExtractionCoverage.Skipped, "file_limit");
        }
        if (isHtml)
        {
            // Read the bounded source independently of the extracted-text quota:
            // large script/style blocks must not consume the readable text budget.
            using var reader = new StreamReader(path, Encoding.UTF8, true);
            var source = new StringBuilder((int)Math.Min(64 * 1024, Math.Max(4096, file.Length)));
            var buffer = ArrayPool<char>.Shared.Rent(16 * 1024);
            try
            {
                while (source.Length <= MaxFileBytes)
                {
                    token.ThrowIfCancellationRequested();
                    int read = reader.Read(buffer, 0, Math.Min(16 * 1024, (int)(MaxFileBytes + 1 - source.Length)));
                    if (read == 0)
                    {
                        break;
                    }
                    if (buffer.AsSpan(0, read).Contains('\0'))
                    {
                        return Empty(ExtractionCoverage.Empty, "binary");
                    }
                    source.Append(buffer, 0, read);
                }
            }
            finally
            {
                ArrayPool<char>.Shared.Return(buffer, clearArray: true);
            }
            if (source.Length > MaxFileBytes)
            {
                return Empty(ExtractionCoverage.Skipped, "file_limit");
            }
            var html = HtmlTextExtractor.Extract(source.ToString(), MaxTextChars, token);
            return Text(html.Text, "html_document", html.Truncated, html.Truncated ? "char_limit" : "");
        }
        if (TextExtensionsSpan.Contains(extension))
        {
            using var reader = new StreamReader(path, Encoding.UTF8, true);
            // Read in cancellable blocks; pre-size builder up to MaxTextChars to avoid
            // repeated buffer doubling on multi-kilobyte text files.
            var buffer = ArrayPool<char>.Shared.Rent(16 * 1024);
            var builder = new StringBuilder((int)Math.Clamp(file.Length, 256, MaxTextChars));
            try
            {
                while (builder.Length < MaxTextChars)
                {
                    token.ThrowIfCancellationRequested();
                    int read = reader.ReadBlock(buffer, 0, Math.Min(16 * 1024, MaxTextChars - builder.Length));
                    if (read == 0)
                    {
                        break;
                    }
                    if (buffer.AsSpan(0, read).Contains('\0'))
                    {
                        return Empty(ExtractionCoverage.Empty, "binary");
                    }
                    builder.Append(buffer, 0, read);
                }
            }
            finally
            {
                ArrayPool<char>.Shared.Return(buffer, clearArray: true);
            }
            bool partial = !reader.EndOfStream;
            if (partial && builder.Length > 0 && char.IsHighSurrogate(builder[^1]))
            {
                builder.Length--;
            }
            return Text(builder.ToString(), "text_lines", partial, partial ? "char_limit" : "");
        }
        if (isPdf)
        {
            try
            {
                using var pdf = PdfDocument.Open(path);
                var output = new StringBuilder((int)Math.Clamp(file.Length, 4096, 65536));
                var units = new List<ExtractionUnit>();
                int pages = 0;
                bool hasText = false;
                bool charLimit = false;
                foreach (var page in pdf.GetPages().Take(MaxPdfPages))
                {
                    token.ThrowIfCancellationRequested();
                    int start = output.Length;
                    pages++;
                    output.AppendLine($"[Página {page.Number}]");
                    // PDF operators often position every word/glyph without storing
                    // literal spaces. page.Text concatenates that internal stream,
                    // making visible "un error" become an unsearchable "unerror".
                    // Recover words geometrically, then order blocks for reading.
                    var words = page.GetWords(NearestNeighbourWordExtractor.Instance).ToArray();
                    hasText |= words.Length > 0;
                    try
                    {
                        var blocks = DocstrumBoundingBoxes.Instance.GetBlocks(words);
                        foreach (var block in UnsupervisedReadingOrderDetector.Instance.Get(blocks))
                        {
                            output.AppendLine(block.Text);
                        }
                    }
                    catch (Exception error) when (error is ArgumentException or InvalidOperationException)
                    {
                        // Degenerate layout still keeps recovered word separators;
                        // never fall back to concatenated page.Text.
                        for (int w = 0; w < words.Length; w++)
                        {
                            if (w > 0)
                            {
                                output.Append(' ');
                            }
                            output.Append(words[w].Text);
                        }
                        output.AppendLine();
                    }
                    if (output.Length > MaxTextChars)
                    {
                        charLimit = true;
                        output.Length = MaxTextChars;
                        if (char.IsHighSurrogate(output[^1]))
                        {
                            output.Length--;
                        }
                    }
                    units.Add(new("pdf_page", start, output.Length - start, page.Number));
                    if (charLimit || (output.Length >= MaxTextChars && pages < pdf.NumberOfPages))
                    {
                        charLimit = true;
                        break;
                    }
                }
                bool pageLimit = pages < pdf.NumberOfPages;
                token.ThrowIfCancellationRequested();
                // Native text wins. OCR fallback is limited to PDFs with no recovered text;
                // mixed digital/scanned pages remain explicitly outside this first adapter.
                if (!hasText && optionalReader is { } ocr && ocr(path, token) is { } recognized)
                {
                    return recognized;
                }
                return new(output.ToString(), profile, version,
                    charLimit || pageLimit ? ExtractionCoverage.Partial : hasText ? ExtractionCoverage.Complete : ExtractionCoverage.Empty,
                    charLimit ? "char_limit" : pageLimit ? "page_limit" : hasText ? "" : "no_text", units, pdf.NumberOfPages, pages);
            }
            catch (PdfDocumentEncryptedException)
            {
                return Empty(ExtractionCoverage.Skipped, "pdf_encrypted");
            }
            catch (UglyToad.PdfPig.Core.PdfDocumentFormatException error)
            {
                // Same contract as malformed Office XML: an unreadable source is
                // InvalidDataException, never a raw parser-library exception.
                throw new InvalidDataException("Documento PDF inválido.", error);
            }
        }
        if (isOffice)
        {
            using var zip = ZipFile.OpenRead(path);
            var entry = zip.GetEntry(extension.Equals(".docx", StringComparison.OrdinalIgnoreCase) ? "word/document.xml" : "content.xml");
            if (entry is null) return Empty(ExtractionCoverage.Empty, "office_entry_missing");
            if (entry.Length > 8 * 1024 * 1024) return Empty(ExtractionCoverage.Skipped, "office_entry_limit");
            using var stream = entry.Open();
            using var xml = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 8 * 1024 * 1024 });
            // Stream incrementally rather than loading an XDocument DOM + 8M-char join into LOH.
            var output = new StringBuilder(Math.Min(65536, MaxTextChars));
            int paragraphDepth = 0;
            bool hasParagraph = false;
            bool partial = false;
            void AppendBounded(ReadOnlySpan<char> span)
            {
                int remaining = MaxTextChars + 1 - output.Length;
                if (remaining <= 0)
                {
                    partial = true;
                    return;
                }
                if (span.Length >= remaining)
                {
                    output.Append(span[..remaining]);
                    partial = true;
                }
                else
                {
                    output.Append(span);
                }
            }
            try
            {
                while (xml.Read())
                {
                    token.ThrowIfCancellationRequested();
                    switch (xml.NodeType)
                    {
                        case XmlNodeType.Element:
                            if (xml.LocalName is "p" or "h")
                            {
                                if (hasParagraph)
                                {
                                    AppendBounded("\n");
                                }
                                hasParagraph = true;
                                if (!xml.IsEmptyElement)
                                {
                                    paragraphDepth++;
                                }
                            }
                            else if (paragraphDepth > 0)
                            {
                                if (xml.LocalName is "tab")
                                {
                                    AppendBounded("\t");
                                }
                                else if (xml.LocalName is "br" or "cr" or "line-break")
                                {
                                    AppendBounded("\n");
                                }
                                else if (xml.LocalName is "s")
                                {
                                    AppendBounded(" ");
                                }
                            }
                            break;
                        case XmlNodeType.Text:
                        case XmlNodeType.CDATA:
                        case XmlNodeType.SignificantWhitespace:
                            if (paragraphDepth > 0)
                            {
                                AppendBounded(xml.Value.AsSpan());
                            }
                            break;
                        case XmlNodeType.EndElement:
                            if (xml.LocalName is "p" or "h" && paragraphDepth > 0)
                            {
                                paragraphDepth--;
                            }
                            break;
                    }
                    if (output.Length > MaxTextChars)
                    {
                        partial = true;
                        break;
                    }
                }
            }
            catch (XmlException error)
            {
                throw new InvalidDataException("Documento Office XML inválido.", error);
            }
            if (output.Length > MaxTextChars)
            {
                partial = true;
                output.Length = MaxTextChars;
                if (output.Length > 0 && char.IsHighSurrogate(output[^1]))
                {
                    output.Length--;
                }
            }
            return Text(output.ToString(), "office_document", partial, partial ? "char_limit" : "");
        }
        if ((MediaFormats.IsImage(path) || MediaFormats.IsAudioVideo(path)) && optionalReader is { } mediaReader && mediaReader(path, token) is { } mediaResult)
            return mediaResult;
        return Empty(ExtractionCoverage.Unsupported, "format_unsupported"); // Names remain discoverable.
    }
}

/// <summary>Immutable extractor/version pair captured for one catalog pass. Delegates
/// must themselves capture immutable options; the Windows adapter supplies a frozen clone.</summary>
public sealed class ContentReaderSnapshot
{
    readonly Func<string,CancellationToken,ContentExtraction> read;
    readonly Func<string,int> version;
    public ContentReaderSnapshot(Func<string,CancellationToken,ContentExtraction> read,Func<string,int> version)
    { ArgumentNullException.ThrowIfNull(read);ArgumentNullException.ThrowIfNull(version);this.read=read;this.version=version; }
    public ContentExtraction Read(string path,CancellationToken token=default)=>read(path,token);
    public int Version(string path)=>version(path);
}
