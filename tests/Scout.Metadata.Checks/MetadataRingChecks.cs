using Microsoft.Data.Sqlite;
using Scout.Core;

static class MetadataRingChecks
{
    public static async Task Run(string fixture,Action<bool,string> check)
    {
        var root=Path.Combine(fixture,"ring-library");Directory.CreateDirectory(root);
        var file=Path.Combine(root,"music-library-respaldo.json");File.WriteAllText(file,"{}");
        var database=Path.Combine(fixture,"ring.sqlite");var store=new IndexStore(database);store.ConfigureAccess([root]);
        await store.UpdatePathsAsync([file],[root]);
        using(var db=new SqliteConnection("Data Source="+database))
        {
            db.Open();using var command=db.CreateCommand();
            // Fill every slot, as in a real catalogue with more than 8192 deltas.
            // The next production UPSERT must replace its slot atomically.
            command.CommandText="""
                WITH RECURSIVE n(value) AS (SELECT 1 UNION ALL SELECT value+1 FROM n WHERE value<8192)
                INSERT OR REPLACE INTO catalog_metadata_changes SELECT value%8192,value,'fixture',NULL FROM n;
                UPDATE catalog_metadata_generation SET revision=8192;
                DROP TRIGGER catalog_metadata_location_UPDATE;
                CREATE TRIGGER catalog_metadata_location_UPDATE AFTER UPDATE ON catalog_location
                BEGIN UPDATE catalog_metadata_generation SET revision=revision+1;
                    INSERT OR REPLACE INTO catalog_metadata_changes SELECT revision%8192,revision,new.path,old.path FROM catalog_metadata_generation;
                END;
                PRAGMA user_version=0;
                """;command.ExecuteNonQuery();
        }
        // Open a catalogue carrying the old broken trigger; migration must repair
        // its definition without resetting the ring identity or generation.
        store=new IndexStore(database);store.ConfigureAccess([root]);
        using(var db=new SqliteConnection("Data Source="+database))
        {
            db.Open();using var command=db.CreateCommand();command.CommandText="SELECT revision FROM catalog_metadata_generation";
            check(Convert.ToInt64(command.ExecuteScalar())==8192,"legacy ring trigger migration preserves the confirmed generation");
        }
        File.AppendAllText(file," ");await store.UpdatePathsAsync([file],[root]);
        check(store.CatalogMetadataForPaths([file]).Single().Bytes==3,"full delta ring allows production metadata UPSERT after a file changes");
        using(var db=new SqliteConnection("Data Source="+database))
        {
            db.Open();using var command=db.CreateCommand();
            command.CommandText="SELECT count(*) FROM catalog_metadata_changes";
            check(Convert.ToInt64(command.ExecuteScalar())==8192,"delta ring remains bounded after wraparound");
            command.CommandText="SELECT revision FROM catalog_metadata_generation";long generation=Convert.ToInt64(command.ExecuteScalar());
            new IndexStore(database);
            check(Convert.ToInt64(command.ExecuteScalar())==generation,"reopening trigger migration preserves delta generation and existing catalogue");
            command.CommandText="INSERT INTO search(search,rank) VALUES('integrity-check',1)";command.ExecuteNonQuery();
            check(true,"FTS remains consistent after ring wraparound");
        }
    }
}
