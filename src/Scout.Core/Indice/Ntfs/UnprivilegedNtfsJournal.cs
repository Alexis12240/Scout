using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Scout.Core;

/// <summary>What the catalog knows about names the journal no longer carries.</summary>
public interface INtfsCatalogNames
{
    /// <summary>The last cataloged path of a file by its NTFS id on the volume with this
    /// serial (FILE_ID_INFO, "X16"), or null.</summary>
    string? PathOf(string volumeSerial, ulong file);
    /// <summary>Cataloged folders directly inside <paramref name="parent"/>, at most
    /// <paramref name="limit"/>.</summary>
    IReadOnlyList<string> Folders(string parent, int limit);
}

/// <summary>
/// The NTFS change journal read as a standard user. FSCTL_READ_UNPRIVILEGED_USN_JOURNAL
/// on a handle to any folder of the volume returns every record without file names
/// (measured: the whole 354,777-record journal of C: in 0.53 s, no elevation), and
/// OpenFileById resolves the ids of existing files. Names are restored here so the pump
/// treats these records exactly as the elevated broker's:
/// <list type="bullet">
/// <item>an existing file or folder: the name of its current path;</item>
/// <item>a deleted or renamed file: the name of its cataloged path (the catalog keeps
/// every file's NTFS id);</item>
/// <item>a deleted or renamed folder (folders carry no id in the catalog): one record per
/// cataloged sibling folder that no longer exists, so its subtree is reconciled.</item>
/// </list>
/// A record nothing can name keeps an empty name; the pump then reconciles its folder.
/// Enumerating the MFT still needs the elevated broker; discovery then lists folders.
/// </summary>
public sealed class UnprivilegedNtfsJournal : INtfsChangeSource
{
    const uint QueryJournal = 0x000900F4, ReadUnprivileged = 0x000903AB;
    const int PageBytes = 64 * 1024, MissingFolderLimit = 64;
    readonly SafeFileHandle handle;
    readonly INtfsCatalogNames? names;
    readonly string serial;
    public string Key { get; }

    UnprivilegedNtfsJournal(SafeFileHandle handle, string key, string serial, INtfsCatalogNames? names)
    { this.handle = handle; Key = key; this.serial = serial; this.names = names; }

    public static UnprivilegedNtfsJournal? TryOpen(string root, INtfsCatalogNames? names, out string reason)
    {
        reason = "unprivileged-unavailable";
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            string full = Path.GetFullPath(root), drive = Path.GetPathRoot(full)!;
            if (drive.Length != 3 || drive[1] != ':' || !new DriveInfo(drive).DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase)) { reason = "non-NTFS/remote"; return null; }
            // Attribute access is enough for both control codes and OpenFileById.
            var opened = CreateFileW(full, 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
            if (opened.IsInvalid) { reason = "folder-access-" + Marshal.GetLastWin32Error(); opened.Dispose(); return null; }
            if (!GetFileInformationByHandleEx(opened, 18, out var id, 24)) { reason = "volume-id-" + Marshal.GetLastWin32Error(); opened.Dispose(); return null; }
            var journal = new UnprivilegedNtfsJournal(opened, drive.ToUpperInvariant(), id.Volume.ToString("X16"), names);
            try { journal.Query(); reason = "NTFS journal (standard user)"; return journal; }
            catch (Win32Exception error) { journal.Dispose(); reason = "journal-" + error.NativeErrorCode; return null; }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        { reason = "unprivileged-" + error.GetType().Name; return null; }
    }

    public NtfsJournalState Query()
    {
        var output = new byte[56];
        if (!DeviceIoControl(handle, QueryJournal, null, 0, output, output.Length, out int returned, IntPtr.Zero) || returned < 32)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        ulong id = BinaryPrimitives.ReadUInt64LittleEndian(output);
        long first = BinaryPrimitives.ReadInt64LittleEndian(output.AsSpan(8)), next = BinaryPrimitives.ReadInt64LittleEndian(output.AsSpan(16)), lowest = BinaryPrimitives.ReadInt64LittleEndian(output.AsSpan(24));
        if (first < 0 || next < first || lowest < 0) throw new InvalidDataException("Invalid NTFS journal boundaries.");
        return new(id, first, next, lowest);
    }

    public NtfsPage Read(long start, ulong journal)
    {
        // READ_USN_JOURNAL_DATA_V0; start must be a record boundary (as the pump's are).
        var input = new byte[40];
        BinaryPrimitives.WriteInt64LittleEndian(input, start);
        BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(8), 0xFFFFFFFF);
        BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(32), journal);
        var output = new byte[PageBytes];
        if (!DeviceIoControl(handle, ReadUnprivileged, input, input.Length, output, output.Length, out int returned, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        var page = Decode(output.AsSpan(0, returned));
        return page with { Records = Name(page.Records) };
    }

    /// <summary>Parses USN_RECORD_V2/V3 pages; names are kept when present (tests feed
    /// named pages) and range-tracking V4 records are skipped.</summary>
    public static NtfsPage Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 8) throw new InvalidDataException("Invalid NTFS page length.");
        var records = new List<NtfsRecord>();
        int offset = 8;
        while (offset < bytes.Length)
        {
            if (bytes.Length - offset < 8) throw new InvalidDataException("Truncated NTFS record.");
            int length = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]));
            ushort major = BinaryPrimitives.ReadUInt16LittleEndian(bytes[(offset + 4)..]);
            if (length < 8 || length % 8 != 0 || length > bytes.Length - offset) throw new InvalidDataException("Invalid NTFS record length.");
            var record = bytes.Slice(offset, length);
            if (major is 2 or 3)
            {
                bool v3 = major == 3;
                int fields = v3 ? 40 : 24, minimum = v3 ? 76 : 60;
                if (length < minimum) throw new InvalidDataException("Invalid NTFS record.");
                ulong file = BinaryPrimitives.ReadUInt64LittleEndian(record[8..]);
                ulong parent = BinaryPrimitives.ReadUInt64LittleEndian(record[(v3 ? 24 : 16)..]);
                long usn = BinaryPrimitives.ReadInt64LittleEndian(record[fields..]);
                uint reason = BinaryPrimitives.ReadUInt32LittleEndian(record[(fields + 16)..]);
                uint attributes = BinaryPrimitives.ReadUInt32LittleEndian(record[(fields + 28)..]);
                int nameBytes = BinaryPrimitives.ReadUInt16LittleEndian(record[(fields + 32)..]), nameOffset = BinaryPrimitives.ReadUInt16LittleEndian(record[(fields + 34)..]);
                if (nameBytes % 2 != 0 || nameBytes > 0 && (nameOffset < minimum || nameOffset + nameBytes > length)) throw new InvalidDataException("Invalid NTFS record name.");
                string name = nameBytes == 0 ? "" : System.Text.Encoding.Unicode.GetString(record.Slice(nameOffset, nameBytes));
                if (name == ".." || name.IndexOfAny(['\0', '\\', '/']) >= 0) throw new InvalidDataException("Invalid NTFS filename.");
                records.Add(new(file, parent, usn, reason, (FileAttributes)attributes, name));
            }
            offset += length;
        }
        return new(BinaryPrimitives.ReadUInt64LittleEndian(bytes), records);
    }

    IReadOnlyList<NtfsRecord> Name(IReadOnlyList<NtfsRecord> records)
    {
        var named = new List<NtfsRecord>(records.Count);
        var present = new Dictionary<ulong, string?>();
        string? Current(ulong id) { if (!present.TryGetValue(id, out var path)) present[id] = path = Resolve(id); return path; }
        foreach (var record in records)
        {
            if (record.Name.Length > 0) { named.Add(record); continue; }
            string? path = Current(record.File) ?? names?.PathOf(serial, record.File);
            if (path is not null && Path.GetFileName(path) is { Length: > 0 } name) { named.Add(record with { Name = name }); continue; }
            bool folder = (record.Attributes & FileAttributes.Directory) != 0;
            if (folder && names is not null && Current(record.Parent) is { } parent)
            {
                var gone = names.Folders(parent, MissingFolderLimit).Where(candidate => !Directory.Exists(candidate)).ToArray();
                if (gone.Length > 0) { foreach (var candidate in gone) named.Add(record with { Name = Path.GetFileName(candidate) }); continue; }
            }
            named.Add(record);
        }
        return named;
    }

    public string? Resolve(ulong id)
    {
        var descriptor = new FileIdDescriptor { Size = 24, Id = id };
        using var file = OpenFileById(handle, ref descriptor, 0x80, 7, IntPtr.Zero, 0x02200000);
        if (file.IsInvalid) return null;
        var buffer = new char[1024];
        int length = GetFinalPathNameByHandleW(file, buffer, buffer.Length, 0);
        if (length >= buffer.Length) { buffer = new char[Math.Min(length + 1, 32768)]; length = GetFinalPathNameByHandleW(file, buffer, buffer.Length, 0); }
        if (length <= 0 || length >= buffer.Length) return null;
        string final = new(buffer, 0, length);
        return final.StartsWith("\\\\?\\", StringComparison.Ordinal) && !final.StartsWith("\\\\?\\UNC\\", StringComparison.Ordinal) ? final[4..] : null;
    }

    public IReadOnlyList<string> Links(ulong id) => NtfsVolume.LinksOf(handle, id);

    public bool Inaccessible(ulong id)
    {
        var descriptor = new FileIdDescriptor { Size = 24, Id = id };
        using var file = OpenFileById(handle, ref descriptor, 0x80, 7, IntPtr.Zero, 0x02200000);
        return file.IsInvalid && Marshal.GetLastWin32Error() == 5;
    }

    public void Dispose() => handle.Dispose();

    [StructLayout(LayoutKind.Sequential)] struct FileIdDescriptor { public uint Size, Type; public ulong Id, High; }
    [StructLayout(LayoutKind.Sequential)] struct IdInfo { public ulong Volume, Low, High; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out IdInfo info, uint size);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[]? input, int inputLength, byte[] output, int outputLength, out int returned, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern SafeFileHandle OpenFileById(SafeFileHandle volume, ref FileIdDescriptor descriptor, uint access, uint share, IntPtr security, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern int GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] path, int length, uint flags);
}
