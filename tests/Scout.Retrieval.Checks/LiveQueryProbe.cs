using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Scout.Core;

static class LiveQueryProbe
{
    public static void Run(string data,string output)
    {
        data=Path.GetFullPath(data);output=Path.GetFullPath(output);
        if(!data.Equals(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Scout"),StringComparison.OrdinalIgnoreCase)||File.Exists(output))throw new ArgumentException("Use the live Scout data directory and a new report path.");
        using var settings=JsonDocument.Parse(File.ReadAllText(Path.Combine(data,"settings.json")));
        string[] Values(string name)=>settings.RootElement.GetProperty(name).EnumerateArray().Select(x=>x.GetString()!).ToArray();
        var index=new IndexStore(Path.Combine(data,"index.sqlite"),readOnly:true);index.ConfigureAccess(Values("Roots"),Values("ExcludedFolders"));
        string database=Directory.GetFiles(data,"semantic-native-*.sqlite").Single();
        using var connection=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=database,Mode=SqliteOpenMode.ReadOnly}.ToString());connection.Open();
        using var command=connection.CreateCommand();command.CommandText="SELECT profile FROM semantic_documents GROUP BY profile";string profile=(string)command.ExecuteScalar()!;
        var vectors=new SemanticStore(database,readOnly:true);var query=new float[256];query[0]=1;
        var rows=new List<object>();using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        for(int pass=0;pass<2;pass++)
        {
            var clock=Stopwatch.StartNew();var snapshot=index.CreateSemanticEligibility(deadline.Token);var eligible=vectors.CurrentPaths(snapshot.Documents,profile);double preparation=clock.Elapsed.TotalMilliseconds;clock.Restart();
            var hits=vectors.Search(query,profile,256,null,deadline.Token,eligible,100,snapshot.CanAdmit);
            rows.Add(new{pass,preparation_ms=preparation,search_ms=clock.Elapsed.TotalMilliseconds,documents=eligible.Count,hits=hits.Count,detail=vectors.LastSearchTiming,snapshot=vectors.LastSnapshotTiming,cache=vectors.SearchCacheState.ToString()});
        }
        string core=typeof(SemanticStore).Assembly.Location;
        var report=new{scope="Live read-only SQLite stores with concurrent writers possible; fixed unit query, not relevance or UI/model latency; no document text/paths in output",inference=false,core_sha256=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(core))),peak_working_set=Process.GetCurrentProcess().PeakWorkingSet64,rows};
        File.WriteAllText(output,JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));Console.WriteLine(JsonSerializer.Serialize(report));
    }
}
