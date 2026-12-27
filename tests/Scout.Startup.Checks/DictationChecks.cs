using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Scout;
using Scout.Core;
internal static partial class Program
{
    /// <summary>Recorded audio at the pace and through the same steps as the microphone.</summary>
    sealed class RecordedMicrophone(ISpeechEnhancer enhancer,Func<float[]> recording):IMicrophoneCapture
    {
        readonly object sync=new();
        readonly FarFieldAudioFrontEnd frontEnd=new();
        List<float> heard=[];
        CancellationTokenSource? playing;
        public event Action<string>? DeviceInterrupted{add{}remove{}}
        public event Action<float>? AudioLevelChanged;
        public void Start(string? deviceId,int maxUtteranceSeconds)
        {
            Cancel();
            var audio=recording();var stop=playing=new CancellationTokenSource();
            new Thread(()=>
            {
                var clock=Stopwatch.StartNew();
                for(int at=0;at<audio.Length&&!stop.IsCancellationRequested;at+=800)
                {
                    while(clock.Elapsed.TotalSeconds<at/16000d)Thread.Sleep(5);
                    var piece=audio.AsSpan(at,Math.Min(800,audio.Length-at)).ToArray();
                    lock(sync)
                    {
                        if(stop.IsCancellationRequested)return;
                        frontEnd.ProcessInPlace(piece);enhancer.ProcessInPlace(piece);heard.AddRange(piece);
                    }
                    AudioLevelChanged?.Invoke(PcmAudioResampler.ComputeRms(piece));
                }
            }){IsBackground=true}.Start();
        }
        public float[] StopAndDrain(){lock(sync){playing?.Cancel();var all=heard.ToArray();heard=[];return all;}}
        public void Cancel(){lock(sync){playing?.Cancel();heard=[];frontEnd.Reset();}}
        public void Dispose()=>Cancel();
    }

    static float[] ReadWave(string path)
    {
        var bytes=File.ReadAllBytes(path);
        int data=bytes.AsSpan().IndexOf("data"u8);
        Check(data>0&&BitConverter.ToInt32(bytes,24)==16000&&BitConverter.ToInt16(bytes,22)==1&&BitConverter.ToInt16(bytes,34)==16,"dictation: the recording is 16 kHz mono");
        return Enumerable.Range(0,(bytes.Length-data-8)/2).Select(i=>BitConverter.ToInt16(bytes,data+8+i*2)/32768f).ToArray();
    }

    /// <summary>Dictation from the voice to the text with the published Scout.exe and the real engine:
    /// --dictation Scout.exe folder-that-holds-runtime recording.wav</summary>
    static int RunDictationChecks(string[] command)
    {
        try{Task.Run(()=>DictationChecks(command[1],command[2],command[3])).GetAwaiter().GetResult();Console.WriteLine($"PASS dictation {checks}");return 0;}
        catch(Exception error){Console.Error.WriteLine(error);return 1;}
    }

    static async Task DictationChecks(string scout,string home,string wave)
    {
        var speech=ReadWave(wave);
        DictationWorkerInit? Assets(DictationOptions options)=>DictationController.ResolveSpeechAssets(options,appBase:home,localAppData:Path.Combine(home,"none"),modelsDirectory:Path.Combine(home,"models"));
        Check(Assets(new()) is not null,"dictation: the engine is found next to Scout");
        var recording=speech;
        using var enhancer=new FastDpdfNetEnhancer(new SpeechEnhancerOptions(Enabled:true));
        using var dictation=new DictationController(tap=>new RecordedMicrophone(tap,()=>recording),Assets,scout,speechEnhancer:enhancer);
        var events=new List<(double At,DictationEvent Event)>();var clock=Stopwatch.StartNew();
        dictation.EventRaised+=e=>{lock(events)events.Add((clock.Elapsed.TotalSeconds,e));Console.WriteLine($"{clock.Elapsed.TotalSeconds,6:0.0}s {e.State} {e.ErrorCode} {e.Text}");};
        await dictation.StartListeningAsync(new());
        await Task.Delay(TimeSpan.FromSeconds(speech.Length/16000d+.5));
        var final=await dictation.StopAndFinalizeAsync().WaitAsync(TimeSpan.FromSeconds(60));
        Check(final is {State:DictationState.Finalized}&&final.Text.Contains("country",StringComparison.OrdinalIgnoreCase),"dictation: what was said is written");
        Check(events.Any(e=>e.Event is {IsFinal:false,Text.Length:>0}),"dictation: it is written while speaking");
    }
}
