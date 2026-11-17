using System.Text.RegularExpressions;

namespace Scout.Core;

public sealed record CodeLocation(int StartLine, int EndLine, string? Symbol, string? Repository);
public static class CodeEvidence
{
    // Language-specific syntax can refine this boundary later. Every chunk has an
    // exact line range; unsupported declarations retain a line-based fallback.
    static readonly Regex Declaration = new(
        @"^\s*(?:(?:public|private|protected|internal|static|async|export|pub|abstract|sealed|override|final)\s+)*(?:(?:class|interface|struct|enum|record|def|fn|func|function|trait|impl|module)\s+(?<name>[\p{L}_][\p{L}\p{N}_]*)|(?:[\w<>?\[\],]+\s+)+(?<name>[\p{L}_][\p{L}\p{N}_]*)\s*\()",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static List<string> Chunks(string body, int maximum = 3000)
    {
        if (maximum < 128)
        {
            throw new ArgumentOutOfRangeException(nameof(maximum));
        }

        var chunks = new List<string>();
        int start = 0;
        int lastLine = 0;
        int pos = 0;
        int length = body.Length;
        // Walk lines by index (preserving exact \r\n / \n / \r boundaries) to match
        // SemanticStore relocation chunk proofs without allocating a Match per line.
        while (pos < length)
        {
            int lineStart = pos;
            while (pos < length && body[pos] != '\r' && body[pos] != '\n')
            {
                pos++;
            }
            if (pos < length)
            {
                if (body[pos] == '\r' && pos + 1 < length && body[pos + 1] == '\n')
                {
                    pos += 2;
                }
                else
                {
                    pos++;
                }
            }

            int lineLength = pos - lineStart;
            if (lineStart > start
                && (pos - start > maximum || (lineStart - start >= 256 && Declaration.IsMatch(body.AsSpan(lineStart, lineLength)))))
            {
                chunks.Add(body[start..lineStart]);
                start = lineStart;
            }
            while (pos - start > maximum)
            {
                int end = start + maximum;
                if (char.IsHighSurrogate(body[end - 1]))
                {
                    end--;
                }
                chunks.Add(body[start..end]);
                start = end;
            }
            lastLine = pos;
        }
        if (lastLine > start)
        {
            chunks.Add(body[start..lastLine]);
        }
        return chunks;
    }

    public static CodeLocation? Locate(string path, string body, string excerpt)
    {
        if (!SearchQuery.IsCode(path) || string.IsNullOrEmpty(excerpt))
        {
            return null;
        }

        int offset = body.IndexOf(excerpt, StringComparison.Ordinal);
        if (offset < 0 || body.IndexOf(excerpt, offset + excerpt.Length, StringComparison.Ordinal) >= 0)
        {
            return null;
        }

        int start = 1;
        for (int i = 0; i < offset; i++)
        {
            if (body[i] == '\n')
            {
                start++;
            }
        }

        int end = start + excerpt.Count(c => c == '\n');
        string? symbol = null;
        int pos = 0;
        while (pos < excerpt.Length)
        {
            int lineStart = pos;
            while (pos < excerpt.Length && excerpt[pos] != '\r' && excerpt[pos] != '\n')
            {
                pos++;
            }
            if (pos > lineStart)
            {
                var match = Declaration.Match(excerpt.Substring(lineStart, pos - lineStart));
                if (match.Success)
                {
                    symbol = match.Groups["name"].Value;
                    break;
                }
            }
            while (pos < excerpt.Length && (excerpt[pos] == '\r' || excerpt[pos] == '\n'))
            {
                pos++;
            }
        }
        return new(start, end, symbol, null);
    }
}
