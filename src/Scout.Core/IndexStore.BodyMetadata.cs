using Microsoft.Data.Sqlite;

namespace Scout.Core;

public sealed partial class IndexStore
{
    // Character counts preserve SQLite code-point/NUL semantics. Text eligibility
    // excludes all .NET Unicode whitespace, including newline-only documents.
    // Only the one-time upgrade reads bodies; steady-state queries use metadata.
    internal const string BodyWhitespace="char(9,10,11,12,13,32,133,160,5760,8192,8193,8194,8195,8196,8197,8198,8199,8200,8201,8202,8232,8233,8239,8287,12288)";
    // Runs inside the schema ladder's transaction (IndexStore.Schema.cs).
    static void EnsureBodyMetadata(SqliteConnection db,SqliteTransaction tx)
    {
        var columns=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using(var c=db.CreateCommand())
        {
            c.Transaction=tx;c.CommandText="PRAGMA table_info(files)";
            using var r=c.ExecuteReader();while(r.Read())columns.Add(r.GetString(1));
        }
        // A built-in SQL expression also works for external SQL writers; no custom
        // connection function is required by the metadata triggers.
        const string whitespace=BodyWhitespace;
        string hasText="CASE WHEN length(trim(body,"+whitespace+"))>0 THEN 1 ELSE 0 END";
        bool upgrade;
        using(var check=db.CreateCommand()){check.Transaction=tx;check.CommandText="SELECT sql FROM sqlite_master WHERE type='trigger' AND name='files_body_metadata_ai'";upgrade=!(check.ExecuteScalar() as string??"").Contains(whitespace,StringComparison.Ordinal);}
        using var migration=db.CreateCommand();migration.Transaction=tx;
        bool backfill=!columns.Contains("body_chars")||!columns.Contains("body_has_text");
        if(!columns.Contains("body_chars")){migration.CommandText="ALTER TABLE files ADD COLUMN body_chars INTEGER NOT NULL DEFAULT 0";migration.ExecuteNonQuery();}
        if(!columns.Contains("body_has_text")){migration.CommandText="ALTER TABLE files ADD COLUMN body_has_text INTEGER NOT NULL DEFAULT 0";migration.ExecuteNonQuery();}
        if(backfill)
        {
            migration.CommandText="UPDATE files SET body_chars=length(body),body_has_text="+hasText;
            migration.ExecuteNonQuery();
        }
        if(upgrade)
        {
            if(!backfill){migration.CommandText="UPDATE files SET body_has_text=0 WHERE body_has_text=1 AND length(trim(body,"+whitespace+"))=0";migration.ExecuteNonQuery();}
            migration.CommandText="DROP TRIGGER IF EXISTS files_body_metadata_ai; DROP TRIGGER IF EXISTS files_body_metadata_au;";migration.ExecuteNonQuery();
        }
        // UPDATE OF body is deliberate: metadata changes never wake files_au.
        // Both application and external SQL body writes maintain it atomically.
        migration.CommandText=$"""
            CREATE TRIGGER IF NOT EXISTS files_body_metadata_ai AFTER INSERT ON files BEGIN
                UPDATE files SET body_chars=length(new.body),body_has_text=CASE WHEN length(trim(new.body,{whitespace}))>0 THEN 1 ELSE 0 END WHERE id=new.id;
            END;
            CREATE TRIGGER IF NOT EXISTS files_body_metadata_au AFTER UPDATE OF body ON files BEGIN
                UPDATE files SET body_chars=length(new.body),body_has_text=CASE WHEN length(trim(new.body,{whitespace}))>0 THEN 1 ELSE 0 END WHERE id=new.id;
            END;
            CREATE INDEX IF NOT EXISTS files_body_metadata ON files(root,name,path,stamp,bytes,body_chars,body_version,content_epoch,body_stamp) WHERE body_has_text=1;
            """;
        migration.ExecuteNonQuery();
    }
}
