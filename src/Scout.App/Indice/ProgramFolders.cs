using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;

public partial class MainWindow
{
    static readonly TimeSpan ProgramFoldersInterval = TimeSpan.FromMinutes(10);
    int readingProgramFolders;
    (string Database, int Files, DateTime ReadUtc) programFoldersRead;

    /// <summary>Tells the folders of programs from the person's with the names already saved, off the interface. It is
    /// read again only when files were added or removed since, and not more than once every few minutes.</summary>
    void ReadProgramFolders()
    {
        if (exiting || !indexReady) return;
        var opened = store;
        int files = indexCount;
        bool same = programFoldersRead.Database == opened.DatabasePath;
        if (same && (programFoldersRead.Files == files || DateTime.UtcNow - programFoldersRead.ReadUtc < ProgramFoldersInterval)) return;
        if (Interlocked.CompareExchange(ref readingProgramFolders, 1, 0) != 0) return;
        programFoldersRead = (opened.DatabasePath, files, DateTime.UtcNow);
        string[] roots = settings.Roots.ToArray();
        Task.Run(() =>
        {
            try { FileUse.ProgramFolderMap = opened.ReadProgramFolders(roots, ntfsAccessLifetime.Token); }
            catch (OperationCanceledException) { }
            finally { Volatile.Write(ref readingProgramFolders, 0); }
        }).Observe("program-folders");
    }
}
