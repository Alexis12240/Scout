using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Scout.Core;

public sealed record DuplicateGroup(
    string ContentHash,
    long FileBytes,
    StorageCleanupCandidate Keeper,
    IReadOnlyList<StorageCleanupCandidate> RedundantCopies)
{
    public long ReclaimableBytes => FileBytes * RedundantCopies.Count;
}

public sealed record DuplicateScanReport(
    IReadOnlyList<DuplicateGroup> Groups,
    int FilesScanned,
    int SizeBucketsHashed,
    int FullHashesComputed,
    int HardLinksSkipped,
    int SkippedInaccessible,
    bool Limited,
    double ElapsedMs)
{
    public long TotalReclaimableBytes => Groups.Sum(g => g.ReclaimableBytes);
    public int TotalRedundantFiles => Groups.Sum(g => g.RedundantCopies.Count);
}

public enum StorageUnifyOutcome { Unified, AlreadyUnified, DifferentVolume, ChangedBeforeAction, PolicyRejected, Failed }

public sealed record StorageUnifyResult(
    string KeeperPath,
    string RedundantPath,
    StorageUnifyOutcome Outcome,
    long ReclaimedBytes,
    string? Error = null);

public enum StorageClutterKind { StaleTemporary, StaleLogOrDump, StaleArchiveOrInstaller, StaleBuildCache, ExtractedArchive, EmptyDirectory }

public sealed record StorageClutterItem(
    StorageClutterKind Kind,
    string Path,
    long Bytes,
    DateTime LastWriteUtc,
    bool IsDirectory);

public sealed record StorageClutterReport(
    IReadOnlyList<StorageClutterItem> Items,
    int DirectoriesScanned,
    int Skipped,
    bool Limited,
    double ElapsedMs)
{
    public long TotalReclaimableBytes => Items.Sum(i => i.Bytes);
}

/// <summary>
/// Safe, zero-hardcoding duplicate file detector and NTFS hard-link unifier.
/// Uses a 3-stage streaming cascade (size -> head+tail 16 KiB SHA-256 -> full SHA-256),
/// skips files already sharing physical identity (hard links), and validates every candidate
/// through <see cref="StorageCleanupPolicy"/> so Scout data, models, databases, executables,
/// and reparse points are never eligible.
/// </summary>
public static partial class StorageDuplicateAnalyzer
{
    public const long DefaultMinFileBytes = 64 * 1024; // 64 KiB
    const int PartialSampleBytes = 16 * 1024;          // 16 KiB head + 16 KiB tail
    const int MaxFilesDefault = 200_000;

    [GeneratedRegex(@"(?:\s*-\s*(?:copia|copy)(?:\s*\(\d+\))?|\s*\(\d+\))$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CopySuffixRegex();

    public static DuplicateScanReport Scan(
        IReadOnlyList<string> roots,
        StorageCleanupPolicy policy,
        long minFileBytes = DefaultMinFileBytes,
        int maxFiles = MaxFilesDefault,
        TimeSpan? timeLimit = null,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(roots);
        ArgumentNullException.ThrowIfNull(policy);
        if (minFileBytes < 1) throw new ArgumentOutOfRangeException(nameof(minFileBytes));
        if (maxFiles < 1) throw new ArgumentOutOfRangeException(nameof(maxFiles));

        var watch = Stopwatch.StartNew();
        var limit = timeLimit ?? TimeSpan.FromSeconds(25);
        var bySize = new Dictionary<long, List<StorageCleanupCandidate>>();
        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenIdentities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        int scanned = 0, hardLinksSkipped = 0, skipped = 0;
        bool limited = false;

        var queue = new Queue<string>();
        foreach (string rawRoot in roots.Where(p => !string.IsNullOrWhiteSpace(p) && Directory.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string full = Path.GetFullPath(rawRoot);
            if (!HasReparseAncestor(full)) queue.Enqueue(full);
            else skipped++;
        }

        // Stage 1: collect policy-approved candidates grouped by exact byte length.
        while (queue.Count > 0 && !limited)
        {
            token.ThrowIfCancellationRequested();
            if (watch.Elapsed >= limit) { limited = true; break; }

            string dir = queue.Dequeue();
            if (!seenDirs.Add(dir)) continue;

            try
            {
                if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) { skipped++; continue; }
                foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    if (scanned >= maxFiles || watch.Elapsed >= limit) { limited = true; break; }

                    if ((entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0
                        || entry.Name.StartsWith('.')
                        || entry.Name.StartsWith("Scout", StringComparison.OrdinalIgnoreCase))
                    {
                        skipped++;
                        continue;
                    }

                    if ((entry.Attributes & FileAttributes.Directory) != 0)
                    {
                        queue.Enqueue(entry.FullName);
                        continue;
                    }

                    if (entry is FileInfo fi && fi.Length < minFileBytes) continue;
                    scanned++;

                    var candidate = policy.Capture(entry.FullName);
                    if (candidate is null || candidate.Bytes < minFileBytes) { skipped++; continue; }

                    // Already hard-linked to the same physical file: shares disk blocks, not wasted space.
                    if (!seenIdentities.Add(candidate.Identity))
                    {
                        hardLinksSkipped++;
                        continue;
                    }

                    if (!bySize.TryGetValue(candidate.Bytes, out var bucket))
                        bySize[candidate.Bytes] = bucket = new List<StorageCleanupCandidate>(2);
                    bucket.Add(candidate);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped++;
            }
        }

        // Stage 2 & 3: partial head+tail SHA-256 -> full SHA-256 verification.
        var groups = new List<DuplicateGroup>();
        int sizeBucketsHashed = 0, fullHashes = 0;

        foreach (var (size, bucket) in bySize.OrderByDescending(kv => kv.Key * (kv.Value.Count - 1)))
        {
            if (bucket.Count < 2) continue;
            token.ThrowIfCancellationRequested();
            if (watch.Elapsed >= limit) { limited = true; break; }
            sizeBucketsHashed++;

            var byPartial = new Dictionary<string, List<StorageCleanupCandidate>>(StringComparer.Ordinal);
            foreach (var candidate in bucket)
            {
                token.ThrowIfCancellationRequested();
                string? partial = TryHashPartial(candidate.Path, size);
                if (partial is null) { skipped++; continue; }
                if (!byPartial.TryGetValue(partial, out var pList))
                    byPartial[partial] = pList = new List<StorageCleanupCandidate>(2);
                pList.Add(candidate);
            }

            foreach (var pList in byPartial.Values)
            {
                if (pList.Count < 2) continue;
                var byFull = new Dictionary<string, List<StorageCleanupCandidate>>(StringComparer.Ordinal);
                foreach (var candidate in pList)
                {
                    token.ThrowIfCancellationRequested();
                    if (watch.Elapsed >= limit) { limited = true; break; }
                    string? fullHash = TryHashFull(candidate.Path, token);
                    if (fullHash is null) { skipped++; continue; }
                    fullHashes++;
                    if (!byFull.TryGetValue(fullHash, out var fList))
                        byFull[fullHash] = fList = new List<StorageCleanupCandidate>(2);
                    fList.Add(candidate);
                }

                foreach (var (hash, exactCopies) in byFull)
                {
                    if (exactCopies.Count < 2) continue;
                    var ordered = OrderCanonicalFirst(exactCopies);
                    groups.Add(new DuplicateGroup(hash, size, ordered[0], ordered.Skip(1).ToArray()));
                }
            }
        }

        groups.Sort((a, b) => b.ReclaimableBytes.CompareTo(a.ReclaimableBytes));
        return new DuplicateScanReport(groups, scanned, sizeBucketsHashed, fullHashes, hardLinksSkipped, skipped, limited, watch.Elapsed.TotalMilliseconds);
    }

    /// <summary>
    /// Unifies a verified redundant copy onto <paramref name="keeper"/> using an NTFS hard link
    /// (same volume only). Both paths remain valid and readable, while duplicate disk blocks are freed.
    /// Uses atomic staging + rollback if hard-link creation fails.
    /// </summary>
    public static StorageUnifyResult UnifyWithHardLink(
        StorageCleanupCandidate keeper,
        StorageCleanupCandidate redundant,
        StorageCleanupPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(keeper);
        ArgumentNullException.ThrowIfNull(redundant);
        ArgumentNullException.ThrowIfNull(policy);

        if (!OperatingSystem.IsWindows())
            return new(keeper.Path, redundant.Path, StorageUnifyOutcome.Failed, 0, "NTFS hard links require Windows.");

        if (keeper.Path.Equals(redundant.Path, StringComparison.OrdinalIgnoreCase))
            return new(keeper.Path, redundant.Path, StorageUnifyOutcome.AlreadyUnified, 0);

        if (!policy.Unchanged(keeper) || !policy.Unchanged(redundant))
            return new(keeper.Path, redundant.Path, StorageUnifyOutcome.ChangedBeforeAction, 0, "File changed or rejected since review.");

        if (string.Equals(keeper.Identity, redundant.Identity, StringComparison.OrdinalIgnoreCase))
            return new(keeper.Path, redundant.Path, StorageUnifyOutcome.AlreadyUnified, 0);

        string? keeperRoot = Path.GetPathRoot(keeper.Path);
        string? redundantRoot = Path.GetPathRoot(redundant.Path);
        if (!string.Equals(keeperRoot, redundantRoot, StringComparison.OrdinalIgnoreCase))
            return new(keeper.Path, redundant.Path, StorageUnifyOutcome.DifferentVolume, 0, "Hard links require the same NTFS volume.");

        // Re-verify bit-for-bit equality right before replacing the redundant copy.
        string? keeperHash = TryHashFull(keeper.Path, CancellationToken.None);
        string? redundantHash = TryHashFull(redundant.Path, CancellationToken.None);
        if (keeperHash is null || redundantHash is null || !string.Equals(keeperHash, redundantHash, StringComparison.Ordinal))
            return new(keeper.Path, redundant.Path, StorageUnifyOutcome.ChangedBeforeAction, 0, "Content hash mismatch on revalidation.");

        string backupPath = redundant.Path + ".scout-unify-" + Guid.NewGuid().ToString("N")[..8] + ".bak";
        try
        {
            File.Move(redundant.Path, backupPath);
            if (!CreateHardLinkW(redundant.Path, keeper.Path, IntPtr.Zero))
            {
                int err = Marshal.GetLastWin32Error();
                try { File.Move(backupPath, redundant.Path); } catch { }
                return new(keeper.Path, redundant.Path, StorageUnifyOutcome.Failed, 0, $"CreateHardLinkW failed ({err}).");
            }

            try { File.Delete(backupPath); } catch { }
            return new(keeper.Path, redundant.Path, StorageUnifyOutcome.Unified, redundant.Bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (File.Exists(backupPath) && !File.Exists(redundant.Path))
            {
                try { File.Move(backupPath, redundant.Path); } catch { }
            }
            return new(keeper.Path, redundant.Path, StorageUnifyOutcome.Failed, 0, ex.Message);
        }
    }

    internal static List<StorageCleanupCandidate> OrderCanonicalFirst(List<StorageCleanupCandidate> copies)
    {
        return copies
            .OrderBy(c => CopyPenalty(c.Path))
            .ThenBy(c => c.Path.Length)
            .ThenBy(c => c.Stamp)
            .ThenBy(c => c.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    static int CopyPenalty(string path)
    {
        int score = 0;
        string name = Path.GetFileNameWithoutExtension(path);
        if (CopySuffixRegex().IsMatch(name) || name.StartsWith("Copy of ", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Copia de ", StringComparison.OrdinalIgnoreCase))
            score += 4;
        string norm = path.Replace('/', '\\');
        if (norm.Contains("\\Temp\\", StringComparison.OrdinalIgnoreCase)) score += 3;
        if (norm.Contains("\\Downloads\\", StringComparison.OrdinalIgnoreCase)) score += 2;
        return score;
    }

    static bool HasReparseAncestor(string path)
    {
        try
        {
            for (string? cur = path; cur is not null; cur = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(cur)))
                if ((File.GetAttributes(cur) & FileAttributes.ReparsePoint) != 0) return true;
            return false;
        }
        catch { return true; }
    }

    static string? TryHashPartial(string path, long size)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, PartialSampleBytes);
            // Sample head + middle + tail into a single contiguous buffer and pre-filter with
            // SIMD XXH3-128 (46 GB/s native / identical managed fallback). Stage 3 still verifies
            // full-file SHA-256 before reporting or hard-link unifying.
            byte[] buf = new byte[PartialSampleBytes * 3];
            int total = ReadFully(stream, buf.AsSpan(0, PartialSampleBytes));
            if (size > PartialSampleBytes * 2)
            {
                long midOffset = Math.Max(total, (size - PartialSampleBytes) / 2);
                stream.Seek(midOffset, SeekOrigin.Begin);
                total += ReadFully(stream, buf.AsSpan(total, PartialSampleBytes));
            }
            if (size > PartialSampleBytes)
            {
                long tailOffset = Math.Max(PartialSampleBytes, size - PartialSampleBytes);
                stream.Seek(tailOffset, SeekOrigin.Begin);
                total += ReadFully(stream, buf.AsSpan(total, PartialSampleBytes));
            }
            Span<byte> digest = stackalloc byte[16];
            NativeHashing.ComputeXxHash128(buf.AsSpan(0, total), digest);
            return Convert.ToHexString(digest);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    static int ReadFully(Stream stream, Span<byte> buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = stream.Read(buffer[total..]);
            if (n == 0) break;
            total += n;
        }
        return total;
    }

    static string? TryHashFull(string path, CancellationToken token)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buf = new byte[65536];
            int read;
            while ((read = stream.Read(buf, 0, buf.Length)) > 0)
            {
                token.ThrowIfCancellationRequested();
                sha.AppendData(buf, 0, read);
            }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    static int ReadFully(Stream stream, byte[] buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = stream.Read(buffer, total, buffer.Length - total);
            if (n == 0) break;
            total += n;
        }
        return total;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);
}

/// <summary>
/// Dynamically scans caller-supplied roots for safe-to-review clutter (stale logs/dumps/temps,
/// old archives/installers in Downloads, empty directories, and stale build caches) with zero
/// hardcoded user paths and strict reparse-point / Scout protection.
/// </summary>
public static class StorageClutterAnalyzer
{
    static readonly HashSet<string> LogAndTempExtensions = new(StringComparer.OrdinalIgnoreCase)
    { ".tmp", ".temp", ".bak", ".old", ".dmp", ".mdmp", ".log", ".etl" };

    static readonly HashSet<string> InstallerAndArchiveExtensions = new(StringComparer.OrdinalIgnoreCase)
    { ".msi", ".msix", ".iso", ".zip", ".7z", ".rar", ".cab" };

    static readonly HashSet<string> BuildCacheDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    { "node_modules", "__pycache__", ".pytest_cache", "TestResults" };

    static readonly HashSet<string> ArchiveExtensions = new(StringComparer.OrdinalIgnoreCase)
    { ".zip", ".7z", ".rar" };

    const FileAttributes CloudPlaceholderMask =
        FileAttributes.Offline
        | (FileAttributes)0x00040000 // FILE_ATTRIBUTE_RECALL_ON_OPEN
        | (FileAttributes)0x00400000; // FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS

    public static bool IsCloudOnlyPlaceholder(FileAttributes attributes) =>
        (attributes & CloudPlaceholderMask) != 0;

    static bool IsProjectBuildOutput(string parentDir, string dirName)
    {
        if (BuildCacheDirectoryNames.Contains(dirName)) return true;
        if (dirName.Equals("bin", StringComparison.OrdinalIgnoreCase) || dirName.Equals("obj", StringComparison.OrdinalIgnoreCase))
            return HasAnyPattern(parentDir, "*.csproj", "*.fsproj", "*.vbproj", "*.sln", "*.slnx");
        if (dirName.Equals("target", StringComparison.OrdinalIgnoreCase))
            return File.Exists(Path.Combine(parentDir, "Cargo.toml")) || File.Exists(Path.Combine(parentDir, "pom.xml"));
        if (dirName.Equals("artifacts", StringComparison.OrdinalIgnoreCase) || dirName.Equals(".evaluation", StringComparison.OrdinalIgnoreCase))
            return Directory.Exists(Path.Combine(parentDir, ".git"))
                || File.Exists(Path.Combine(parentDir, ".git"))
                || HasAnyPattern(parentDir, "*.csproj", "*.sln", "*.slnx");
        return false;
    }

    static bool HasAnyPattern(string dir, params string[] patterns)
    {
        try
        {
            foreach (string pattern in patterns)
                if (Directory.EnumerateFiles(dir, pattern, SearchOption.TopDirectoryOnly).Any())
                    return true;
        }
        catch { }
        return false;
    }

    static string StripCopySuffix(string baseName)
    {
        string trimmed = baseName.Trim();
        int open = trimmed.LastIndexOf(" (", StringComparison.Ordinal);
        if (open > 0 && trimmed.EndsWith(')'))
        {
            string inner = trimmed[(open + 2)..^1];
            if (inner.Length is > 0 and <= 4 && inner.All(char.IsDigit))
                return trimmed[..open].TrimEnd();
        }
        return trimmed;
    }

    static bool HasExtractedSiblingFolder(string parentDir, FileInfo archiveFile, CancellationToken token)
    {
        string baseName = StripCopySuffix(Path.GetFileNameWithoutExtension(archiveFile.Name));
        if (string.IsNullOrWhiteSpace(baseName)) return false;
        string siblingPath = Path.Combine(parentDir, baseName);
        try
        {
            if (!Directory.Exists(siblingPath)) return false;
            var attrs = File.GetAttributes(siblingPath);
            if ((attrs & FileAttributes.ReparsePoint) != 0 || IsCloudOnlyPlaceholder(attrs)) return false;
            long siblingBytes = MeasureDirectoryBounded(siblingPath, 5_000, token);
            return siblingBytes > 0 && siblingBytes >= archiveFile.Length / 2;
        }
        catch
        {
            return false;
        }
    }

    public static StorageClutterReport Scan(
        IReadOnlyList<string> roots,
        DateTime nowUtc,
        long minLogBytes = 1024 * 1024,
        int staleTempDays = 7,
        int staleDownloadDays = 30,
        int staleCacheDays = 30,
        int maxEntries = 100_000,
        TimeSpan? timeLimit = null,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(roots);
        var watch = Stopwatch.StartNew();
        var limit = timeLimit ?? TimeSpan.FromSeconds(15);
        var items = new List<StorageClutterItem>();
        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int dirsScanned = 0, skipped = 0, visited = 0;
        bool limited = false;

        DateTime tempCutoff = nowUtc.AddDays(-Math.Max(1, staleTempDays));
        DateTime downloadCutoff = nowUtc.AddDays(-Math.Max(1, staleDownloadDays));
        DateTime cacheCutoff = nowUtc.AddDays(-Math.Max(1, staleCacheDays));

        var queue = new Queue<string>();
        foreach (string r in roots.Where(p => !string.IsNullOrWhiteSpace(p) && Directory.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase))
            queue.Enqueue(Path.GetFullPath(r));

        while (queue.Count > 0 && !limited)
        {
            token.ThrowIfCancellationRequested();
            if (watch.Elapsed >= limit || visited >= maxEntries) { limited = true; break; }

            string dir = queue.Dequeue();
            if (!seenDirs.Add(dir)) continue;

            try
            {
                var dirInfo = new DirectoryInfo(dir);
                if ((dirInfo.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0
                    || dirInfo.Name.StartsWith("Scout", StringComparison.OrdinalIgnoreCase))
                {
                    skipped++;
                    continue;
                }

                dirsScanned++;
                bool inDownloads = dir.Replace('/', '\\').Contains("\\Downloads", StringComparison.OrdinalIgnoreCase);
                int childCount = 0;

                foreach (var entry in dirInfo.EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    if (++visited >= maxEntries || watch.Elapsed >= limit) { limited = true; break; }
                    childCount++;

                    if ((entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0
                        || IsCloudOnlyPlaceholder(entry.Attributes)
                        || entry.Name.StartsWith("Scout", StringComparison.OrdinalIgnoreCase))
                    {
                        skipped++;
                        continue;
                    }

                    if ((entry.Attributes & FileAttributes.Directory) != 0)
                    {
                        if (IsProjectBuildOutput(dir, entry.Name) && entry.LastWriteTimeUtc <= cacheCutoff)
                        {
                            long cacheBytes = MeasureDirectoryBounded(entry.FullName, 10_000, token);
                            if (cacheBytes > 0)
                                items.Add(new StorageClutterItem(StorageClutterKind.StaleBuildCache, entry.FullName, cacheBytes, entry.LastWriteTimeUtc, IsDirectory: true));
                            continue;
                        }
                        if (!entry.Name.StartsWith('.'))
                            queue.Enqueue(entry.FullName);
                        continue;
                    }

                    if (entry is not FileInfo fi) continue;
                    string ext = fi.Extension;
                    if (LogAndTempExtensions.Contains(ext) && fi.Length >= minLogBytes && fi.LastWriteTimeUtc <= tempCutoff)
                    {
                        var kind = ext.Equals(".log", StringComparison.OrdinalIgnoreCase) || ext.Equals(".dmp", StringComparison.OrdinalIgnoreCase) || ext.Equals(".mdmp", StringComparison.OrdinalIgnoreCase)
                            ? StorageClutterKind.StaleLogOrDump
                            : StorageClutterKind.StaleTemporary;
                        items.Add(new StorageClutterItem(kind, fi.FullName, fi.Length, fi.LastWriteTimeUtc, IsDirectory: false));
                    }
                    else if (ArchiveExtensions.Contains(ext) && fi.Length >= minLogBytes && HasExtractedSiblingFolder(dir, fi, token))
                    {
                        items.Add(new StorageClutterItem(StorageClutterKind.ExtractedArchive, fi.FullName, fi.Length, fi.LastWriteTimeUtc, IsDirectory: false));
                    }
                    else if (inDownloads && InstallerAndArchiveExtensions.Contains(ext) && fi.Length >= minLogBytes && fi.LastWriteTimeUtc <= downloadCutoff)
                    {
                        items.Add(new StorageClutterItem(StorageClutterKind.StaleArchiveOrInstaller, fi.FullName, fi.Length, fi.LastWriteTimeUtc, IsDirectory: false));
                    }
                }

                if (childCount == 0 && !roots.Any(r => Path.GetFullPath(r).Equals(dir, StringComparison.OrdinalIgnoreCase)))
                {
                    items.Add(new StorageClutterItem(StorageClutterKind.EmptyDirectory, dir, 0, dirInfo.LastWriteTimeUtc, IsDirectory: true));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped++;
            }
        }

        items.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
        return new StorageClutterReport(items, dirsScanned, skipped, limited, watch.Elapsed.TotalMilliseconds);
    }

    static long MeasureDirectoryBounded(string path, int maxEntries, CancellationToken token)
    {
        long total = 0;
        int seen = 0;
        var q = new Queue<string>();
        q.Enqueue(path);
        while (q.Count > 0 && seen < maxEntries)
        {
            token.ThrowIfCancellationRequested();
            string d = q.Dequeue();
            try
            {
                if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue;
                foreach (var e in new DirectoryInfo(d).EnumerateFileSystemInfos())
                {
                    if (++seen >= maxEntries) break;
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0 || IsCloudOnlyPlaceholder(e.Attributes)) continue;
                    if ((e.Attributes & FileAttributes.Directory) != 0) q.Enqueue(e.FullName);
                    else if (e is FileInfo fi) total += fi.Length;
                }
            }
            catch { }
        }
        return total;
    }
}
