using System.Text.Json;
if(!args.SequenceEqual(new[]{"--run"}))return 2;
// Test-only harmless child: no hooks, task, elevated operation or personal data.
bool clean=Environment.GetEnvironmentVariable("DOTNET_STARTUP_HOOKS") is null
 && Environment.GetEnvironmentVariable("CORECLR_PROFILER_PATH") is null
 && Environment.GetEnvironmentVariable("SCOUT_UNTRUSTED_FIXTURE") is null
 && Environment.GetEnvironmentVariable("CORECLR_ENABLE_PROFILING")=="0"
 && Environment.GetEnvironmentVariable("DOTNET_EnableDiagnostics")=="0";
File.WriteAllText("launcher-fixture.json",JsonSerializer.Serialize(new{Clean=clean,FixedArguments=true,WindowsDirectory=Environment.GetEnvironmentVariable("SystemRoot")}));
return clean?0:1;
