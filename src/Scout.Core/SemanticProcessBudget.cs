namespace Scout.Core;

// CPU/commit limits are enforced by the native Windows job. Host and GPU
// observations stop further admission; they are not allocator hard limits.
public sealed record SemanticProcessBudget(long HostPrivateBytes=1024L*1024*1024,long GpuBytes=1536L*1024*1024,long ModelWorkingSetBytes=2L*1024*1024*1024)
{
    public static SemanticProcessBudget FromEnvironment(long gpuDefault=1536L*1024*1024,long modelDefault=2L*1024*1024*1024)=>new(Read("SCOUT_HOST_PRIVATE_BYTES",1024L*1024*1024),Read("SCOUT_GPU_BYTES",gpuDefault),Read("SCOUT_MODEL_WORKING_SET_BYTES",modelDefault));
    static long Read(string name,long fallback)
    {
        var value=Environment.GetEnvironmentVariable(name);if(string.IsNullOrWhiteSpace(value))return fallback;
        if(!long.TryParse(value,out var bytes)||bytes<64L*1024*1024||bytes>8L*1024*1024*1024)throw new InvalidDataException(name+": 64 MiB a 8 GiB.");return bytes;
    }
    public string? Violation(long hostPrivate,long? gpuDedicated,long? gpuShared,long? modelWorkingSet=null)
    {
        if(modelWorkingSet>ModelWorkingSetBytes)return "RAM working set del motor supera el presupuesto supervisado";
        if(hostPrivate>HostPrivateBytes)return "RAM privada del lanzador supera el presupuesto supervisado";
        if(gpuDedicated is long dedicated&&gpuShared is long shared&&dedicated+shared>GpuBytes)return "Memoria GPU del motor supera el presupuesto supervisado";
        return null;
    }
}
