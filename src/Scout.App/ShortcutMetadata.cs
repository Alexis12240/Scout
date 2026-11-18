using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;

namespace Scout;

/// <summary>Parsed shortcut target, icon location, and shell-link metadata flags.</summary>
internal record ShortcutInfo(
    string Target,
    string Icon,
    int Index,
    bool HasDarwinId = false,
    bool HasAppUserModelId = false,
    bool HasIdListOnly = false);

internal static class ShortcutMetadata
{
    sealed record CachedShortcut(ShortcutInfo Info, long FileLength, long LastWriteTicks);

    static readonly ConcurrentDictionary<string, CachedShortcut> cache = new(StringComparer.OrdinalIgnoreCase);
    static readonly byte[] ShellLinkClsid = [0x01, 0x14, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46];
    static readonly Guid AppUserModelFormatId = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");

    internal static void Invalidate(string path) => cache.TryRemove(path, out _);

    internal static ShortcutInfo? Cached(string path) => cache.TryGetValue(path, out var entry) ? entry.Info : null;

    internal static void Clear() => cache.Clear();

    /// <summary>Returns the cached resolved target path, falling back to the shortcut path itself for special links without a disk target.</summary>
    internal static string CachedTarget(string path)
    {
        if (cache.TryGetValue(path, out var entry) && !string.IsNullOrWhiteSpace(entry.Info.Target))
        {
            return entry.Info.Target;
        }
        return path;
    }

    /// <summary>Reads and caches shortcut metadata, automatically refreshing when a .lnk file's length or timestamp changes on disk.</summary>
    internal static ShortcutInfo Read(string path)
    {
        if (!Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            return new(path, path, 0);
        }
        TryReadStamp(path, out long length, out long ticks);
        if (cache.TryGetValue(path, out var cached) && cached.FileLength == length && cached.LastWriteTicks == ticks)
        {
            return cached.Info;
        }
        var resolved = Resolve(path);
        cache[path] = new(resolved, length, ticks);
        return resolved;
    }

    internal static Task<ShortcutInfo> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(new ShortcutInfo(path, path, 0));
        }
        return Task.Run(() => Read(path), cancellationToken);
    }

    /// <summary>Splits an icon location string of the form "path,index", expanding environment variables.</summary>
    internal static (string Path, int Index) ParseIconLocation(string? raw, int defaultIndex)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return ("", defaultIndex);
        }
        string trimmed = raw.Trim();
        int index = defaultIndex;
        int comma = trimmed.LastIndexOf(',');
        if (comma >= 0 && int.TryParse(trimmed[(comma + 1)..].Trim(), out int parsedIndex))
        {
            index = parsedIndex;
            trimmed = trimmed[..comma];
        }
        string expanded = Environment.ExpandEnvironmentVariables(trimmed.Trim().Trim('"'));
        return (expanded, index);
    }

    static ShortcutInfo Resolve(string path)
    {
        if (!Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            return new(path, path, 0);
        }
        if (TryReadBinary(path, out var parsed))
        {
            return parsed;
        }
        if (!OperatingSystem.IsWindows())
        {
            return new(path, path, 0);
        }
        object? shell = null;
        object? link = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!);
            dynamic automation = shell!;
            link = automation.CreateShortcut(path);
            dynamic shortcut = link;
            string rawTarget = shortcut.TargetPath ?? "";
            string target = LauncherSelection.NormalizeExecutablePath(rawTarget) ?? "";
            string location = shortcut.IconLocation ?? "";
            var (iconPath, index) = ParseIconLocation(location, 0);
            string resolvedIcon = SafeLocalFileExists(iconPath) ? iconPath : (target.Length > 0 ? target : iconPath);
            return new(target, resolvedIcon, index, HasIdListOnly: target.Length == 0);
        }
        catch
        {
            return new(path, path, 0);
        }
        finally
        {
            if (link is not null && Marshal.IsComObject(link))
            {
                Marshal.ReleaseComObject(link);
            }
            if (shell is not null && Marshal.IsComObject(shell))
            {
                Marshal.ReleaseComObject(shell);
            }
        }
    }

    /// <summary>
    /// Parses standard [MS-SHLLINK] shortcuts directly in managed code to avoid COM
    /// activation on the discovery pool while still reporting dead local targets.
    /// </summary>
    internal static bool TryReadBinary(string path, out ShortcutInfo info)
    {
        info = default!;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length < 76 || stream.Length > 262144)
            {
                return false;
            }
            var data = new byte[(int)stream.Length];
            stream.ReadExactly(data);
            ReadOnlySpan<byte> span = data;
            if (BinaryPrimitives.ReadUInt32LittleEndian(span) != 0x4C)
            {
                return false;
            }
            if (!span.Slice(4, 16).SequenceEqual(ShellLinkClsid))
            {
                return false;
            }
            uint flags = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(20, 4));
            int iconIndex = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(56, 4));
            int pos = 76;
            bool hasIdList = false;
            if ((flags & 0x01) != 0)
            {
                if (pos + 2 > span.Length)
                {
                    return false;
                }
                ushort idListSize = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(pos, 2));
                pos += 2;
                if (pos + idListSize > span.Length)
                {
                    return false;
                }
                hasIdList = idListSize > 0;
                pos += idListSize;
            }
            string? linkInfoTarget = null;
            if ((flags & 0x02) != 0)
            {
                if (pos + 28 > span.Length)
                {
                    return false;
                }
                uint linkInfoSize = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(pos, 4));
                uint headerSize = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(pos + 4, 4));
                uint linkInfoFlags = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(pos + 8, 4));
                if (linkInfoSize < 28 || headerSize < 28 || headerSize > linkInfoSize || pos + linkInfoSize > span.Length)
                {
                    return false;
                }
                ReadOnlySpan<byte> block = span.Slice(pos, (int)linkInfoSize);
                linkInfoTarget = ReadLinkInfoTarget(block, headerSize, linkInfoFlags);
                pos += (int)linkInfoSize;
            }
            bool unicode = (flags & 0x80) != 0;
            string relativePath = "";
            string workingDir = "";
            string iconLocation = "";
            foreach (uint mask in new uint[] { 0x04, 0x08, 0x10, 0x20, 0x40 })
            {
                if ((flags & mask) == 0)
                {
                    continue;
                }
                if (pos + 2 > span.Length)
                {
                    return false;
                }
                int charCount = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(pos, 2));
                int byteCount = charCount * (unicode ? 2 : 1);
                pos += 2;
                if (pos + byteCount > span.Length)
                {
                    return false;
                }
                if (mask is 0x08 or 0x10 or 0x40)
                {
                    string value = unicode
                        ? Encoding.Unicode.GetString(span.Slice(pos, byteCount))
                        : Encoding.Default.GetString(span.Slice(pos, byteCount));
                    if (mask == 0x08)
                    {
                        relativePath = value;
                    }
                    else if (mask == 0x10)
                    {
                        workingDir = value;
                    }
                    else
                    {
                        iconLocation = value;
                    }
                }
                pos += byteCount;
            }
            string? envTarget = null;
            string? envIcon = null;
            bool hasDarwin = (flags & 0x1000) != 0;
            bool hasAppUserModelId = false;
            while (pos + 4 <= span.Length)
            {
                uint blockSize = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(pos, 4));
                if (blockSize < 4 || pos + blockSize > span.Length)
                {
                    break;
                }
                if (blockSize >= 8)
                {
                    uint signature = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(pos + 4, 4));
                    ReadOnlySpan<byte> extra = span.Slice(pos, (int)blockSize);
                    if (signature == 0xA0000001u && blockSize >= 788)
                    {
                        envTarget = ReadEnvironmentBlockString(extra);
                    }
                    else if (signature == 0xA0000007u && blockSize >= 788)
                    {
                        envIcon = ReadEnvironmentBlockString(extra);
                    }
                    else if (signature == 0xA0000006u && blockSize >= 788)
                    {
                        hasDarwin = true;
                    }
                    else if (signature == 0xA0000009u)
                    {
                        hasAppUserModelId |= HasAppUserModelProperty(extra[8..]);
                    }
                }
                pos += (int)blockSize;
            }
            string? shortcutDir = Path.GetDirectoryName(path);
            string? relativeTarget = ResolveRelativeCandidate(relativePath, shortcutDir);
            string resolvedTarget = PickTargetCandidate(envTarget, linkInfoTarget, relativeTarget);
            if (resolvedTarget.Length == 0 && !hasDarwin && !hasAppUserModelId)
            {
                return false;
            }
            var (parsedIcon, parsedIndex) = ParseIconLocation(iconLocation, iconIndex);
            string resolvedIconPath = ResolveRelativeCandidate(parsedIcon, shortcutDir, workingDir) ?? parsedIcon;
            var (parsedEnvIcon, _) = ParseIconLocation(envIcon, parsedIndex);
            string resolvedEnvIcon = ResolveRelativeCandidate(parsedEnvIcon, shortcutDir, workingDir) ?? parsedEnvIcon;
            string finalIcon = PickIconCandidate(resolvedEnvIcon, resolvedIconPath, resolvedTarget);
            info = new(
                resolvedTarget,
                finalIcon,
                parsedIndex,
                HasDarwinId: hasDarwin,
                HasAppUserModelId: hasAppUserModelId,
                HasIdListOnly: hasIdList && resolvedTarget.Length == 0);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OverflowException or ArgumentException)
        {
            return false;
        }
    }

    static string? ReadLinkInfoTarget(ReadOnlySpan<byte> block, uint headerSize, uint linkInfoFlags)
    {
        if ((linkInfoFlags & 0x01) != 0)
        {
            string basePath = "";
            string suffix = "";
            if (headerSize >= 0x24)
            {
                int baseUni = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(block.Slice(0x1C, 4)));
                int suffixUni = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(block.Slice(0x20, 4)));
                if (baseUni > 0 && baseUni < block.Length)
                {
                    basePath = ReadNullTerminatedUnicode(block[baseUni..]);
                }
                if (suffixUni > 0 && suffixUni < block.Length)
                {
                    suffix = ReadNullTerminatedUnicode(block[suffixUni..]);
                }
            }
            if (basePath.Length == 0)
            {
                int baseAnsi = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(block.Slice(0x10, 4)));
                int suffixAnsi = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(block.Slice(0x18, 4)));
                if (baseAnsi > 0 && baseAnsi < block.Length)
                {
                    basePath = ReadNullTerminatedAnsi(block[baseAnsi..]);
                }
                if (suffix.Length == 0 && suffixAnsi > 0 && suffixAnsi < block.Length)
                {
                    suffix = ReadNullTerminatedAnsi(block[suffixAnsi..]);
                }
            }
            if (basePath.Length > 0)
            {
                return suffix.Length == 0 ? basePath : Path.Combine(basePath, suffix);
            }
        }
        if ((linkInfoFlags & 0x02) != 0)
        {
            int netOff = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(block.Slice(0x14, 4)));
            if (netOff > 0 && netOff + 20 <= block.Length)
            {
                ReadOnlySpan<byte> netBlock = block[netOff..];
                uint netSize = BinaryPrimitives.ReadUInt32LittleEndian(netBlock[..4]);
                if (netSize >= 20 && netSize <= netBlock.Length)
                {
                    ReadOnlySpan<byte> net = netBlock[..(int)netSize];
                    int nameOff = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(net.Slice(0x08, 4)));
                    string netName = "";
                    if (nameOff > 0x14 && net.Length >= 0x18)
                    {
                        int nameUni = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(net.Slice(0x14, 4)));
                        if (nameUni > 0 && nameUni < net.Length)
                        {
                            netName = ReadNullTerminatedUnicode(net[nameUni..]);
                        }
                    }
                    if (netName.Length == 0 && nameOff > 0 && nameOff < net.Length)
                    {
                        netName = ReadNullTerminatedAnsi(net[nameOff..]);
                    }
                    string suffix = "";
                    if (headerSize >= 0x24)
                    {
                        int suffixUni = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(block.Slice(0x20, 4)));
                        if (suffixUni > 0 && suffixUni < block.Length)
                        {
                            suffix = ReadNullTerminatedUnicode(block[suffixUni..]);
                        }
                    }
                    if (suffix.Length == 0)
                    {
                        int suffixAnsi = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(block.Slice(0x18, 4)));
                        if (suffixAnsi > 0 && suffixAnsi < block.Length)
                        {
                            suffix = ReadNullTerminatedAnsi(block[suffixAnsi..]);
                        }
                    }
                    if (netName.Length > 0)
                    {
                        return suffix.Length == 0 ? netName : Path.Combine(netName, suffix);
                    }
                }
            }
        }
        return null;
    }

    static string? ReadEnvironmentBlockString(ReadOnlySpan<byte> extra)
    {
        string unicodeValue = ReadNullTerminatedUnicode(extra.Slice(268, 520));
        if (!string.IsNullOrWhiteSpace(unicodeValue))
        {
            return Environment.ExpandEnvironmentVariables(unicodeValue);
        }
        string ansiValue = ReadNullTerminatedAnsi(extra.Slice(8, 260));
        return string.IsNullOrWhiteSpace(ansiValue) ? null : Environment.ExpandEnvironmentVariables(ansiValue);
    }

    static bool HasAppUserModelProperty(ReadOnlySpan<byte> store)
    {
        int offset = 0;
        while (offset + 4 <= store.Length)
        {
            uint storageSize = BinaryPrimitives.ReadUInt32LittleEndian(store[offset..]);
            if (storageSize < 24 || offset + storageSize > store.Length)
            {
                break;
            }
            uint version = BinaryPrimitives.ReadUInt32LittleEndian(store.Slice(offset + 4, 4));
            if (version == 0x53505331u)
            {
                var formatId = new Guid(store.Slice(offset + 8, 16));
                if (formatId == AppUserModelFormatId)
                {
                    int propOffset = offset + 24;
                    int storageEnd = offset + (int)storageSize;
                    while (propOffset + 4 <= storageEnd)
                    {
                        uint valueSize = BinaryPrimitives.ReadUInt32LittleEndian(store[propOffset..]);
                        if (valueSize < 9 || propOffset + valueSize > storageEnd)
                        {
                            break;
                        }
                        uint propertyId = BinaryPrimitives.ReadUInt32LittleEndian(store.Slice(propOffset + 4, 4));
                        if (propertyId == 5)
                        {
                            return true;
                        }
                        propOffset += (int)valueSize;
                    }
                }
            }
            offset += (int)storageSize;
        }
        return false;
    }

    static string? ResolveRelativeCandidate(string? raw, string? primaryBase, string? secondaryBase = null)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }
        string expanded = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
        if (string.IsNullOrWhiteSpace(expanded))
        {
            return null;
        }
        if (Path.IsPathFullyQualified(expanded) || expanded.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            return LauncherSelection.NormalizeExecutablePath(expanded) ?? expanded;
        }
        foreach (string? root in new[] { primaryBase, secondaryBase })
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }
            try
            {
                string combined = Path.GetFullPath(Path.Combine(root, expanded));
                if (SafeLocalPathExists(combined))
                {
                    return combined;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
            }
        }
        if (!string.IsNullOrWhiteSpace(primaryBase))
        {
            try
            {
                return Path.GetFullPath(Path.Combine(primaryBase, expanded));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
            }
        }
        return expanded;
    }

    static string PickTargetCandidate(string? envTarget, string? linkInfoTarget, string? relativeTarget)
    {
        string?[] orderedForExistence = [envTarget, linkInfoTarget, relativeTarget];
        foreach (string? candidate in orderedForExistence)
        {
            string? normalized = LauncherSelection.NormalizeExecutablePath(candidate);
            if (!string.IsNullOrWhiteSpace(normalized) && SafeLocalPathExists(normalized))
            {
                return normalized;
            }
        }
        string?[] orderedFallback = [linkInfoTarget, envTarget, relativeTarget];
        foreach (string? candidate in orderedFallback)
        {
            string? normalized = LauncherSelection.NormalizeExecutablePath(candidate);
            if (!string.IsNullOrWhiteSpace(normalized))
            {
                return normalized;
            }
        }
        return "";
    }

    static string PickIconCandidate(string? envIcon, string? iconPath, string resolvedTarget)
    {
        foreach (string? candidate in new[] { envIcon, iconPath })
        {
            if (!string.IsNullOrWhiteSpace(candidate) && SafeLocalFileExists(candidate))
            {
                return candidate;
            }
        }
        if (!string.IsNullOrWhiteSpace(resolvedTarget) && SafeLocalFileExists(resolvedTarget))
        {
            return resolvedTarget;
        }
        if (!string.IsNullOrWhiteSpace(envIcon))
        {
            return envIcon;
        }
        if (!string.IsNullOrWhiteSpace(iconPath))
        {
            return iconPath;
        }
        return resolvedTarget;
    }

    static bool SafeLocalPathExists(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || !Path.IsPathFullyQualified(path))
        {
            return false;
        }
        if (!LauncherSelection.IsReadyFixedLocalDrive(path))
        {
            return false;
        }
        return File.Exists(path) || Directory.Exists(path);
    }

    static bool SafeLocalFileExists(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || !Path.IsPathFullyQualified(path))
        {
            return false;
        }
        if (!LauncherSelection.IsReadyFixedLocalDrive(path))
        {
            return false;
        }
        return File.Exists(path);
    }

    static void TryReadStamp(string path, out long length, out long lastWriteTicks)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.Exists)
            {
                length = info.Length;
                lastWriteTicks = info.LastWriteTimeUtc.Ticks;
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
        length = -1;
        lastWriteTicks = -1;
    }

    static string ReadNullTerminatedUnicode(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.Length - (bytes.Length % 2);
        for (int i = 0; i + 1 < end; i += 2)
        {
            if (bytes[i] == 0 && bytes[i + 1] == 0)
            {
                return Encoding.Unicode.GetString(bytes[..i]);
            }
        }
        return Encoding.Unicode.GetString(bytes[..end]);
    }

    static string ReadNullTerminatedAnsi(ReadOnlySpan<byte> bytes)
    {
        int zero = bytes.IndexOf((byte)0);
        return Encoding.Default.GetString(zero >= 0 ? bytes[..zero] : bytes);
    }
}
