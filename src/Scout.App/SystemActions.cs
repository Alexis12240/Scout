using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Threading.Tasks;
using System.Windows;
using NAudio.CoreAudioApi;
using Scout.Core;
namespace Scout;
internal static class SystemActions
{
    internal static async Task<string?> Execute(CommandSpec command,Window owner,WindowTarget previous)
    {
        var id=command.Id;
        if(WindowsSystemCommands.TryCreateLaunch(id,Environment.GetFolderPath(Environment.SpecialFolder.System),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),out var tool))
        {
            if(id=="windows-terminal"&&!File.Exists(tool!.FileName))
            {PowerShellLauncher.Open();return UiText.TranslateLabel("Windows Terminal no está disponible; se abrió PowerShell.");}
            if(!File.Exists(tool!.FileName)||tool.Arguments.Any(argument=>!File.Exists(argument)))
                throw new InvalidOperationException(UiText.TranslateLabel("Esta herramienta no está disponible en la instalación actual de Windows."));
            var start=Launcher.OpenInfo(tool.FileName);start.UseShellExecute=tool.UseShellExecute;
            foreach(string argument in tool.Arguments)start.ArgumentList.Add(argument);
            // No runas verb: Windows owns any authorization requested by its tool.
            // Shell execution can reuse an existing tool window and return no process handle.
            using var process=Launcher.Start(start);
            return "";
        }
        if(id.StartsWith("win:",StringComparison.Ordinal)){await SystemSettingsLauncher.Open(SettingsCatalog.Target(id),id,owner);return "";}
        if(id=="close-active")
        {
            if(!Native.ValidExternal(previous))throw new InvalidOperationException(UiText.TranslateLabel("No hay una ventana anterior válida. Abre Scout desde otra app con el atajo."));
            if(!Confirm(owner,UiText.Format($"¿Solicitar el cierre de «{previous.Title}»? La app puede pedir guardar cambios.")))return null;
            if(!Native.RequestClose(previous))throw new InvalidOperationException(UiText.TranslateLabel("Windows no aceptó la solicitud de cierre."));
            return UiText.TranslateLabel("Se solicitó cerrar la ventana anterior.");
        }
        if(id is "close-all" or "close-others")
        {
            if(id=="close-others" && !Native.ValidExternal(previous))throw new InvalidOperationException(UiText.TranslateLabel("No hay una ventana anterior válida para conservar."));
            var targets=Native.AppWindows().Where(t=>id!="close-others" || t.Handle!=previous.Handle).ToList();
            if(targets.Count==0)return UiText.TranslateLabel("No hay otras ventanas para cerrar.");
            if(!Confirm(owner,UiText.Format($"¿Solicitar el cierre de {targets.Count} ventanas? Las aplicaciones pueden pedir guardar cambios. No se terminarán procesos por la fuerza.")))return null;
            var accepted=targets.Count(Native.RequestClose);
            return UiText.Format($"Solicitudes de cierre enviadas: {accepted}/{targets.Count}.");
        }
        if(command.Confirm && !Confirm(owner,UiText.Language=="en-US"?$"{CommandLocalization.Title(command,UiText.Language)}?\n{CommandLocalization.Detail(command,UiText.Language)}":$"¿{command.Title}?\n{command.Detail}"))return null;
        if(id is "restart" or "shutdown" or "signout")
        {
            var args=id=="signout" ? new[]{"/l"} : new[]{id=="restart" ? "/r" : "/s","/t","0"};
            await Run(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"shutdown.exe"),args);
        }
        else if(id=="lock") { if(!Native.LockWorkStation())throw new InvalidOperationException(UiText.TranslateLabel("No se pudo bloquear la sesión.")); }
        else if(id is "sleep" or "hibernate") { if(!Native.SetSuspendState(id=="hibernate",false,false))throw new InvalidOperationException(UiText.TranslateLabel("Windows no pudo suspender/hibernar. Comprueba las opciones de energía del equipo.")); }
        else if(id=="desktop")Native.KeyChord(0x5B,0x44);
        else if(id.StartsWith("volume-") || id=="mute")
        {
            using var enumerator=new MMDeviceEnumerator();
            using var device=enumerator.GetDefaultAudioEndpoint(DataFlow.Render,Role.Multimedia);
            var endpoint=device.AudioEndpointVolume;
            if(id=="mute")endpoint.Mute=!endpoint.Mute;
            else
            {
                var level=id=="volume-up" ? endpoint.MasterVolumeLevelScalar+.1f : id=="volume-down" ? endpoint.MasterVolumeLevelScalar-.1f : int.Parse(id[7..])/100f;
                endpoint.MasterVolumeLevelScalar=Math.Clamp(level,0,1);
                // Setting volume preserves mute state; only the mute action changes it.
            }
            return UiText.Format($"Volumen: {Math.Round(endpoint.MasterVolumeLevelScalar*100)}%{(endpoint.Mute ? UiText.TranslateLabel(" · Silenciado") : "")}");
        }
        else if(id.StartsWith("brightness-"))
        {
            var percent=byte.Parse(id[11..]);
            await Task.Run(()=>
            {
                using var searcher=new ManagementObjectSearcher("root\\WMI","SELECT * FROM WmiMonitorBrightnessMethods");
                using var displays=searcher.Get();
                if(displays.Count==0)throw new InvalidOperationException(UiText.TranslateLabel("Esta pantalla no expone control de brillo WMI. Usa Ajustes de pantalla."));
                foreach(ManagementObject display in displays)using(display)display.InvokeMethod("WmiSetBrightness",new object[]{1u,percent});
            });
            return UiText.Format($"Brillo solicitado: {percent}%");
        }
        else if(id=="play-pause")Native.KeyChord(0xB3);
        else if(id=="media-next")Native.KeyChord(0xB0);
        else if(id=="media-prev")Native.KeyChord(0xB1);
        else if(id=="clipboard-clear")Clipboard.Clear();
        else if(id=="recycle-empty")
        { var result=Native.SHEmptyRecycleBin(new System.Windows.Interop.WindowInteropHelper(owner).Handle,null,0);if(result<0)System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(result);return UiText.TranslateLabel("Solicitud enviada a la papelera de Windows."); }
        else if(id=="terminal")PowerShellLauncher.Open();
        else
        {
            var target=id switch {
                "settings"=>"ms-settings:","settings-sound"=>"ms-settings:sound","settings-display"=>"ms-settings:display",
                "settings-wifi"=>"ms-settings:network-wifi","settings-bluetooth"=>"ms-settings:bluetooth",
                "settings-power"=>"ms-settings:powersleep","settings-apps"=>"ms-settings:appsfeatures",
                "taskmgr"=>"taskmgr.exe","explorer"=>"explorer.exe","screenshot"=>"ms-screenclip:",
                "downloads"=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads"),
                "documents"=>Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "desktop-folder"=>Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                _=>throw new InvalidOperationException(UiText.TranslateLabel("Comando desconocido."))};
            if(target.StartsWith("ms-settings:",StringComparison.OrdinalIgnoreCase))await SystemSettingsLauncher.Open(target);
            else Launcher.Open(target);
        }
        // Empty means a successful action whose own visible result is sufficient.
        // Null means cancellation; keep that distinction for usage history.
        return "";
    }
    static bool Confirm(Window owner,string message)=>ConfirmDialog.Ask(owner,message);
    static async Task Run(string file,string[] args)
    {
        var info=new ProcessStartInfo(file){UseShellExecute=false,CreateNoWindow=true};
        foreach(var arg in args)info.ArgumentList.Add(arg);
        using var process=Launcher.Start(info)??throw new InvalidOperationException(UiText.TranslateLabel("No se pudo ejecutar la acción."));
        await process.WaitForExitAsync();if(process.ExitCode!=0)throw new InvalidOperationException(UiText.TranslateLabel("Windows rechazó la acción. Código: ")+process.ExitCode);
    }
}
