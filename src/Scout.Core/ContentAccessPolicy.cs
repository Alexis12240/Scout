using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Scout.Core;

public sealed record ContentAccessDecision(bool Allowed,string Reason);

// Single-user local policy. A cache scope or hash never grants access to a path.
public sealed class ContentAccessPolicy
{
    const int MaxCachedAncestors = 4096;
    const long AncestorCacheTtlMs = 1000;
    static readonly char[] DirectorySeparators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];

    readonly string[] roots, exclusions;
    readonly ConcurrentDictionary<string, long> safeAncestors = new(StringComparer.OrdinalIgnoreCase);

    public ContentAccessPolicy(IEnumerable<string> roots, IEnumerable<string>? exclusions = null)
    {
        this.roots = roots.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        this.exclusions = (exclusions ?? []).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static bool IsWithin(string path, string root)
        => path.Equals(root, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    public bool IsAllowed(string path) => Check(path).Allowed;
    public ContentAccessDecision Check(string path) => Check(path, out _);
    public ContentAccessDecision CheckDirectory(string path) => CheckEntry(path, true, out _);

    // Query eligibility can compare identity on the same authorized handle.
    internal ContentAccessDecision Check(string path, out FileIdentity? observed)
        => CheckEntry(path, false, out observed);

    ContentAccessDecision? CheckStrictAncestors(string path)
    {
        string? volumeRoot = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(volumeRoot) || path.Length <= volumeRoot.Length)
        {
            return null;
        }
        string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (trimmed.Length <= volumeRoot.Length)
        {
            return null;
        }
        int leafSeparator = trimmed.LastIndexOfAny(DirectorySeparators);
        if (leafSeparator < volumeRoot.Length)
        {
            return null;
        }

        long now = Environment.TickCount64;
        string immediateParent = trimmed[..leafSeparator];
        if (safeAncestors.TryGetValue(immediateParent, out long cachedTick) && (ulong)(now - cachedTick) < AncestorCacheTtlMs)
        {
            return null;
        }

        // Verify every uncached/expired strict ancestor top-down; never cache failures.
        int index = volumeRoot.Length;
        while (index <= leafSeparator)
        {
            int nextSeparator = trimmed.IndexOfAny(DirectorySeparators, index);
            if (nextSeparator < 0 || nextSeparator > leafSeparator)
            {
                break;
            }
            if (nextSeparator > index)
            {
                string ancestor = trimmed[..nextSeparator];
                if (!safeAncestors.TryGetValue(ancestor, out long ancestorTick) || (ulong)(now - ancestorTick) >= AncestorCacheTtlMs)
                {
                    var attributes = File.GetAttributes(ancestor);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        return new(false, "reparse_point");
                    }
                    if ((attributes & (FileAttributes.Offline | (FileAttributes)0x400000 | (FileAttributes)0x40000)) != 0)
                    {
                        return new(false, "not_hydrated");
                    }
                    if (safeAncestors.Count >= MaxCachedAncestors)
                    {
                        safeAncestors.Clear();
                    }
                    safeAncestors[ancestor] = now;
                }
            }
            index = nextSeparator + 1;
        }
        return null;
    }

    // Each check opens a handle on the entry; diagnostics and checks count them.
    static long entryChecks;
    internal static long EntryChecks => Interlocked.Read(ref entryChecks);
    ContentAccessDecision CheckEntry(string path, bool directory, out FileIdentity? observed)
    {
        Interlocked.Increment(ref entryChecks);
        observed = null;
        try
        {
            path = Path.GetFullPath(path);
            if (!roots.Any(r => IsWithin(path, r)))
            {
                return new(false, "outside_roots");
            }
            if (exclusions.Any(r => IsWithin(path, r)))
            {
                return new(false, "excluded");
            }
            if (CheckStrictAncestors(path) is { } ancestorFailure)
            {
                return ancestorFailure;
            }

            // Always verify leaf attributes and open the target handle live; FinalPath
            // still catches any ancestor junction introduced within the short TTL.
            var leafAttributes = File.GetAttributes(path);
            if ((leafAttributes & FileAttributes.ReparsePoint) != 0)
            {
                return new(false, "reparse_point");
            }
            if ((leafAttributes & (FileAttributes.Offline | (FileAttributes)0x400000 | (FileAttributes)0x40000)) != 0)
            {
                return new(false, "not_hydrated");
            }
            if (((leafAttributes & FileAttributes.Directory) != 0) != directory)
            {
                return new(false, directory ? "not_directory" : "not_file");
            }

            if (OperatingSystem.IsWindows())
            {
                // Open for attributes and the security descriptor only, never for data:
                // a data open is what antivirus scans on every cold file (~6 ms each),
                // which made checking a library after a suspend take minutes. Read
                // permission is then proven from the descriptor against this user's token.
                using var handle = CreateFileW(path, FileReadAttributes | ReadControl, 7, IntPtr.Zero, 3, directory ? 0x02300000u : 0x00300000u, IntPtr.Zero);
                if (handle.IsInvalid || !ReadPermission.Granted(handle))
                {
                    return new(false, "denied_or_unavailable");
                }
                var resolved = FinalPath(handle);
                if (resolved is null)
                {
                    return new(false, "unresolved_handle");
                }
                if (resolved.StartsWith("\\\\?\\UNC\\", StringComparison.OrdinalIgnoreCase))
                {
                    resolved = "\\\\" + resolved[8..];
                }
                else if (resolved.StartsWith("\\\\?\\", StringComparison.Ordinal))
                {
                    resolved = resolved[4..];
                }
                if (!resolved.Equals(path, StringComparison.OrdinalIgnoreCase))
                {
                    return new(false, "path_changed");
                }
                observed = FileIdentity.Read(handle);
                if (observed is null)
                {
                    return new(false, "unresolved_identity");
                }
            }
            else
            {
                if (directory)
                {
                    using var entries = Directory.EnumerateFileSystemEntries(path).GetEnumerator();
                    entries.MoveNext();
                }
                else
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                }
            }
            return new(true, "allowed");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new(false, "denied_or_unavailable");
        }
    }
    const uint FileReadAttributes = 0x80, ReadControl = 0x00020000;
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFileW(string path,uint access,uint sharing,IntPtr security,uint disposition,uint flags,IntPtr template);
    // Final path of an opened handle, or null when it cannot be resolved within
    // FinalPathLimit characters. This is the decision the previous single call
    // with a 32768-character buffer made, without allocating that 64 KB buffer
    // on every access check: typical paths fit the stack buffer; a longer one is
    // retried with a buffer of the size the API reports (terminator included).
    const int FinalPathLimit=32768;
    static string? FinalPath(SafeFileHandle handle)
    {
        Span<char> small=stackalloc char[512];
        uint length=GetFinalPathNameByHandleW(handle,ref MemoryMarshal.GetReference(small),(uint)small.Length,0);
        if(length==0)return null;
        if(length<small.Length)return new string(small[..(int)length]);
        while(true)
        {
            // length is now the required size including the terminator.
            if(length>FinalPathLimit)return null;
            var rented=System.Buffers.ArrayPool<char>.Shared.Rent((int)length);
            try
            {
                uint capacity=(uint)Math.Min(rented.Length,FinalPathLimit);
                uint written=GetFinalPathNameByHandleW(handle,ref rented[0],capacity,0);
                if(written==0)return null;
                if(written<capacity)return new string(rented,0,(int)written);
                // The path grew between the calls (or the limit was reached).
                if(capacity>=FinalPathLimit)return null;
                length=written;
            }
            finally{System.Buffers.ArrayPool<char>.Shared.Return(rented);}
        }
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle,ref char path,uint length,uint flags);
}
