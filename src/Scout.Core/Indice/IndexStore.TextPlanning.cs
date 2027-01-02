using Microsoft.Data.Sqlite;
using System.Text.Json;

// Planning checks count live access checks (ContentAccessPolicy.EntryChecks).
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Scout.TextPlanning.Checks")]

namespace Scout.Core;

public static class SemanticScopePolicy
{
    static readonly HashSet<string> documents = new([".pdf", ".docx", ".pptx", ".xlsx", ".odt", ".txt", ".md", ".rst", ".tex",
        ".doc", ".xls", ".ppt", ".rtf", ".ods", ".odp", ".epub", ".eml", ".msg", ".markdown"], StringComparer.OrdinalIgnoreCase);
    public static bool Contains(string path, bool documentsOnly) => !documentsOnly || documents.Contains(DocumentKinds.Usual(Path.GetExtension(path)));
    public static int EstimateChunks(int characters) => characters <= 0 ? 0 : characters <= 3000 ? 1 : 1 + (int)Math.Ceiling((characters - 3000) / 2650.0);
}

internal enum TextPlanningItemState
{
    Current = 0,
    Pending = 1,
    Unavailable = 2
}

internal sealed record TextPlanningCheckpoint(
    string PlanKey,
    string MetaIdentity,
    long MetaRevision,
    string MoveIdentity,
    long MoveRevision,
    string AccessIdentity,
    string VectorsState,
    string CursorPath,
    bool SweepComplete,
    int Documents,
    int CurrentCount,
    int PendingCount,
    int UnavailableCount);

internal sealed record TextPlanningKnownEntry(string Path, TextPlanningItemState State, string Route, int Fragments);

public sealed partial class IndexStore
{
    const string TextPlanningSchemaSql = """
        CREATE TABLE IF NOT EXISTS text_planning_state(
            plan_key TEXT PRIMARY KEY,
            meta_identity TEXT NOT NULL,
            meta_revision INTEGER NOT NULL,
            move_identity TEXT NOT NULL,
            move_revision INTEGER NOT NULL,
            access_identity TEXT NOT NULL,
            vectors_state TEXT NOT NULL,
            cursor_path TEXT NOT NULL,
            sweep_complete INTEGER NOT NULL,
            documents INTEGER NOT NULL,
            current_count INTEGER NOT NULL,
            pending_count INTEGER NOT NULL,
            unavailable_count INTEGER NOT NULL
        );
        CREATE TABLE IF NOT EXISTS text_planning_known(
            plan_key TEXT NOT NULL,
            path TEXT NOT NULL COLLATE NOCASE,
            state INTEGER NOT NULL,
            route TEXT NOT NULL,
            fragments INTEGER NOT NULL,
            PRIMARY KEY(plan_key, path)
        );
        CREATE INDEX IF NOT EXISTS text_planning_known_state ON text_planning_known(plan_key, state, path COLLATE NOCASE);
        """;

    public IReadOnlyList<IndexedDocument> TextPlanningPage(string after, bool documentsOnly, int limit = 128, CancellationToken token = default)
    {
        if (limit is < 1 or > 128)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }
        using var db = Open();
        RegisterAccess(db);
        db.CreateFunction<string, int>("scout_text_scope", path => SemanticScopePolicy.Contains(path, documentsOnly) ? 1 : 0);
        using var c = db.CreateCommand();
        c.CommandText = """
            SELECT path,name,root,stamp,bytes,body_chars,body_version,content_epoch FROM files
            WHERE body_has_text=1 AND path COLLATE NOCASE>$after COLLATE NOCASE
              AND scout_access(path,root)=1 AND scout_text_scope(path)=1
            ORDER BY path COLLATE NOCASE LIMIT $limit;
            """;
        c.Parameters.AddWithValue("$after", after);
        c.Parameters.AddWithValue("$limit", limit);
        using var cancelled = token.Register(c.Cancel);
        using var rows = c.ExecuteReader();
        var result = new List<IndexedDocument>();
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            result.Add(new(rows.GetString(0), rows.GetString(1), rows.GetString(2), rows.GetInt64(3), rows.GetInt64(4), rows.GetInt32(5), rows.GetInt32(6), rows.GetInt32(7)));
        }
        return result;
    }

    /// <summary>Catalog rows for <paramref name="paths"/> that are in text scope. With
    /// <paramref name="verifyAccess"/> each row also proves live access by opening the file.
    /// Without it the rows come from the catalog alone: callers may schedule or reuse work
    /// with them but never read content, which <see cref="IsCurrent"/> and
    /// <see cref="DocumentBodySnapshot"/> verify again at execution.</summary>
    internal IReadOnlyList<IndexedDocument> TextPlanningMetadataForPaths(IReadOnlyList<string> paths, bool documentsOnly, CancellationToken token = default, bool verifyAccess = true)
    {
        if (paths.Count > 128)
        {
            throw new ArgumentOutOfRangeException(nameof(paths));
        }
        token.ThrowIfCancellationRequested();
        if (paths.Count == 0)
        {
            return [];
        }
        using var db = Open();
        if (verifyAccess)
        {
            RegisterAccess(db);
        }
        db.CreateFunction<string, int>("scout_text_scope", path => SemanticScopePolicy.Contains(path, documentsOnly) ? 1 : 0);
        using var c = db.CreateCommand();
        c.CommandText = $"""
            SELECT path,name,root,stamp,bytes,body_chars,body_version,content_epoch FROM files
            WHERE path IN (SELECT value FROM json_each($paths))
              AND body_has_text=1 {(verifyAccess ? "AND scout_access(path,root)=1" : "")} AND scout_text_scope(path)=1
            ORDER BY path COLLATE NOCASE;
            """;
        c.Parameters.AddWithValue("$paths", JsonSerializer.Serialize(paths));
        using var cancel = token.Register(c.Cancel);
        using var rows = c.ExecuteReader();
        var result = new List<IndexedDocument>();
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            result.Add(new(rows.GetString(0), rows.GetString(1), rows.GetString(2), rows.GetInt64(3), rows.GetInt64(4), rows.GetInt32(5), rows.GetInt32(6), rows.GetInt32(7)));
        }
        return result;
    }

    internal int CountTextEligibleDocuments(bool documentsOnly, CancellationToken token = default, string? maxPathInclusive = null)
    {
        token.ThrowIfCancellationRequested();
        using var db = Open();
        using var c = db.CreateCommand();
        if (maxPathInclusive is null)
        {
            c.CommandText = "SELECT path, root FROM files WHERE body_has_text=1";
        }
        else
        {
            c.CommandText = "SELECT path, root FROM files WHERE body_has_text=1 AND path COLLATE NOCASE<=$maxPath COLLATE NOCASE";
            c.Parameters.AddWithValue("$maxPath", maxPathInclusive);
        }
        using var cancel = token.Register(c.Cancel);
        using var rows = c.ExecuteReader();
        int count = 0;
        var roots = accessRoots;
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            string path = rows.GetString(0);
            string root = rows.GetString(1);
            if (!SemanticScopePolicy.Contains(path, documentsOnly)) continue;
            if (Excluded(path, root)) continue;
            if (roots is not null && !roots.Any(r => Inside(path, r))) continue;
            count++;
        }
        return count;
    }

    internal TextPlanningCheckpoint? ReadTextPlanningState(string planKey, CancellationToken token = default)
    {
        if (readOnly)
        {
            return null;
        }
        token.ThrowIfCancellationRequested();
        using var db = Open();
        using var check = db.CreateCommand();
        check.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='text_planning_state'";
        if (check.ExecuteScalar() is null)
        {
            return null;
        }
        using var c = db.CreateCommand();
        c.CommandText = """
            SELECT meta_identity,meta_revision,move_identity,move_revision,access_identity,vectors_state,
                   cursor_path,sweep_complete,documents,current_count,pending_count,unavailable_count
            FROM text_planning_state WHERE plan_key=$key
            """;
        c.Parameters.AddWithValue("$key", planKey);
        using var cancel = token.Register(c.Cancel);
        using var r = c.ExecuteReader();
        if (!r.Read())
        {
            return null;
        }
        return new(
            planKey,
            r.GetString(0),
            r.GetInt64(1),
            r.GetString(2),
            r.GetInt64(3),
            r.GetString(4),
            r.GetString(5),
            r.GetString(6),
            r.GetInt32(7) != 0,
            r.GetInt32(8),
            r.GetInt32(9),
            r.GetInt32(10),
            r.GetInt32(11));
    }

    /// <summary>One page of known entries in a single state, with their stored route.
    /// Lets an automatic pass reuse a pending plan instead of re-reading bodies.</summary>
    internal IReadOnlyList<TextPlanningKnownEntry> TextPlanningKnownEntriesPage(string planKey, TextPlanningItemState state, string after, int limit = 128, CancellationToken token = default)
    {
        if (limit is < 1 or > 128)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }
        token.ThrowIfCancellationRequested();
        using var db = Open();
        using var check = db.CreateCommand();
        check.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='text_planning_known'";
        if (check.ExecuteScalar() is null)
        {
            return [];
        }
        using var c = db.CreateCommand();
        c.CommandText = """
            SELECT path,route,fragments FROM text_planning_known
            WHERE plan_key=$key AND state=$state AND path COLLATE NOCASE>$after COLLATE NOCASE
            ORDER BY path COLLATE NOCASE LIMIT $limit
            """;
        c.Parameters.AddWithValue("$key", planKey);
        c.Parameters.AddWithValue("$state", (int)state);
        c.Parameters.AddWithValue("$after", after);
        c.Parameters.AddWithValue("$limit", limit);
        using var cancel = token.Register(c.Cancel);
        using var rows = c.ExecuteReader();
        var result = new List<TextPlanningKnownEntry>();
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            result.Add(new(rows.GetString(0), state, rows.GetString(1), rows.GetInt32(2)));
        }
        return result;
    }

    internal IReadOnlyList<string> TextPlanningKnownPathsPage(string planKey, bool includeCurrent, string after, int limit = 128, CancellationToken token = default)
    {
        if (limit is < 1 or > 128)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }
        token.ThrowIfCancellationRequested();
        using var db = Open();
        using var check = db.CreateCommand();
        check.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='text_planning_known'";
        if (check.ExecuteScalar() is null)
        {
            return [];
        }
        using var c = db.CreateCommand();
        c.CommandText = includeCurrent
            ? """
              SELECT path FROM text_planning_known
              WHERE plan_key=$key AND path COLLATE NOCASE>$after COLLATE NOCASE
              ORDER BY path COLLATE NOCASE LIMIT $limit
              """
            : """
              SELECT path FROM text_planning_known
              WHERE plan_key=$key AND state IN (1,2) AND path COLLATE NOCASE>$after COLLATE NOCASE
              ORDER BY path COLLATE NOCASE LIMIT $limit
              """;
        c.Parameters.AddWithValue("$key", planKey);
        c.Parameters.AddWithValue("$after", after);
        c.Parameters.AddWithValue("$limit", limit);
        using var cancel = token.Register(c.Cancel);
        using var rows = c.ExecuteReader();
        var result = new List<string>();
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            result.Add(rows.GetString(0));
        }
        return result;
    }

    internal void ResetTextPlanningState(string planKey, TextPlanningCheckpoint initial, CancellationToken token = default)
    {
        if (readOnly)
        {
            return;
        }
        writer.Wait(token);
        try
        {
            using var db = Open();
            using var tx = db.BeginTransaction();
            using (var schema = db.CreateCommand())
            {
                schema.Transaction = tx;
                schema.CommandText = TextPlanningSchemaSql;
                schema.ExecuteNonQuery();
            }
            using (var clear = db.CreateCommand())
            {
                clear.Transaction = tx;
                clear.CommandText = "DELETE FROM text_planning_known WHERE plan_key=$key";
                clear.Parameters.AddWithValue("$key", planKey);
                clear.ExecuteNonQuery();
            }
            UpsertTextPlanningState(db, tx, initial);
            tx.Commit();
        }
        finally
        {
            writer.Release();
        }
    }

    internal void InvalidateOtherTextPlanningStates(string activeProfile, CancellationToken token = default)
    {
        if (readOnly || string.IsNullOrWhiteSpace(activeProfile))
        {
            return;
        }
        token.ThrowIfCancellationRequested();
        writer.Wait(token);
        try
        {
            using var db = Open();
            using var check = db.CreateCommand();
            check.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='text_planning_state'";
            if (check.ExecuteScalar() is null)
            {
                return;
            }
            using var tx = db.BeginTransaction();
            using (var delKnown = db.CreateCommand())
            {
                delKnown.Transaction = tx;
                delKnown.CommandText = "DELETE FROM text_planning_known WHERE substr(plan_key, 1, length($p) + 1) <> $prefix";
                delKnown.Parameters.AddWithValue("$p", activeProfile);
                delKnown.Parameters.AddWithValue("$prefix", activeProfile + "|");
                delKnown.ExecuteNonQuery();
            }
            using (var delState = db.CreateCommand())
            {
                delState.Transaction = tx;
                delState.CommandText = "DELETE FROM text_planning_state WHERE substr(plan_key, 1, length($p) + 1) <> $prefix";
                delState.Parameters.AddWithValue("$p", activeProfile);
                delState.Parameters.AddWithValue("$prefix", activeProfile + "|");
                delState.ExecuteNonQuery();
            }
            tx.Commit();
        }
        finally
        {
            writer.Release();
        }
    }

    internal TextPlanningCheckpoint SaveTextPlanningPage(
        string planKey,
        IReadOnlyList<TextPlanningKnownEntry> upserts,
        IReadOnlyList<string> deletes,
        TextPlanningCheckpoint state,
        bool recomputeCounts,
        CancellationToken token = default)
    {
        if (readOnly)
        {
            return state;
        }
        writer.Wait(token);
        try
        {
            using var db = Open();
            using var tx = db.BeginTransaction();
            using (var schema = db.CreateCommand())
            {
                schema.Transaction = tx;
                schema.CommandText = TextPlanningSchemaSql;
                schema.ExecuteNonQuery();
            }
            if (deletes.Count > 0)
            {
                using var del = db.CreateCommand();
                del.Transaction = tx;
                del.CommandText = "DELETE FROM text_planning_known WHERE plan_key=$key AND path=$path";
                del.Parameters.AddWithValue("$key", planKey);
                var pathParam = del.Parameters.Add("$path", SqliteType.Text);
                del.Prepare();
                foreach (string path in deletes)
                {
                    pathParam.Value = path;
                    del.ExecuteNonQuery();
                }
            }
            if (upserts.Count > 0)
            {
                using var ins = db.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO text_planning_known(plan_key,path,state,route,fragments)
                    VALUES($key,$path,$state,$route,$fragments)
                    ON CONFLICT(plan_key,path) DO UPDATE SET
                        state=excluded.state,
                        route=excluded.route,
                        fragments=excluded.fragments
                    """;
                ins.Parameters.AddWithValue("$key", planKey);
                var pathParam = ins.Parameters.Add("$path", SqliteType.Text);
                var stateParam = ins.Parameters.Add("$state", SqliteType.Integer);
                var routeParam = ins.Parameters.Add("$route", SqliteType.Text);
                var fragParam = ins.Parameters.Add("$fragments", SqliteType.Integer);
                ins.Prepare();

                bool hasExistingUnavailable;
                using (var chk = db.CreateCommand())
                {
                    chk.Transaction = tx;
                    chk.CommandText = "SELECT EXISTS(SELECT 1 FROM text_planning_known WHERE plan_key=$key AND state=$state LIMIT 1)";
                    chk.Parameters.AddWithValue("$key", planKey);
                    chk.Parameters.AddWithValue("$state", (int)TextPlanningItemState.Unavailable);
                    hasExistingUnavailable = Convert.ToInt64(chk.ExecuteScalar()) != 0;
                }

                SqliteCommand? clearNonUnavailable = null;
                Microsoft.Data.Sqlite.SqliteParameter? clearPathParam = null;
                if (hasExistingUnavailable)
                {
                    clearNonUnavailable = db.CreateCommand();
                    clearNonUnavailable.Transaction = tx;
                    clearNonUnavailable.CommandText = "DELETE FROM text_planning_known WHERE plan_key=$key AND path=$path";
                    clearNonUnavailable.Parameters.AddWithValue("$key", planKey);
                    clearPathParam = clearNonUnavailable.Parameters.Add("$path", SqliteType.Text);
                    clearNonUnavailable.Prepare();
                }

                try
                {
                    foreach (var entry in upserts)
                    {
                        if (entry.State == TextPlanningItemState.Unavailable)
                        {
                            pathParam.Value = entry.Path;
                            stateParam.Value = (int)entry.State;
                            routeParam.Value = entry.Route;
                            fragParam.Value = entry.Fragments;
                            ins.ExecuteNonQuery();
                        }
                        else if (clearNonUnavailable is not null)
                        {
                            // Current is implicit and Pending lives in DurableWorkGraph: never duplicate 20k rows in text_planning_known.
                            clearPathParam!.Value = entry.Path;
                            clearNonUnavailable.ExecuteNonQuery();
                        }
                    }
                }
                finally
                {
                    clearNonUnavailable?.Dispose();
                }
            }
            if (recomputeCounts)
            {
                int unavailableCount = 0;
                using var count = db.CreateCommand();
                count.Transaction = tx;
                count.CommandText = "SELECT count(*) FROM text_planning_known WHERE plan_key=$key AND state=$state";
                count.Parameters.AddWithValue("$key", planKey);
                count.Parameters.AddWithValue("$state", (int)TextPlanningItemState.Unavailable);
                unavailableCount = Convert.ToInt32(count.ExecuteScalar());
                int pendingCount = Math.Max(0, state.PendingCount);
                int docs = Math.Max(pendingCount + unavailableCount, state.Documents);
                int currentCount = Math.Max(0, docs - pendingCount - unavailableCount);
                state = state with
                {
                    Documents = docs,
                    CurrentCount = currentCount,
                    PendingCount = pendingCount,
                    UnavailableCount = unavailableCount
                };
            }
            UpsertTextPlanningState(db, tx, state);
            tx.Commit();
            return state;
        }
        finally
        {
            writer.Release();
        }
    }

    static void UpsertTextPlanningState(SqliteConnection db, SqliteTransaction tx, TextPlanningCheckpoint state)
    {
        using var c = db.CreateCommand();
        c.Transaction = tx;
        c.CommandText = """
            INSERT INTO text_planning_state(
                plan_key,meta_identity,meta_revision,move_identity,move_revision,
                access_identity,vectors_state,cursor_path,sweep_complete,
                documents,current_count,pending_count,unavailable_count)
            VALUES(
                $key,$metaId,$metaRev,$moveId,$moveRev,
                $access,$vectors,$cursor,$complete,
                $docs,$curr,$pend,$unavail)
            ON CONFLICT(plan_key) DO UPDATE SET
                meta_identity=excluded.meta_identity,
                meta_revision=excluded.meta_revision,
                move_identity=excluded.move_identity,
                move_revision=excluded.move_revision,
                access_identity=excluded.access_identity,
                vectors_state=excluded.vectors_state,
                cursor_path=excluded.cursor_path,
                sweep_complete=excluded.sweep_complete,
                documents=excluded.documents,
                current_count=excluded.current_count,
                pending_count=excluded.pending_count,
                unavailable_count=excluded.unavailable_count
            """;
        c.Parameters.AddWithValue("$key", state.PlanKey);
        c.Parameters.AddWithValue("$metaId", state.MetaIdentity);
        c.Parameters.AddWithValue("$metaRev", state.MetaRevision);
        c.Parameters.AddWithValue("$moveId", state.MoveIdentity);
        c.Parameters.AddWithValue("$moveRev", state.MoveRevision);
        c.Parameters.AddWithValue("$access", state.AccessIdentity);
        c.Parameters.AddWithValue("$vectors", state.VectorsState);
        c.Parameters.AddWithValue("$cursor", state.CursorPath);
        c.Parameters.AddWithValue("$complete", state.SweepComplete ? 1 : 0);
        c.Parameters.AddWithValue("$docs", state.Documents);
        c.Parameters.AddWithValue("$curr", state.CurrentCount);
        c.Parameters.AddWithValue("$pend", state.PendingCount);
        c.Parameters.AddWithValue("$unavail", state.UnavailableCount);
        c.ExecuteNonQuery();
    }
}

