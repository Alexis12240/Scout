using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace Scout.Core;

internal sealed record SemanticMove(string OldPath,string NewPath,string FileId,string RevisionId);

public sealed partial class IndexStore
{
    internal string MoveAccessIdentity=>JsonSerializer.Serialize(new{accessRoots,ExcludedFolders});
    internal (string Identity,long Revision) MoveGeneration()
    {
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText="SELECT identity,revision FROM catalog_move_generation WHERE singleton=1";
        using var r=c.ExecuteReader();r.Read();return(r.GetString(0),r.GetInt64(1));
    }
    internal List<SemanticMove> SemanticMoves(CancellationToken token)
    {
        using var db = Open();
        using var c = db.CreateCommand();
        // Symmetric with MediaMovesForCandidates / MediaRelocationPage: require one
        // unique missing origin and one unique available destination per revision.
        c.CommandText = """
            SELECT old.path,now.path,old.file_id,old.revision_id
            FROM catalog_location old
            JOIN catalog_instance instance ON instance.id=old.file_id AND instance.provider='win32_file_id'
            JOIN catalog_location now INDEXED BY catalog_location_moves ON now.file_id=old.file_id AND now.revision_id=old.revision_id AND now.availability='available'
            WHERE old.availability='missing' AND old.path<>now.path COLLATE NOCASE
              AND NOT EXISTS(SELECT 1 FROM catalog_location alternate INDEXED BY catalog_location_moves WHERE alternate.file_id=now.file_id
                AND alternate.revision_id=now.revision_id AND alternate.availability='available' AND alternate.path<>now.path COLLATE NOCASE)
              AND NOT EXISTS(SELECT 1 FROM catalog_location competing INDEXED BY catalog_location_moves WHERE competing.file_id=old.file_id
                AND competing.revision_id=old.revision_id AND competing.availability='missing' AND competing.path<>old.path COLLATE NOCASE)
            ORDER BY old.path,now.path
            """;
        using var cancel = token.Register(c.Cancel);
        using var r = c.ExecuteReader();
        var rows = new List<SemanticMove>();
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            rows.Add(new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3)));
        }
        // Do not guess between multiple hard-link locations or competing histories.
        var oldCounts = rows.GroupBy(x => x.OldPath, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        var newCounts = rows.GroupBy(x => x.NewPath, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        return rows.Where(x => oldCounts[x.OldPath] == 1 && newCounts[x.NewPath] == 1).ToList();
    }
    internal bool IsMoveCurrent(SemanticMove move,IndexedDocument doc,bool media=false)
    {
        if(!(media?IsMediaCurrent(doc):IsCurrent(doc)))return false;
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText="""
            SELECT 1 FROM catalog_location old JOIN catalog_location now ON now.file_id=old.file_id AND now.revision_id=old.revision_id
            JOIN files f ON f.path=now.path
            WHERE old.path=$old AND old.availability='missing' AND now.path=$now AND now.availability='available'
              AND now.file_id=$file AND now.revision_id=$revision
              AND f.name=$title COLLATE BINARY AND f.root=$root COLLATE NOCASE
            """;
        c.Parameters.AddWithValue("$old",move.OldPath);c.Parameters.AddWithValue("$now",doc.Path);
        c.Parameters.AddWithValue("$file",move.FileId);c.Parameters.AddWithValue("$revision",move.RevisionId);
        c.Parameters.AddWithValue("$title",doc.Title);c.Parameters.AddWithValue("$root",doc.Root);
        return c.ExecuteScalar() is not null;
    }
}
