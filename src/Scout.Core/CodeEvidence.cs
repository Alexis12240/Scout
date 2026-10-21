using System.Text.RegularExpressions;

namespace Scout.Core;

public sealed record CodeLocation(int StartLine, int EndLine, string? Symbol, string? Repository);
public static class CodeEvidence
{
    // Language-specific syntax can refine this boundary later. Every chunk has an
    // exact line range; unsupported declarations retain a line-based fallback.
    static readonly Regex Declaration = new(@"^\s*(?:(?:public|private|protected|internal|static|async|export|pub|abstract|sealed|override|final)\s+)*(?:(?:class|interface|struct|enum|record|def|fn|func|function|trait|impl|module)\s+(?<name>[\p{L}_][\p{L}\p{N}_]*)|(?:[\w<>?\[\],]+\s+)+(?<name>[\p{L}_][\p{L}\p{N}_]*)\s*\()", RegexOptions.CultureInvariant);
    public static List<string> Chunks(string body, int maximum = 3000)
    {
        if (maximum < 128) throw new ArgumentOutOfRangeException(nameof(maximum));
        var chunks = new List<string>(); int start = 0, lastLine = 0;
        foreach (Match line in Regex.Matches(body, @"[^\r\n]*(?:\r\n|\n|\r|$)"))
        {
            if (line.Length == 0) continue;
            if (line.Index > start && (line.Index + line.Length - start > maximum || line.Index - start >= 256 && Declaration.IsMatch(line.Value)))
            { chunks.Add(body[start..line.Index]); start = line.Index; }
            while (line.Index + line.Length - start > maximum)
            { int end = start + maximum; if (char.IsHighSurrogate(body[end - 1])) end--; chunks.Add(body[start..end]); start = end; }
            lastLine = line.Index + line.Length;
        }
        if (lastLine > start) chunks.Add(body[start..lastLine]); return chunks;
    }
    public static CodeLocation? Locate(string path, string body, string excerpt)
    {
        if (!SearchQuery.IsCode(path) || string.IsNullOrEmpty(excerpt)) return null;
        int offset = body.IndexOf(excerpt, StringComparison.Ordinal); if (offset < 0 || body.IndexOf(excerpt, offset + excerpt.Length, StringComparison.Ordinal) >= 0) return null;
        int start = 1; for (int i = 0; i < offset; i++) if (body[i] == '\n') start++;
        int end = start + excerpt.Count(c => c == '\n'); string? symbol = null;
        foreach (Match line in Regex.Matches(excerpt, @"[^\r\n]+")) { var match = Declaration.Match(line.Value); if (match.Success) { symbol = match.Groups["name"].Value; break; } }
        return new(start, end, symbol, null);
    }
}
