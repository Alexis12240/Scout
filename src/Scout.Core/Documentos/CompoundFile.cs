using System.Buffers.Binary;
using System.Text;

namespace Scout.Core;

/// <summary>Reads the container of Office 97-2003 and of Outlook messages: a small file system inside a file.
/// Every length comes from the file, so all of them are checked; what does not add up is <see cref="InvalidDataException"/>.</summary>
internal sealed class CompoundFile : IDisposable
{
    internal const int MaxStreamBytes = 64 * 1024 * 1024;
    const uint EndOfChain = 0xFFFFFFFE, Free = 0xFFFFFFFF;
    const int MaxEntries = 65_536;

    readonly record struct Entry(string Name, byte Kind, uint Left, uint Right, uint Child, uint Start, long Size);

    readonly Stream file;
    readonly int sectorShift, miniShift;
    readonly long miniCutoff;
    readonly List<uint> fat = [];
    readonly uint[] miniFat;
    readonly byte[] miniStream;
    readonly Dictionary<string, Entry> streams = new(StringComparer.OrdinalIgnoreCase);

    internal IReadOnlyCollection<string> Names => streams.Keys;

    internal static bool Is(ReadOnlySpan<byte> start) => start.StartsWith((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]);

    internal CompoundFile(Stream file)
    {
        this.file = file;
        Span<byte> header = stackalloc byte[512];
        file.Position = 0;
        if (file.ReadAtLeast(header, 512, throwOnEndOfStream: false) < 512 || !Is(header)) throw Bad();
        sectorShift = U16(header, 30);
        miniShift = U16(header, 32);
        if (sectorShift is not (9 or 12) || miniShift is < 4 or > 9) throw Bad();
        miniCutoff = U32(header, 56);

        long sectors = file.Length >> sectorShift;
        uint fatSectors = U32(header, 44);
        if (fatSectors > sectors) throw Bad();
        var fatList = new List<uint>();
        for (int i = 0; i < 109 && fatList.Count < fatSectors; i++) fatList.Add(U32(header, 76 + i * 4));
        uint next = U32(header, 68);
        for (uint left = U32(header, 72); left > 0 && next < EndOfChain && fatList.Count < fatSectors; left--)
        {
            byte[] more = Sector(next);
            int count = more.Length / 4 - 1;
            for (int i = 0; i < count && fatList.Count < fatSectors; i++) fatList.Add(U32(more, i * 4));
            next = U32(more, count * 4);
        }
        foreach (uint at in fatList)
        {
            byte[] table = Sector(at);
            for (int i = 0; i < table.Length; i += 4) fat.Add(U32(table, i));
        }

        byte[] directory = Chain(U32(header, 48), MaxEntries * 128L);
        var entries = new Entry[directory.Length / 128];
        for (int i = 0; i < entries.Length; i++)
        {
            var raw = directory.AsSpan(i * 128, 128);
            int length = Math.Clamp(U16(raw, 64) - 2, 0, 62);
            // The files of 512-byte sectors only use the lower half of the size.
            long size = sectorShift == 9 ? U32(raw, 120) : BinaryPrimitives.ReadInt64LittleEndian(raw[120..]);
            entries[i] = new(Encoding.Unicode.GetString(raw[..length]), raw[66], U32(raw, 68), U32(raw, 72), U32(raw, 76), U32(raw, 116), size);
        }
        if (entries.Length == 0 || entries[0].Kind != 5) throw Bad();

        byte[] miniTable = U32(header, 64) > 0 ? Chain(U32(header, 60), file.Length) : [];
        miniFat = new uint[miniTable.Length / 4];
        for (int i = 0; i < miniFat.Length; i++) miniFat[i] = U32(miniTable, i * 4);
        miniStream = entries[0].Size > 0 && entries[0].Start < EndOfChain ? Chain(entries[0].Start, MaxStreamBytes) : [];

        var seen = new HashSet<uint> { 0 };
        var pending = new Stack<(uint Id, string Folder)>();
        pending.Push((entries[0].Child, ""));
        while (pending.TryPop(out var item))
        {
            if (item.Id >= entries.Length || !seen.Add(item.Id)) continue;
            var entry = entries[item.Id];
            pending.Push((entry.Left, item.Folder));
            pending.Push((entry.Right, item.Folder));
            if (entry.Kind == 1) pending.Push((entry.Child, item.Folder + entry.Name + "/"));
            else if (entry.Kind == 2) streams.TryAdd(item.Folder + entry.Name, entry);
        }
    }

    /// <summary>The whole stream, or null when the file does not have it.</summary>
    internal byte[]? Read(string name)
    {
        if (!streams.TryGetValue(name, out var entry)) return null;
        if (entry.Size is < 0 or > MaxStreamBytes) throw new DocumentLimitException();
        if (entry.Size == 0) return [];
        byte[] data = entry.Size < miniCutoff ? MiniChain(entry.Start, entry.Size) : Chain(entry.Start, entry.Size);
        if (data.Length < entry.Size) throw Bad();
        return data.Length == entry.Size ? data : data[..(int)entry.Size];
    }

    byte[] Sector(uint number)
    {
        int size = 1 << sectorShift;
        long at = ((long)number + 1) << sectorShift;
        if (number >= EndOfChain || at >= file.Length) throw Bad();
        // The last sector can be cut short.
        var data = new byte[size];
        file.Position = at;
        file.ReadAtLeast(data, size, throwOnEndOfStream: false);
        return data;
    }

    byte[] Chain(uint start, long limit)
    {
        var output = new MemoryStream();
        long steps = 0;
        for (uint at = start; at < EndOfChain && output.Length < limit; at = at < fat.Count ? fat[(int)at] : throw Bad())
        {
            if (++steps > fat.Count) throw Bad();
            output.Write(Sector(at));
        }
        return output.ToArray();
    }

    byte[] MiniChain(uint start, long limit)
    {
        var output = new MemoryStream();
        int size = 1 << miniShift, steps = 0;
        for (uint at = start; at < EndOfChain && output.Length < limit; at = miniFat[at])
        {
            long offset = (long)at << miniShift;
            if (at >= miniFat.Length || ++steps > miniFat.Length || offset >= miniStream.Length) throw Bad();
            output.Write(miniStream, (int)offset, (int)Math.Min(size, miniStream.Length - offset));
        }
        return output.ToArray();
    }

    static ushort U16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
    static uint U32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
    static InvalidDataException Bad() => new("Documento de Office antiguo inválido.");

    public void Dispose() => file.Dispose();
}

/// <summary>The document is well formed, but it asks for more than Scout reads.</summary>
internal sealed class DocumentLimitException() : Exception("office_entry_limit");

/// <summary>The document asks for a password.</summary>
internal sealed class DocumentLockedException() : Exception("document_encrypted");
