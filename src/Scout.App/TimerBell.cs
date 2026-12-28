using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Scout.Core;
namespace Scout;

/// <summary>The sound of the timer. It repeats until someone answers, and after a minute it stops by itself.</summary>
internal sealed class TimerBell : IDisposable
{
    internal static readonly TimeSpan Longest=TimeSpan.FromMinutes(1),Every=TimeSpan.FromSeconds(4.2),Rest=TimeSpan.FromSeconds(1.2),Sample=TimeSpan.FromSeconds(8);
    const int FadeMilliseconds=60,Latency=120;
    readonly object gate=new();
    CancellationTokenSource? ringing;

    /// <summary>Plays one tone to its end, or until it is told to stop.</summary>
    internal Func<string,string,CancellationToken,Task> Sound{get;init;}=Play;
    internal Func<TimeSpan,CancellationToken,Task> Wait{get;init;}=Task.Delay;
    internal Func<TimeSpan> Clock{get;init;}=()=>Stopwatch.GetElapsedTime(0);

    /// <param name="file">The user's own sound, for <see cref="TimerTones.Own"/>.</param>
    internal Task Ring(string tone,string file)=>Begin(tone,file,Longest,again:true);
    /// <summary>Once, to choose it.</summary>
    internal Task Try(string tone,string file)=>Begin(tone,file,Sample,again:false);

    Task Begin(string tone,string file,TimeSpan longest,bool again)
    {
        Stop();
        if(tone==TimerTones.Silence)return Task.CompletedTask;
        var mine=new CancellationTokenSource();
        lock(gate)ringing=mine;
        return Task.Run(()=>Repeat(tone,file,longest,again,mine));
    }

    async Task Repeat(string tone,string file,TimeSpan longest,bool again,CancellationTokenSource mine)
    {
        var stop=mine.Token;
        try
        {
            var began=Clock();
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(stop);
            if(!again)limit.CancelAfter(longest);
            do
            {
                var from=Clock();
                // A long song of the user's is cut when the minute is over.
                var left=longest-(from-began);
                using var turn=CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
                turn.CancelAfter(left);
                await Sound(tone,file,turn.Token).ConfigureAwait(false);
                if(!again||stop.IsCancellationRequested)return;
                var played=Clock()-from;
                await Wait(Every-played>Rest?Every-played:Rest,stop).ConfigureAwait(false);
            }
            while(Clock()-began<longest);
        }
        catch(OperationCanceledException){}
        // Without speakers the notice on screen still says it.
        catch(Exception error) when(error is COMException or InvalidOperationException or IOException or NAudio.MmException){FailureLog.RecordTolerated(error,"timer-tone");}
        finally
        {
            lock(gate)if(ReferenceEquals(ringing,mine))ringing=null;
            mine.Dispose();
        }
    }

    internal void Stop()
    {
        lock(gate){ringing?.Cancel();ringing=null;}
    }

    public void Dispose()=>Stop();

    static async Task Play(string tone,string file,CancellationToken stop)
    {
        using var source=Open(tone,file);
        var sound=new FadeInOutSampleProvider(source.ToSampleProvider());
        using var output=new WasapiOut(AudioClientShareMode.Shared,true,Latency);
        output.Init(sound);
        output.Play();
        while(output.PlaybackState==PlaybackState.Playing&&!stop.IsCancellationRequested)
            await Task.Delay(30,CancellationToken.None).ConfigureAwait(false);
        if(output.PlaybackState!=PlaybackState.Playing)return;
        // Cut short it would click.
        sound.BeginFadeOut(FadeMilliseconds);
        await Task.Delay(FadeMilliseconds+Latency,CancellationToken.None).ConfigureAwait(false);
        output.Stop();
    }

    /// <summary>The user's file may have been moved, or be something Windows cannot read: then it is the usual one.</summary>
    internal static WaveStream Open(string tone,string file)
    {
        if(tone==TimerTones.Own)
        {
            try{if(File.Exists(file))return new MediaFoundationReader(file);}
            catch(Exception error) when(error is COMException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or DllNotFoundException){FailureLog.RecordTolerated(error,"timer-own-tone");}
        }
        string name=TimerTones.Included(tone)?tone:TimerTones.Wood;
        return new WaveFileReader(typeof(TimerBell).Assembly.GetManifestResourceStream($"Scout.Tones.{name}.wav")!);
    }
}
