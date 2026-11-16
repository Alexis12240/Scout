using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using UglyToad.PdfPig;
namespace Scout.Core;
public static class ContentReader
{
    public const long MaxFileBytes = 25 * 1024 * 1024;
    public const int MaxTextChars = 500_000;
    static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    { ".txt", ".md", ".csv", ".log", ".json", ".xml", ".yaml", ".yml", ".toml", ".ini", ".cfg", ".c", ".h", ".cpp", ".hpp", ".cs", ".py", ".m", ".ps1", ".bat", ".js", ".ts", ".tsx", ".jsx", ".html", ".css", ".sql", ".ino", ".tex", ".rst" };
    public static string Read(string path)
    {
        var file = new FileInfo(path);
        if (file.Length > MaxFileBytes) return "";
        var extension = file.Extension.ToLowerInvariant();
        if (TextExtensions.Contains(extension))
        {
            using var reader = new StreamReader(path, Encoding.UTF8, true);
            var buffer = new char[MaxTextChars];
            var length = reader.ReadBlock(buffer, 0, buffer.Length);
            var text = new string(buffer, 0, length);
            return text.Contains('\0') ? "" : text;
        }
        if (extension == ".pdf")
        {
            using var pdf = PdfDocument.Open(path);
            var output = new StringBuilder();
            foreach (var page in pdf.GetPages().Take(500))
            {
                output.AppendLine($"[Página {page.Number}]");
                output.AppendLine(page.Text);
                if (output.Length >= MaxTextChars) break;
            }
            return output.ToString()[..Math.Min(output.Length, MaxTextChars)];
        }
        if (extension is ".docx" or ".odt")
        {
            using var zip = ZipFile.OpenRead(path);
            var entry = zip.GetEntry(extension == ".docx" ? "word/document.xml" : "content.xml");
            if (entry is null || entry.Length > 8 * 1024 * 1024) return "";
            using var stream = entry.Open();
            using var xml = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 8 * 1024 * 1024 });
            var document = XDocument.Load(xml);
            var output = string.Join("\n", document.Descendants().Where(e => e.Name.LocalName is "p" or "h").Select(e => e.Value));
            return output[..Math.Min(output.Length, MaxTextChars)];
        }
        return ""; // Other formats remain discoverable by name and path.
    }
}
