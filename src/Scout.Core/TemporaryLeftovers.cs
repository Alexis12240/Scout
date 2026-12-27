namespace Scout.Core;

/// <summary>
/// Clears the temporary folders a Scout that ended abruptly left behind. They hold pieces of
/// the user's files (page images, recognized text, audio) or a whole update package, and each
/// is deleted by the work that made it; a power cut, a forced close or an installed update
/// leaves it there for good. Only exact Scout names are touched, never a link, and only what
/// is older than a day and than this process.
/// </summary>
public static class TemporaryLeftovers
{
    public static readonly TimeSpan MinimumAge = TimeSpan.FromHours(24);
    // The installer and the uninstaller look after their own folders.
    static readonly string[] Folders =
    [
        "Scout-asr-", "Scout-media-", "Scout-native-media-", "Scout-heif-thumb-", "Scout-heif-preview-",
        "Scout-pdf-preview-", "Scout-pdf-text-", "Scout-pdf-ocr-", "Scout-pdf-geom-", "Scout-selection-ocr-", "Scout-Update-"
    ];
    const string HeifPicture = "Scout-ocr-heif-";

    /// <summary>True for the exact names Scout gives: a known beginning and 32 hexadecimal digits.</summary>
    public static bool IsOwn(string name, bool folder)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!folder)
            return name.EndsWith(".png", StringComparison.Ordinal) && Matches(name.AsSpan(0, name.Length - 4), HeifPicture);
        foreach (string prefix in Folders)
            if (Matches(name, prefix)) return true;
        return false;
    }

    static bool Matches(ReadOnlySpan<char> name, string prefix)
        => name.Length == prefix.Length + 32 && name.StartsWith(prefix, StringComparison.Ordinal)
            && name[prefix.Length..].IndexOfAnyExceptInRange('0', 'f') < 0 && Guid.TryParseExact(name[prefix.Length..], "N", out _);

    /// <summary>Deletes what is left in <paramref name="temporary"/> and returns how many
    /// entries went. What is in use or protected stays for another day.</summary>
    public static int Sweep(string temporary, DateTime processStartedUtc, DateTime nowUtc, CancellationToken token = default)
    {
        DateTime before = nowUtc - MinimumAge;
        if (processStartedUtc < before) before = processStartedUtc;
        int removed = 0;
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        FileSystemInfo[] found;
        try { found = new DirectoryInfo(temporary).EnumerateFileSystemInfos("Scout-*", options).ToArray(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return 0; }
        foreach (var entry in found)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (!IsOwn(entry.Name, entry is DirectoryInfo) || entry.CreationTimeUtc >= before || entry.LastWriteTimeUtc >= before) continue;
                if (entry is DirectoryInfo folder)
                {
                    // Work of another Scout that is still writing inside.
                    if (folder.EnumerateFiles("*", options).Any(file => file.LastWriteTimeUtc >= before)) continue;
                    folder.Delete(recursive: true);
                }
                else entry.Delete();
                removed++;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        return removed;
    }
}
