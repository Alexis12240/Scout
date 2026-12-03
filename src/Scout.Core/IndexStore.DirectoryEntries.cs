using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Scout.Core;

public sealed partial class IndexStore
{
    readonly record struct DiscoveredDirectoryEntry(
        string Path,
        FileAttributes Attributes,
        long LastWriteTimeUtcTicks,
        long Bytes);

    const int FindExInfoBasic = 1;
    const int FindExSearchNameMatch = 0;
    const int FindFirstExLargeFetch = 2;
    const int ErrorFileNotFound = 2;
    const int ErrorPathNotFound = 3;
    const int ErrorAccessDenied = 5;
    const int ErrorNoMoreFiles = 18;
    const long FileTimeEpochTicks = 504_911_232_000_000_000L;
    static readonly IntPtr InvalidFindHandle = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Win32FindDataW
    {
        public uint FileAttributes;
        public uint CreationTimeLow;
        public uint CreationTimeHigh;
        public uint LastAccessTimeLow;
        public uint LastAccessTimeHigh;
        public uint LastWriteTimeLow;
        public uint LastWriteTimeHigh;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint Reserved0;
        public uint Reserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string FileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
        public string AlternateFileName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    static extern IntPtr FindFirstFileExW(
        string lpFileName,
        int fInfoLevelId,
        out Win32FindDataW lpFindFileData,
        int fSearchOp,
        IntPtr lpSearchFilter,
        int dwAdditionalFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool FindNextFileW(IntPtr hFindFile, out Win32FindDataW lpFindFileData);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool FindClose(IntPtr hFindFile);

    static string BuildWin32SearchPattern(string directory)
    {
        string baseDir = directory;
        if (baseDir.Length >= 248 && !baseDir.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            baseDir = baseDir.StartsWith(@"\\", StringComparison.Ordinal)
                ? @"\\?\UNC\" + baseDir[2..]
                : @"\\?\" + baseDir;
        }
        return baseDir.EndsWith(Path.DirectorySeparatorChar) || baseDir.EndsWith(Path.AltDirectorySeparatorChar)
            ? baseDir + "*"
            : baseDir + Path.DirectorySeparatorChar + "*";
    }

    static Exception CreateWin32DirectoryException(int errorCode, string directory)
    {
        if (errorCode == ErrorAccessDenied)
        {
            return new UnauthorizedAccessException($"Access to the path '{directory}' is denied.");
        }
        return new Win32Exception(errorCode);
    }

    // Collects all immediate entries of one directory in a single Win32 FindFirstFileExW
    // pass (FindExInfoBasic + FIND_FIRST_EX_LARGE_FETCH), avoiding per-file FileInfo and
    // GetAttributes syscalls while keeping completeness failure reporting exact.
    static List<DiscoveredDirectoryEntry> EnumerateCatalogEntriesBatch(
        string directory,
        CancellationToken token,
        Action<Exception> failed)
    {
        var results = new List<DiscoveredDirectoryEntry>();
        if (!OperatingSystem.IsWindows())
        {
            IEnumerator<string> entries;
            try { entries = Directory.EnumerateFileSystemEntries(directory).GetEnumerator(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { failed(error); return results; }
            using (entries)
            while (true)
            {
                token.ThrowIfCancellationRequested();
                bool more;
                string? path = null;
                try { more = entries.MoveNext(); if (more) path = entries.Current; }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { failed(error); return results; }
                if (!more) break;
                try
                {
                    var info = new FileInfo(path!);
                    var attrs = File.GetAttributes(path!);
                    long ticks = (attrs & FileAttributes.Directory) != 0 ? 0 : info.LastWriteTimeUtc.Ticks;
                    long bytes = (attrs & FileAttributes.Directory) != 0 ? 0 : info.Length;
                    results.Add(new DiscoveredDirectoryEntry(path!, attrs, ticks, bytes));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // Skip transient entry error identically to per-entry handling.
                }
            }
            return results;
        }

        string pattern = BuildWin32SearchPattern(directory);
        IntPtr handle = FindFirstFileExW(
            pattern,
            FindExInfoBasic,
            out var data,
            FindExSearchNameMatch,
            IntPtr.Zero,
            FindFirstExLargeFetch);

        if (handle == InvalidFindHandle)
        {
            int err = Marshal.GetLastWin32Error();
            if (err != ErrorFileNotFound && err != ErrorNoMoreFiles)
            {
                var ex = CreateWin32DirectoryException(err, directory);
                if (ex is UnauthorizedAccessException || err == ErrorPathNotFound)
                {
                    failed(ex);
                }
                else
                {
                    failed(new IOException(ex.Message, ex));
                }
            }
            return results;
        }

        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                string name = data.FileName;
                if (name is not ("." or ".."))
                {
                    var attrs = (FileAttributes)data.FileAttributes;
                    long ticks = 0;
                    long bytes = 0;
                    if ((attrs & FileAttributes.Directory) == 0)
                    {
                        long fileTime = ((long)data.LastWriteTimeHigh << 32) | data.LastWriteTimeLow;
                        ticks = (ulong)fileTime <= (ulong)(DateTime.MaxValue.Ticks - FileTimeEpochTicks)
                            ? fileTime + FileTimeEpochTicks
                            : DateTime.MaxValue.Ticks;
                        bytes = ((long)data.FileSizeHigh << 32) | data.FileSizeLow;
                    }
                    results.Add(new DiscoveredDirectoryEntry(Path.Combine(directory, name), attrs, ticks, bytes));
                }

                if (!FindNextFileW(handle, out data))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != ErrorNoMoreFiles)
                    {
                        var ex = CreateWin32DirectoryException(err, directory);
                        failed(ex is UnauthorizedAccessException ? ex : new IOException(ex.Message, ex));
                    }
                    break;
                }
            }
        }
        finally
        {
            FindClose(handle);
        }

        return results;
    }

    // Lazy enumeration keeps each discovery turn independent of directory size.
    // A failure during MoveNext still invalidates completeness, preventing pruning.
    static IEnumerable<string> EnumerateCatalogEntries(string directory,CancellationToken token,Action<Exception> failed)
    {
        IEnumerator<string> entries;
        try{entries=Directory.EnumerateFileSystemEntries(directory).GetEnumerator();}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){failed(error);yield break;}
        using(entries)
        while(true)
        {
            token.ThrowIfCancellationRequested();bool more;string? path=null;
            try{more=entries.MoveNext();if(more)path=entries.Current;}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){failed(error);yield break;}
            if(!more)yield break;
            yield return path!;
        }
    }
}
