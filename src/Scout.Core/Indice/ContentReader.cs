using System.Buffers;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
            return new((path,token)=>ReadDetailed(path,reader,version,token),path=>CurrentVersion(path,version),
                (string path, Stream? openSource, bool computeContentProof, string securityScope, out ContentIdentity.Verified? verifiedContent, CancellationToken token) =>
                    ReadDetailedCore(path, reader, version, openSource, computeContentProof, securityScope, out verifiedContent, token),
                hasMediaReader: reader is not null);
        }
    }

    internal static bool SupportsNonMediaExtraction(string path)
    {
        ReadOnlySpan<char> extension = Path.GetExtension(path.AsSpan());
        return extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".html", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".htm", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".ipynb", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".docx", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".odt", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".pptx", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase)
            || TextExtensionsSpan.Contains(extension)
            || DocumentKinds.IsText(extension.ToString()) || DocumentKinds.IsContainer(extension.ToString()) || DocumentKinds.IsAdded(extension.ToString());
    }
    public const long MaxFileBytes = 25 * 1024 * 1024;
    public const int MaxTextChars = 500_000;
    public const int MaxPdfPages = 500;
    public const int MaxPptxSlides = 500;
    public const int MaxXlsxSheets = 100;
    static readonly Encoding Windows1252 = InitWindows1252();
    static Encoding InitWindows1252()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1252);
    }

    static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    { ".txt", ".md", ".csv", ".log", ".json", ".xml", ".xaml", ".yaml", ".yml", ".toml", ".ini", ".cfg", ".c", ".h", ".cpp", ".hpp", ".cs", ".py", ".m", ".ps1", ".bat", ".js", ".ts", ".tsx", ".jsx", ".html", ".css", ".sql", ".ino", ".tex", ".rst", ".rs", ".go", ".java", ".kt", ".swift", ".rb", ".php", ".vue", ".svelte", ".ipynb", ".sh" };
    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> TextExtensionsSpan = TextExtensions.GetAlternateLookup<ReadOnlySpan<char>>();

    // Retain the PDF extraction identity introduced by local-16. HTML changes
    // invalidate only that format, not all text or every existing embedding.
    /// <summary>A stored PDF extraction at the PDF reader's version (1) is final when it
    /// found text, or when the size limit skipped the file: the optional OCR fallback,
    /// which carries the media version, runs only inside a PDF read that was admitted.</summary>
    public static bool PdfReaderVersionIsFinal(string path, string profile, string coverage, bool hasText)
        => Path.GetExtension(path.AsSpan()).Equals(".pdf", StringComparison.OrdinalIgnoreCase)
            && (string.IsNullOrEmpty(profile) || profile.StartsWith("pdf-geometric", StringComparison.Ordinal))
            && (hasText && coverage != nameof(ExtractionCoverage.Empty) || coverage == nameof(ExtractionCoverage.Skipped));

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
        // Word also has its headers, notes and comments since version 2.
        string usual = DocumentKinds.Usual(ext.ToString());
        return usual == ".docx" ? 2 : usual is ".odt" or ".pptx" or ".xlsx" || DocumentKinds.IsAdded(usual) || DocumentKinds.IsText(usual) ? 1 : 0;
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
        => ReadDetailedCore(path, optionalReader, optionalVersion, openSource: null, computeContentProof: false, securityScope: "local-user", out _, token);

    static ContentExtraction ReadDetailedCore(string path, Func<string, CancellationToken, ContentExtraction?>? optionalReader,
        Func<string, int>? optionalVersion, Stream? openSource, bool computeContentProof, string securityScope, out ContentIdentity.Verified? verifiedContent, CancellationToken token)
    {
        verifiedContent = null;
        token.ThrowIfCancellationRequested();
        var file = new FileInfo(path);
        string extension = DocumentKinds.Usual(Path.GetExtension(path));
        bool isPdf = extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase);
        bool isHtml = !isPdf && (extension.Equals(".html", StringComparison.OrdinalIgnoreCase) || extension.Equals(".htm", StringComparison.OrdinalIgnoreCase));
        bool isNotebook = !isPdf && !isHtml && extension.Equals(".ipynb", StringComparison.OrdinalIgnoreCase);
        bool isDocx = !isPdf && !isHtml && !isNotebook && extension.Equals(".docx", StringComparison.OrdinalIgnoreCase);
        bool isOdt = !isPdf && !isHtml && !isNotebook && !isDocx && extension.Equals(".odt", StringComparison.OrdinalIgnoreCase);
        bool isPptx = !isPdf && !isHtml && !isNotebook && !isDocx && !isOdt && extension.Equals(".pptx", StringComparison.OrdinalIgnoreCase);
        bool isXlsx = !isPdf && !isHtml && !isNotebook && !isDocx && !isOdt && !isPptx && extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase);
        bool isOffice = isDocx || isOdt || isPptx || isXlsx;
        string profile = isPdf ? "pdf-geometric-v1" : isHtml ? "html-passive-v2" : isOffice || extension is ".ods" or ".odp" ? "office-xml-v1"
            : extension is ".doc" or ".xls" or ".ppt" or ".msg" ? "office-binary-v1" : extension is ".rtf" or ".epub" or ".eml" ? extension[1..] + "-v1" : "text-utf8-bom-v0";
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
        if (file.Length > DocumentKinds.Limit(path))
        {
            return Empty(ExtractionCoverage.Skipped, "file_limit");
        }
        if (isHtml)
        {
            // Read the bounded source independently of the extracted-text quota:
            // large script/style blocks must not consume the readable text budget.
            var (source, partialSource, isBinary) = ReadTextWithFallback(path, openSource, computeContentProof, securityScope, file.Length, (int)MaxFileBytes + 1, out verifiedContent, token);
            if (isBinary)
            {
                return Empty(ExtractionCoverage.Empty, "binary");
            }
            if (partialSource || source.Length > MaxFileBytes)
            {
                return Empty(ExtractionCoverage.Skipped, "file_limit");
            }
            var html = HtmlTextExtractor.Extract(source, MaxTextChars, token);
            return Text(html.Text, "html_document", html.Truncated, html.Truncated ? "char_limit" : "");
        }
        if (isNotebook)
        {
            var (source, partialSource, isBinary) = ReadTextWithFallback(path, openSource, computeContentProof, securityScope, file.Length, (int)MaxFileBytes + 1, out verifiedContent, token);
            if (isBinary)
            {
                return Empty(ExtractionCoverage.Empty, "binary");
            }
            if (partialSource || source.Length > MaxFileBytes)
            {
                return Empty(ExtractionCoverage.Skipped, "file_limit");
            }
            var (notebookText, partialNotebook) = ExtractNotebookText(source, MaxTextChars, token);
            return Text(notebookText, "text_lines", partialNotebook, partialNotebook ? "char_limit" : "");
        }
        if (TextExtensions.Contains(extension) || DocumentKinds.IsText(extension))
        {
            var (text, partial, isBinary) = ReadTextWithFallback(path, openSource, computeContentProof, securityScope, file.Length, MaxTextChars, out verifiedContent, token);
            if (isBinary)
            {
                return Empty(ExtractionCoverage.Empty, "binary");
            }
            return Text(text, "text_lines", partial, partial ? "char_limit" : "");
        }
        if (isPdf)
        {
            try
            {
                using var pdf = PdfDocument.Open(SharedFile.ReadAllBytes(path));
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
        if (isDocx || isOdt)
        {
            using var zip = SharedFile.OpenZip(path);
            var entry = OfficeXmlHelpers.FindEntry(zip, isDocx ? "word/document.xml" : "content.xml");
            if (entry is null) return Empty(ExtractionCoverage.Empty, "office_entry_missing");
            if (entry.Length > OfficeXmlHelpers.MaxDocumentXmlBytes) return Empty(ExtractionCoverage.Skipped, "office_entry_limit");
            var (text, partial) = isDocx
                ? ExtractDocxText(entry, MaxTextChars, token)
                : ExtractOdtText(entry, MaxTextChars, token);
            if (isDocx && !partial) (text, partial) = WithDocxMargins(zip, text, token);
            return Text(text, "office_document", partial, partial ? "char_limit" : "");
        }
        if (isPptx)
        {
            return ExtractPptx(path, profile, version, token);
        }
        if (isXlsx)
        {
            return ExtractXlsx(path, profile, version, token);
        }
        if (DocumentKinds.IsAdded(extension))
        {
            return ReadAdded(path, extension, profile, version, token);
        }
        if ((MediaFormats.IsImage(path) || MediaFormats.IsAudioVideo(path)) && optionalReader is { } mediaReader && mediaReader(path, token) is { } mediaResult)
            return mediaResult;
        return Empty(ExtractionCoverage.Unsupported, "format_unsupported"); // Names remain discoverable.
    }

    static (string Text, bool Partial, bool IsBinary) ReadTextWithFallback(
        string path,
        Stream? openSource,
        bool computeContentProof,
        string securityScope,
        long fileLength,
        int maxChars,
        out ContentIdentity.Verified? verifiedContent,
        CancellationToken token)
    {
        verifiedContent = null;
        bool ownsStream = openSource is null || !openSource.CanSeek;
        FileStream? ownedStream = ownsStream
            ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)
            : null;
        try
        {
            Stream rawStream = ownedStream ?? openSource!;
            FileIdentity? beforeIdentity = !ownsStream && computeContentProof && rawStream is FileStream fs
                ? FileIdentity.Read(fs.SafeFileHandle)
                : null;
            bool hashActive = beforeIdentity is not null && beforeIdentity.Bytes <= MaxFileBytes;
            rawStream.Position = 0;

            Span<byte> bom = stackalloc byte[4];
            int bomRead = rawStream.Read(bom);
            rawStream.Position = 0;
            bool hasBom = (bomRead >= 3 && bom[0] == 0xEF && bom[1] == 0xBB && bom[2] == 0xBF)
                || (bomRead >= 2 && ((bom[0] == 0xFF && bom[1] == 0xFE) || (bom[0] == 0xFE && bom[1] == 0xFF)))
                || (bomRead >= 4 && bom[0] == 0x00 && bom[1] == 0x00 && bom[2] == 0xFE && bom[3] == 0xFF);

            using var hashing = hashActive ? new SinglePassSha256Stream(rawStream) : null;
            Stream effectiveStream = (Stream?)hashing ?? rawStream;

            (string Text, bool Partial, bool IsBinary) outcome;
            try
            {
                var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: !hasBom);
                outcome = ReadStreamBounded(effectiveStream, utf8, detectBom: true, fileLength, maxChars, token);
            }
            catch (DecoderFallbackException) when (!hasBom)
            {
                hashing?.SeekToZero();
                rawStream.Position = 0;
                outcome = ReadStreamBounded(effectiveStream, Windows1252, detectBom: false, fileLength, maxChars, token);
            }

            if (hashing is not null && !outcome.IsBinary && !outcome.Partial && hashing.TryFinalizeSha256(out string? sha256Hex, out long hashedBytes))
            {
                verifiedContent = ContentIdentity.TryCreateFromOpenHandle((FileStream)rawStream, beforeIdentity!, sha256Hex!, hashedBytes, MaxFileBytes, securityScope);
            }

            return outcome;
        }
        finally
        {
            ownedStream?.Dispose();
        }
    }

    sealed class SinglePassSha256Stream : Stream
    {
        readonly Stream inner;
        readonly IncrementalHash sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long position;
        long highWaterHashed;
        bool finalized;

        public SinglePassSha256Stream(Stream inner) => this.inner = inner;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => position; set => throw new NotSupportedException(); }

        // Preserves SHA-256 progress accumulated across [0..highWaterHashed) so
        // decoder fallback rewinds never hash already-observed bytes a second time.
        public void SeekToZero()
        {
            position = 0;
            finalized = false;
        }

        public bool TryFinalizeSha256(out string? sha256Hex, out long totalBytes)
        {
            if (finalized)
            {
                sha256Hex = null;
                totalBytes = 0;
                return false;
            }
            finalized = true;
            totalBytes = highWaterHashed;
            sha256Hex = Convert.ToHexString(sha.GetHashAndReset());
            return true;
        }

        void FeedUnseen(ReadOnlySpan<byte> buffer, long readStart, int count)
        {
            long readEnd = readStart + count;
            if (!finalized && readEnd > highWaterHashed)
            {
                int skip = readStart < highWaterHashed ? (int)(highWaterHashed - readStart) : 0;
                sha.AppendData(buffer.Slice(skip, count - skip));
                highWaterHashed = readEnd;
            }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            long start = position;
            int n = inner.Read(buffer, offset, count);
            if (n > 0)
            {
                position = start + n;
                FeedUnseen(buffer.AsSpan(offset, n), start, n);
            }
            return n;
        }

        public override int Read(Span<byte> buffer)
        {
            long start = position;
            int n = inner.Read(buffer);
            if (n > 0)
            {
                position = start + n;
                FeedUnseen(buffer[..n], start, n);
            }
            return n;
        }

        public override int ReadByte()
        {
            long start = position;
            int b = inner.ReadByte();
            if (b >= 0)
            {
                position = start + 1;
                byte one = (byte)b;
                FeedUnseen(new ReadOnlySpan<byte>(ref one), start, 1);
            }
            return b;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) sha.Dispose();
            base.Dispose(disposing);
        }
    }

    static (string Text, bool Partial, bool IsBinary) ReadStreamBounded(Stream stream, Encoding encoding, bool detectBom, long fileLength, int maxChars, CancellationToken token)
    {
        using var reader = new StreamReader(stream, encoding, detectBom, bufferSize: 16 * 1024, leaveOpen: true);
        var buffer = ArrayPool<char>.Shared.Rent(16 * 1024);
        var builder = new StringBuilder((int)Math.Clamp(fileLength, 256, Math.Min(maxChars, 1024 * 1024)));
        try
        {
            while (builder.Length < maxChars)
            {
                token.ThrowIfCancellationRequested();
                int read = reader.ReadBlock(buffer, 0, Math.Min(16 * 1024, maxChars - builder.Length));
                if (read == 0)
                {
                    break;
                }
                if (buffer.AsSpan(0, read).Contains('\0'))
                {
                    return ("", false, true);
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
        return (builder.ToString(), partial, false);
    }

    static (string Text, bool Partial) ExtractNotebookText(string json, int maxChars, CancellationToken token)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return TruncateText(json, maxChars);
            }
            var output = new StringBuilder(Math.Min(65536, maxChars));
            bool partial = false;
            void AppendCells(JsonElement cells)
            {
                if (cells.ValueKind != JsonValueKind.Array)
                {
                    return;
                }
                foreach (var cell in cells.EnumerateArray())
                {
                    token.ThrowIfCancellationRequested();
                    if (partial)
                    {
                        break;
                    }
                    if (cell.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }
                    string? cellType = cell.TryGetProperty("cell_type", out var typeProp) && typeProp.ValueKind == JsonValueKind.String
                        ? typeProp.GetString()
                        : null;
                    if (cellType is not ("markdown" or "code"))
                    {
                        continue;
                    }
                    if (!cell.TryGetProperty("source", out var sourceProp))
                    {
                        continue;
                    }
                    int cellStart = output.Length;
                    if (output.Length > 0 && output[^1] != '\n')
                    {
                        if (output.Length >= maxChars)
                        {
                            partial = true;
                            break;
                        }
                        output.Append('\n');
                    }
                    bool hadCellText = false;
                    void AppendSourceSpan(ReadOnlySpan<char> span)
                    {
                        if (span.Length == 0 || partial)
                        {
                            return;
                        }
                        hadCellText = true;
                        int remaining = maxChars - output.Length;
                        if (remaining <= 0)
                        {
                            partial = true;
                            return;
                        }
                        if (span.Length > remaining)
                        {
                            output.Append(span[..remaining]);
                            partial = true;
                        }
                        else
                        {
                            output.Append(span);
                        }
                    }
                    if (sourceProp.ValueKind == JsonValueKind.String)
                    {
                        AppendSourceSpan(sourceProp.GetString().AsSpan());
                    }
                    else if (sourceProp.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var line in sourceProp.EnumerateArray())
                        {
                            token.ThrowIfCancellationRequested();
                            if (line.ValueKind == JsonValueKind.String)
                            {
                                AppendSourceSpan(line.GetString().AsSpan());
                                if (partial)
                                {
                                    break;
                                }
                            }
                        }
                    }
                    if (!hadCellText && output.Length > cellStart)
                    {
                        output.Length = cellStart;
                    }
                }
            }
            if (doc.RootElement.TryGetProperty("cells", out var rootCells))
            {
                AppendCells(rootCells);
            }
            else if (doc.RootElement.TryGetProperty("worksheets", out var worksheets) && worksheets.ValueKind == JsonValueKind.Array)
            {
                foreach (var ws in worksheets.EnumerateArray())
                {
                    token.ThrowIfCancellationRequested();
                    if (ws.ValueKind == JsonValueKind.Object && ws.TryGetProperty("cells", out var wsCells))
                    {
                        AppendCells(wsCells);
                    }
                    if (partial)
                    {
                        break;
                    }
                }
            }
            if (partial && output.Length > 0 && char.IsHighSurrogate(output[^1]))
            {
                output.Length--;
            }
            return (output.ToString(), partial);
        }
        catch (JsonException)
        {
            return TruncateText(json, maxChars);
        }

        static (string Text, bool Partial) TruncateText(string text, int limit)
        {
            if (text.Length <= limit)
            {
                return (text, false);
            }
            int len = limit;
            if (len > 0 && char.IsHighSurrogate(text[len - 1]))
            {
                len--;
            }
            return (text[..len], true);
        }
    }

    static (string Text, bool Partial) ExtractDocxText(ZipArchiveEntry entry, int maxChars, CancellationToken token)
    {
        using var stream = entry.Open();
        using var xml = XmlReader.Create(stream, OfficeXmlHelpers.CreateXmlSettings(OfficeXmlHelpers.MaxDocumentXmlBytes));
        var output = new StringBuilder(Math.Min(65536, maxChars));
        int paragraphDepth = 0;
        int textElementDepth = 0;
        int skipDepth = 0;
        int tableRowDepth = 0;
        int tableCellDepth = 0;
        bool rowHasCellContent = false;
        bool cellHasContent = false;
        bool hasEmittedContent = false;
        char pendingSeparator = '\0';
        bool partial = false;

        void AppendRaw(ReadOnlySpan<char> span)
        {
            if (span.IsEmpty || partial) return;
            int remaining = maxChars + 1 - output.Length;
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

        void Emit(ReadOnlySpan<char> span)
        {
            if (span.IsEmpty || partial) return;
            if (pendingSeparator != '\0')
            {
                Span<char> sep = [pendingSeparator];
                pendingSeparator = '\0';
                AppendRaw(sep);
                if (partial) return;
            }
            AppendRaw(span);
            hasEmittedContent = true;
            if (tableCellDepth > 0)
            {
                cellHasContent = true;
                rowHasCellContent = true;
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
                        if (skipDepth > 0)
                        {
                            if (!xml.IsEmptyElement) skipDepth++;
                            break;
                        }
                        if (OfficeXmlHelpers.IsDocxSkippedElement(xml.LocalName))
                        {
                            if (!xml.IsEmptyElement) skipDepth = 1;
                            break;
                        }
                        if (xml.LocalName == "tr" && OfficeXmlHelpers.IsWordNamespaceOrUnprefixed(xml))
                        {
                            if (!xml.IsEmptyElement)
                            {
                                tableRowDepth++;
                                if (tableRowDepth == 1) rowHasCellContent = false;
                            }
                            break;
                        }
                        if (xml.LocalName == "tc" && OfficeXmlHelpers.IsWordNamespaceOrUnprefixed(xml))
                        {
                            if (!xml.IsEmptyElement)
                            {
                                tableCellDepth++;
                                if (tableCellDepth == 1) cellHasContent = false;
                            }
                            break;
                        }
                        if (xml.LocalName == "p" && OfficeXmlHelpers.IsWordOrDrawingNamespaceOrUnprefixed(xml))
                        {
                            if (hasEmittedContent)
                            {
                                pendingSeparator = tableRowDepth == 1 && tableCellDepth == 1 && rowHasCellContent && !cellHasContent ? '\t' : '\n';
                            }
                            if (!xml.IsEmptyElement) paragraphDepth++;
                            break;
                        }
                        if (paragraphDepth > 0)
                        {
                            if (OfficeXmlHelpers.IsDocxTextElement(xml))
                            {
                                if (!xml.IsEmptyElement) textElementDepth++;
                            }
                            else if (xml.LocalName == "tab")
                            {
                                Emit("\t");
                            }
                            else if (xml.LocalName is "br" or "cr")
                            {
                                Emit("\n");
                            }
                            else if (xml.LocalName == "noBreakHyphen")
                            {
                                Emit("-");
                            }
                        }
                        break;
                    case XmlNodeType.Text:
                    case XmlNodeType.CDATA:
                    case XmlNodeType.SignificantWhitespace:
                        if (skipDepth == 0 && paragraphDepth > 0 && textElementDepth > 0)
                        {
                            Emit(xml.Value.AsSpan());
                        }
                        break;
                    case XmlNodeType.Whitespace:
                        if (skipDepth == 0 && paragraphDepth > 0 && textElementDepth > 0)
                        {
                            var ws = xml.Value.AsSpan();
                            if (!ws.Contains('\n') && !ws.Contains('\r'))
                            {
                                Emit(ws);
                            }
                        }
                        break;
                    case XmlNodeType.EndElement:
                        if (skipDepth > 0)
                        {
                            skipDepth--;
                            break;
                        }
                        if (textElementDepth > 0 && OfficeXmlHelpers.IsDocxTextElement(xml))
                        {
                            textElementDepth--;
                        }
                        else if (paragraphDepth > 0 && xml.LocalName == "p" && OfficeXmlHelpers.IsWordOrDrawingNamespaceOrUnprefixed(xml))
                        {
                            paragraphDepth--;
                        }
                        else if (tableCellDepth > 0 && xml.LocalName == "tc" && OfficeXmlHelpers.IsWordNamespaceOrUnprefixed(xml))
                        {
                            tableCellDepth--;
                        }
                        else if (tableRowDepth > 0 && xml.LocalName == "tr" && OfficeXmlHelpers.IsWordNamespaceOrUnprefixed(xml))
                        {
                            tableRowDepth--;
                        }
                        break;
                }
                if (output.Length > maxChars)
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

        return FinalizeBounded(output, maxChars, partial);
    }

    /// <summary>What a Word document says outside its body. The header of each section is usually the same one, said once.</summary>
    static (string Text, bool Partial) WithDocxMargins(ZipArchive zip, string body, CancellationToken token)
    {
        var output = new BoundedText(MaxTextChars);
        output.Append(body);
        var said = new HashSet<string>(StringComparer.Ordinal);
        foreach (string part in new[] { "footnotes", "endnotes", "comments", "header", "footer" })
            foreach (var entry in zip.Entries.Where(entry => IsPart(entry.FullName, part)).OrderBy(entry => entry.FullName, StringComparer.OrdinalIgnoreCase).Take(64))
            {
                if (output.Full) return (output.ToString(), true);
                if (entry.Length > OfficeXmlHelpers.MaxDocumentXmlBytes) { output.Cut(); continue; }
                string text;
                bool cut;
                // The body is already read: a damaged note does not hide it.
                try { (text, cut) = ExtractDocxText(entry, MaxTextChars, token); }
                catch (InvalidDataException) { continue; }
                if (string.IsNullOrWhiteSpace(text) || !said.Add(text.Trim())) continue;
                output.Line();
                output.Append(text.Trim('\n'));
                if (cut) output.Cut();
            }
        return (output.ToString(), output.Full);

        static bool IsPart(string name, string part)
        {
            const string Folder = "word/";
            name = name.Replace('\\', '/');
            if (!name.StartsWith(Folder + part, StringComparison.OrdinalIgnoreCase) || !name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) return false;
            return name.AsSpan(Folder.Length + part.Length, name.Length - Folder.Length - part.Length - 4).IndexOfAnyExceptInRange('0', '9') < 0;
        }
    }

    /// <summary>The kinds of document in <see cref="DocumentKinds"/> that need their own reader.</summary>
    static ContentExtraction ReadAdded(string path, string kind, string profile, int version, CancellationToken token)
    {
        var units = new List<ExtractionUnit>();
        int pages = 0;
        ContentExtraction Nothing(ExtractionCoverage coverage, string reason) => new("", profile, version, coverage, reason, []);
        try
        {
            BoundedText output;
            if (kind is ".ods" or ".odp" or ".epub")
            {
                using var zip = SharedFile.OpenZip(path);
                if (kind == ".epub") output = BookText.Extract(zip, MaxTextChars, token);
                else
                {
                    var entry = OfficeXmlHelpers.FindEntry(zip, "content.xml");
                    if (entry is null) return Nothing(ExtractionCoverage.Empty, "office_entry_missing");
                    if (entry.Length > OfficeXmlHelpers.MaxWorkbookXmlBytes) return Nothing(ExtractionCoverage.Skipped, "office_entry_limit");
                    var (text, cut) = ExtractOdtText(entry, MaxTextChars, token, drawings: kind == ".odp");
                    output = new(MaxTextChars);
                    output.Append(text);
                    if (cut) output.Cut();
                }
            }
            else if (kind is ".rtf" or ".eml")
            {
                byte[] bytes = SharedFile.ReadAllBytes(path);
                output = kind == ".rtf" ? RtfText.Extract(bytes, MaxTextChars, token) : MailText.Extract(bytes, MaxTextChars, token);
            }
            else
            {
                using var file = SharedFile.Open(path);
                Span<byte> start = stackalloc byte[8];
                int read = file.ReadAtLeast(start, 8, throwOnEndOfStream: false);
                // Some programs save rich text with the name of Word.
                if (kind == ".doc" && start[..read].StartsWith("{\\rtf"u8))
                {
                    if (file.Length > MaxFileBytes) return Nothing(ExtractionCoverage.Skipped, "file_limit");
                    output = RtfText.Extract(SharedFile.ReadAllBytes(path), MaxTextChars, token);
                }
                else
                {
                    using var compound = new CompoundFile(file);
                    output = kind switch
                    {
                        ".doc" => OldOfficeText.Word(compound, MaxTextChars, token),
                        ".xls" => OldOfficeText.Excel(compound, MaxTextChars, units, token),
                        ".ppt" => OldOfficeText.PowerPoint(compound, MaxTextChars, units, out pages, token),
                        _ => OldOfficeText.Outlook(compound, MaxTextChars, token)
                    };
                }
            }
            token.ThrowIfCancellationRequested();
            string found = output.ToString();
            if (string.IsNullOrWhiteSpace(found)) return Nothing(output.Full ? ExtractionCoverage.Partial : ExtractionCoverage.Empty, output.Full ? "char_limit" : "no_text");
            if (units.Count == 0) units.Add(new("office_document", 0, found.Length));
            return new(found, profile, version, output.Full ? ExtractionCoverage.Partial : ExtractionCoverage.Complete, output.Full ? "char_limit" : "", units, pages, pages);
        }
        catch (DocumentLimitException) { return Nothing(ExtractionCoverage.Skipped, "office_entry_limit"); }
        catch (DocumentLockedException) { return Nothing(ExtractionCoverage.Skipped, "document_encrypted"); }
        // Every length in these files comes from the file itself.
        catch (Exception error) when (error is ArgumentException or OverflowException or IndexOutOfRangeException or FormatException)
        {
            throw new InvalidDataException("Documento inválido.", error);
        }
    }

    static (string Text, bool Partial) ExtractOdtText(ZipArchiveEntry entry, int maxChars, CancellationToken token, bool drawings = false)
    {
        using var stream = entry.Open();
        using var xml = XmlReader.Create(stream, OfficeXmlHelpers.CreateXmlSettings(OfficeXmlHelpers.MaxWorkbookXmlBytes));
        var output = new StringBuilder(Math.Min(65536, maxChars));
        var textContainerStack = new Stack<bool>(16);
        int paragraphDepth = 0;
        int skipDepth = 0;
        int tableRowDepth = 0;
        int tableCellDepth = 0;
        bool rowHasCellContent = false;
        bool cellHasContent = false;
        bool hasEmittedContent = false;
        char pendingSeparator = '\0';
        bool partial = false;

        void AppendRaw(ReadOnlySpan<char> span)
        {
            if (span.IsEmpty || partial) return;
            int remaining = maxChars + 1 - output.Length;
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

        void Emit(ReadOnlySpan<char> span)
        {
            if (span.IsEmpty || partial) return;
            if (pendingSeparator != '\0')
            {
                Span<char> sep = [pendingSeparator];
                pendingSeparator = '\0';
                AppendRaw(sep);
                if (partial) return;
            }
            AppendRaw(span);
            hasEmittedContent = true;
            if (tableCellDepth > 0)
            {
                cellHasContent = true;
                rowHasCellContent = true;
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
                        if (skipDepth > 0)
                        {
                            if (!xml.IsEmptyElement) skipDepth++;
                            break;
                        }
                        // In a presentation all the text is inside frames and shapes.
                        if (OfficeXmlHelpers.IsOdtSkippedElement(xml.LocalName) && !(drawings && xml.LocalName is "frame" or "custom-shape" or "g"))
                        {
                            if (!xml.IsEmptyElement) skipDepth = 1;
                            break;
                        }
                        bool isTextContainer = OfficeXmlHelpers.IsOdtTextElement(xml);
                        if (isTextContainer && xml.LocalName is "p" or "h")
                        {
                            if (hasEmittedContent)
                            {
                                pendingSeparator = tableRowDepth == 1 && tableCellDepth == 1 && rowHasCellContent && !cellHasContent ? '\t' : '\n';
                            }
                            if (!xml.IsEmptyElement) paragraphDepth++;
                        }
                        else if (xml.LocalName == "table-row")
                        {
                            if (!xml.IsEmptyElement)
                            {
                                tableRowDepth++;
                                if (tableRowDepth == 1) rowHasCellContent = false;
                            }
                        }
                        else if (xml.LocalName == "table-cell")
                        {
                            if (!xml.IsEmptyElement)
                            {
                                tableCellDepth++;
                                if (tableCellDepth == 1) cellHasContent = false;
                            }
                        }
                        else if (paragraphDepth > 0 && textContainerStack.Count > 0 && textContainerStack.Peek())
                        {
                            if (xml.LocalName == "tab")
                            {
                                Emit("\t");
                            }
                            else if (xml.LocalName == "line-break")
                            {
                                Emit("\n");
                            }
                            else if (xml.LocalName == "s")
                            {
                                int count = OfficeXmlHelpers.ParseOdtSpaceCount(xml);
                                Emit(OfficeXmlHelpers.Spaces(count));
                            }
                        }
                        if (!xml.IsEmptyElement)
                        {
                            textContainerStack.Push(isTextContainer);
                        }
                        break;
                    case XmlNodeType.Text:
                    case XmlNodeType.CDATA:
                    case XmlNodeType.SignificantWhitespace:
                        if (skipDepth == 0 && paragraphDepth > 0 && textContainerStack.Count > 0 && textContainerStack.Peek())
                        {
                            Emit(xml.Value.AsSpan());
                        }
                        break;
                    case XmlNodeType.Whitespace:
                        if (skipDepth == 0 && paragraphDepth > 0 && textContainerStack.Count > 0 && textContainerStack.Peek())
                        {
                            var ws = xml.Value.AsSpan();
                            if (!ws.Contains('\n') && !ws.Contains('\r'))
                            {
                                Emit(ws);
                            }
                        }
                        break;
                    case XmlNodeType.EndElement:
                        if (skipDepth > 0)
                        {
                            skipDepth--;
                            break;
                        }
                        if (textContainerStack.Count > 0)
                        {
                            textContainerStack.Pop();
                        }
                        if (paragraphDepth > 0 && xml.LocalName is "p" or "h" && OfficeXmlHelpers.IsOdtTextElement(xml))
                        {
                            paragraphDepth--;
                        }
                        else if (tableCellDepth > 0 && xml.LocalName == "table-cell")
                        {
                            tableCellDepth--;
                        }
                        else if (tableRowDepth > 0 && xml.LocalName == "table-row")
                        {
                            tableRowDepth--;
                        }
                        break;
                }
                if (output.Length > maxChars)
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

        return FinalizeBounded(output, maxChars, partial);
    }

    static ContentExtraction ExtractPptx(string path, string profile, int version, CancellationToken token)
    {
        using var zip = SharedFile.OpenZip(path);
        var slides = OfficeXmlHelpers.GetOrderedSlideEntries(zip);
        if (slides.Count == 0)
        {
            return new("", profile, version, ExtractionCoverage.Empty, "office_entry_missing", []);
        }

        var output = new StringBuilder(Math.Min(65536, MaxTextChars));
        var units = new List<ExtractionUnit>(Math.Min(slides.Count, MaxPptxSlides));
        int totalSlides = slides.Count;
        int processedSlides = 0;
        bool hasText = false;
        bool charLimit = false;
        bool oversizedSkipped = false;

        foreach (var (slideNumber, slideEntry) in slides)
        {
            token.ThrowIfCancellationRequested();
            if (processedSlides >= MaxPptxSlides)
            {
                break;
            }
            processedSlides++;

            if (slideEntry.Length > OfficeXmlHelpers.MaxDocumentXmlBytes)
            {
                oversizedSkipped = true;
                continue;
            }

            int remaining = MaxTextChars - output.Length;
            if (remaining <= 0)
            {
                charLimit = true;
                break;
            }

            var (slideText, slidePartial) = OfficeXmlHelpers.ExtractDrawingMlText(slideEntry, remaining, skipChromePlaceholders: true, token);
            string notesText = "";
            bool notesPartial = false;
            var notesEntry = OfficeXmlHelpers.FindNotesEntry(zip, slideNumber);
            if (notesEntry is not null && notesEntry.Length <= OfficeXmlHelpers.MaxDocumentXmlBytes && !slidePartial)
            {
                int notesBudget = Math.Max(0, remaining - slideText.Length - 32);
                if (notesBudget > 0)
                {
                    (notesText, notesPartial) = OfficeXmlHelpers.ExtractDrawingMlText(notesEntry, notesBudget, skipChromePlaceholders: true, token);
                }
            }

            bool slideHasContent = !string.IsNullOrWhiteSpace(slideText) || !string.IsNullOrWhiteSpace(notesText);
            if (slideHasContent)
            {
                hasText = true;
                if (output.Length > 0 && output[^1] != '\n')
                {
                    if (output.Length >= MaxTextChars) { charLimit = true; break; }
                    output.Append('\n');
                }
                int unitStart = output.Length;
                AppendClamped(output, $"[Diapositiva {slideNumber}]\n", MaxTextChars, ref charLimit);
                if (!string.IsNullOrWhiteSpace(slideText) && !charLimit)
                {
                    AppendClamped(output, slideText, MaxTextChars, ref charLimit);
                }
                if (!string.IsNullOrWhiteSpace(notesText) && !charLimit)
                {
                    if (output.Length > unitStart && output[^1] != '\n')
                    {
                        AppendClamped(output, "\n", MaxTextChars, ref charLimit);
                    }
                    AppendClamped(output, "[Notas]\n", MaxTextChars, ref charLimit);
                    AppendClamped(output, notesText, MaxTextChars, ref charLimit);
                }
                TrimTrailingHighSurrogate(output);
                if (output.Length > unitStart)
                {
                    units.Add(new("pptx_slide", unitStart, output.Length - unitStart, Page: slideNumber));
                }
            }

            if (slidePartial || notesPartial || charLimit || output.Length >= MaxTextChars)
            {
                charLimit = true;
                break;
            }
        }

        if (!hasText)
        {
            if (oversizedSkipped)
            {
                return new("", profile, version, ExtractionCoverage.Skipped, "office_entry_limit", [], totalSlides, processedSlides);
            }
            return new("", profile, version, ExtractionCoverage.Empty, "no_text", [], totalSlides, processedSlides);
        }

        bool pageLimit = processedSlides < totalSlides || oversizedSkipped;
        var coverage = charLimit || pageLimit ? ExtractionCoverage.Partial : ExtractionCoverage.Complete;
        string reason = charLimit ? "char_limit" : pageLimit ? (oversizedSkipped ? "office_entry_limit" : "page_limit") : "";
        return new(output.ToString(), profile, version, coverage, reason, units, totalSlides, processedSlides);
    }

    static ContentExtraction ExtractXlsx(string path, string profile, int version, CancellationToken token)
    {
        using var zip = SharedFile.OpenZip(path);
        var worksheets = OfficeXmlHelpers.GetOrderedWorksheetEntries(zip, token);
        if (worksheets.Count == 0)
        {
            return new("", profile, version, ExtractionCoverage.Empty, "office_entry_missing", []);
        }

        var sharedStrings = OfficeXmlHelpers.ReadSharedStrings(zip, token, out bool sharedTruncated);
        var output = new StringBuilder(Math.Min(65536, MaxTextChars));
        var units = new List<ExtractionUnit>(Math.Min(worksheets.Count, MaxXlsxSheets));
        int totalSheets = worksheets.Count;
        int processedSheets = 0;
        bool hasText = false;
        bool charLimit = sharedTruncated;
        bool oversizedSkipped = false;

        foreach (var (sheetNumber, sheetName, sheetEntry) in worksheets)
        {
            token.ThrowIfCancellationRequested();
            if (processedSheets >= MaxXlsxSheets)
            {
                break;
            }
            processedSheets++;

            if (sheetEntry.Length > OfficeXmlHelpers.MaxWorkbookXmlBytes)
            {
                oversizedSkipped = true;
                continue;
            }

            int remaining = MaxTextChars - output.Length;
            if (remaining <= 0)
            {
                charLimit = true;
                break;
            }

            var (sheetText, sheetPartial) = OfficeXmlHelpers.ExtractWorksheetText(sheetEntry, sharedStrings, remaining, token);
            if (!string.IsNullOrWhiteSpace(sheetText))
            {
                hasText = true;
                if (output.Length > 0 && output[^1] != '\n')
                {
                    if (output.Length >= MaxTextChars) { charLimit = true; break; }
                    output.Append('\n');
                }
                int unitStart = output.Length;
                AppendClamped(output, $"[Hoja: {sheetName}]\n", MaxTextChars, ref charLimit);
                if (!charLimit)
                {
                    AppendClamped(output, sheetText, MaxTextChars, ref charLimit);
                }
                TrimTrailingHighSurrogate(output);
                if (output.Length > unitStart)
                {
                    units.Add(new("xlsx_sheet", unitStart, output.Length - unitStart, Page: sheetNumber));
                }
            }

            if (sheetPartial || charLimit || output.Length >= MaxTextChars)
            {
                charLimit = true;
                break;
            }
        }

        if (!hasText)
        {
            if (oversizedSkipped)
            {
                return new("", profile, version, ExtractionCoverage.Skipped, "office_entry_limit", [], totalSheets, processedSheets);
            }
            return new("", profile, version, ExtractionCoverage.Empty, "no_text", [], totalSheets, processedSheets);
        }

        bool sheetLimit = processedSheets < totalSheets || oversizedSkipped;
        var coverage = charLimit || sheetLimit ? ExtractionCoverage.Partial : ExtractionCoverage.Complete;
        string reason = charLimit ? "char_limit" : sheetLimit ? (oversizedSkipped ? "office_entry_limit" : "page_limit") : "";
        return new(output.ToString(), profile, version, coverage, reason, units, totalSheets, processedSheets);
    }

    static (string Text, bool Partial) FinalizeBounded(StringBuilder output, int maxChars, bool partial)
    {
        if (output.Length > maxChars)
        {
            partial = true;
            output.Length = maxChars;
            TrimTrailingHighSurrogate(output);
        }
        return (output.ToString(), partial);
    }

    static void AppendClamped(StringBuilder output, ReadOnlySpan<char> span, int maxChars, ref bool truncated)
    {
        if (span.IsEmpty || truncated) return;
        int remaining = maxChars - output.Length;
        if (remaining <= 0)
        {
            truncated = true;
            return;
        }
        if (span.Length > remaining)
        {
            output.Append(span[..remaining]);
            truncated = true;
        }
        else
        {
            output.Append(span);
        }
    }

    static void TrimTrailingHighSurrogate(StringBuilder output)
    {
        if (output.Length > 0 && char.IsHighSurrogate(output[^1]))
        {
            output.Length--;
        }
    }
}

/// <summary>Immutable extractor/version pair captured for one catalog pass. Delegates
/// must themselves capture immutable options; the Windows adapter supplies a frozen clone.</summary>
public sealed class ContentReaderSnapshot
{
    internal delegate ContentExtraction ReadWithProofDelegate(
        string path,
        Stream? openSource,
        bool computeContentProof,
        string securityScope,
        out ContentIdentity.Verified? verifiedContent,
        CancellationToken token);

    readonly Func<string,CancellationToken,ContentExtraction> read;
    readonly Func<string,int> version;
    readonly ReadWithProofDelegate? readWithProof;
    readonly bool hasMediaReader;
    internal bool IsCapturedDefault { get; }
    public ContentReaderSnapshot(Func<string,CancellationToken,ContentExtraction> read,Func<string,int> version)
    { ArgumentNullException.ThrowIfNull(read);ArgumentNullException.ThrowIfNull(version);this.read=read;this.version=version;IsCapturedDefault=false; }
    internal ContentReaderSnapshot(Func<string,CancellationToken,ContentExtraction> read,Func<string,int> version, ReadWithProofDelegate readWithProof, bool hasMediaReader)
    { ArgumentNullException.ThrowIfNull(read);ArgumentNullException.ThrowIfNull(version);ArgumentNullException.ThrowIfNull(readWithProof);this.read=read;this.version=version;this.readWithProof=readWithProof;this.hasMediaReader=hasMediaReader;IsCapturedDefault=true; }
    internal bool ShouldOpenSourceStream(IndexedDocument doc)
    {
        if (doc.Bytes > DocumentKinds.Limit(doc.Path)) return false;
        if (ContentReader.SupportsNonMediaExtraction(doc.Path)) return true;
        return hasMediaReader && (MediaFormats.IsImage(doc.Path) || MediaFormats.IsAudioVideo(doc.Path));
    }
    public ContentExtraction Read(string path,CancellationToken token=default)=>read(path,token);
    internal ContentExtraction ReadWithContentProof(string path, Stream? openSource, bool computeContentProof, string securityScope, out ContentIdentity.Verified? verifiedContent, CancellationToken token = default)
    {
        if (readWithProof is not null)
        {
            return readWithProof(path, openSource, computeContentProof, securityScope, out verifiedContent, token);
        }
        verifiedContent = null;
        return read(path, token);
    }
    public int Version(string path)=>version(path);
}
