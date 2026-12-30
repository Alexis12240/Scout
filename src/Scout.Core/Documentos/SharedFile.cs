namespace Scout.Core;

/// <summary>Reads files that another program has open for writing. Word, Excel and the editors of PDF keep theirs that way.</summary>
public static class SharedFile
{
    public static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public static byte[] ReadAllBytes(string path)
    {
        using var file = Open(path);
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    public static System.IO.Compression.ZipArchive OpenZip(string path)
    {
        var file = Open(path);
        try { return new(file, System.IO.Compression.ZipArchiveMode.Read); }
        catch { file.Dispose(); throw; }
    }
}
