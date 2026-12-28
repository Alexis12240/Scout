using System;
using System.Collections.Generic;
using System.IO;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using Scout.Core;
namespace Scout;

/// <summary>What the other programs are playing, on any speaker. The web pages of Scout count as another program: Windows gives them their own volume.</summary>
internal static class OtherSounds
{
    internal static readonly MusicDucking Music=new(Now,()=>Path.Combine(ScoutSettings.DataDirectory,"music-volume.json"),error=>FailureLog.RecordTolerated(error,"music-volume"));

    internal static IReadOnlyList<SoundSession> Now()
    {
        var found=new List<SoundSession>();
        using var devices=new MMDeviceEnumerator();
        foreach(var device in devices.EnumerateAudioEndPoints(DataFlow.Render,DeviceState.Active))
        {
            try
            {
                var all=device.AudioSessionManager.Sessions;
                for(int i=0;i<all.Count;i++)
                {
                    var session=all[i];
                    if(session.IsSystemSoundsSession||session.GetProcessID==(uint)Environment.ProcessId||session.State==AudioSessionState.AudioSessionStateExpired)continue;
                    found.Add(new Session(session));
                }
            }
            catch(Exception error){FailureLog.RecordTolerated(error,"other-sounds");} // A speaker that has just been unplugged.
        }
        return found;
    }

    sealed class Session(AudioSessionControl control):SoundSession
    {
        public override string Id{get;}=control.GetSessionInstanceIdentifier;
        public override string Program{get;}=control.GetSessionIdentifier;
        public override bool Playing=>control.State==AudioSessionState.AudioSessionStateActive;
        public override float Volume{get=>control.SimpleAudioVolume.Volume;set=>control.SimpleAudioVolume.Volume=Math.Clamp(value,0f,1f);}
    }
}
