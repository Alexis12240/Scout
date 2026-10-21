using Microsoft.Data.Sqlite;
namespace Scout.Core;
internal static class DerivedRevision
{
    internal static void Initialize(SqliteConnection db){using var c=db.CreateCommand();c.CommandText="CREATE TABLE IF NOT EXISTS derived_revision(path TEXT COLLATE NOCASE PRIMARY KEY,epoch INTEGER NOT NULL)";c.ExecuteNonQuery();}
    internal static long Epoch(SqliteConnection db,string path,SqliteTransaction? tx=null){using var c=db.CreateCommand();c.Transaction=tx;c.CommandText="SELECT epoch FROM derived_revision WHERE path=$p";c.Parameters.AddWithValue("$p",path);return Convert.ToInt64(c.ExecuteScalar()??0L);}
    internal static bool Matches(SqliteConnection db,IndexedDocument d,SqliteTransaction? tx=null)=>Epoch(db,d.Path,tx)==d.RevisionEpoch;
    internal static void Mark(SqliteConnection db,SqliteTransaction tx,string path,long epoch){using var c=db.CreateCommand();c.Transaction=tx;c.CommandText="INSERT INTO derived_revision VALUES($p,$e) ON CONFLICT(path) DO UPDATE SET epoch=excluded.epoch";c.Parameters.AddWithValue("$p",path);c.Parameters.AddWithValue("$e",epoch);c.ExecuteNonQuery();}
}
