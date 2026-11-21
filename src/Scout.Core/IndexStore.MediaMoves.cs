using System.Text.Json;
namespace Scout.Core;

public sealed partial class IndexStore
{
    internal IReadOnlyList<SemanticMove> MediaMovesForCandidates(IReadOnlyList<IndexedDocument> candidates,CancellationToken token)
    {
        if(candidates.Count>128)throw new ArgumentOutOfRangeException(nameof(candidates));
        using var db=Open();using var c=db.CreateCommand();c.CommandText="""
            SELECT old.path,now.path,old.file_id,old.revision_id FROM catalog_location now
            JOIN catalog_instance i ON i.id=now.file_id AND i.provider='win32_file_id'
            JOIN catalog_location old INDEXED BY catalog_location_moves ON old.file_id=now.file_id AND old.revision_id=now.revision_id
            WHERE now.path IN (SELECT value FROM json_each($paths)) AND now.availability='available'
              AND old.availability='missing' AND old.path<>now.path COLLATE NOCASE
              AND NOT EXISTS(SELECT 1 FROM catalog_location alternate INDEXED BY catalog_location_moves WHERE alternate.file_id=now.file_id
                AND alternate.revision_id=now.revision_id AND alternate.availability='available' AND alternate.path<>now.path COLLATE NOCASE)
              AND NOT EXISTS(SELECT 1 FROM catalog_location competing INDEXED BY catalog_location_moves WHERE competing.file_id=old.file_id
                AND competing.revision_id=old.revision_id AND competing.availability='missing' AND competing.path<>old.path COLLATE NOCASE)
            ORDER BY now.path
            """;
        c.Parameters.AddWithValue("$paths",JsonSerializer.Serialize(candidates.Select(d=>d.Path)));using var cancelled=token.Register(c.Cancel);
        var result=new List<SemanticMove>();using var rows=c.ExecuteReader();while(rows.Read()){token.ThrowIfCancellationRequested();result.Add(new(rows.GetString(0),rows.GetString(1),rows.GetString(2),rows.GetString(3)));}return result;
    }
    internal bool CatalogPathExists(string path)
    {using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT 1 FROM files WHERE path=$path";c.Parameters.AddWithValue("$path",path);return c.ExecuteScalar() is not null;}
}
