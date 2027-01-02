using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Scout.Core;

/// <summary>Structured content of one PowerPoint (.pptx) slide.</summary>
public sealed record SlideModel(
    int Number,
    string Title,
    IReadOnlyList<string> Bullets,
    IReadOnlyList<IReadOnlyList<string>> Tables,
    string Notes);

/// <summary>Bounded structured representation of a .pptx presentation.</summary>
public sealed record PresentationModel(
    IReadOnlyList<SlideModel> Slides,
    bool Truncated)
{
    public static PresentationModel Empty { get; } = new([], false);

    /// <summary>Finds the first slide whose title, bullets, table cells, or notes match any term in <paramref name="queryOrExcerpt"/>.</summary>
    public SlideModel? FindMatchingSlide(string? queryOrExcerpt)
    {
        var terms = OfficeXmlHelpers.ExtractMatchTerms(queryOrExcerpt);
        if (terms.Length == 0 || Slides.Count == 0) return null;

        foreach (var slide in Slides)
        {
            if (OfficeXmlHelpers.ContainsAnyTerm(slide.Title, terms)
                || OfficeXmlHelpers.ContainsAnyTerm(slide.Notes, terms)
                || slide.Bullets.Any(b => OfficeXmlHelpers.ContainsAnyTerm(b, terms))
                || slide.Tables.Any(r => r.Any(c => OfficeXmlHelpers.ContainsAnyTerm(c, terms))))
            {
                return slide;
            }
        }
        return null;
    }

    public static PresentationModel Parse(
        string path,
        int maxSlides = 200,
        int maxChars = 260_000,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        token.ThrowIfCancellationRequested();
        var info = new FileInfo(path);
        if (!info.Exists || info.Length > DocumentKinds.MaxContainerBytes)
        {
            return new([], info.Exists && info.Length > DocumentKinds.MaxContainerBytes);
        }
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return ParsePptx(stream, maxSlides, maxChars, token);
    }

    public static PresentationModel ParsePptx(
        Stream zipStream,
        int maxSlides = 200,
        int maxChars = 260_000,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(zipStream);
        maxSlides = Math.Clamp(maxSlides, 1, ContentReader.MaxPptxSlides);
        maxChars = Math.Clamp(maxChars, 1, ContentReader.MaxTextChars);

        using var zip = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
        var entries = OfficeXmlHelpers.GetOrderedSlideEntries(zip);
        if (entries.Count == 0) return Empty;

        var slides = new List<SlideModel>(Math.Min(entries.Count, maxSlides));
        int remainingChars = maxChars;
        bool truncated = entries.Count > maxSlides;

        for (int i = 0; i < entries.Count && slides.Count < maxSlides; i++)
        {
            token.ThrowIfCancellationRequested();
            var (slideNumber, entry) = entries[i];
            if (remainingChars <= 0)
            {
                truncated = true;
                break;
            }
            if (entry.Length > OfficeXmlHelpers.MaxDocumentXmlBytes)
            {
                truncated = true;
                continue;
            }

            var (title, bullets, tables, consumed, slideTruncated) = ParseSlideEntry(entry, remainingChars, token);
            remainingChars = Math.Max(0, remainingChars - consumed);
            truncated |= slideTruncated;

            string notes = "";
            if (remainingChars > 0)
            {
                var notesEntry = OfficeXmlHelpers.FindNotesEntry(zip, slideNumber);
                if (notesEntry is not null && notesEntry.Length <= OfficeXmlHelpers.MaxDocumentXmlBytes)
                {
                    var (nText, nTruncated) = OfficeXmlHelpers.ExtractDrawingMlText(notesEntry, remainingChars, skipChromePlaceholders: true, token);
                    notes = nText.Trim();
                    remainingChars = Math.Max(0, remainingChars - notes.Length);
                    truncated |= nTruncated;
                }
            }

            slides.Add(new(slideNumber, title, bullets, tables, notes));
        }

        return new(slides, truncated);
    }

    static (string Title, IReadOnlyList<string> Bullets, IReadOnlyList<IReadOnlyList<string>> Tables, int ConsumedChars, bool Truncated)
        ParseSlideEntry(ZipArchiveEntry entry, int maxChars, CancellationToken token)
    {
        const int MaxTableRows = 120;
        const int MaxTableCols = 24;

        var titleParts = new List<string>(2);
        var bullets = new List<string>(8);
        var tableRows = new List<IReadOnlyList<string>>(4);
        int consumed = 0;
        bool truncated = false;

        using var stream = entry.Open();
        using var xml = XmlReader.Create(stream, OfficeXmlHelpers.CreateXmlSettings(OfficeXmlHelpers.MaxDocumentXmlBytes));

        int skipDepth = 0;
        int shapeDepth = 0;
        bool shapeIsTitle = false;
        bool shapeIsChrome = false;
        int tableDepth = 0;
        int paragraphDepth = 0;
        int textElementDepth = 0;

        var paragraphText = new StringBuilder(128);
        List<string>? currentRow = null;
        StringBuilder? currentCell = null;

        void AppendBounded(StringBuilder target, ReadOnlySpan<char> span)
        {
            if (span.IsEmpty || truncated) return;
            int remaining = maxChars - consumed;
            if (remaining <= 0)
            {
                truncated = true;
                return;
            }
            if (span.Length > remaining)
            {
                int len = remaining;
                if (len > 0 && char.IsHighSurrogate(span[len - 1])) len--;
                target.Append(span[..len]);
                consumed += len;
                truncated = true;
            }
            else
            {
                target.Append(span);
                consumed += span.Length;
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
                        if (xml.LocalName is "Fallback" or "extLst")
                        {
                            if (!xml.IsEmptyElement) skipDepth = 1;
                            break;
                        }
                        if (xml.LocalName == "sp" && OfficeXmlHelpers.IsPresentationNamespaceOrUnprefixed(xml))
                        {
                            if (!xml.IsEmptyElement)
                            {
                                shapeDepth++;
                                if (shapeDepth == 1)
                                {
                                    shapeIsTitle = false;
                                    shapeIsChrome = false;
                                }
                            }
                            break;
                        }
                        if (shapeDepth == 1 && xml.LocalName == "ph")
                        {
                            string? phType = OfficeXmlHelpers.GetAttr(xml, "type");
                            if (phType is "title" or "ctrTitle") shapeIsTitle = true;
                            else if (phType is "sldNum" or "ftr" or "hdr" or "dt") shapeIsChrome = true;
                            break;
                        }
                        if (shapeDepth == 1 && !shapeIsTitle && !shapeIsChrome && xml.LocalName == "cNvPr")
                        {
                            string? name = OfficeXmlHelpers.GetAttr(xml, "name");
                            if (name is not null && (name.StartsWith("Title", StringComparison.OrdinalIgnoreCase)
                                || name.StartsWith("Título", StringComparison.OrdinalIgnoreCase)
                                || name.StartsWith("Titulo", StringComparison.OrdinalIgnoreCase)))
                            {
                                shapeIsTitle = true;
                            }
                            break;
                        }
                        if (xml.LocalName == "tbl" && OfficeXmlHelpers.IsDrawingNamespaceOrUnprefixed(xml))
                        {
                            if (!xml.IsEmptyElement) tableDepth++;
                            break;
                        }
                        if (tableDepth == 1 && xml.LocalName == "tr" && OfficeXmlHelpers.IsDrawingNamespaceOrUnprefixed(xml))
                        {
                            if (!xml.IsEmptyElement)
                            {
                                if (tableRows.Count < MaxTableRows) currentRow = new List<string>(4);
                                else { truncated = true; skipDepth = 1; }
                            }
                            break;
                        }
                        if (tableDepth == 1 && currentRow is not null && xml.LocalName == "tc" && OfficeXmlHelpers.IsDrawingNamespaceOrUnprefixed(xml))
                        {
                            if (!xml.IsEmptyElement)
                            {
                                if (currentRow.Count < MaxTableCols) currentCell = new StringBuilder(32);
                                else { truncated = true; skipDepth = 1; }
                            }
                            break;
                        }
                        if (xml.LocalName == "p" && OfficeXmlHelpers.IsDrawingNamespaceOrUnprefixed(xml))
                        {
                            if (!xml.IsEmptyElement)
                            {
                                paragraphDepth++;
                                if (paragraphDepth == 1) paragraphText.Clear();
                            }
                            break;
                        }
                        if (paragraphDepth == 1 && !shapeIsChrome)
                        {
                            if (OfficeXmlHelpers.IsDrawingTextElement(xml))
                            {
                                if (!xml.IsEmptyElement) textElementDepth++;
                            }
                            else if (xml.LocalName == "br")
                            {
                                AppendBounded(paragraphText, "\n");
                            }
                            else if (xml.LocalName == "tab")
                            {
                                AppendBounded(paragraphText, "\t");
                            }
                        }
                        break;
                    case XmlNodeType.Text:
                    case XmlNodeType.CDATA:
                    case XmlNodeType.SignificantWhitespace:
                        if (skipDepth == 0 && !shapeIsChrome && paragraphDepth == 1 && textElementDepth > 0)
                        {
                            AppendBounded(paragraphText, xml.Value.AsSpan());
                        }
                        break;
                    case XmlNodeType.Whitespace:
                        if (skipDepth == 0 && !shapeIsChrome && paragraphDepth == 1 && textElementDepth > 0)
                        {
                            var ws = xml.Value.AsSpan();
                            if (!ws.Contains('\n') && !ws.Contains('\r'))
                            {
                                AppendBounded(paragraphText, ws);
                            }
                        }
                        break;
                    case XmlNodeType.EndElement:
                        if (skipDepth > 0)
                        {
                            skipDepth--;
                            break;
                        }
                        if (textElementDepth > 0 && OfficeXmlHelpers.IsDrawingTextElement(xml))
                        {
                            textElementDepth--;
                        }
                        else if (paragraphDepth > 0 && xml.LocalName == "p" && OfficeXmlHelpers.IsDrawingNamespaceOrUnprefixed(xml))
                        {
                            if (paragraphDepth == 1 && !shapeIsChrome && paragraphText.Length > 0)
                            {
                                string text = paragraphText.ToString().Trim();
                                if (text.Length > 0)
                                {
                                    if (currentCell is not null)
                                    {
                                        if (currentCell.Length > 0) currentCell.Append(' ');
                                        currentCell.Append(text);
                                    }
                                    else if (shapeIsTitle)
                                    {
                                        titleParts.Add(text);
                                    }
                                    else
                                    {
                                        bullets.Add(text);
                                    }
                                }
                                paragraphText.Clear();
                            }
                            paragraphDepth--;
                        }
                        else if (tableDepth == 1 && currentCell is not null && xml.LocalName == "tc" && OfficeXmlHelpers.IsDrawingNamespaceOrUnprefixed(xml))
                        {
                            currentRow?.Add(currentCell.ToString().Trim());
                            currentCell = null;
                        }
                        else if (tableDepth == 1 && currentRow is not null && xml.LocalName == "tr" && OfficeXmlHelpers.IsDrawingNamespaceOrUnprefixed(xml))
                        {
                            if (currentRow.Any(c => c.Length > 0)) tableRows.Add(currentRow.ToArray());
                            currentRow = null;
                        }
                        else if (tableDepth > 0 && xml.LocalName == "tbl" && OfficeXmlHelpers.IsDrawingNamespaceOrUnprefixed(xml))
                        {
                            tableDepth--;
                        }
                        else if (shapeDepth > 0 && xml.LocalName == "sp" && OfficeXmlHelpers.IsPresentationNamespaceOrUnprefixed(xml))
                        {
                            shapeDepth--;
                            if (shapeDepth == 0)
                            {
                                shapeIsTitle = false;
                                shapeIsChrome = false;
                            }
                        }
                        break;
                }
                if (truncated) break;
            }
        }
        catch (XmlException error)
        {
            throw new InvalidDataException("Documento Office XML inválido.", error);
        }

        string title = titleParts.Count > 0 ? string.Join(" — ", titleParts) : "";
        return (title, bullets, tableRows, consumed, truncated);
    }
}
