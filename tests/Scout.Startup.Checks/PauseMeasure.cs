using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using Scout;
using Scout.Core;
internal static partial class Program
{
    /// <summary>When the real window stops listening, with a voice through a Windows microphone: --pauses Scout.exe folder voices.
    /// It only listens: what was said is written down and not done.</summary>
    static async Task RunPauseMeasure(MainWindow window,string scout,string home,string voices)
    {
        if(!window.IsVisible)Call(window,"ShowScout");
        string models=Path.Combine(home,"modelos");var store=new ModelStore(models);
        using(var client=new System.Net.Http.HttpClient())await Task.Run(()=>store.DownloadAsync(ModelCatalog.SpanishDictation,client,null,default));
        DictationWorkerInit? Assets(DictationOptions options)=>DictationController.ResolveSpeechAssets(options with{LiveLanguage="es"},appBase:home,localAppData:Path.Combine(home,"none"),modelsDirectory:models);
        Check(Assets(new())?.Live is not null,"pauses: the live engine is there");
        using var dictation=new DictationController(Assets,scout);
        TaskCompletionSource<DictationEvent>? done=null;var clock=new Stopwatch();var words=new List<string>();
        var hear=typeof(MainWindow).GetMethod("OnDictationEvent",Fields)!.CreateDelegate<Action<DictationEvent>>(window);
        dictation.EventRaised+=e=>
        {
            if(e.State is DictationState.Finalized or DictationState.Error or DictationState.Cancelled){done?.TrySetResult(e);return;}
            hear(e);
            if(e is {State:DictationState.Listening,Text.Length:>0})lock(words)words.Add($"{clock.Elapsed.TotalSeconds:0.0} {e.Text}");
        };
        dictation.AudioLevelChanged+=typeof(MainWindow).GetMethod("OnDictationAudioLevelChanged",Fields)!.CreateDelegate<Action<float>>(window);
        ((IDisposable?)Get(window,"dictation"))?.Dispose();
        Set(window,"dictationEnhancerEnabled",((ScoutSettings)Get(window,"settings")!).SpeechEnhancerEnabled);Set(window,"dictation",dictation);
        var report=new List<string>{"nombre\tprimera parte\tvoz\tdejó de oír\ttexto\tfrase"};
        try
        {
            // The first one only loads the engine.
            var all=File.ReadAllLines(Path.Combine(voices,"frases.tsv"));
            // Called with «Hey Scout» it waits less.
            foreach(var (line,called) in all.Take(1).Select(line=>(line,false)).Concat(all.Where(line=>line.Contains("-2.0")||line.Contains("-3.0")||line.StartsWith("sola")).Select(line=>(line,false))).Concat(all.Where(line=>line.Contains("-2.0")||line.Contains("-3.0")||line.StartsWith("sola")).Select(line=>(line,true))))
            {
                var part=line.Split('\t');lock(words)words.Clear();
                done=new(TaskCreationOptions.RunContinuationsAsynchronously);
                await (Task)Call(window,"StartDictationAsync",called)!;
                using var player=new System.Media.SoundPlayer(Path.Combine(voices,part[0]+".wav"));player.Load();
                clock.Restart();player.Play();
                double ended=0;
                for(;clock.Elapsed.TotalSeconds<30&&!done.Task.IsCompleted;await Task.Delay(20))if(ended==0&&(int)Get(window,"wakeEndRequested")! ==1)ended=clock.Elapsed.TotalSeconds;
                var last=done.Task.IsCompleted?done.Task.Result:null;player.Stop();
                report.Add(string.Join('\t',part[0],part[2],part[3],ended.ToString("0.00",CultureInfo.InvariantCulture),last?.Text??last?.ErrorCode??"sin terminar",part[1]));
                Console.WriteLine(report[^1]);lock(words)Console.WriteLine("    "+string.Join(" | ",words));
                if(last is null)dictation.Cancel();
                await Task.Delay(400);
            }
            Check(report.Count>14,"pauses: everything was played");
        }
        finally{Set(window,"dictation",null!);File.WriteAllLines(Path.Combine(voices,"resultado.tsv"),report);}
    }
}
