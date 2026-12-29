using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Xml.Linq;
namespace Scout;
internal static class RenderRecovery
{
    internal sealed record Evidence(string Module,string Driver,long Length,long WriteTicks,long Record);
    internal static string Status {get;private set;}="WPF: automatic rendering";
    static readonly HashSet<string> GraphicsModules=new(StringComparer.OrdinalIgnoreCase)
    {"atidxx64.dll","atiumd64.dll","nvwgf2umx.dll","nvldumdx.dll","igd10iumd64.dll","igd12umd64.dll","igdumd64.dll","igc64.dll","d3d9.dll","d3d11.dll","wpfgfx_cor3.dll"};
    internal static bool GraphicsFault(string module)=>GraphicsModules.Contains(module);
    internal static bool SameDriver(Evidence value)
    {
        if(!GraphicsFault(value.Module)||!Path.IsPathFullyQualified(value.Driver)||!string.Equals(Path.GetFileName(value.Driver),value.Module,StringComparison.OrdinalIgnoreCase))return false;
        string system=Path.TrimEndingDirectorySeparator(Environment.SystemDirectory)+Path.DirectorySeparatorChar;
        if(!Path.GetFullPath(value.Driver).StartsWith(system,StringComparison.OrdinalIgnoreCase))return false;
        var file=new FileInfo(value.Driver);return file.Exists&&file.Length==value.Length&&file.LastWriteTimeUtc.Ticks==value.WriteTicks;
    }
    /// <summary>One hardware-rendering trial per recorded crash. Software rendering
    /// costs every frame (Acrylic, animations, scrolling) on the CPU, so a single crash
    /// earns one controlled retry on the same driver; a crash during that trial makes
    /// software rendering permanent until the driver binary changes.</summary>
    internal sealed record Trial(Evidence Evidence,DateTime StartedUtc,bool Failed);
    static bool SameBinary(Evidence a,Evidence b)=>string.Equals(a.Driver,b.Driver,StringComparison.OrdinalIgnoreCase)&&a.Length==b.Length&&a.WriteTicks==b.WriteTicks;
    static string Cache=>Path.Combine(Scout.Core.ScoutSettings.DataDirectory,"render-recovery.json");
    static string TrialCache=>Path.Combine(Scout.Core.ScoutSettings.DataDirectory,"render-recovery-trial.json");
    internal static void ApplyCached()
    {
        try
        {
            if(!File.Exists(Cache)||new FileInfo(Cache).Length>16384)return;
            var evidence=JsonSerializer.Deserialize<Evidence>(File.ReadAllText(Cache));
            if(evidence is null||!SameDriver(evidence))return;
            var trial=ReadTrial();
            bool sameBinary=trial is not null&&SameBinary(trial.Evidence,evidence);
            if(sameBinary&&trial!.Failed){Apply(evidence);return;}
            if(!sameBinary||trial!.Evidence.Record!=evidence.Record)
            {
                WriteAtomic(TrialCache,JsonSerializer.Serialize(new Trial(evidence,DateTime.UtcNow,false)));
                Status="WPF: hardware rendering trial after recorded UI graphics crash ("+evidence.Module+", event "+evidence.Record+"); a repeat crash returns to software compatibility.";
                return;
            }
            Status="WPF: hardware rendering kept since "+trial!.StartedUtc.ToLocalTime().ToString("g")+" trial after recorded crash ("+evidence.Module+", event "+evidence.Record+").";
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException or ArgumentException){}
    }
    static Trial? ReadTrial()
    {
        try{return File.Exists(TrialCache)&&new FileInfo(TrialCache).Length<=4096?JsonSerializer.Deserialize<Trial>(File.ReadAllText(TrialCache)):null;}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException){return null;}
    }
    static void WriteAtomic(string path,string text)
    {
        string temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{File.WriteAllText(temporary,text);File.Move(temporary,path,true);}finally{if(File.Exists(temporary))File.Delete(temporary);}
    }
    /// <summary>A newly observed crash on the same driver after a trial began ends the
    /// trial; the original crash (same record) or one older than the trial does not.</summary>
    internal static bool EndsTrial(Trial? trial,Evidence crash,DateTime crashUtc)=>trial is {Failed:false}&&SameBinary(trial.Evidence,crash)&&crash.Record!=trial.Evidence.Record&&crashUtc>=trial.StartedUtc;
    static void Apply(Evidence evidence)
    {
        RenderOptions.ProcessRenderMode=RenderMode.SoftwareOnly;
        Status="WPF: software compatibility after recorded UI graphics crash ("+evidence.Module+", event "+evidence.Record+"). Semantic GPU unchanged.";
    }
    internal static Task ObserveAsync()=>Task.Run(async()=>
    {
        try
        {
            string ledger=Path.Combine(Scout.Core.ScoutSettings.DataDirectory,StartupLaunchReceipt.FileName);
            if(!File.Exists(ledger)||new FileInfo(ledger).Length>128*1024)return;
            var history=JsonSerializer.Deserialize<StartupLaunchReceipt.Ledger>(File.ReadAllText(ledger));
            var sessions=history?.Events.GroupBy(e=>e.ProcessId).ToDictionary(g=>g.Key,g=>g.Min(e=>e.Utc));
            if(sessions is null)return;
            using var reader=new EventLogReader(new EventLogQuery("Application",PathType.LogName,"*[System[(EventID=1000)]]"){ReverseDirection=true});
            for(int i=0;i<64;i++)
            {
                using var entry=reader.ReadEvent();if(entry is null)return;
                if(entry.TimeCreated is DateTime time&&time.ToUniversalTime()<DateTime.UtcNow.AddDays(-2))return;
                var xml=XElement.Parse(entry.ToXml());XNamespace ns=xml.Name.Namespace;
                var fields=xml.Element(ns+"EventData")?.Elements(ns+"Data").ToDictionary(e=>(string?)e.Attribute("Name")??"",e=>e.Value);
                if(fields is null||!fields.TryGetValue("ModuleName",out string? module)||!GraphicsFault(module)||!fields.TryGetValue("AppPath",out string? app)||!string.Equals(app,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase))continue;
                if(!fields.TryGetValue("ProcessId",out string? raw))continue;
                int pid=raw.StartsWith("0x",StringComparison.OrdinalIgnoreCase)?Convert.ToInt32(raw[2..],16):int.Parse(raw);
                if(!sessions.TryGetValue(pid,out var started)||entry.TimeCreated is not DateTime at||at.ToUniversalTime()<started.UtcDateTime)continue;
                if(!fields.TryGetValue("ModulePath",out string? path))continue;
                var file=new FileInfo(path);if(!file.Exists)continue;
                var evidence=new Evidence(module,file.FullName,file.Length,file.LastWriteTimeUtc.Ticks,entry.RecordId??0);
                if(!SameDriver(evidence))continue;
                var trial=ReadTrial();
                // Already permanent for this binary, or the crash that started the trial.
                if(trial is {Failed:true}&&SameBinary(trial.Evidence,evidence))return;
                if(trial is {Failed:false}&&trial.Evidence.Record==evidence.Record)return;
                WriteAtomic(Cache,JsonSerializer.Serialize(evidence));
                if(EndsTrial(trial,evidence,at.ToUniversalTime()))WriteAtomic(TrialCache,JsonSerializer.Serialize(new Trial(evidence,trial!.StartedUtc,true)));
                var dispatcher=Application.Current.Dispatcher;
                if(!dispatcher.HasShutdownStarted)await dispatcher.InvokeAsync(()=>Apply(evidence));
                return;
            }
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or EventLogException or JsonException or ArgumentException or FormatException or OverflowException or InvalidOperationException){}
    });
}
