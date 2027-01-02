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
        public string? DeviceName=>"Grabación";
        public bool Untreated{get;set;}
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
                        if(!Untreated)frontEnd.ProcessInPlace(piece);
                        enhancer.ProcessInPlace(piece);heard.AddRange(piece);
                        if(Untreated)frontEnd.ProcessInPlace(piece);
                    }
                    AudioLevelChanged?.Invoke(PcmAudioResampler.ComputeRms(piece));
                }
            }){IsBackground=true}.Start();
        }
        public float[] StopAndDrain(){lock(sync){playing?.Cancel();var all=heard.ToArray();heard=[];return all;}}
        public void Cancel(){lock(sync){playing?.Cancel();heard=[];frontEnd.Reset();}}
        public void Dispose()=>Cancel();
    }

    static void SaveWave(string path,float[] samples)
    {
        using var file=new BinaryWriter(File.Create(path));
        file.Write("RIFF"u8);file.Write(36+samples.Length*2);file.Write("WAVEfmt "u8);file.Write(16);file.Write((short)1);file.Write((short)1);
        file.Write(16000);file.Write(32000);file.Write((short)2);file.Write((short)16);file.Write("data"u8);file.Write(samples.Length*2);
        foreach(float sample in samples)file.Write((short)(Math.Clamp(sample,-1f,1f)*32767));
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

    /// <summary>Live dictation in Spanish with the published Scout.exe, downloading its model as Settings does:
    /// --dictation-live Scout.exe folder-that-holds-runtime spanish.wav english.wav</summary>
    static int RunLiveDictationChecks(string[] command)
    {
        try{Task.Run(()=>LiveDictationChecks(command[1],command[2],command[3],command[4])).GetAwaiter().GetResult();Console.WriteLine($"PASS live dictation {checks}");return 0;}
        catch(Exception error){Console.Error.WriteLine(error);return 1;}
    }

    static async Task LiveDictationChecks(string scout,string home,string spanish,string english)
    {
        ScoutSettings.ConfigureDataDirectory(Path.Combine(home,"live"));
        // With an accent, like the folder of many people.
        string models=Path.Combine(home,"modelos de José");
        var store=new ModelStore(models);
        using(var client=new System.Net.Http.HttpClient())await store.DownloadAsync(ModelCatalog.SpanishDictation,client,null,default);
        Check(store.Installed(ModelCatalog.SpanishDictation),"live dictation: its model is downloaded and verified");
        DictationWorkerInit? Assets(DictationOptions options)=>DictationController.ResolveSpeechAssets(options,appBase:home,localAppData:Path.Combine(home,"none"),modelsDirectory:models);
        Check(TinyRecognizer.Built,"live dictation: Scout is built with its engine");
        Check(Assets(new(LiveLanguage:"es"))?.Tiny is not null&&Assets(new(LiveLanguage:"en"))?.Tiny is null&&Assets(new("en",LiveLanguage:"es"))?.Tiny is null,"live dictation: only for Spanish");
        float[] voice=ReadWave(spanish),other=ReadWave(english),recording=voice;
        using var enhancer=new FastDpdfNetEnhancer(new SpeechEnhancerOptions(Enabled:true));
        // Each engine is started only once the one before has ended: two at once need twice the memory.
        Process? last=null;bool together=false;
        Process? Launch(ProcessStartInfo info){together|=last is{HasExited:false};var started=Process.Start(info);last=started is null?null:Process.GetProcessById(started.Id);return started;}
        using var dictation=new DictationController(tap=>new RecordedMicrophone(tap,()=>recording),Assets,scout,Launch,enhancer);
        var clock=Stopwatch.StartNew();var words=new List<(double At,string Text)>();
        dictation.EventRaised+=e=>{lock(words)if(e is {State:DictationState.Listening,Text.Length:>0})words.Add((clock.Elapsed.TotalSeconds,e.Text));Console.WriteLine($"{clock.Elapsed.TotalSeconds,6:0.0}s {e.State} {e.ErrorCode} {e.Text}");};
        async Task<DictationEvent?> Say(float[] audio,DictationOptions options)
        {
            recording=audio;lock(words)words.Clear();clock.Restart();
            await dictation.StartListeningAsync(options);await Task.Delay(TimeSpan.FromSeconds(audio.Length/16000d+.3));
            var before=clock.Elapsed;var final=await dictation.StopAndFinalizeAsync().WaitAsync(TimeSpan.FromSeconds(60));
            Console.WriteLine($"first words {(words.Count>0?words[0].At:-1):0.0}s, final text {(clock.Elapsed-before).TotalSeconds:0.00}s after stopping, {(dictation.WorkerProcessId is int id?Process.GetProcessById(id).PrivateMemorySize64>>20:0)} MB");
            return final;
        }
        bool Right(DictationEvent? final)=>final?.Text.Contains("pregunta qué puedes hacer tú por tu país",StringComparison.OrdinalIgnoreCase)==true;
        Check(Right(await Say(voice,new(LiveLanguage:"es"))),"live dictation: what was said is written");
        int? first=dictation.WorkerProcessId;
        Check(Right(await Say(voice,new(LiveLanguage:"es")))&&dictation.WorkerProcessId==first,"live dictation: the engine waits for the next order");
        Check(words.Count>5&&words[0].At<3&&words[^1].At<voice.Length/16000d+.3,"live dictation: the words appear while they are spoken");
        Check(Right(await Say([..voice.Select(sample=>sample*.05f)],new(LiveLanguage:"es"))),"live dictation: a quiet voice is written too");
        Check((await Say(new float[32000],new(LiveLanguage:"es")))?.ErrorCode==DictationController.NoAudio,"live dictation: a microphone without sound is said");
        var random=new Random(1);
        Check((await Say([..Enumerable.Range(0,32000).Select(_=>(random.NextSingle()-.5f)*.002f)],new(LiveLanguage:"es")))?.ErrorCode==DictationController.NoSpeech,"live dictation: a quiet room writes nothing");
        Check((await Say(other,new("en",LiveLanguage:"es")))?.Text.Contains("country",StringComparison.OrdinalIgnoreCase)==true&&dictation.WorkerProcessId!=first,"live dictation: English is written by Whisper");
        Check(!together,"live dictation: the engine before has ended when the next one starts");
        Check(Right(await Say(voice,new(LiveLanguage:"es"))),"live dictation: and back to Spanish");
        // The larger engine that hears the finished phrase again, on the processor: no graphics card here.
        using(var client=new System.Net.Http.HttpClient{Timeout=Timeout.InfiniteTimeSpan})await store.DownloadAsync(ModelCatalog.CarefulHearing,client,null,default);
        byte[] sent=CarefulHearing.Wave([.25f,-.25f]);int lead=44+CarefulHearing.LeadIn*2;
        Check(sent.Length==lead+4&&BitConverter.ToInt32(sent,4)==sent.Length-8&&BitConverter.ToInt32(sent,40)==sent.Length-44&&sent[44..lead].All(value=>value==0)&&BitConverter.ToInt16(sent,lead)>16000&&BitConverter.ToInt16(sent,lead+2)<-16000,"careful hearing: it gets half a second of silence and then the whole phrase");
        // One of these machines took 1.3 s and another more than 2.5: a computer that slow does without it.
        await using(var hurried=new CarefulHearing(()=>store){Patience=TimeSpan.FromMilliseconds(20)})
            Check(!await hurried.PrepareAsync(default)&&!hurried.Ready&&hurried.ProcessId is null&&await hurried.HearAsync(voice[..48000],default) is null,"careful hearing: where it cannot answer in time, it is unloaded and nobody waits for it");
        // As on the first dictation of the day, with the file out of memory: the engine reads it in such small pieces that it took 40 to 90 s here.
        string large=store.PathOf(ModelCatalog.CarefulHearing);
        using(File.OpenHandle(large,FileMode.Open,FileAccess.Read,FileShare.Read,(FileOptions)0x20000000)){} // Opened without cache, Windows lets go of what it kept of it.
        await using(var cold=new CarefulHearing(()=>store){Patience=TimeSpan.FromSeconds(20)})
        {
            clock.Restart();Check(await cold.PrepareAsync(default),"careful hearing: it starts with its file out of memory");
            double took=clock.Elapsed.TotalSeconds;Console.WriteLine($"careful hearing: loaded in {took:0.0}s with its file out of memory");
            Check(took<25,$"careful hearing: and soon, because it is read ahead ({took:0.0} s)");
        }
        // Loaded in case somebody speaks, and nobody does: its memory comes back soon, also if Scout comes out again meanwhile.
        await using(var ahead=new CarefulHearing(()=>store){Patience=TimeSpan.FromSeconds(20),UnusedAhead=TimeSpan.FromSeconds(4)})
        {
            async Task<bool> Gone(int seconds){for(var end=DateTime.UtcNow.AddSeconds(seconds);ahead.ProcessId is not null;await Task.Delay(100))if(DateTime.UtcNow>end)return false;return true;}
            Check(await ahead.PrepareAsync(default,ahead:true)&&ahead.Ready,"careful hearing: it loads ahead");
            await Task.Delay(2500);await ahead.PrepareAsync(default,ahead:true);
            Check(await Gone(4),"careful hearing: nobody spoke, and it gives its memory back");
            Check(await ahead.PrepareAsync(default,ahead:true)&&await ahead.PrepareAsync(default)&&!await Gone(8),"careful hearing: with a dictation it waits for the next one");
        }
        await using(var careful=new CarefulHearing(()=>store){Patience=TimeSpan.FromSeconds(20)})
        {
            Check(await careful.HearAsync(voice,default) is null,"careful hearing: until it is loaded, nobody waits for it");
            Check(!await careful.LoadedAsync(TimeSpan.FromSeconds(5),default),"careful hearing: nobody waits for what is not loading");
            clock.Restart();var starting=careful.PrepareAsync(default);
            for(int wait=0;careful.State!="loading"&&!careful.Ready&&wait<100;wait++)await Task.Delay(20);
            Check(await careful.LoadedAsync(TimeSpan.FromMinutes(3),default)&&careful.Ready,"careful hearing: while it loads it can be waited for");
            Check(await starting&&careful.Ready,"careful hearing: it starts");
            Console.WriteLine($"careful hearing: loaded in {clock.Elapsed.TotalSeconds:0.0}s on {careful.Device}");
            int? server=careful.ProcessId;string? again=null;
            for(int i=0;i<3;i++){clock.Restart();string? heard=await careful.HearAsync(voice[..Math.Min(voice.Length,48000)],default);Console.WriteLine($"careful hearing: {clock.Elapsed.TotalSeconds:0.00}s «{heard}»");again??=heard;}
            Check(again?.Contains("qué puede hacer tu país por ti",StringComparison.OrdinalIgnoreCase)==true,"careful hearing: it hears Spanish");
            Check(await careful.PrepareAsync(default)&&careful.ProcessId==server,"careful hearing: it waits for the next order");
            // The whole way: the microphone, the live words and the phrase heard again.
            var events=0;using(var both=new DictationController(tap=>new RecordedMicrophone(tap,()=>voice[..48000]),Assets,scout){Careful=careful})
            {
                both.EventRaised+=e=>{if(e is {State:DictationState.Listening,Text.Length:>0})Interlocked.Increment(ref events);};
                // As when the bar opens: the live engine is loaded first. Cold, its first words can take these same 3.3 s.
                await both.WarmUpAsync(new(LiveLanguage:"es"));
                await both.StartListeningAsync(new(LiveLanguage:"es"));await Task.Delay(3300);
                clock.Restart();var final=await both.StopAndFinalizeAsync().WaitAsync(TimeSpan.FromSeconds(60));
                double whole=clock.Elapsed.TotalSeconds;Console.WriteLine($"careful hearing: final text {whole:0.00}s after stopping «{final?.Text}»");
                Check(events>0&&final?.Text.Contains("qué puede hacer tu país por ti",StringComparison.OrdinalIgnoreCase)==true,"careful hearing: the words appear live and the phrase ends right");
                // With the silence that ends an order, it has already begun when Scout stops listening.
                float[] paused=[..voice[..48000],..new float[32000]];
                using(var pausing=new DictationController(tap=>new RecordedMicrophone(tap,()=>paused),Assets,scout){Careful=careful})
                {
                    await pausing.WarmUpAsync(new(LiveLanguage:"es"));
                    await pausing.StartListeningAsync(new(LiveLanguage:"es"));await Task.Delay(4900);
                    bool began=typeof(DictationController).GetField("ahead",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(pausing) is not null;
                    clock.Restart();final=await pausing.StopAndFinalizeAsync().WaitAsync(TimeSpan.FromSeconds(60));
                    double waited=clock.Elapsed.TotalSeconds;Console.WriteLine($"careful hearing: after a pause, final text {waited:0.00}s after stopping «{final?.Text}» (began before {began})");
                    Check(began&&final?.Text.Contains("qué puede hacer tu país por ti",StringComparison.OrdinalIgnoreCase)==true,"careful hearing: it begins in the silence, before Scout stops listening");
                    // Two seconds of silence: if the last words of the live engine made it begin again, nothing would be gained.
                    Check(waited<whole,$"careful hearing: and that is time gained ({waited:0.00}s, {whole:0.00}s without the pause)");
                }
                await careful.RemoveProgramsAsync();
            }
            Check(!careful.Ready&&!Directory.Exists(Path.Combine(models,ModelCatalog.CarefulHearing.Parts[1].Id)),"careful hearing: it can be removed");
        }
        store.Remove(ModelCatalog.CarefulHearing);
        Check(Right(await Say(voice,new(LiveLanguage:"es"))),"careful hearing: without it, dictation goes on as before");
        dictation.Dispose(); // It holds the files while it is loaded.
        // Who had the engine before keeps dictating with it, and changes on downloading the new one.
        using(var client=new System.Net.Http.HttpClient())await store.DownloadAsync(ModelCatalog.EarlierDictation,client,null,default);
        Check(Assets(new(LiveLanguage:"es")) is {Tiny:not null,Live:null},"live dictation: with both, the new one writes");
        store.Remove(ModelCatalog.SpanishDictation.Parts[0]);
        Check(Assets(new(LiveLanguage:"es")) is {Tiny:null,Live:not null},"live dictation: without the new one, the one before is used");
        using(var before=new DictationController(tap=>new RecordedMicrophone(tap,()=>voice),Assets,scout,null,enhancer))
        {
            await before.StartListeningAsync(new(LiveLanguage:"es"));await Task.Delay(TimeSpan.FromSeconds(voice.Length/16000d+.3));
            Check(Right(await before.StopAndFinalizeAsync().WaitAsync(TimeSpan.FromSeconds(60))),"live dictation: the one before still writes");
        }
        store.Remove(ModelCatalog.EarlierDictation);
        Check(Assets(new(LiveLanguage:"es")) is {Tiny:null,Live:null},"live dictation: without its model, Whisper writes as before");
    }

    /// <summary>The whole way with a microphone of Windows: --microphone Scout.exe folder recording.wav
    /// The recording is played in a virtual cable whose other end is the default microphone.</summary>
    static int RunMicrophoneChecks(string[] command)
    {
        try{Task.Run(()=>MicrophoneChecks(command[1],command[2],command[3])).GetAwaiter().GetResult();Console.WriteLine($"PASS microphone {checks}");return 0;}
        catch(Exception error){Console.Error.WriteLine(error);return 1;}
    }

    /// <summary>What Windows gives and what Scout makes of it must be the recording that was played: --microphone-sound folder recording.wav</summary>
    static int RunMicrophoneSound(string[] command)
    {
        try{Task.Run(()=>MicrophoneSound(command[1],command[2])).GetAwaiter().GetResult();Console.WriteLine($"PASS microphone sound {checks}");return 0;}
        catch(Exception error){Console.Error.WriteLine(error);return 1;}
    }

    static async Task MicrophoneSound(string home,string wave)
    {
        ScoutSettings.ConfigureDataDirectory(Path.Combine(home,"datos"));
        double seconds=ReadWave(wave).Length/16000d;
        async Task Play(){using var player=new System.Media.SoundPlayer(wave);player.Play();await Task.Delay(TimeSpan.FromSeconds(seconds+1));}
        for(int run=0;run<14;run++)await Onset(run,run%4==3,seconds,Play,home);
        throw new Exception("measured");
#pragma warning disable CS0162
        var original=Spectrum(ReadWave(wave));
        var plain=new List<byte>();
        using(var raw=new NAudio.CoreAudioApi.WasapiCapture())
        {
            Console.WriteLine(raw.WaveFormat);
            raw.DataAvailable+=(_,e)=>{lock(plain)plain.AddRange(e.Buffer.AsSpan(0,e.BytesRecorded).ToArray());};
            raw.StartRecording();await Play();raw.StopRecording();
            lock(plain)Compare("windows",PcmAudioResampler.ResampleFloat32BytesTo16kMono(plain.ToArray(),raw.WaveFormat.SampleRate,raw.WaveFormat.Channels),.95);
        }
        foreach(bool clean in new[]{false,true})
        {
            using var enhancer=clean?new FastDpdfNetEnhancer(new SpeechEnhancerOptions(Enabled:true)):null;
            using var alone=new AudioCaptureService(enhancer,keepPlayback:true);
            alone.Start(null,60);await Play();
            Compare(clean?"scout":"scout-plain",alone.StopAndDrain(),.88);
        }
        // The cable takes to the microphone what plays, so without what plays almost nothing must be left.
        // Also with every processor busy, when what plays arrives late. Then Windows itself loses pieces of the sound and it jumps:
        // each time there is a moment until it is followed, so what counts is in how many of the half seconds it is taken away.
        foreach(bool busy in new[]{false,true})
        {
            var known=new PlaybackCanceller();double before=0,left=0;var was=new Dictionary<int,double>();var stays=new Dictionary<int,double>();int cleaned=0;
            using var done=new CancellationTokenSource();
            if(busy)for(int i=0;i<Environment.ProcessorCount;i++)new Thread(()=>{while(!done.IsCancellationRequested)Thread.SpinWait(1000);}){IsBackground=true}.Start();
            using(new PlaybackTap((sound,at)=>known.Play(sound,at)))
            using(var raw=new NAudio.CoreAudioApi.WasapiCapture())
            {
                int count=0;
                raw.DataAvailable+=(_,e)=>
                {
                    double now=PlaybackTap.Now;var heard=PcmAudioResampler.ResampleFloat32BytesTo16kMono(e.Buffer.AsSpan(0,e.BytesRecorded),raw.WaveFormat.SampleRate,raw.WaveFormat.Channels);
                    foreach(float sample in heard)before+=count>16000*(seconds+2)?sample*sample:0;
                    foreach(float sample in known.Hear(heard,now)){left+=count>16000*(seconds+2)?sample*sample:0;stays[cleaned/8000]=stays.GetValueOrDefault(cleaned++/8000)+sample*sample;}
                    for(int i=0;i<heard.Length;i++)was[(count+i)/8000]=was.GetValueOrDefault((count+i)/8000)+heard[i]*heard[i];
                    count+=heard.Length;
                };
                raw.StartRecording();await Play();await Play();raw.StopRecording();
            }
            done.Cancel();
            double less=10*Math.Log10(left/Math.Max(before,1e-9));Console.WriteLine($"microphone without what plays: {less:0.0} dB{(busy?", with the computer busy":"")}");
            var halves=was.Where(half=>half.Key>2*(seconds+2)&&half.Value>1&&stays.ContainsKey(half.Key)).Select(half=>10*Math.Log10(stays[half.Key]/half.Value)).ToArray();
            Console.WriteLine($"each half second: {string.Join(" ",halves.Select(half=>half.ToString("0")))}");
            if(!busy)Check(before>1&&less<-15,$"microphone sound: what Windows plays is taken away ({less:0.0} dB, {before:0.0})");
            else Check(halves.Length>=10&&halves.Count(half=>half<-15)>=halves.Length*.8,$"microphone sound: what Windows plays is taken away with the computer busy ({halves.Count(half=>half<-15)} of {halves.Length} half seconds)");
        }
        // The same with the microphone that dictates: a song that plays is not a voice, neither for what is written nor for the silence.
        double Loud(bool keep)
        {
            using var dictating=new AudioCaptureService(null,keep){Untreated=true};
            dictating.Start(null,60);Task.Run(async()=>{await Play();await Play();}).GetAwaiter().GetResult();
            var all=dictating.StopAndDrain();Check(Math.Abs(all.Length/16000d-2*(seconds+1))<2.5,$"dictation microphone: all of it arrives ({all.Length/16000d:0.0} s)");
            var second=all.Skip((int)(16000*(seconds+2))).ToArray();return PcmAudioResampler.ComputeRms(second);
        }
        double with=Loud(true),taken=20*Math.Log10(Math.Max(Loud(false),1e-7)/with);
        Check(with>.005&&taken<-15,$"dictation microphone: what the computer plays is taken away ({taken:0.0} dB)");
        await MusicGoesDown(wave);
        void Compare(string name,float[] heard,double least)
        {
            SaveWave(Path.Combine(home,name+".wav"),heard);
            double same=Likeness(original,Spectrum([..heard,..new float[48000]]));
            Console.WriteLine($"{name}: {same:0.000}");
            Check(same>=least,$"microphone sound: {name} is the voice that was spoken");
        }
    }

    static async Task Onset(int run,bool busy,double seconds,Func<Task> play,string home)
    {
        const int Rate=16000;var known=new PlaybackCanceller();var mic=new List<float>();var clean=new List<float>();
        using var done=new CancellationTokenSource();
        using var tape=new BinaryWriter(File.Create(Path.Combine(home,$"cinta{run}{(busy?"o":"")}.wav")));
        void Note(byte kind,double at,float[] sound){lock(tape){tape.Write(kind);tape.Write(at);tape.Write(sound.Length);foreach(float one in sound)tape.Write(one);}}
        if(busy)for(int i=0;i<Environment.ProcessorCount;i++)new Thread(()=>{while(!done.IsCancellationRequested)Thread.SpinWait(1000);}){IsBackground=true}.Start();
        using(new PlaybackTap((sound,at)=>{Note(1,at,sound);known.Play(sound,at);}))
        using(var raw=new NAudio.CoreAudioApi.WasapiCapture())
        {
            raw.DataAvailable+=(_,e)=>
            {
                double now=PlaybackTap.Now;var heard=PcmAudioResampler.ResampleFloat32BytesTo16kMono(e.Buffer.AsSpan(0,e.BytesRecorded),raw.WaveFormat.SampleRate,raw.WaveFormat.Channels);
                Note(2,now,heard);mic.AddRange(heard);clean.AddRange(known.Hear(heard,now));
            };
            raw.StartRecording();await play();await play();raw.StopRecording();
        }
        done.Cancel();clean.AddRange(known.Rest());float[] m=[..mic],c=[..clean];
        double Loud(float[] s,double from,double to){double all=0;for(int i=(int)(from*Rate);i<Math.Min(s.Length,(int)(to*Rate));i++)all+=s[i]*s[i];return all;}
        double Less(double from,double to)=>10*Math.Log10(Math.Max(1e-9,Loud(c,from,to))/Math.Max(1e-9,Loud(m,from,to)));
        double Begins(double after){for(double t=after;t<m.Length/(double)Rate;t+=.02)if(Loud(m,t,t+.02)>.02)return t;return 99;}
        double one=Begins(0),two=Begins(one+seconds+.3),window=seconds+2;
        string Steps(double at)=>string.Join(" ",Enumerable.Range(0,20).Select(i=>Loud(m,at+i*.1,at+i*.1+.1)<.05?"-":Less(at+i*.1,at+i*.1+.1).ToString("0")));
        Console.WriteLine($"RUN {run}{(busy?" busy":"")} begins {one:0.00} {two:0.00} (counted from {window:0.00}) total {Less(window,99):0.0} first half {Less(window,window+.5):0} rest {Less(window+.5,99):0.0}");
        Console.WriteLine($"   first {Steps(one)}");Console.WriteLine($"   second {Steps(two)}");
        Console.WriteLine($"   halves {string.Join(" ",Enumerable.Range(0,(int)(m.Length/8000d)).Select(h=>Loud(m,h/2d,h/2d+.5)<1?"-":Less(h/2d,h/2d+.5).ToString("0")))}");
    }

    /// <summary>A program that is in a call: it records and plays until it is closed.</summary>
    static int HoldMicrophone(string wave)
    {
        using var microphone=new NAudio.CoreAudioApi.WasapiCapture();microphone.StartRecording();
        using var voice=new System.Media.SoundPlayer(wave);voice.PlayLooping();
        Thread.Sleep(TimeSpan.FromMinutes(2));return 0;
    }

    /// <summary>With another program playing, the volume that Windows has for it goes down with the microphone open and comes back.</summary>
    static async Task MusicGoesDown(string wave)
    {
        using var player=Process.Start(new ProcessStartInfo("powershell",["-NoProfile","-Command",$"$p=New-Object System.Media.SoundPlayer '{wave}';$p.PlayLooping();Start-Sleep 120"]){UseShellExecute=false})!;
        try
        {
            SoundSession? Its()=>OtherSounds.Now().FirstOrDefault(sound=>sound.Playing&&sound.Id.Contains("powershell",StringComparison.OrdinalIgnoreCase));
            async Task<bool> Reaches(Func<bool> ready){for(var end=DateTime.UtcNow.AddSeconds(20);!ready();await Task.Delay(50))if(DateTime.UtcNow>end)return false;return true;}
            Check(await Reaches(()=>Its() is not null),"music: Windows says what another program plays");
            string note=Path.Combine(ScoutSettings.DataDirectory,"music-volume.json");
            Its()!.Volume=.8f;
            bool Is(float volume)=>Its() is {} its&&Math.Abs(its.Volume-volume)<.02f;
            Check(await Reaches(()=>Is(.8f)),"music: at its own volume");
            using(var microphone=new AudioCaptureService())
            {
                var clock=Stopwatch.StartNew();
                microphone.Start(null,60);
                Check(await Reaches(()=>Is(.8f*MusicDucking.Left)),$"music: with the microphone open it goes down ({clock.ElapsedMilliseconds} ms)");
                Check(File.Exists(note),"music: and what it had is written down");
                microphone.StopAndDrain();
                Check(await Reaches(()=>Is(.8f)&&!File.Exists(note)),"music: it comes back when it closes");
                microphone.Start(null,60);await Reaches(()=>Is(.8f*MusicDucking.Left));microphone.Cancel();
                Check(await Reaches(()=>Is(.8f)),"music: also when it is cancelled");
                microphone.Start(null,60);await Reaches(()=>Is(.8f*MusicDucking.Left));
            }
            OtherSounds.Music.Finish(TimeSpan.FromSeconds(2));
            Check(Is(.8f)&&!File.Exists(note),"music: and before Scout leaves");

            // Another program at the microphone, that also plays, as in a call.
            float low=.8f*MusicDucking.Left;
            MicrophoneUsers.Watch(true);
            using(var waiting=new NAudio.CoreAudioApi.WasapiCapture())
            {
                waiting.StartRecording();await Task.Delay(2500);
                Check(Is(.8f),"music: Scout waiting for «Hey Scout» does not lower it");
                waiting.StopRecording();
            }
            await Task.Delay(4000); // It is asleep again by now: what wakes it is the note of Windows.
            using var call=Process.Start(new ProcessStartInfo(Environment.ProcessPath!,["--hold-microphone",wave]){UseShellExecute=false})!;
            try
            {
                Check(await Reaches(()=>MicrophoneUsers.Now().Contains(call.Id)),"music: Windows says who uses the microphone");
                var clock=Stopwatch.StartNew();
                Check(await Reaches(()=>Is(low)),$"music: with another program at the microphone it goes down ({clock.ElapsedMilliseconds} ms after)");
                SoundSession? Voice()=>OtherSounds.Now().FirstOrDefault(sound=>sound.Speaking&&sound.Playing);
                Check(await Reaches(()=>Voice() is not null)&&Math.Abs(Voice()!.Volume-1)<.02f,"music: and the voice of the call does not");
            }
            finally{call.Kill(true);}
            var after=Stopwatch.StartNew();
            Check(await Reaches(()=>Is(.8f)&&!File.Exists(note)),$"music: it comes back when it leaves the microphone ({after.ElapsedMilliseconds} ms after)");
            MicrophoneUsers.Watch(false);
        }
        finally{player.Kill(true);}
    }

    /// <summary>Loudness of each frequency every 10 ms.</summary>
    static double[][] Spectrum(float[] audio)
    {
        const int size=400,step=160,bins=size/2+1;
        var window=Enumerable.Range(0,size).Select(i=>.5-.5*Math.Cos(2*Math.PI*i/(size-1))).ToArray();
        var cosine=Enumerable.Range(0,size).Select(i=>Math.Cos(2*Math.PI*i/size)).ToArray();
        var sine=Enumerable.Range(0,size).Select(i=>Math.Sin(2*Math.PI*i/size)).ToArray();
        return Enumerable.Range(0,(audio.Length-size)/step+1).AsParallel().AsOrdered().Select(frame=>
        {
            var levels=new double[bins];
            for(int bin=0;bin<bins;bin++)
            {
                double real=0,imaginary=0;
                for(int i=0;i<size;i++){double value=audio[frame*step+i]*window[i];real+=value*cosine[bin*i%size];imaginary+=value*sine[bin*i%size];}
                levels[bin]=Math.Log10(real*real+imaginary*imaginary+1e-6);
            }
            return levels;
        }).ToArray();
    }

    /// <summary>Correlation of the two spectra where they match best, up to three seconds later: 1 is the same sound.</summary>
    static double Likeness(double[][] original,double[][] heard)
    {
        double best=0;
        for(int late=0;late<300&&late+original.Length<=heard.Length;late++)
        {
            double n=0,a=0,b=0,aa=0,bb=0,ab=0;
            for(int frame=0;frame<original.Length;frame++)for(int bin=0;bin<original[frame].Length;bin++)
            {
                double x=original[frame][bin],y=heard[late+frame][bin];
                n++;a+=x;b+=y;aa+=x*x;bb+=y*y;ab+=x*y;
            }
            best=Math.Max(best,(n*ab-a*b)/Math.Sqrt(Math.Max(1e-9,(n*aa-a*a)*(n*bb-b*b))));
        }
        return best;
    }

    static async Task MicrophoneChecks(string scout,string home,string wave)
    {
        ScoutSettings.ConfigureDataDirectory(Path.Combine(home,"microphone"));
        foreach(var one in DictationController.EnumerateMicrophones())Console.WriteLine($"Microphone: {one.FriendlyName} default={one.IsDefault}");
        DictationWorkerInit? Assets(DictationOptions options)=>DictationController.ResolveSpeechAssets(options,appBase:home,localAppData:Path.Combine(home,"none"),modelsDirectory:Path.Combine(home,"models"));
        using var enhancer=new FastDpdfNetEnhancer(new SpeechEnhancerOptions(Enabled:true));
        using var dictation=new DictationController(tap=>new AudioCaptureService(tap,keepPlayback:true),Assets,scout,speechEnhancer:enhancer); // The voice is played.
        var clock=Stopwatch.StartNew();float loudest=0;bool live=false;
        dictation.AudioLevelChanged+=level=>loudest=Math.Max(loudest,level);
        dictation.EventRaised+=e=>{live|=e is {State:DictationState.Listening,Text.Length:>0};Console.WriteLine($"{clock.Elapsed.TotalSeconds,6:0.0}s {e.State} {e.ErrorCode} {e.Text}");};
        double seconds=ReadWave(wave).Length/16000d;
        for(int round=1;round<=2;round++)
        {
            live=false;loudest=0;
            await dictation.StartListeningAsync(new());
            Check(dictation.State==DictationState.Listening,$"microphone {round}: it opens ({dictation.MicrophoneName})");
            using(var player=new System.Media.SoundPlayer(wave)){player.Play();await Task.Delay(TimeSpan.FromSeconds(seconds+1));}
            var final=await dictation.StopAndFinalizeAsync().WaitAsync(TimeSpan.FromSeconds(60));
            Console.WriteLine($"loudest={loudest:0.0000}");
            Check(loudest>.01f,$"microphone {round}: the sound arrives");
            Check(live,$"microphone {round}: it is written while speaking");
            Check(final?.Text.Contains("country",StringComparison.OrdinalIgnoreCase)==true,$"microphone {round}: what was said is written");
        }
        // Opening and closing quickly must not leave anything waiting.
        for(int round=0;round<40;round++)
        {
            await dictation.StartListeningAsync(new()).WaitAsync(TimeSpan.FromSeconds(10));await Task.Delay(40+round*3);
            await Task.Run(dictation.Cancel).WaitAsync(TimeSpan.FromSeconds(10));
        }
        Check(true,"microphone: opening and closing 40 times does not hang");
    }

    static async Task DictationChecks(string scout,string home,string wave)
    {
        ScoutSettings.ConfigureDataDirectory(Path.Combine(home,"profile"));
        var speech=ReadWave(wave);
        DictationWorkerInit? Assets(DictationOptions options)=>DictationController.ResolveSpeechAssets(options,appBase:home,localAppData:Path.Combine(home,"none"),modelsDirectory:Path.Combine(home,"models"));
        Check(Assets(new()) is not null,"dictation: the engine is found next to Scout");
        // What tells «Hey Scout» from anything else. Giving up on it while it loads used to close it, so the next call was late too.
        using(var reader=new WakePhraseReader(()=>Assets(new()) is { } init?init with { IdleTimeoutSeconds=60,InitialPrompt=WakeWordListenerService.VerifierPrompt }:null,scout))
        {
            var called=speech[..Math.Min(speech.Length,40000)];var loading=Stopwatch.StartNew();
            using(var hurry=new CancellationTokenSource(50))
            {
                bool late=false;try{await reader.ReadAsync(called,"en",hurry.Token);}catch(OperationCanceledException){late=true;}
                Check(late&&loading.ElapsedMilliseconds<2000,"wake phrase: who asks does not wait longer than wanted");
            }
            for(var end=DateTime.UtcNow.AddSeconds(30);reader.ProcessId is null&&DateTime.UtcNow<end;)await Task.Delay(20);
            int? process=reader.ProcessId;
            string? first=await reader.ReadAsync(called,"en",default).WaitAsync(TimeSpan.FromSeconds(60));
            Console.WriteLine($"wake phrase: loaded and read in {loading.Elapsed.TotalSeconds:0.00}s «{first}»");
            Check(process is not null&&reader.ProcessId==process&&first?.Contains("Americans",StringComparison.OrdinalIgnoreCase)==true,"wake phrase: the engine goes on loading and reads the next call");
            loading.Restart();string? second=await reader.ReadAsync(called,"en",default).WaitAsync(TimeSpan.FromSeconds(60));
            Console.WriteLine($"wake phrase: read in {loading.Elapsed.TotalSeconds:0.00}s once loaded");
            Check(second==first&&reader.ProcessId==process,"wake phrase: and it stays for the one after");
            using(var hurry=new CancellationTokenSource(100)){try{await reader.ReadAsync(called,"en",hurry.Token);}catch(OperationCanceledException){}}
            Check(await reader.ReadAsync(called,"en",default).WaitAsync(TimeSpan.FromSeconds(60))==first&&reader.ProcessId==process,"wake phrase: an answer that nobody waited for is not taken for the next one");
        }
        var recording=speech;
        using var enhancer=new FastDpdfNetEnhancer(new SpeechEnhancerOptions(Enabled:true));
        using var dictation=new DictationController(tap=>new RecordedMicrophone(tap,()=>recording),Assets,scout,speechEnhancer:enhancer);
        var events=new List<(double At,DictationEvent Event)>();var clock=Stopwatch.StartNew();
        dictation.EventRaised+=e=>{lock(events)events.Add((clock.Elapsed.TotalSeconds,e));Console.WriteLine($"{clock.Elapsed.TotalSeconds,6:0.0}s {e.State} {e.ErrorCode} {e.Text}");};
        await dictation.StartListeningAsync(new());
        await Task.Delay(TimeSpan.FromSeconds(speech.Length/16000d+.5));
        var final=await dictation.StopAndFinalizeAsync().WaitAsync(TimeSpan.FromSeconds(60));
        Check(final is {State:DictationState.Finalized}&&final.Text.Contains("country",StringComparison.OrdinalIgnoreCase),"dictation: what was said is written");
        Check(events.Any(e=>e.Event is {State:DictationState.Listening,Text.Length:>0}),"dictation: it is written while speaking");

        // Closing Scout halfway drops the text but not the engine, which takes seconds to load.
        int? engine=dictation.WorkerProcessId;
        await dictation.StartListeningAsync(new());await Task.Delay(1500);dictation.Cancel();
        await dictation.StartListeningAsync(new());await Task.Delay(TimeSpan.FromSeconds(speech.Length/16000d+.5));
        final=await dictation.StopAndFinalizeAsync().WaitAsync(TimeSpan.FromSeconds(60));
        Check(engine is not null&&dictation.WorkerProcessId==engine,"dictation: cancelling keeps the engine loaded");
        Check(final?.Text.Contains("country",StringComparison.OrdinalIgnoreCase)==true,"dictation: after cancelling, the next one is written whole");

        // In "auto" Scout expects its own language, and still takes the other one when that is what is spoken.
        await dictation.StartListeningAsync(new(LiveLanguage:"es"));await Task.Delay(TimeSpan.FromSeconds(speech.Length/16000d+.5));
        final=await dictation.StopAndFinalizeAsync().WaitAsync(TimeSpan.FromSeconds(60));
        Check(final?.Text.Contains("country",StringComparison.OrdinalIgnoreCase)==true,"dictation: with Scout in Spanish, English is still written in English");

        async Task<DictationEvent?> Hear(float[] audio)
        {
            recording=audio;await dictation.StartListeningAsync(new());await Task.Delay(TimeSpan.FromSeconds(audio.Length/16000d+.3));
            return await dictation.StopAndFinalizeAsync().WaitAsync(TimeSpan.FromSeconds(60));
        }
        Check(await Hear(new float[32000]) is {State:DictationState.Finalized,ErrorCode:DictationController.NoAudio},"dictation: a microphone without sound is said");
        var random=new Random(1);
        Check(await Hear(Enumerable.Range(0,32000).Select(_=>(random.NextSingle()-.5f)*.002f).ToArray()) is {State:DictationState.Finalized,ErrorCode:DictationController.NoSpeech},"dictation: a quiet room is not a broken microphone");
        // A short phrase from far away and a long pause: the average of the recording is almost silence.
        var quiet=speech.Take(38400).Select(sample=>sample*.02f).Concat(Enumerable.Range(0,96000).Select(_=>(random.NextSingle()-.5f)*.001f)).ToArray();
        Check(await Hear(quiet) is {Text:var far}&&far.Contains("Americans",StringComparison.OrdinalIgnoreCase),"dictation: a quiet phrase before a pause is written");

        // Without a usable graphics card it goes on with the processor.
        recording=speech;
        DictationWorkerInit? NoCard(DictationOptions options)=>options.UseGpu?Assets(options)! with{ModelSha256=new string('0',64)}:Assets(options);
        using(var processor=new DictationController(tap=>new RecordedMicrophone(tap,()=>recording),NoCard,scout))
        {
            await processor.StartListeningAsync(new());await Task.Delay(TimeSpan.FromSeconds(speech.Length/16000d+.5));
            Check((await processor.StopAndFinalizeAsync().WaitAsync(TimeSpan.FromSeconds(60)))?.Text.Contains("country",StringComparison.OrdinalIgnoreCase)==true,"dictation: when the graphics card fails, the processor writes it");
        }

        // A model made for the graphics card never runs on the processor, where it takes more than a minute.
        DictationWorkerInit? NeedsCard(DictationOptions options)=>Assets(options)! with{RequireGpu=options.UseGpu};
        using(var processor=new DictationController(tap=>new RecordedMicrophone(tap,()=>recording),NeedsCard,scout))
        {
            await processor.StartListeningAsync(new());await Task.Delay(TimeSpan.FromSeconds(speech.Length/16000d+.5));
            Check((await processor.StopAndFinalizeAsync().WaitAsync(TimeSpan.FromSeconds(60)))?.Text.Contains("country",StringComparison.OrdinalIgnoreCase)==true,"dictation: without a graphics card, the model for the processor writes it");
        }

        // The engine leaves by itself when it is not used.
        using(var brief=new DictationController(tap=>new RecordedMicrophone(tap,()=>recording),options=>Assets(options)! with{IdleTimeoutSeconds=15},scout))
        {
            await brief.StartListeningAsync(new(IdleTimeout:TimeSpan.FromMinutes(5)));await Task.Delay(3000);brief.Cancel();
            Check(brief.WorkerProcessId is not null,"dictation: the engine waits a while for the next one");
            await Task.Delay(TimeSpan.FromSeconds(20));
            Check(brief.WorkerProcessId is null,"dictation: without use the engine closes and gives its memory back");
        }

        // An engine that cannot start is said at once, without waiting for Stop.
        DictationWorkerInit? Damaged(DictationOptions options)=>Assets(options)! with{ModelSha256=new string('0',64)};
        using var broken=new DictationController(tap=>new RecordedMicrophone(tap,()=>recording),Damaged,scout);
        var failed=new TaskCompletionSource<DictationEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        broken.EventRaised+=e=>{if(e.State==DictationState.Error)failed.TrySetResult(e);};
        await broken.StartListeningAsync(new());
        Check((await failed.Task.WaitAsync(TimeSpan.FromSeconds(20))).ErrorCode=="artifact_verification_failed"&&broken.State==DictationState.Error,"dictation: a damaged engine is said while listening");
    }
}
