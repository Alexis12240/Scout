using Microsoft.Data.Sqlite;

namespace Scout.Core;

public sealed partial class IndexStore
{
    public async Task SeedAuthorizedMftAsync(IReadOnlyList<string> roots, CancellationToken token, IReadOnlyList<string>? selectedRoots = null)
    {
        var candidates = new List<string>(); var reports = new List<string>();
        var graph=new DurableWorkGraph(WorkGraphPath);string source="mft/"+Guid.NewGuid().ToString("N");
        foreach(string root in roots)
        {
            using var turn=await DomainWorkTurn.EnterAsync(graph,WorkDispatchRoute.Catalog,source,"catalog.mft",token,BackendWorkKind.Discovery).ConfigureAwait(false);
            var result=await Task.Run(()=>{var files=MftDiscovery.Seed(root,token,out var report,WorkGraphPath+".mft.sqlite");return(Files:files,Report:report);},token).ConfigureAwait(false);
            candidates.AddRange(result.Files);reports.Add(result.Report);
        }
        // Scoped MFT already enumerates descendants. Publish its file/folder
        // candidates without recursively scanning every directory again.
        if (candidates.Count > 0) await UpdateMetadataPathsAsync(candidates, selectedRoots ?? roots,false, token).ConfigureAwait(false);
        DiscoveryReport = string.Join("; ", reports);
    }

    public string? VerifiedContent(IndexedDocument document, string scope)
    {
        using var db = Open(); using var command = db.CreateCommand();
        command.CommandText = """
            SELECT c.id FROM files f JOIN catalog_location l ON l.path=f.path
            JOIN catalog_revision_content rc ON rc.revision_id=l.revision_id
            JOIN catalog_content c ON c.id=rc.content_id
            WHERE f.path=$path AND f.stamp=$stamp AND f.bytes=$bytes AND f.content_epoch=$epoch
              AND l.availability='available' AND c.security_scope=$scope LIMIT 1
            """;
        command.Parameters.AddWithValue("$path", document.Path); command.Parameters.AddWithValue("$stamp", document.Stamp);
        command.Parameters.AddWithValue("$bytes", document.Bytes); command.Parameters.AddWithValue("$epoch", document.RevisionEpoch);
        command.Parameters.AddWithValue("$scope", scope); return command.ExecuteScalar() as string;
    }
    public async Task<ContentIdentityResult> EnsureContentAsync(IndexedDocument document, string scope, CancellationToken token)
    {
        if (!IsMediaCurrent(document)) return new("revision_changed");
        string? key = VerifiedContent(document, scope); if (key is not null) return new("verified", key);
        // A large source advances one bounded quantum; the background catalog
        // lane continues it without delaying extraction until the full read ends.
        return await VerifyContentAsync(document.Path, scope, long.MaxValue, token).ConfigureAwait(false);
    }
}
