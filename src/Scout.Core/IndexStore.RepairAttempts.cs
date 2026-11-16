using Microsoft.Data.Sqlite;
namespace Scout.Core;
public sealed partial class IndexStore
{
    static void InitializeRepairAttempts(SqliteConnection db,SqliteTransaction tx)
    {
        using var c=db.CreateCommand();c.Transaction=tx;c.CommandText="CREATE TABLE IF NOT EXISTS catalog_repair_attempt(path TEXT COLLATE NOCASE PRIMARY KEY,stamp INTEGER NOT NULL,bytes INTEGER NOT NULL,epoch INTEGER NOT NULL,version INTEGER NOT NULL,reason TEXT NOT NULL)";c.ExecuteNonQuery();
    }
    void RetainEmptyRepair(SqliteConnection db,string path,long stamp,long bytes,int epoch,int version,string reason)
    {
        using var c=db.CreateCommand();c.CommandText="INSERT INTO catalog_repair_attempt SELECT path,stamp,bytes,content_epoch,$v,$reason FROM files WHERE path=$p AND stamp=$s AND bytes=$b AND content_epoch=$e ON CONFLICT(path) DO UPDATE SET stamp=excluded.stamp,bytes=excluded.bytes,epoch=excluded.epoch,version=excluded.version,reason=excluded.reason";
        c.Parameters.AddWithValue("$p",path);c.Parameters.AddWithValue("$s",stamp);c.Parameters.AddWithValue("$b",bytes);c.Parameters.AddWithValue("$e",epoch);c.Parameters.AddWithValue("$v",version);c.Parameters.AddWithValue("$reason",reason);c.ExecuteNonQuery();
    }
    public int RetainedRepairCount()
    {
        using var db=Open();using var c=db.CreateCommand();
        db.CreateFunction<string,int>("scout_current_version",ContentReader.CurrentVersion);
        c.CommandText="SELECT count(*) FROM catalog_repair_attempt a JOIN files f ON f.path=a.path WHERE a.stamp=f.stamp AND a.bytes=f.bytes AND a.epoch=f.content_epoch AND a.version=scout_current_version(f.path)";
        return Convert.ToInt32(c.ExecuteScalar());
    }
}
