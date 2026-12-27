using Microsoft.Data.Sqlite;
namespace Scout.Core;

public sealed partial class ChangeJournal
{
    static SqliteCommand CreateMarkContentChangeCommand(
        SqliteConnection db,
        SqliteTransaction tx,
        out SqliteParameter rootParam,
        out SqliteParameter pathParam,
        out SqliteParameter changedParam)
    {
        var c = db.CreateCommand();
        c.Transaction = tx;
        c.CommandText = """
            INSERT INTO change_content_events
            SELECT $r,$p,(SELECT generation FROM change_clock)
            WHERE $changed=1 OR EXISTS(SELECT 1 FROM change_content_events WHERE root=$r AND path=$p)
            ON CONFLICT(root,path) DO UPDATE SET generation=excluded.generation;
            """;
        rootParam = c.Parameters.Add("$r", SqliteType.Text);
        pathParam = c.Parameters.Add("$p", SqliteType.Text);
        changedParam = c.Parameters.Add("$changed", SqliteType.Integer);
        return c;
    }

    /// <summary>Confirm exact path generations only after verified catalog update.
    /// Never clears a root gap or a newer event for the same path.</summary>
    internal Task ConfirmEventsAsync(IReadOnlyList<ChangeEvent> events, CancellationToken token)
        => ExecuteWriteAsync(() =>
        {
            token.ThrowIfCancellationRequested();
            if (events.Count == 0)
            {
                return;
            }
            using var db = Open();
            using var tx = db.BeginTransaction();
            using var deleteEvent = db.CreateCommand();
            deleteEvent.Transaction = tx;
            deleteEvent.CommandText = "DELETE FROM change_events WHERE root=$r AND path=$p AND generation=$g";
            var er = deleteEvent.Parameters.Add("$r", SqliteType.Text);
            var ep = deleteEvent.Parameters.Add("$p", SqliteType.Text);
            var eg = deleteEvent.Parameters.Add("$g", SqliteType.Integer);
            deleteEvent.Prepare();

            using var deleteContent = db.CreateCommand();
            deleteContent.Transaction = tx;
            deleteContent.CommandText = "DELETE FROM change_content_events WHERE root=$r AND path=$p AND generation=$g";
            var cr = deleteContent.Parameters.Add("$r", SqliteType.Text);
            var cp = deleteContent.Parameters.Add("$p", SqliteType.Text);
            var cg = deleteContent.Parameters.Add("$g", SqliteType.Integer);
            deleteContent.Prepare();

            foreach (var e in events)
            {
                token.ThrowIfCancellationRequested();
                er.Value = e.Root;
                ep.Value = e.Path;
                eg.Value = e.Generation;
                deleteEvent.ExecuteNonQuery();

                cr.Value = e.Root;
                cp.Value = e.Path;
                cg.Value = e.Generation;
                deleteContent.ExecuteNonQuery();
            }
            token.ThrowIfCancellationRequested();
            tx.Commit();Written();
        }, token);
}
