using Scout.Core;

/// <summary>The NTFS change journal read as the standard user these checks run as: no
/// broker, no service, no elevation. Windows withholds every file name from such a
/// reader; the source must restore them from the file system and the catalog so the pump
/// places each change as it does with the elevated broker.</summary>
static class UnprivilegedJournalChecks
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    static extern bool CreateHardLinkW(string link, string existing, IntPtr security);
    sealed class Names : INtfsCatalogNames
    {
        public readonly Dictionary<ulong, string> Files = [];
        public readonly List<string> FolderList = [];
        public string? PathOf(string volumeSerial, ulong file) => Files.GetValueOrDefault(file);
        public IReadOnlyList<string> Folders(string parent, int limit) =>
            FolderList.Where(f => string.Equals(Path.GetDirectoryName(f), parent, StringComparison.OrdinalIgnoreCase)).Take(limit).ToArray();
    }

    public static void Run(string folder, Action<bool, string> check)
    {
        if (!OperatingSystem.IsWindows()) return;
        string root = Path.Combine(folder, "unprivileged-journal");
        Directory.CreateDirectory(root);
        var names = new Names();
        using var journal = UnprivilegedNtfsJournal.TryOpen(root, names, out string reason);
        check(journal is not null && reason == "NTFS journal (standard user)",
            "the NTFS change journal opens without administrator rights (" + reason + ")");
        if (journal is null) return;

        var state = journal.Query();
        List<NtfsRecord> ReadFrom(ref long position)
        {
            var records = new List<NtfsRecord>();
            for (int pages = 0; pages < 4096; pages++)
            {
                var page = journal.Read(position, state.Id);
                records.AddRange(page.Records);
                if ((long)page.Next == position) break;
                position = (long)page.Next;
            }
            return records;
        }
        long position = state.Next;

        string a = Path.Combine(root, "a.txt"), b = Path.Combine(root, "b.txt"), gone = Path.Combine(root, "gone"), c = Path.Combine(gone, "c.txt");
        File.WriteAllText(a, "a"); File.Move(a, b);
        Directory.CreateDirectory(gone); File.WriteAllText(c, "c");
        var created = ReadFrom(ref position);
        check(created.Any(r => r.Name == "b.txt") && created.Any(r => r.Name == "c.txt") && created.Any(r => r.Name == "gone" && (r.Attributes & FileAttributes.Directory) != 0),
            "records of existing files and folders carry the names Windows withholds from a standard user");
        check(created.Where(r => r.Name is "b.txt" or "c.txt").All(r => journal.Resolve(r.File) is { } path && path.StartsWith(root, StringComparison.OrdinalIgnoreCase)),
            "file ids resolve to their paths without elevation");

        // The same file under two names: a change made through one changes both.
        string twin = Path.Combine(root, "twin.txt");
        if (CreateHardLinkW(twin, b, IntPtr.Zero))
        {
            ulong shared = created.First(r => r.Name == "b.txt").File;
            check(journal.Links(shared).Order(StringComparer.OrdinalIgnoreCase).SequenceEqual(new[] { b, twin }.Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase),
                "every name of a file is known without elevation");
            ReadFrom(ref position);
        }

        // The catalog knows the deleted file by its id, and the deleted folder by its path.
        ulong cId = created.First(r => r.Name == "c.txt").File;
        names.Files[cId] = c; names.FolderList.Add(gone);
        File.Delete(c); Directory.Delete(gone);
        var deleted = ReadFrom(ref position);
        check(deleted.Any(r => r.File == cId && r.Name == "c.txt" && (r.Reason & 0x200) != 0),
            "a deleted file is named from its cataloged path");
        check(deleted.Any(r => (r.Attributes & FileAttributes.Directory) != 0 && r.Name == "gone" && (r.Reason & 0x200) != 0),
            "a deleted folder is named from the cataloged folder that no longer exists");
        check(journal.Query().Next >= position, "reading the journal leaves it unchanged");
    }

    /// <summary>The real journal, showing only the records of some files.</summary>
    sealed class Only(INtfsChangeSource inner, HashSet<ulong> files) : INtfsChangeSource
    {
        public int Shown;
        public string Key => inner.Key;
        public NtfsJournalState Query() => inner.Query();
        public NtfsPage Read(long start, ulong journal)
        {
            var page = inner.Read(start, journal);
            var mine = page.Records.Where(r => files.Contains(r.File)).ToArray();
            Shown += mine.Length;
            return page with { Records = mine };
        }
        public string? Resolve(ulong id) => inner.Resolve(id);
        public IReadOnlyList<string> Links(ulong id) => inner.Links(id);
        public bool Inaccessible(ulong id) => inner.Inaccessible(id);
        public void Dispose() { }
    }
    sealed class Clock : TimeProvider
    {
        long stamp = 1000;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => stamp;
        public void Advance(int seconds) => stamp += seconds * 1000L;
    }

    /// <summary>What the system does all day in its own folders: a file written where this user
    /// cannot look.</summary>
    public static async Task ClosedFolders(string folder, Action<bool, string> check)
    {
        if (!OperatingSystem.IsWindows()) return;
        string place = Path.Combine(folder, "closed-folders"), root = Path.Combine(place, "Documents"), shut = Path.Combine(place, "System"), deep = Path.Combine(shut, "Deep");
        Directory.CreateDirectory(root); Directory.CreateDirectory(deep);
        using var journal = UnprivilegedNtfsJournal.TryOpen(root, null, out _);
        if (journal is null) return;
        string path = Path.Combine(deep, "log.bin");
        File.WriteAllText(path, "log");
        ulong file = NtfsVolume.DirectoryId(path)!.Value, parent = NtfsVolume.DirectoryId(deep)!.Value;
        string user = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
        var only = new Only(journal, [file]);
        var clock = new Clock();
        await using var changes = new ChangeJournal(Path.Combine(folder, "closed-folders.sqlite"));
        await changes.CommitNtfsAsync(null, new(only.Key, journal.Query().Id.ToString("X16"), journal.Query().Next), [], [root]);
        await changes.ConfirmAsync(await changes.SnapshotAsync(), [root]);
        var pump = new NtfsChangePump(_ => (only, "fixture"), clock);
        using (var writer = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        {
            Icacls(shut, "/deny", $"*{user}:(OI)(CI)(F)");
            try
            {
                check(journal.Resolve(parent) is null && journal.Inaccessible(parent) && journal.Resolve(file) is null,
                    "a folder this user cannot open is told apart from one that is gone");
                for (int i = 0; i < 3; i++)
                {
                    writer.Write(new byte[4096]); writer.Flush(true);
                    clock.Advance(6); await pump.PollAsync([root], changes);
                }
            }
            finally { Icacls(shut, "/remove:d", "*" + user); }
        }
        check(only.Shown > 0 && pump.UnresolvedSamples.Count == 0 && (await changes.SnapshotAsync()).Gaps.Count == 0,
            $"what is written in a folder this user cannot open asks for no sweep ({only.Shown} records, {pump.UnresolvedSamples.Count} unplaced)");
    }

    static void Icacls(string path, params string[] arguments)
    {
        var start = new System.Diagnostics.ProcessStartInfo("icacls.exe") { UseShellExecute = false, RedirectStandardOutput = true };
        start.ArgumentList.Add(path);
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var process = System.Diagnostics.Process.Start(start)!;
        process.StandardOutput.ReadToEnd(); process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException("icacls " + process.ExitCode);
    }
}
