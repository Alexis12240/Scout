using Microsoft.Data.Sqlite;

namespace Scout.Core;

public sealed partial class IndexStore
{
    // Groups the metadata writes of a discovery sweep into short transactions.
    //
    // A first sweep used to pay one durable commit per file. The batch keeps the
    // per-file statements (ApplyMetadata / ApplyFolderMetadata) and their order,
    // but commits after MaxRows writes or MaxHold of wall time, whichever comes
    // first. Invariants:
    //  - Only observations that must be written open a transaction, so an
    //    unchanged sweep never takes the writer.
    //  - Each row runs inside its own savepoint: a failing file is rolled back
    //    alone and reported to the caller; the rest of the batch survives.
    //  - If SQLite aborts the whole transaction, or the commit fails, every row
    //    of the batch is replayed with its own transaction, exactly as the
    //    per-file path would have written it; rows that fail again are reported.
    //  - The writer is held from the first write to the commit. The sweep must
    //    flush before anything that waits on another domain (a work turn, the
    //    extraction lane, a progress callback, scan state, pruning) so that no
    //    one can wait on the writer while this batch waits on them.
    //  - Commit order equals observation order; FileCatalog.Observe and the
    //    content_epoch increment run unchanged inside the same transaction.
    //
    // PRAGMA synchronous deliberately stays at SQLite's default (FULL) for this
    // database. With NORMAL in WAL mode a power loss may roll back the last
    // commits, and other stores act on these commits as durable facts: the
    // change journal confirms USN events after UpdateVerifiedPathsAsync and
    // advances its scan generation after a complete sweep (ChangeJournal), and
    // the work graph records receipts after extraction commits. A lost catalogue
    // commit behind a durable confirmation would never be replayed, leaving a
    // stale identity or content_epoch. Grouping commits removes most of the
    // fsync cost without weakening that boundary.
    sealed class MetadataBatch : IDisposable
    {
        internal const int MaxRows = 128;
        internal static readonly TimeSpan MaxHold = TimeSpan.FromMilliseconds(50);
        const string RowSavepoint = "scout_metadata_row";
        const string SaveRow = "SAVEPOINT " + RowSavepoint;
        const string ReleaseRow = "RELEASE " + RowSavepoint;

        readonly IndexStore store;
        readonly CancellationToken token;
        readonly Action<int> committed;
        readonly Action<string, string, Exception> failed;
        readonly List<object> rows = new(MaxRows);
        SqliteTransaction? transaction;
        long openedAt;
        int changedRows;

        public MetadataBatch(IndexStore store, CancellationToken token, Action<int> committed, Action<string, string, Exception> failed)
        {
            this.store = store;
            this.token = token;
            this.committed = committed;
            this.failed = failed;
            Connection = store.Open();
            Commands = new ReusedCommands(Connection);
        }

        // Observation queries must share the open transaction (a connection with
        // a pending transaction rejects commands that do not carry it).
        public SqliteConnection Connection { get; }
        public SqliteTransaction? Transaction => transaction;
        public ReusedCommands Commands { get; }

        public void Add(MetadataObservation observation) => Apply(observation);
        public void Add(FolderObservation observation) => Apply(observation);

        void Apply(object row)
        {
            if (transaction is null) Begin();
            Commands.Get(transaction, SaveRow).ExecuteNonQuery();
            bool changed;
            try
            {
                changed = Write(Commands, transaction!, row);
                Commands.Get(transaction, ReleaseRow).ExecuteNonQuery();
            }
            catch (SqliteException)
            {
                RollBackRow();
                throw;
            }
            rows.Add(row);
            if (changed && row is MetadataObservation) changedRows++;
            if (rows.Count >= MaxRows) Flush();
            else FlushIfDue();
        }

        // Called between filesystem operations so that time spent observing
        // unchanged files also counts against the writer hold budget.
        public void FlushIfDue()
        {
            if (transaction is not null && System.Diagnostics.Stopwatch.GetElapsedTime(openedAt) >= MaxHold) Flush();
        }

        static bool Write(ReusedCommands commands, SqliteTransaction tx, object row) => row switch
        {
            MetadataObservation file => ApplyMetadata(commands, tx, file),
            FolderObservation folder => ApplyFolderMetadata(commands, tx, folder),
            _ => throw new InvalidOperationException("Unknown metadata row.")
        };

        void Begin()
        {
            store.writer.Wait(token);
            try
            {
                transaction = Connection.BeginTransaction();
            }
            catch
            {
                store.writer.Release();
                throw;
            }
            openedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        }

        // Undo only the failing row. When SQLite has already rolled back the
        // whole transaction (SQLITE_FULL, RAISE(ROLLBACK)...), the savepoint is
        // gone and Microsoft.Data.Sqlite reports the transaction as completed:
        // the batch is abandoned and its earlier rows are replayed one by one.
        void RollBackRow()
        {
            try
            {
                transaction!.Rollback(RowSavepoint);
                transaction.Release(RowSavepoint);
            }
            catch (Exception error) when (error is SqliteException or InvalidOperationException)
            {
                Abandon(replay: true);
            }
        }

        public void Flush()
        {
            if (transaction is null) return;
            try
            {
                transaction.Commit();
            }
            catch (Exception error) when (error is SqliteException or InvalidOperationException)
            {
                Abandon(replay: true);
                return;
            }
            int changed = changedRows;
            Close();
            if (changed > 0) committed(changed);
        }

        void Abandon(bool replay)
        {
            var pending = rows.ToArray();
            try { transaction?.Rollback(); }
            catch (SqliteException) { /* SQLite already rolled the transaction back. */ }
            catch (InvalidOperationException) { /* Already completed. */ }
            Close();
            if (!replay) return;
            foreach (var row in pending) Replay(row);
        }

        void Replay(object row)
        {
            var (path, phase) = row is MetadataObservation file
                ? (file.Path, "metadatos")
                : (((FolderObservation)row).Path, "metadatos de carpeta");
            try
            {
                store.writer.Wait(token);
                try
                {
                    using var tx = Connection.BeginTransaction();
                    bool changed = Write(Commands, tx, row);
                    tx.Commit();
                    if (changed && row is MetadataObservation) committed(1);
                }
                finally { store.writer.Release(); }
            }
            catch (SqliteException error)
            {
                failed(path, phase, error);
            }
        }

        void Close()
        {
            transaction?.Dispose();
            transaction = null;
            rows.Clear();
            changedRows = 0;
            store.writer.Release();
        }

        // Normal completion flushes explicitly. On an exception or cancellation
        // the rows already applied are still complete per-file writes, so they
        // are committed rather than discarded; a failure here is not replayed.
        public void Dispose()
        {
            if (transaction is not null)
            {
                try
                {
                    transaction.Commit();
                    int changed = changedRows;
                    Close();
                    if (changed > 0) committed(changed);
                }
                catch (Exception error) when (error is SqliteException or InvalidOperationException)
                {
                    Abandon(replay: false);
                }
            }
            Commands.Dispose();
            Connection.Dispose();
        }
    }
}
