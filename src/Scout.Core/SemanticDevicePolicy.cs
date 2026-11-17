namespace Scout.Core;

public enum SemanticDevicePreference { Auto, Nvidia, Integrated, Cpu, Unknown }
public enum SemanticAdapterKind { Cpu, Nvidia, Integrated }
public enum SemanticBackend { Unavailable, PytorchCpu, PytorchCuda, LlamaCppCpu, LlamaCppVulkan }

/// <summary>A backend/device/profile combination verified by the caller, not mere hardware detection.</summary>
public sealed record SemanticDeviceCapability(string DeviceId,string DisplayName,SemanticAdapterKind Adapter,
    SemanticBackend Backend,string ProfileId,bool Validated);
public sealed record SemanticDeviceRequest(string? Preference,bool OnBattery,string RequiredProfileId);
public sealed record SemanticDeviceSelection(bool Available,string? DeviceId,string? DisplayName,
    SemanticBackend Backend,string ProfileId,string Reason);

/// <summary>Persist only in the owning session. All timestamps are supplied by the caller.</summary>
public sealed record SemanticDevicePolicyState(SemanticDeviceSelection? Applied=null,
    DateTimeOffset? LastAppliedAt=null,SemanticDevicePreference Preference=SemanticDevicePreference.Unknown,
    SemanticDeviceSelection? Pending=null,DateTimeOffset? PendingSince=null,bool PendingImmediate=false);
public sealed record SemanticDeviceTransition(SemanticDevicePolicyState State,SemanticDeviceSelection Recommended,
    bool SwitchNow,bool PendingSafeSwitch,string Reason);

/// <summary>Pure policy; performs no probing, process creation, index writes or worker disposal.</summary>
public static class SemanticDevicePolicy
{
    public static readonly TimeSpan StabilityDelay=TimeSpan.FromSeconds(10);
    public static readonly TimeSpan MinimumResidence=TimeSpan.FromSeconds(30);

    public static SemanticDevicePreference ParsePreference(string? value)=>value?.Trim().ToUpperInvariant() switch
    {
        null or "" or "AUTO" or "AUTO CON INTEGRADA"=>SemanticDevicePreference.Auto,
        "GPU" or "DEDICADA" or "DISCRETE" or "NVIDIA" or "CUDA"=>SemanticDevicePreference.Nvidia,
        "INTEGRADA" or "INTEGRATED"=>SemanticDevicePreference.Integrated,
        "CPU"=>SemanticDevicePreference.Cpu,
        _=>SemanticDevicePreference.Unknown
    };

    public static SemanticDeviceSelection Select(SemanticDeviceRequest request,IEnumerable<SemanticDeviceCapability> capabilities)
    {
        ArgumentNullException.ThrowIfNull(request);ArgumentNullException.ThrowIfNull(capabilities);
        if(string.IsNullOrWhiteSpace(request.RequiredProfileId))throw new ArgumentException("An exact compatible index profile is required.",nameof(request));
        var proven=capabilities.Where(c=>Eligible(c,request.RequiredProfileId)).OrderBy(c=>BackendOrder(c.Backend)).ThenBy(c=>c.DeviceId,StringComparer.Ordinal).ToArray();
        SemanticDeviceCapability? Find(SemanticAdapterKind kind)=>proven.FirstOrDefault(c=>c.Adapter==kind);
        var preference=ParsePreference(request.Preference);
        bool integratedAuto=request.Preference?.Trim().Equals(NativeDevices.AutoIntegrated,StringComparison.OrdinalIgnoreCase)==true;
        SemanticDeviceCapability? chosen;string reason;
        switch(preference)
        {
            case SemanticDevicePreference.Auto:
                if(request.OnBattery)
                {
                    chosen=(integratedAuto?Find(SemanticAdapterKind.Integrated):null)??Find(SemanticAdapterKind.Cpu)??Find(SemanticAdapterKind.Nvidia);
                    reason=chosen?.Adapter switch
                    {
                        SemanticAdapterKind.Integrated=>"Auto en batería: integrada con Vulkan y perfil compatibles validados.",
                        SemanticAdapterKind.Cpu=>integratedAuto?"Auto con integrada en batería: CPU compatible; no hay integrada con Vulkan y perfil validados. No se activa NVIDIA.":"Auto en batería: CPU compatible por política conservadora; la integrada requiere una selección expresa y no se afirma ahorro energético.",
                        SemanticAdapterKind.Nvidia=>"Auto en batería: NVIDIA es la única opción validada compatible; CPU e integrada no están disponibles.",
                        _=>"Auto en batería: no hay un motor validado compatible con este índice."
                    };
                }
                else
                {
                    chosen=Find(SemanticAdapterKind.Nvidia)??(integratedAuto?Find(SemanticAdapterKind.Integrated):null)??Find(SemanticAdapterKind.Cpu);
                    reason=chosen?.Adapter switch
                    {
                        SemanticAdapterKind.Nvidia=>"Auto con alimentación de red: GPU dedicada validada para el perfil actual.",
                        SemanticAdapterKind.Integrated=>"Auto con alimentación de red: integrada Vulkan validada; GPU dedicada compatible no disponible.",
                        SemanticAdapterKind.Cpu=>integratedAuto?"Auto con alimentación de red: CPU compatible; no hay GPU validada para este perfil.":"Auto con alimentación de red: CPU compatible; no hay GPU dedicada validada y la integrada requiere selección expresa.",
                        _=>"Auto con alimentación de red: no hay un motor validado compatible con este índice."
                    };
                }
                break;
            case SemanticDevicePreference.Nvidia:
                chosen=Find(SemanticAdapterKind.Nvidia)??Find(SemanticAdapterKind.Cpu);
                reason=chosen?.Adapter==SemanticAdapterKind.Nvidia?"NVIDIA elegida explícitamente; backend y perfil validados.":"NVIDIA solicitada sin backend y perfil compatibles validados; "+Fallback(chosen);
                break;
            case SemanticDevicePreference.Integrated:
                chosen=Find(SemanticAdapterKind.Integrated)??Find(SemanticAdapterKind.Cpu);
                reason=chosen?.Adapter==SemanticAdapterKind.Integrated?"Integrada elegida explícitamente con Vulkan y perfil compatibles validados.":"Integrada solicitada sin Vulkan y perfil compatibles validados; "+Fallback(chosen);
                break;
            case SemanticDevicePreference.Cpu:
                chosen=Find(SemanticAdapterKind.Cpu);reason=chosen is not null?"CPU elegida explícitamente para el perfil actual.":"CPU solicitada sin un backend validado compatible con este índice.";
                break;
            default:
                chosen=Find(SemanticAdapterKind.Cpu);reason="Preferencia desconocida; "+Fallback(chosen);break;
        }
        return new(chosen is not null,chosen?.DeviceId,chosen?.DisplayName,chosen?.Backend??SemanticBackend.Unavailable,request.RequiredProfileId,reason);
    }

    public static SemanticDeviceTransition Evaluate(SemanticDevicePolicyState? state,SemanticDeviceRequest request,
        IEnumerable<SemanticDeviceCapability> capabilities,DateTimeOffset now,bool safeBoundary)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        state??=new();var snapshot=capabilities.ToArray();var target=Select(request,snapshot);var preference=ParsePreference(request.Preference);
        if(Same(state.Applied,target))return new(state with{Pending=null,PendingSince=null,PendingImmediate=false,Preference=preference},target,false,false,"El motor actual ya coincide con la política.");
        bool requestedChange=state.Preference!=SemanticDevicePreference.Unknown&&state.Preference!=preference;
        bool activeLost=state.Applied is {Available:true} active&&!snapshot.Any(c=>Eligible(c,request.RequiredProfileId)&&Same(active,Selection(c)));
        bool samePending=Same(state.Pending,target);
        bool immediate=state.Applied is null or {Available:false}||requestedChange||activeLost||(samePending&&state.PendingImmediate);
        var since=samePending?state.PendingSince??now:now;
        var pending=state with{Preference=preference,Pending=target,PendingSince=since,PendingImmediate=immediate};
        if(!safeBoundary)return new(pending,target,false,true,"Cambio pendiente: terminar el lote o la consulta activa antes de sustituir el motor.");
        if(!immediate&&(now-since<StabilityDelay||state.LastAppliedAt is DateTimeOffset appliedAt&&now-appliedAt<MinimumResidence))
            return new(pending,target,false,true,"Cambio pendiente: estabilizar alimentación durante 10 s y respetar 30 s entre cambios automáticos.");
        return new(new(target,now,preference),target,true,false,target.Available?"Aplicar la selección validada en este límite seguro.":"Detener el uso del motor en este límite seguro: no hay backend compatible validado.");
    }

    static string Fallback(SemanticDeviceCapability? chosen)=>chosen is null?"no hay una alternativa CPU compatible disponible.":"se utiliza CPU compatible como alternativa explícita.";
    static int BackendOrder(SemanticBackend backend)=>backend switch{SemanticBackend.PytorchCuda=>0,SemanticBackend.LlamaCppVulkan=>1,SemanticBackend.PytorchCpu=>2,SemanticBackend.LlamaCppCpu=>3,_=>99};
    static bool Eligible(SemanticDeviceCapability capability,string profile)=>capability.Validated&&!string.IsNullOrWhiteSpace(capability.DeviceId)&&capability.ProfileId==profile&&(capability.Adapter switch
    {
        SemanticAdapterKind.Cpu=>capability.Backend is SemanticBackend.PytorchCpu or SemanticBackend.LlamaCppCpu,
        SemanticAdapterKind.Nvidia=>capability.Backend is SemanticBackend.PytorchCuda or SemanticBackend.LlamaCppVulkan,
        SemanticAdapterKind.Integrated=>capability.Backend==SemanticBackend.LlamaCppVulkan,
        _=>false
    });
    static SemanticDeviceSelection Selection(SemanticDeviceCapability c)=>new(true,c.DeviceId,c.DisplayName,c.Backend,c.ProfileId,"");
    static bool Same(SemanticDeviceSelection? first,SemanticDeviceSelection? second)=>first is not null&&second is not null&&first.Available==second.Available&&first.DeviceId==second.DeviceId&&first.Backend==second.Backend&&first.ProfileId==second.ProfileId;
}
