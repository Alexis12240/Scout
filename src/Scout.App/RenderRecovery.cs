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
    static string Cache=>Path.Combine(Scout.Core.ScoutSettings.DataDirectory,"render-recovery.json");
    internal static void ApplyCached()
    {
        try
        {
            if(!File.Exists(Cache)||new FileInfo(Cache).Length>16384)return;
            var evidence=JsonSerializer.Deserialize<Evidence>(File.ReadAllText(Cache));
            if(evidence is not null&&SameDriver(evidence))Apply(evidence);
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException or ArgumentException){}
    }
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
                string temporary=Cache+"."+Guid.NewGuid().ToString("N")+".tmp";
                try{File.WriteAllText(temporary,JsonSerializer.Serialize(evidence));File.Move(temporary,Cache,true);}finally{if(File.Exists(temporary))File.Delete(temporary);}
                var dispatcher=Application.Current.Dispatcher;
                if(!dispatcher.HasShutdownStarted)await dispatcher.InvokeAsync(()=>Apply(evidence));
                return;
            }
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or EventLogException or JsonException or ArgumentException or FormatException or OverflowException or InvalidOperationException){}
    });
}
