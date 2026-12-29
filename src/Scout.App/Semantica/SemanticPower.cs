using System;
using System.Runtime.InteropServices;
namespace Scout;

// Sampling is cheap and does not enumerate/wake a discrete GPU. Unknown power
// state keeps the last choice; a cold unknown state takes the saving path.
internal static class SemanticPower
{
    [StructLayout(LayoutKind.Sequential)]struct Status
    {public byte Ac,Battery,Percent,Flag;public uint Life,FullLife;}
    [DllImport("kernel32.dll")]static extern bool GetSystemPowerStatus(out Status status);
    internal static bool? OnBattery()
    {try{return GetSystemPowerStatus(out var s)?s.Ac switch{0=>true,1=>false,_=>null}:null;}catch{return null;}}
}
internal sealed class SemanticPowerGate
{
    bool? applied,candidate;DateTimeOffset candidateSince,lastSwitch;
    internal bool Resolve(bool? observed,DateTimeOffset now)
    {
        if(applied is null){applied=observed??true;candidate=applied;lastSwitch=candidateSince=now;return applied.Value;}
        if(observed is null)return applied.Value;
        if(candidate!=observed){candidate=observed;candidateSince=now;}
        if(candidate!=applied&&now-candidateSince>=TimeSpan.FromSeconds(10)&&now-lastSwitch>=TimeSpan.FromSeconds(30))
        {applied=candidate;lastSwitch=now;}
        return applied.Value;
    }
}
