using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;
public partial class MainWindow
{
    long shortcutProbeRevision;readonly object shortcutProbeGate=new();
    // One overwritten local diagnostic receipt, only for bare Win activation.
    // No typed keys, query text, window titles or document paths are recorded.
    async void QueueShortcutProbe(bool requestedVisible)
    {
        if(exiting)return;long revision=Interlocked.Increment(ref shortcutProbeRevision);
        try
        {
            await backendActivities.RunAsync(async()=>
            {
                await Task.Delay(300);if(exiting||revision!=Interlocked.Read(ref shortcutProbeRevision))return;
                var state=await Dispatcher.InvokeAsync(()=>new{Visible=IsVisible,Active=IsActive,Hook=windowsKey?.Report??(keyBridgeActive?"Auxiliar protegido del atajo conectado":"Captura no disponible"),Native.LastWindowsMaskError});
                await Task.Run(()=>
                {
                    string foreground="unavailable";
                    try{Native.GetWindowThreadProcessId(Native.GetForegroundWindow(),out uint pid);using var process=Process.GetProcessById((int)pid);foreground=process.ProcessName;}catch(ArgumentException){}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
                    lock(shortcutProbeGate)
                    {
                        if(revision!=Interlocked.Read(ref shortcutProbeRevision))return;
                        var receipt=new{AtUtc=DateTime.UtcNow,RequestedVisible=requestedVisible,state.Visible,state.Active,state.Hook,state.LastWindowsMaskError,ForegroundProcess=foreground,StartForeground=foreground.Equals("StartMenuExperienceHost",StringComparison.OrdinalIgnoreCase)};
                        string path=Path.Combine(ScoutSettings.DataDirectory,"shortcut-last-tap.json"),temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                        try{File.WriteAllText(temporary,System.Text.Json.JsonSerializer.Serialize(receipt));File.Move(temporary,path,true);}
                        finally{if(File.Exists(temporary))File.Delete(temporary);}
                    }
                });
            });
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException){}
    }
}
