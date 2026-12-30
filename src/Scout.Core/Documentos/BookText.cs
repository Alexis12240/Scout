using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Scout.Core;

/// <summary>The text of an electronic book (.epub), in the order in which it is read.</summary>
internal static class BookText
{
    const int MaxChapters = 5000;

    internal static BoundedText Extract(ZipArchive zip, int maxChars, CancellationToken token)
    {
        if (OfficeXmlHelpers.FindEntry(zip, "META-INF/encryption.xml") is not null && OfficeXmlHelpers.FindEntry(zip, "META-INF/rights.xml") is not null)
            throw new DocumentLockedException();
        var output = new BoundedText(maxChars);
        foreach (var chapter in Chapters(zip).Take(MaxChapters))
        {
            token.ThrowIfCancellationRequested();
            if (output.Full) break;
            if (chapter.Length > OfficeXmlHelpers.MaxDocumentXmlBytes) { output.Cut(); continue; }
            using var reader = new StreamReader(chapter.Open(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            output.Line();
            output.Append(HtmlTextExtractor.Extract(reader.ReadToEnd(), maxChars, token).Text);
        }
        return output;
    }

    static List<ZipArchiveEntry> Chapters(ZipArchive zip)
    {
        var chapters = new List<ZipArchiveEntry>();
        if (Attributes(zip, "META-INF/container.xml", "rootfile").Select(found => found.GetValueOrDefault("full-path")).FirstOrDefault(path => path is not null) is { } package)
        {
            string folder = package.Contains('/') ? package[..(package.LastIndexOf('/') + 1)] : "";
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var item in Attributes(zip, package, "item"))
                if (item.TryGetValue("id", out string? id) && item.TryGetValue("href", out string? href)) files.TryAdd(id, href);
            foreach (var item in Attributes(zip, package, "itemref"))
                if (item.TryGetValue("idref", out string? id) && files.TryGetValue(id, out string? href)
                    && OfficeXmlHelpers.FindEntry(zip, Resolve(folder, Uri.UnescapeDataString(href))) is { } entry) chapters.Add(entry);
        }
        // A book with a damaged list still has its pages.
        return chapters.Count > 0 ? chapters : [.. zip.Entries.Where(entry => Path.GetExtension(entry.FullName).ToLowerInvariant() is ".xhtml" or ".html" or ".htm").OrderBy(entry => entry.FullName, StringComparer.OrdinalIgnoreCase)];
    }

    static string Resolve(string folder, string href)
    {
        var parts = new List<string>(folder.Split('/', StringSplitOptions.RemoveEmptyEntries));
        foreach (string part in href.Split('#')[0].Split('/', StringSplitOptions.RemoveEmptyEntries))
            if (part == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
            else if (part != ".") parts.Add(part);
        return string.Join('/', parts);
    }

    static List<Dictionary<string, string>> Attributes(ZipArchive zip, string path, string element)
    {
        var found = new List<Dictionary<string, string>>();
        if (OfficeXmlHelpers.FindEntry(zip, path) is not { } entry || entry.Length > OfficeXmlHelpers.MaxAuxXmlBytes) return found;
        var settings = OfficeXmlHelpers.CreateXmlSettings(OfficeXmlHelpers.MaxAuxXmlBytes);
        settings.DtdProcessing = DtdProcessing.Ignore;
        try
        {
            using var xml = XmlReader.Create(entry.Open(), settings);
            while (xml.Read())
            {
                if (xml.NodeType != XmlNodeType.Element || xml.LocalName != element) continue;
                var values = new Dictionary<string, string>(StringComparer.Ordinal);
                while (xml.MoveToNextAttribute()) values.TryAdd(xml.LocalName, xml.Value);
                found.Add(values);
            }
        }
        catch (XmlException) { }
        return found;
    }
}
