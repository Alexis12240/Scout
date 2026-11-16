using Microsoft.Data.Sqlite;
using Scout.Core;

// A fresh temporary folder with a corpus root and an index path. Never touches
// the user's index; disposal clears pooled connections before deleting.
sealed class Fixture : IDisposable
{
    public string Folder { get; } = Path.Combine(Path.GetTempPath(), "scout-catalog-store-" + Guid.NewGuid().ToString("N"));
    public string Root { get; }
    public string Database { get; }

    public Fixture()
    {
        Root = Path.Combine(Folder, "root");
        Directory.CreateDirectory(Root);
        Database = Path.Combine(Folder, "index.sqlite");
    }

    public string Write(string relative, string text = "x")
    {
        string path = Path.Combine(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    // Unpooled so a check's raw connection never shares state with the store.
    public SqliteConnection Raw(bool readOnly = false)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Database,
            Pooling = false,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate
        }.ToString());
        db.Open();
        return db;
    }

    public long Scalar(string sql)
    {
        using var db = Raw();
        using var c = db.CreateCommand();
        c.CommandText = sql;
        return Convert.ToInt64(c.ExecuteScalar());
    }

    public void Execute(string sql)
    {
        using var db = Raw();
        using var c = db.CreateCommand();
        c.CommandText = sql;
        c.ExecuteNonQuery();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(Folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

sealed class Inline(Action<IndexProgress> action) : IProgress<IndexProgress>
{
    public void Report(IndexProgress value) => action(value);
}
