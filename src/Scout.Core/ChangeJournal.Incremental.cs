using Microsoft.Data.Sqlite;
namespace Scout.Core;

public sealed partial class ChangeJournal
{
    static void MarkContentChange(SqliteConnection db,SqliteTransaction tx,string root,string path,bool changed)
    {
        using var c=db.CreateCommand();c.Transaction=tx;
        c.CommandText="""
            INSERT INTO change_content_events
            SELECT $r,$p,(SELECT generation FROM change_clock)
            WHERE $changed=1 OR EXISTS(SELECT 1 FROM change_content_events WHERE root=$r AND path=$p)
            ON CONFLICT(root,path) DO UPDATE SET generation=excluded.generation;
            """;
        c.Parameters.AddWithValue("$r",root);c.Parameters.AddWithValue("$p",path);c.Parameters.AddWithValue("$changed",changed?1:0);c.ExecuteNonQuery();
    }
    /// <summary>Confirm exact path generations only after verified catalog update.
    /// Never clears a root gap or a newer event for the same path.</summary>
    internal Task ConfirmEventsAsync(IReadOnlyList<ChangeEvent> events,CancellationToken token)=>Task.Run(()=>
    {
        token.ThrowIfCancellationRequested();using var db=Open();using var tx=db.BeginTransaction();
        foreach(var e in events)
        {
            token.ThrowIfCancellationRequested();using var c=db.CreateCommand();c.Transaction=tx;
            c.CommandText="DELETE FROM change_events WHERE root=$r AND path=$p AND generation=$g;DELETE FROM change_content_events WHERE root=$r AND path=$p AND generation=$g";
            c.Parameters.AddWithValue("$r",e.Root);c.Parameters.AddWithValue("$p",e.Path);c.Parameters.AddWithValue("$g",e.Generation);c.ExecuteNonQuery();
        }
        token.ThrowIfCancellationRequested();tx.Commit();
    },token);
}
