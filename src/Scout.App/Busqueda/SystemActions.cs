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
    internal static async Task<string?> Execute(CommandSpec command,Window owner,WindowTarget previous,AssistantIntent? intent=null)
    {
        var id=command.Id;
        DesiredToggleState desiredState=intent is not null&&string.Equals(intent.CommandId,id,StringComparison.Ordinal)
            ?intent.DesiredState
            :DesiredToggleState.Toggle;
        string? targetValue=intent is not null&&string.Equals(intent.CommandId,id,StringComparison.Ordinal)
            ?intent.TargetValue
            :null;
        if(WindowsSystemCommands.TryCreateLaunch(id,Environment.GetFolderPath(Environment.SpecialFolder.System),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),out var tool))
        {
            if(id=="windows-terminal"&&!File.Exists(tool!.FileName))
            {await OffWindow.Run(PowerShellLauncher.Open);return UiText.Get(UiStrings.WindowsTerminalUnavailablePowerShell);}
            if(!File.Exists(tool!.FileName)||tool.Arguments.Any(argument=>!File.Exists(argument)))
                throw new InvalidOperationException(UiText.Get(UiStrings.ToolUnavailableCurrentWindows));
            var start=Launcher.OpenInfo(tool.FileName);start.UseShellExecute=tool.UseShellExecute;
            foreach(string argument in tool.Arguments)start.ArgumentList.Add(argument);
            // No runas verb: Windows owns any authorization requested by its tool.
            // Shell execution can reuse an existing tool window and return no process handle.
            await OffWindow.Run(()=>Launcher.Start(start)?.Dispose());
            return "";
        }
        if(QuickToggles.ReportsInRow(id))return await QuickSettings.ToggleAsync(id,desiredState,targetValue);
        if(id==QuickToggles.Cast){Native.KeyChord(0x5B,0x4B);return "";}
        if(id.StartsWith("win:",StringComparison.Ordinal)){await SystemSettingsLauncher.Open(SettingsCatalog.Target(id),id,owner);return "";}
        if(id=="close-active")
        {
            if(!Native.ValidExternal(previous))throw new InvalidOperationException(UiText.Get(UiStrings.NoValidPreviousWindow));
            if(!ConfirmDialog.Ask(owner,new Question(UiText.Get(UiStrings.AskCloseOne,previous.Title),UiText.Get(UiStrings.AskCloseOneAfter),UiText.Get(UiStrings.AskCloseOneAction))))return null;
            if(!Native.RequestClose(previous))throw new InvalidOperationException(UiText.Get(UiStrings.WindowsDidNotAccept));
            return UiText.Get(UiStrings.PreviousWindowWasAsked);
        }
        if(id is "close-all" or "close-others")
        {
            if(id=="close-others" && !Native.ValidExternal(previous))throw new InvalidOperationException(UiText.Get(UiStrings.NoValidPreviousWindowKeep));
            var targets=Native.AppWindows().Where(t=>id!="close-others" || t.Handle!=previous.Handle).ToList();
            if(targets.Count==0)return UiText.Get(UiStrings.NoOtherWindowsClose);
            if(!ConfirmDialog.Ask(owner,new Question(UiText.Get(UiStrings.AskCloseMany,targets.Count),UiText.Get(UiStrings.AskCloseManyAfter),UiText.Get(UiStrings.AskCloseAction))))return null;
            var accepted=targets.Count(Native.RequestClose);
            return UiText.Get(UiStrings.CloseRequestsSent,accepted,targets.Count);
        }
        if(id is "window-maximize" or "window-minimize" or "window-restore" or "window-snap-left" or "window-snap-right")
        {
            if(!Native.ValidExternal(previous))throw new InvalidOperationException(UiText.Get(UiStrings.NoValidPreviousWindow));
            var ok=id switch
            {
                "window-maximize"=>Native.MaximizeWindow(previous),
                "window-minimize"=>Native.MinimizeWindow(previous),
                "window-restore"=>Native.RestoreWindow(previous),
                "window-snap-left"=>Native.SnapWindow(previous,true),
                "window-snap-right"=>Native.SnapWindow(previous,false),
                _=>false
            };
            if(!ok)throw new InvalidOperationException(UiText.Get(UiStrings.CouldNotExecuteAction));
            return "";
        }
        if((command.Confirm || (AssistantIntentResolver.IsDestructiveCommand(id) && id!="recycle-empty")) && !ConfirmDialog.Ask(owner,About(command)))return null;
        if(id is "restart" or "shutdown" or "signout")
        {
            var args=id=="signout" ? new[]{"/l"} : new[]{id=="restart" ? "/r" : "/s","/t","0"};
            await Run(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"shutdown.exe"),args);
        }
        else if(id=="lock") { if(!Native.LockWorkStation())throw new InvalidOperationException(UiText.Get(UiStrings.CouldNotLockSession)); }
        else if(id is "sleep" or "hibernate") { if(!Native.SetSuspendState(id=="hibernate",false,false))throw new InvalidOperationException(UiText.Get(UiStrings.WindowsCouldNotSleep)); }
        else if(id=="desktop")Native.KeyChord(0x5B,0x44);
        else if(id.StartsWith("volume-") || id=="mute")
        {
            using var enumerator=new MMDeviceEnumerator();
            using var device=enumerator.GetDefaultAudioEndpoint(DataFlow.Render,Role.Multimedia);
            var endpoint=device.AudioEndpointVolume;
            if(id=="mute")endpoint.Mute=AssistantIntentResolver.ResolveDesiredBooleanState(intent,"mute",endpoint.Mute);
            else
            {
                var level=id=="volume-up" ? endpoint.MasterVolumeLevelScalar+.1f : id=="volume-down" ? endpoint.MasterVolumeLevelScalar-.1f : int.Parse(id[7..])/100f;
                endpoint.MasterVolumeLevelScalar=Math.Clamp(level,0,1);
                // Setting volume preserves mute state; only the mute action changes it.
            }
            return UiText.Get(UiStrings.Volume,Math.Round(endpoint.MasterVolumeLevelScalar*100),(endpoint.Mute ? UiText.Get(UiStrings.Muted) : ""));
        }
        else if(id.StartsWith("brightness-"))
        {
            var percent=byte.Parse(id[11..]);
            await Task.Run(()=>
            {
                using var searcher=new ManagementObjectSearcher("root\\WMI","SELECT * FROM WmiMonitorBrightnessMethods");
                using var displays=searcher.Get();
                if(displays.Count==0)throw new InvalidOperationException(UiText.Get(UiStrings.DisplayDoesNotExpose));
                foreach(ManagementObject display in displays)using(display)display.InvokeMethod("WmiSetBrightness",new object[]{1u,percent});
            });
            return UiText.Get(UiStrings.RequestedBrightness,percent);
        }
        else if(id=="clipboard-clear")await SharedClipboard.Clear();
        else if(id=="recycle-empty")
        { var handle=new System.Windows.Interop.WindowInteropHelper(owner).Handle;var result=await OffWindow.Run(()=>Native.SHEmptyRecycleBin(handle,null,0));if(result<0)System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(result);return UiText.Get(UiStrings.RequestSentWindowsRecycle); }
        else if(id=="terminal")await OffWindow.Run(PowerShellLauncher.Open);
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
                _=>throw new InvalidOperationException(UiText.Get(UiStrings.UnknownCommand))};
            if(target.StartsWith("ms-settings:",StringComparison.OrdinalIgnoreCase))await SystemSettingsLauncher.Open(target);
            else await OffWindow.Run(()=>Launcher.Open(target));
        }
        // Empty means a successful action whose own visible result is sufficient.
        // Null means cancellation; keep that distinction for usage history.
        return "";
    }
    // The command already has its verb and its sentence: they are the question, the button and what happens next.
    internal static Question About(CommandSpec command)
    {
        string title=CommandLocalization.Title(command,UiText.Language);
        return new(UiText.Language=="en-US"?title+"?":"¿"+title+"?",CommandLocalization.Detail(command,UiText.Language),title,Destroys:command.Id=="clipboard-clear");
    }
    /// <summary>Now, but nobody is closed by force: with a delay, Windows would.</summary>
    internal static Task TurnOff()=>Run(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"shutdown.exe"),["/s","/t","0"]);
    static async Task Run(string file,string[] args)
    {
        var info=new ProcessStartInfo(file){UseShellExecute=false,CreateNoWindow=true};
        foreach(var arg in args)info.ArgumentList.Add(arg);
        using var process=await OffWindow.Run(()=>Launcher.Start(info))??throw new InvalidOperationException(UiText.Get(UiStrings.CouldNotExecuteAction));
        await process.WaitForExitAsync();if(process.ExitCode!=0)throw new InvalidOperationException(UiText.Get(UiStrings.WindowsRejectedActionCode)+process.ExitCode);
    }
}
internal static partial class Native
{
    internal static bool SnapWindow(WindowTarget target,bool left)=>SnapWindow(target,(leftEdge,topEdge,rightEdge,bottomEdge)=>
    {
        var placement=WindowLayoutMath.ComputeHalfSnap(new WindowWorkRect(leftEdge,topEdge,rightEdge,bottomEdge),left);
        return (placement.X,placement.Y,placement.Width,placement.Height);
    });
}
