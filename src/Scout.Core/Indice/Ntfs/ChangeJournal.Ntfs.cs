using Microsoft.Data.Sqlite;

namespace Scout.Core;

public sealed record NtfsCursor(string Volume,string Journal,long NextUsn);

public sealed partial class ChangeJournal
{
    /// <summary>True when an earlier session saved a USN cursor: the native pump can replay
    /// the offline window from it, or records its own gap when the journal moved on.</summary>
    public bool HasNtfsCursor()
    {
        // Cursors are only ever added or replaced.
        if(Volatile.Read(ref ntfsCursorSaved))return true;
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText="SELECT EXISTS(SELECT 1 FROM ntfs_cursor)";bool saved=Convert.ToInt64(c.ExecuteScalar())!=0;
        if(saved)Volatile.Write(ref ntfsCursorSaved,true);
        return saved;
    }
    bool ntfsCursorSaved;
    public NtfsCursor? ReadNtfsCursor(string volume)
    {
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText="SELECT journal,next_usn FROM ntfs_cursor WHERE volume=$v";c.Parameters.AddWithValue("$v",volume);
        using var rows=c.ExecuteReader();return rows.Read()?new(volume,rows.GetString(0),rows.GetInt64(1)):null;
    }

    // USN progress never outruns its durable events or reconciliation gaps.
    // expected is a fencing token: a stale poller cannot overwrite a newer cursor.
    public async Task CommitNtfsAsync(NtfsCursor? expected, NtfsCursor next, IReadOnlyList<(string Root, string Path)> events, IReadOnlyList<string> gaps, string reason = "usn-unresolved", IReadOnlyCollection<(string Root, string Path)>? contentChanges = null)
    {
        if (next.NextUsn < 0 || string.IsNullOrWhiteSpace(next.Journal) || expected is not null && (!expected.Volume.Equals(next.Volume, StringComparison.OrdinalIgnoreCase) || expected.Journal == next.Journal && next.NextUsn < expected.NextUsn))
        {
            throw new ArgumentException("Invalid USN cursor transition.");
        }
        await FlushAsync().ConfigureAwait(false);
        await ExecuteWriteAsync(() =>
        {
            using var db = Open();
            using var tx = db.BeginTransaction();
            using var c = db.CreateCommand();
            c.Transaction = tx;
            c.CommandText = "SELECT journal,next_usn FROM ntfs_cursor WHERE volume=$v";
            c.Parameters.AddWithValue("$v", next.Volume);
            NtfsCursor? actual;
            using (var rows = c.ExecuteReader())
            {
                actual = rows.Read() ? new(next.Volume, rows.GetString(0), rows.GetInt64(1)) : null;
            }
            if (actual != expected)
            {
                throw new InvalidOperationException("USN cursor was replaced; replay from the durable position.");
            }
            if ((actual is null || actual.Journal != next.Journal) && gaps.Count == 0)
            {
                throw new InvalidOperationException("A USN baseline or journal replacement requires a durable reconciliation gap.");
            }
            bool domainChanged = actual is null || actual.Journal != next.Journal;

            if (events.Count > 0)
            {
                using var bumpClock = db.CreateCommand();
                bumpClock.Transaction = tx;
                bumpClock.CommandText = "UPDATE change_clock SET generation=generation+1";

                using var upsertEvent = db.CreateCommand();
                upsertEvent.Transaction = tx;
                upsertEvent.CommandText = "INSERT INTO change_events VALUES($r,$p,(SELECT generation FROM change_clock)) ON CONFLICT(root,path) DO UPDATE SET generation=excluded.generation";
                var eventRoot = upsertEvent.Parameters.Add("$r", SqliteType.Text);
                var eventPath = upsertEvent.Parameters.Add("$p", SqliteType.Text);

                using var markContent = CreateMarkContentChangeCommand(db, tx, out var contentRoot, out var contentPath, out var contentChanged);

                foreach (var item in events)
                {
                    bumpClock.ExecuteNonQuery();
                    eventRoot.Value = item.Root;
                    eventPath.Value = item.Path;
                    upsertEvent.ExecuteNonQuery();
                    contentRoot.Value = item.Root;
                    contentPath.Value = item.Path;
                    contentChanged.Value = contentChanges?.Contains(item) == true ? 1 : 0;
                    markContent.ExecuteNonQuery();
                }
            }

            if (gaps.Count > 0)
            {
                using var bumpClock = db.CreateCommand();
                bumpClock.Transaction = tx;
                bumpClock.CommandText = "UPDATE change_clock SET generation=generation+1";

                using var upsertGap = db.CreateCommand();
                upsertGap.Transaction = tx;
                // A gap already waiting for a known change stays due at once.
                upsertGap.CommandText = "INSERT INTO change_gaps VALUES($r,$reason,(SELECT generation FROM change_clock)) ON CONFLICT(root) DO UPDATE SET reason=CASE WHEN excluded.reason='usn-unresolved' THEN change_gaps.reason ELSE excluded.reason END,generation=excluded.generation";
                var gapRoot = upsertGap.Parameters.Add("$r", SqliteType.Text);
                upsertGap.Parameters.AddWithValue("$reason", reason);

                foreach (var root in gaps.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    bumpClock.ExecuteNonQuery();
                    gapRoot.Value = root;
                    upsertGap.ExecuteNonQuery();
                    MarkIntegrityGap(db, tx, root, reason, domainChanged);
                }
            }

            c.Parameters.Clear();
            c.CommandText = "INSERT INTO ntfs_cursor VALUES($v,$j,$n) ON CONFLICT(volume) DO UPDATE SET journal=excluded.journal,next_usn=excluded.next_usn";
            c.Parameters.AddWithValue("$v", next.Volume);
            c.Parameters.AddWithValue("$j", next.Journal);
            c.Parameters.AddWithValue("$n", next.NextUsn);
            c.ExecuteNonQuery();
            tx.Commit();
            // The reading position is not part of any answer about pending changes.
            if (events.Count > 0 || gaps.Count > 0) Written();
        }, CancellationToken.None).ConfigureAwait(false);
    }
}
