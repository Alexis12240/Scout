using System.Text;
using System.Text.RegularExpressions;

namespace Scout.Core;

public sealed record CodeLocation(int StartLine, int EndLine, string? Symbol, string? Repository);
public static class CodeEvidence
{
    const int MaxChunkUtf8Bytes = 3600;

    // Language-specific syntax can refine this boundary later. Every chunk has an
    // exact line range; unsupported declarations retain a line-based fallback.
    static readonly Regex Declaration = new(
        @"^\s*(?:(?:public|private|protected|internal|static|async|export|pub|abstract|sealed|override|final|partial)\s+)*(?:(?:namespace|class|interface|struct|enum|record|def|fn|func|function|trait|impl|module)\s+(?<name>[\p{L}_][\p{L}\p{N}_.]*)|(?:[\w<>?\[\],.]+\s+)+(?<name>[\p{L}_][\p{L}\p{N}_]*)\s*\()",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    static readonly Regex ScopeHeader = new(
        @"^\s*(?:(?:public|private|protected|internal|static|async|export|pub|abstract|sealed|override|final|partial)\s+)*(?:(?:namespace|class|interface|struct|enum|record|def|fn|func|function|trait|impl|module)\s+[\p{L}_][\p{L}\p{N}_.]*|(?:[\w<>?\[\],.]+\s+)+[\p{L}_][\p{L}\p{N}_]*\s*\()",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    readonly record struct LineSpan(int Start, int Length, int End);
    readonly record struct ScopeEntry(string Signature, int OpenBraceDepth, int Indent, bool IsFileScoped, bool IsIndentBased);

    public static List<string> Chunks(string body, int maximum = 1600, int overlap = 256)
    {
        if (maximum < 128)
        {
            throw new ArgumentOutOfRangeException(nameof(maximum));
        }
        if (overlap < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(overlap));
        }
        if (string.IsNullOrEmpty(body))
        {
            return [];
        }

        int effectiveOverlap = overlap == 0 ? 0 : Math.Clamp(overlap, 0, Math.Max(0, maximum / 4));
        var lines = CollectLines(body);
        var enclosing = BuildEnclosingHeaders(body, lines, Math.Min(220, maximum / 3));

        var chunks = new List<string>();
        int lineIndex = 0;
        while (lineIndex < lines.Count)
        {
            string header = lineIndex > 0 ? enclosing[lineIndex] : "";
            int bodyBudget = Math.Max(64, maximum - header.Length);
            int headerBytes = header.Length > 0 ? Encoding.UTF8.GetByteCount(header) : 0;
            int byteBudget = Math.Max(128, MaxChunkUtf8Bytes - headerBytes);

            var first = lines[lineIndex];
            if (first.Length > bodyBudget || Encoding.UTF8.GetByteCount(body.AsSpan(first.Start, first.Length)) > byteBudget)
            {
                int pos = first.Start;
                while (pos < first.End)
                {
                    int end = ClampEnd(body, pos, Math.Min(first.End, pos + bodyBudget), byteBudget);
                    string slice = body[pos..end];
                    chunks.Add(header.Length > 0 ? header + slice : slice);
                    pos = end;
                }
                lineIndex++;
                continue;
            }

            int chunkStartPos = first.Start;
            int endLine = lineIndex;
            int currentBytes = 0;
            bool snappedAtDeclaration = false;
            while (endLine < lines.Count)
            {
                var line = lines[endLine];
                int nextLength = line.End - chunkStartPos;
                if (nextLength > bodyBudget)
                {
                    break;
                }

                int lineBytes = Encoding.UTF8.GetByteCount(body.AsSpan(line.Start, line.Length));
                if (currentBytes + lineBytes > byteBudget)
                {
                    break;
                }

                if (endLine > lineIndex
                    && line.Start - chunkStartPos >= Math.Min(256, bodyBudget / 2)
                    && Declaration.IsMatch(body.AsSpan(line.Start, line.Length)))
                {
                    snappedAtDeclaration = true;
                    break;
                }

                currentBytes += lineBytes;
                endLine++;
            }

            if (endLine == lineIndex)
            {
                endLine = lineIndex + 1;
            }

            int chunkEndPos = lines[endLine - 1].End;
            string chunkBody = body[chunkStartPos..chunkEndPos];
            chunks.Add(header.Length > 0 && !chunkBody.StartsWith(header, StringComparison.Ordinal)
                ? header + chunkBody
                : chunkBody);

            if (endLine >= lines.Count)
            {
                break;
            }

            if (snappedAtDeclaration || effectiveOverlap == 0)
            {
                lineIndex = endLine;
                continue;
            }

            int nextStartLine = endLine;
            int overlapChars = 0;
            while (nextStartLine - 1 > lineIndex)
            {
                int candidateLine = nextStartLine - 1;
                int candidateLen = lines[candidateLine].Length;
                if (overlapChars + candidateLen > effectiveOverlap)
                {
                    break;
                }
                overlapChars += candidateLen;
                nextStartLine = candidateLine;
            }
            lineIndex = nextStartLine;
        }
        return chunks;
    }

    static List<LineSpan> CollectLines(string body)
    {
        var lines = new List<LineSpan>();
        int pos = 0;
        int length = body.Length;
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
            lines.Add(new(lineStart, pos - lineStart, pos));
        }
        return lines;
    }

    static string[] BuildEnclosingHeaders(string body, List<LineSpan> lines, int maxHeaderLength)
    {
        var result = new string[lines.Count];
        var stack = new List<ScopeEntry>();
        int braceDepth = 0;
        string? pendingSignature = null;
        int pendingIndent = 0;
        string? cachedHeader = null;
        bool dirty = false;

        for (int i = 0; i < lines.Count; i++)
        {
            var span = body.AsSpan(lines[i].Start, lines[i].Length).TrimEnd("\r\n");
            var trimmed = span.TrimStart();
            bool isBlank = trimmed.IsEmpty;
            int indent = span.Length - trimmed.Length;

            if (!isBlank && !trimmed.StartsWith("#", StringComparison.Ordinal) && !trimmed.StartsWith("//", StringComparison.Ordinal))
            {
                for (int s = stack.Count - 1; s >= 0; s--)
                {
                    if (stack[s].IsIndentBased && indent <= stack[s].Indent)
                    {
                        stack.RemoveAt(s);
                        dirty = true;
                    }
                    else
                    {
                        break;
                    }
                }
            }

            if (dirty)
            {
                cachedHeader = FormatHeader(stack, maxHeaderLength);
                dirty = false;
            }
            result[i] = cachedHeader ?? "";

            if (isBlank)
            {
                continue;
            }

            var (opens, closes) = CountBraces(trimmed);
            if (pendingSignature is not null)
            {
                if (trimmed.StartsWith('{') && opens > closes)
                {
                    stack.Add(new(pendingSignature, braceDepth + 1, pendingIndent, IsFileScoped: false, IsIndentBased: false));
                    dirty = true;
                }
                pendingSignature = null;
            }

            if (ScopeHeader.IsMatch(trimmed))
            {
                string sig = NormalizeSignature(trimmed);
                bool isNamespace = sig.StartsWith("namespace ", StringComparison.Ordinal);
                if (isNamespace && trimmed.EndsWith(';'))
                {
                    stack.Add(new(sig, 0, indent, IsFileScoped: true, IsIndentBased: false));
                    dirty = true;
                }
                else if (opens > closes)
                {
                    stack.Add(new(sig, braceDepth + 1, indent, IsFileScoped: false, IsIndentBased: false));
                    dirty = true;
                }
                else if (trimmed.EndsWith(':') && opens == 0 && closes == 0)
                {
                    stack.Add(new(sig, 0, indent, IsFileScoped: false, IsIndentBased: true));
                    dirty = true;
                }
                else if (!trimmed.EndsWith(';') && opens == 0 && closes == 0)
                {
                    pendingSignature = sig;
                    pendingIndent = indent;
                }
            }

            braceDepth = Math.Max(0, braceDepth + opens - closes);
            for (int s = stack.Count - 1; s >= 0; s--)
            {
                if (!stack[s].IsFileScoped && !stack[s].IsIndentBased && braceDepth < stack[s].OpenBraceDepth)
                {
                    stack.RemoveAt(s);
                    dirty = true;
                }
            }
        }
        return result;
    }

    static (int Opens, int Closes) CountBraces(ReadOnlySpan<char> line)
    {
        int opens = 0, closes = 0;
        bool inSingle = false, inDouble = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if ((inSingle || inDouble) && c == '\\')
            {
                i++;
                continue;
            }
            if (!inDouble && c == '\'')
            {
                inSingle = !inSingle;
                continue;
            }
            if (!inSingle && c == '"')
            {
                inDouble = !inDouble;
                continue;
            }
            if (inSingle || inDouble)
            {
                continue;
            }
            if (c == '/' && i + 1 < line.Length && line[i + 1] == '/')
            {
                break;
            }
            if (c == '{')
            {
                opens++;
            }
            else if (c == '}')
            {
                closes++;
            }
        }
        return (opens, closes);
    }

    static string NormalizeSignature(ReadOnlySpan<char> trimmed)
    {
        int end = trimmed.IndexOfAny('{', ';');
        if (end >= 0)
        {
            trimmed = trimmed[..end].TrimEnd();
        }
        if (trimmed.EndsWith(':'))
        {
            trimmed = trimmed[..^1].TrimEnd();
        }
        var sb = new StringBuilder(Math.Min(96, trimmed.Length));
        bool lastSpace = false;
        foreach (char c in trimmed)
        {
            if (char.IsWhiteSpace(c))
            {
                if (!lastSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    lastSpace = true;
                }
            }
            else
            {
                sb.Append(c);
                lastSpace = false;
            }
            if (sb.Length >= 96)
            {
                break;
            }
        }
        if (sb.Length > 0 && char.IsHighSurrogate(sb[^1]))
        {
            sb.Length--;
        }
        return sb.ToString().TrimEnd();
    }

    static string FormatHeader(List<ScopeEntry> stack, int maxHeaderLength)
    {
        if (stack.Count == 0 || maxHeaderLength < 24)
        {
            return "";
        }
        const string prefix = "// context: ";
        var sb = new StringBuilder(Math.Min(maxHeaderLength, 256));
        sb.Append(prefix);
        int start = Math.Max(0, stack.Count - 3);
        for (int i = start; i < stack.Count; i++)
        {
            string part = stack[i].Signature;
            string sep = i > start ? " > " : "";
            int remaining = maxHeaderLength - sb.Length - 1 - sep.Length;
            if (remaining <= 4)
            {
                break;
            }
            sb.Append(sep);
            if (part.Length > remaining)
            {
                int cut = remaining;
                if (cut > 0 && char.IsHighSurrogate(part[cut - 1]))
                {
                    cut--;
                }
                sb.Append(part.AsSpan(0, cut));
                break;
            }
            sb.Append(part);
        }
        if (sb.Length <= prefix.Length)
        {
            return "";
        }
        sb.Append('\n');
        return sb.ToString();
    }

    static int ClampEnd(string body, int start, int targetEnd, int maxUtf8Bytes)
    {
        int end = targetEnd;
        if (end > start && Encoding.UTF8.GetByteCount(body.AsSpan(start, end - start)) > maxUtf8Bytes)
        {
            int low = start + 1;
            int high = end;
            while (low < high)
            {
                int mid = low + ((high - low + 1) / 2);
                if (Encoding.UTF8.GetByteCount(body.AsSpan(start, mid - start)) <= maxUtf8Bytes)
                {
                    low = mid;
                }
                else
                {
                    high = mid - 1;
                }
            }
            end = low;
        }
        if (end < body.Length && char.IsHighSurrogate(body[end - 1]) && char.IsLowSurrogate(body[end]))
        {
            end += end - start == 1 ? 1 : -1;
        }
        return end;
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
