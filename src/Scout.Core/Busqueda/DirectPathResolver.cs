using System.Text;

namespace Scout.Core;

/// <summary>A syntactically valid local or UNC path pasted into the launcher query box.</summary>
public sealed record DirectPathCandidate(string FullPath, bool IsUnc, string DisplayName, string ParentDisplay);

/// <summary>The result of probing and authorizing a pasted path against <see cref="ContentAccessPolicy"/>.</summary>
public sealed record DirectPathResolution(
    string FullPath,
    bool IsDirectory,
    bool IsUnc,
    string DisplayName,
    string ParentDisplay,
    bool Allowed,
    string Reason);

/// <summary>
/// Pure path parsing, environment-variable expansion, access validation and copy-shortcut
/// eligibility for the launcher. Parsing performs zero filesystem or network I/O; UNC paths
/// are never probed synchronously on the UI thread.
/// </summary>
public static class DirectPathResolver
{
    const int MaxInputLength = 32_767;
    static readonly char[] InvalidExtraChars = ['*', '?', '<', '>', '|', '"'];

    /// <summary>
    /// Parses a pasted local drive path, quoted path, environment-variable path (e.g.
    /// <c>%LOCALAPPDATA%\Scout</c>), home shorthand (<c>~\...</c>) or UNC path without touching disk.
    /// </summary>
    public static DirectPathCandidate? TryParse(string? input, Func<string, string?>? getEnvironmentVariable = null)
    {
        if (string.IsNullOrWhiteSpace(input) || input.Length > MaxInputLength)
        {
            return null;
        }

        string text = StripMatchingQuotes(input.Trim());
        if (text.Length == 0)
        {
            return null;
        }

        // Reject URIs and raw Win32 device namespaces.
        if (text.Contains("://", StringComparison.Ordinal)
            || text.StartsWith("\\\\?\\", StringComparison.Ordinal)
            || text.StartsWith("\\\\.\\", StringComparison.Ordinal)
            || text.StartsWith("//?/", StringComparison.Ordinal)
            || text.StartsWith("//./", StringComparison.Ordinal))
        {
            return null;
        }

        var lookup = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        if (!TryExpandHome(text, lookup, out text))
        {
            return null;
        }
        if (!TryExpandEnvironmentVariables(text, lookup, out text))
        {
            return null;
        }

        text = StripMatchingQuotes(text.Trim());
        if (text.Length == 0)
        {
            return null;
        }

        bool isUnc = false;
        bool isDrive = false;

        if (text.StartsWith("\\\\", StringComparison.Ordinal) || text.StartsWith("//", StringComparison.Ordinal))
        {
            text = text.Replace('/', '\\');
            if (!IsValidUncSyntax(text))
            {
                return null;
            }
            isUnc = true;
        }
        else if (text.Length >= 2 && char.IsAsciiLetter(text[0]) && text[1] == ':'
            && (text.Length == 2 || text[2] is '\\' or '/'))
        {
            text = text.Replace('/', '\\');
            if (text.Length == 2)
            {
                text += "\\";
            }
            isDrive = true;
        }

        if (!isDrive && !isUnc)
        {
            return null;
        }

        if (HasInvalidPathChars(text, isDrive))
        {
            return null;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(text);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        fullPath = NormalizeTrailingSeparator(fullPath, isUnc);
        (string displayName, string parentDisplay) = DescribePath(fullPath, isUnc);
        return new DirectPathCandidate(fullPath, isUnc, displayName, parentDisplay);
    }

    /// <summary>
    /// Resolves a local drive path fast and enforces <see cref="ContentAccessPolicy"/> (exclusions,
    /// reparse points, hydration and user read permissions). Returns <see langword="null"/> for UNC
    /// paths so callers never block the UI thread on network I/O.
    /// </summary>
    public static DirectPathResolution? ResolveLocal(
        string? input,
        IEnumerable<string>? exclusions = null,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        var candidate = TryParse(input, getEnvironmentVariable);
        if (candidate is null || candidate.IsUnc)
        {
            return null;
        }
        return ResolveCandidate(candidate, exclusions);
    }

    /// <summary>
    /// Probes an already-parsed candidate on disk and validates it through
    /// <see cref="ContentAccessPolicy"/> without weakening any security barrier.
    /// Intended to be called off the UI thread (especially when <see cref="DirectPathCandidate.IsUnc"/> is true).
    /// </summary>
    public static DirectPathResolution? ResolveCandidate(DirectPathCandidate candidate, IEnumerable<string>? exclusions = null)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(candidate.FullPath);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or ArgumentException or NotSupportedException)
        {
            return new DirectPathResolution(
                candidate.FullPath,
                IsDirectory: false,
                candidate.IsUnc,
                candidate.DisplayName,
                candidate.ParentDisplay,
                Allowed: false,
                Reason: "denied_or_unavailable");
        }

        bool isDirectory = (attributes & FileAttributes.Directory) != 0;
        var policy = new ContentAccessPolicy([candidate.FullPath], exclusions);
        var decision = isDirectory
            ? policy.CheckDirectory(candidate.FullPath)
            : policy.Check(candidate.FullPath);

        return new DirectPathResolution(
            candidate.FullPath,
            isDirectory,
            candidate.IsUnc,
            candidate.DisplayName,
            candidate.ParentDisplay,
            decision.Allowed,
            decision.Reason);
    }

    /// <summary>Re-checks access to a direct path right before opening it.</summary>
    public static bool CanAccess(string fullPath, bool isDirectory, IEnumerable<string>? exclusions = null)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return false;
        }
        var policy = new ContentAccessPolicy([fullPath], exclusions);
        var decision = isDirectory ? policy.CheckDirectory(fullPath) : policy.Check(fullPath);
        return decision.Allowed;
    }

    /// <summary>
    /// Decides whether <c>Ctrl+C</c> should copy the selected file or folder as a Windows
    /// <c>FileDropList</c>. Preserves normal text copy whenever <c>QueryBox</c> has selected text.
    /// </summary>
    public static bool ShouldCopySelectedFile(
        bool queryHasFocus,
        int querySelectionLength,
        bool compact,
        string? selectedKind,
        string? selectedPath)
    {
        if (compact)
        {
            return false;
        }
        if (queryHasFocus && querySelectionLength > 0)
        {
            return false;
        }
        if (selectedKind is not (HitKinds.File or HitKinds.Folder))
        {
            return false;
        }
        if (string.IsNullOrWhiteSpace(selectedPath))
        {
            return false;
        }
        return Path.IsPathFullyQualified(selectedPath);
    }

    static string StripMatchingQuotes(string value)
    {
        while (value.Length >= 2
            && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
        {
            value = value[1..^1].Trim();
        }
        return value;
    }

    static bool TryExpandHome(string text, Func<string, string?> lookup, out string expanded)
    {
        expanded = text;
        if (text == "~" || text.StartsWith("~\\", StringComparison.Ordinal) || text.StartsWith("~/", StringComparison.Ordinal))
        {
            string? home = lookup("USERPROFILE");
            if (string.IsNullOrWhiteSpace(home))
            {
                home = lookup("HOME");
            }
            if (string.IsNullOrWhiteSpace(home))
            {
                return false;
            }
            expanded = text.Length == 1
                ? home
                : home.TrimEnd('\\', '/') + text[1..];
        }
        return true;
    }

    static bool TryExpandEnvironmentVariables(string text, Func<string, string?> lookup, out string expanded)
    {
        expanded = text;
        int firstPercent = text.IndexOf('%');
        if (firstPercent < 0)
        {
            return true;
        }

        var builder = new StringBuilder(text.Length + 32);
        int index = 0;
        while (index < text.Length)
        {
            int start = text.IndexOf('%', index);
            if (start < 0)
            {
                builder.Append(text, index, text.Length - index);
                break;
            }
            int end = text.IndexOf('%', start + 1);
            if (end < 0)
            {
                // Single literal '%' — not an environment variable reference.
                builder.Append(text, index, text.Length - index);
                break;
            }
            builder.Append(text, index, start - index);
            string name = text.Substring(start + 1, end - start - 1);
            if (name.Length == 0 || name.IndexOfAny(['\\', '/', ' ']) >= 0)
            {
                builder.Append(text, start, end - start + 1);
            }
            else
            {
                string? value = lookup(name);
                if (string.IsNullOrEmpty(value))
                {
                    return false;
                }
                builder.Append(value);
            }
            index = end + 1;
        }
        expanded = builder.ToString();
        return true;
    }

    static bool IsValidUncSyntax(string text)
    {
        if (text.Length < 5 || !text.StartsWith("\\\\", StringComparison.Ordinal) || text.StartsWith("\\\\\\", StringComparison.Ordinal))
        {
            return false;
        }
        string remainder = text[2..];
        int shareSep = remainder.IndexOf('\\');
        if (shareSep <= 0)
        {
            return false;
        }
        string server = remainder[..shareSep];
        if (string.IsNullOrWhiteSpace(server))
        {
            return false;
        }
        string afterServer = remainder[(shareSep + 1)..];
        int nextSep = afterServer.IndexOf('\\');
        string share = nextSep < 0 ? afterServer : afterServer[..nextSep];
        return !string.IsNullOrWhiteSpace(share);
    }

    static bool HasInvalidPathChars(string text, bool isDrive)
    {
        var invalidChars = Path.GetInvalidPathChars();
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c < 0x20 || Array.IndexOf(invalidChars, c) >= 0 || Array.IndexOf(InvalidExtraChars, c) >= 0)
            {
                return true;
            }
            if (c == ':' && !(isDrive && i == 1))
            {
                return true;
            }
        }
        return false;
    }

    static string NormalizeTrailingSeparator(string fullPath, bool isUnc)
    {
        string? root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root))
        {
            return fullPath;
        }
        if (fullPath.Length <= root.Length)
        {
            return isUnc ? fullPath.TrimEnd('\\') : fullPath;
        }
        return fullPath.TrimEnd('\\', '/');
    }

    static (string DisplayName, string ParentDisplay) DescribePath(string fullPath, bool isUnc)
    {
        if (!isUnc && fullPath.Length == 3 && fullPath[1] == ':' && fullPath[2] == '\\')
        {
            return (fullPath, "");
        }
        string name = Path.GetFileName(fullPath);
        string parent = Path.GetDirectoryName(fullPath) ?? "";
        if (string.IsNullOrEmpty(name))
        {
            return (fullPath, "");
        }
        return (name, parent);
    }
}
