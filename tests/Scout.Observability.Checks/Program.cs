using Scout.Core;
using System.Text.Json;

var telemetry = new SearchTelemetry(3);
foreach(var time in new[]{10,20,30,40}) telemetry.Record(SearchStage.Lexical, time, 7);
telemetry.Record(SearchStage.Lexical, 1000, outcome:SearchOutcome.Cancelled);
telemetry.Record(SearchStage.Lexical, 2000, outcome:SearchOutcome.Failed);
var s=telemetry.Snapshot().Stages.Single();
if(s.WindowSamples!=3 || s.P50Milliseconds!=30 || s.P95Milliseconds!=40 || s.Samples!=6 || s.Cancelled!=1 || s.Failed!=1 || s.LastCandidates!=7)
    throw new Exception("Bounded percentiles and outcome accounting failed");
Parallel.For(0,1000,_=>telemetry.Record(SearchStage.Names,1));
if(telemetry.Snapshot().Stages.Single(x=>x.Stage==SearchStage.Names).Completed!=1000) throw new Exception("Concurrent counters lost");
var path=Path.Combine(Path.GetTempPath(),"scout-telemetry-"+Guid.NewGuid().ToString("N"),"metrics.json");
try
{
    SearchTelemetry.SaveSnapshot(path,telemetry.Snapshot());
    using var document=JsonDocument.Parse(File.ReadAllText(path));
    if(document.RootElement.GetProperty("Version").GetInt32()!=1 || document.RootElement.GetProperty("Stages").GetArrayLength()!=2) throw new Exception("Persistence contract failed");
    if(Directory.GetFiles(Path.GetDirectoryName(path)!,"*.tmp").Length!=0) throw new Exception("Temporary output leaked");
}
finally { if(Directory.Exists(Path.GetDirectoryName(path))) Directory.Delete(Path.GetDirectoryName(path)!,true); }
Console.WriteLine("PASS bounded percentiles, cancellation/error separation, concurrent counters and atomic persistence");
