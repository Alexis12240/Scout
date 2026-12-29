namespace Scout.Core;

// CPU/commit limits are enforced by the native Windows job. Host and GPU
// observations stop further admission; they are not allocator hard limits.
public sealed record SemanticProcessBudget(long HostPrivateBytes=1024L*1024*1024,long GpuBytes=1536L*1024*1024,long ModelWorkingSetBytes=2L*1024*1024*1024,bool GpuExplicit=false)
{
    /// <summary>GPU memory (dedicated+shared) the engine process held at its first sample
    /// after loading: weights, KV cache and the worst-case compute buffers llama.cpp reserves
    /// when it creates the context. Null until that sample exists.</summary>
    public long? GpuBaselineBytes{get;init;}
    /// <summary>Growth allowed above the footprint at load before admission stops.</summary>
    public static long GpuHeadroom(long baseline)=>Math.Max(512L*1024*1024,baseline/4);
    /// <summary>
    /// The GPU limit in force. A fixed figure cannot fit every engine configuration: a
    /// worker with a 4096-token context, 4096-token microbatches and 16 sequences reserved
    /// 1,511 MB at load, so a 1,536 MB limit kept it permanently "under pressure" (batches of
    /// one, 150 ms pauses) and any spike stopped the pass. The configured figure stays the
    /// floor; once the footprint at load is known the limit is that footprint plus headroom.
    /// An explicit SCOUT_GPU_BYTES is never raised.
    /// </summary>
    public long EffectiveGpuBytes=>GpuExplicit||GpuBaselineBytes is not long baseline?GpuBytes:Math.Max(GpuBytes,baseline+GpuHeadroom(baseline));
    /// <summary>Pressure means growth: half the headroom above the footprint at load, or
    /// 80 % of the configured limit before that footprint is known or when it is explicit.</summary>
    public bool GpuPressure(long used)=>!GpuExplicit&&GpuBaselineBytes is long baseline&&EffectiveGpuBytes>GpuBytes
        ?used>baseline+GpuHeadroom(baseline)/2
        :used>EffectiveGpuBytes*.8;
    public static SemanticProcessBudget FromEnvironment(long gpuDefault=1536L*1024*1024,long modelDefault=2L*1024*1024*1024)=>
        new(Read("SCOUT_HOST_PRIVATE_BYTES",1024L*1024*1024),Read("SCOUT_GPU_BYTES",gpuDefault),Read("SCOUT_MODEL_WORKING_SET_BYTES",modelDefault),
            GpuExplicit:!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SCOUT_GPU_BYTES")));
    static long Read(string name,long fallback)
    {
        var value=Environment.GetEnvironmentVariable(name);if(string.IsNullOrWhiteSpace(value))return fallback;
        if(!long.TryParse(value,out var bytes)||bytes<64L*1024*1024||bytes>8L*1024*1024*1024)throw new InvalidDataException(name+": 64 MiB a 8 GiB.");return bytes;
    }
    public string? Violation(long hostPrivate,long? gpuDedicated,long? gpuShared,long? modelWorkingSet=null)
    {
        if(modelWorkingSet>ModelWorkingSetBytes)return "RAM working set del motor supera el presupuesto supervisado";
        if(hostPrivate>HostPrivateBytes)return "RAM privada del lanzador supera el presupuesto supervisado";
        if(gpuDedicated is long dedicated&&gpuShared is long shared&&dedicated+shared>EffectiveGpuBytes)return "Memoria GPU del motor supera el presupuesto supervisado";
        return null;
    }
}
