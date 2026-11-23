using Microsoft.Data.Sqlite;
using Scout.Core;

/// <summary>A database Scout creates must be born with auto_vacuum=INCREMENTAL, or it can
/// never return freed pages without the one-time conversion (before this, only the work
/// graph, embedding cache and job store were).</summary>
static class FreshStorageChecks
{
    public static async Task Run(string directory)
    {
        string fresh = Path.Combine(directory, "fresh-stores"); Directory.CreateDirectory(fresh);
        string P(string name) => Path.Combine(fresh, name);
        _ = new IndexStore(P("index.sqlite"));
        await using (new ChangeJournal(P("changes.sqlite"))) { }
        _ = new PdfPageTextStore(P("pdf-pages.sqlite"));
        _ = new MultimodalStore(P("multimodal.sqlite"));
        _ = new TranscriptStore(P("transcripts.sqlite"));
        _ = new SemanticStore(P("semantic-native.sqlite"));
        _ = new QueryAffinityStore(P("query-preferences.sqlite"));
        _ = new ResumableFileHashStore(P("content-hashes.sqlite"));
        using (new SemanticJobStore(P("semantic-jobs.sqlite"))) { }
        _ = new DurableWorkGraph(P("graph.sqlite"));
        SqliteConnection.ClearAllPools();
        var legacy = Directory.GetFiles(fresh, "*.sqlite").Where(SqliteStorageConversion.Pending).Select(Path.GetFileName).ToArray();
        if (legacy.Length != 0) throw new Exception("Fresh databases created without incremental auto-vacuum: " + string.Join(", ", legacy));
        Console.WriteLine("PASS every database Scout creates is born with incremental auto-vacuum");
    }
}
