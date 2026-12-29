using System;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
namespace Scout;

/// <summary>The microphone of Windows itself, for every application at once.</summary>
internal static class MicrophoneSwitch
{
    /// <summary>What it was before, or null when there is no microphone or Windows refuses.</summary>
    internal static bool? Set(bool silent)
    {
        try
        {
            using var devices=new MMDeviceEnumerator();
            bool? before=null;
            // Calls and the rest may each have their own.
            foreach(var role in new[]{Role.Communications,Role.Console})
            {
                if(!devices.HasDefaultAudioEndpoint(DataFlow.Capture,role))continue;
                using var device=devices.GetDefaultAudioEndpoint(DataFlow.Capture,role);
                before=(before??true)&&device.AudioEndpointVolume.Mute;
                device.AudioEndpointVolume.Mute=silent;
            }
            return before;
        }
        catch(Exception error) when(error is COMException or InvalidOperationException or UnauthorizedAccessException){FailureLog.RecordTolerated(error,"microphone-switch");return null;}
    }
}
