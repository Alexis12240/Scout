using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using Scout.Core;
namespace Scout;

/// <summary>What the other programs are playing, on any speaker. The web pages of Scout count as another program: Windows gives them their own volume.</summary>
internal static class OtherSounds
{
    internal static readonly MusicDucking Music=new(Now,()=>Path.Combine(ScoutSettings.DataDirectory,"music-volume.json"),error=>FailureLog.RecordTolerated(error,"music-volume"),
        (what,count)=>DiagnosticEventLog.Record(DiagnosticEventLog.Create("music-volume","music",what,processedCount:count),static()=>ScoutSettings.DataDirectory).Observe("music-volume"));

    internal static IReadOnlyList<SoundSession> Now()
    {
        var found=new List<SoundSession>();
        var speaking=MicrophoneUsers.Now();
        var programs=speaking.Count>0?new RunningPrograms():null;
        var callers=speaking.Select(id=>programs!.Root(id)).ToHashSet();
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
                    found.Add(new Session(session,programs is not null&&callers.Contains(programs.Root((int)session.GetProcessID))));
                }
            }
            catch(Exception error){FailureLog.RecordTolerated(error,"other-sounds");} // A speaker that has just been unplugged.
        }
        return found;
    }

    sealed class Session(AudioSessionControl control,bool speaking):SoundSession
    {
        public override string Id{get;}=control.GetSessionInstanceIdentifier;
        public override string Program{get;}=control.GetSessionIdentifier;
        public override bool Playing=>control.State==AudioSessionState.AudioSessionStateActive;
        public override bool Speaking=>speaking;
        public override float Volume{get=>control.SimpleAudioVolume.Volume;set=>control.SimpleAudioVolume.Volume=Math.Clamp(value,0f,1f);}
    }
}
