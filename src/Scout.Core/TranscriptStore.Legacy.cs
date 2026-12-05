using Microsoft.Data.Sqlite;
namespace Scout.Core;
public sealed partial class TranscriptStore
{
    internal static void InitializeLegacy(SqliteConnection db)
    {
        using var c=db.CreateCommand();
        c.CommandText="SELECT 1 FROM sqlite_master WHERE type='table' AND name='transcript_window'";
        if(c.ExecuteScalar() is null)return;
        c.CommandText="PRAGMA table_info(transcript_window)";bool exists=false;using(var rows=c.ExecuteReader())while(rows.Read())exists|=rows.GetString(1)=="validated_origin";
        if(!exists){c.CommandText="ALTER TABLE transcript_window ADD COLUMN validated_origin INTEGER NOT NULL DEFAULT 0";c.ExecuteNonQuery();}
        c.CommandText="""
            CREATE TABLE IF NOT EXISTS transcript_legacy_archive(window_id INTEGER,path TEXT,signature TEXT,profile TEXT,start REAL,end REAL,text TEXT,evidence TEXT,
                PRIMARY KEY(window_id,path,signature,profile,start));
            CREATE INDEX IF NOT EXISTS transcript_legacy_review ON transcript_window(path,signature,profile,validated_origin);
            CREATE TRIGGER IF NOT EXISTS transcript_au AFTER UPDATE OF text ON transcript_window BEGIN
                INSERT INTO transcript_fts(transcript_fts,rowid,text) VALUES('delete',old.id,old.text);
                INSERT INTO transcript_fts(rowid,text) VALUES(new.id,new.text);
            END;
            """;c.ExecuteNonQuery();
    }
    public bool NeedsLegacyReview(IndexedDocument doc,string profile)
    {
        using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT 1 FROM transcript_window WHERE path=$p AND signature=$s AND profile=$profile AND validated_origin=0 LIMIT 1";Bind(c,doc,profile);return c.ExecuteScalar() is not null;
    }
}
