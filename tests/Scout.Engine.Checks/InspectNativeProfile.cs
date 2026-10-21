using System.Text.Json;
using Scout;
internal static partial class Program
{
    static async Task InspectNativeProfile(string directory)
    {
        directory=Path.GetFullPath(directory);
        using var settings=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory,"settings.json")));
        string Read(string name,string fallback="")=>settings.RootElement.TryGetProperty(name,out var value)?value.GetString()??fallback:fallback;
        if(Read("SemanticBackend")!="LlamaCpp")throw new InvalidOperationException("El perfil habitual no selecciona llama.cpp.");
        // Resolve and verify the actual runtime/model, but never open a personal database.
        var temporary=Path.Combine(Path.GetTempPath(),"ScoutProfileProbe-"+Guid.NewGuid().ToString("N"));
        var options=new SemanticEngineOptions("LlamaCpp",Read("SemanticDevice","Auto"),Read("SemanticNativeDevice","Auto"),Read("SemanticNativeRuntimePath"),Read("SemanticNativeModelPath"),Read("SemanticMode","Equilibrado"));
        var paths=NativeSemanticEngineAdapter.ResolveRuntimePaths(options,Path.Combine(Environment.CurrentDirectory,"app"));
        using var session=new SemanticEngineSession(options with{NativeRuntimePath=paths.RuntimePath,NativeModelPath=paths.ModelPath},temporary);
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var info=await session.Info(timeout.Token);
        var result=new{verified=true,backend="llama.cpp",profile=info.Profile,dimension=info.Dimension,device=session.DeviceDescription,index=SemanticEngineSession.NativeStorePath(directory,info.Profile),embeddings_generated=0,personal_database_opened=false};
        var output=Path.Combine(Environment.CurrentDirectory,"docs/qa-section1-current/personal-native-profile.json");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        await File.WriteAllTextAsync(output,JsonSerializer.Serialize(result,new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine(JsonSerializer.Serialize(result));
    }
}
