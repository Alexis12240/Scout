using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Scout;
using Scout.Core;
internal static partial class Program
{
    /// <summary>Accuracy and time of the engine Scout uses, on recordings listed in list.tsv (name, reference):
    /// --dictation-measure whisper.dll vad.bin folder results.tsv model.bin limit</summary>
    static int RunDictationMeasure(string[] command)
    {
        string folder=command[3],model=command[5];int limit=int.Parse(command[6]);
        string[] apps=["Administrador de tareas","Adobe Acrobat","Antigravity","Apple Music","Bloc de notas","Calculadora","Cámara","Configuración","Discord","Edge","Excel","Explorador de archivos","Google Chrome","Git Bash","Herramienta Recortes","Microsoft Store","NVIDIA Control Panel","OneDrive","OneNote","Outlook","Paint","PowerPoint","Spotify","Steam","Visual Studio Code","WhatsApp","Word","YouTube Music"];
        string prompt=DictationHotwordPrompt.Build(apps)!;
        var clock=Stopwatch.StartNew();
        using var whisper=new NativeWhisperApi(command[1],model,useGpu:false,gpuDevice:0);
        string engine=Path.GetFileNameWithoutExtension(model);
        using var results=new StreamWriter(command[4],append:true,new UTF8Encoding(false)){AutoFlush=true};
        void Line(string set,string variant,string name,double seconds,long milliseconds,string text)=>
            results.WriteLine(string.Join('\t',engine,set,variant,name,seconds.ToString("0.00",System.Globalization.CultureInfo.InvariantCulture),milliseconds,text.Replace('\t',' ').ReplaceLineEndings(" ")));
        Line("load","load","-",0,clock.ElapsedMilliseconds,"");
        foreach(var group in File.ReadAllLines(Path.Combine(folder,"list.tsv")).Select(line=>line.Split('\t')).GroupBy(row=>row[0].Split('/')[0]))
        foreach(var row in group.Take(limit))
        {
            var plain=ReadWave(Path.Combine(folder,row[0]));var heard=(float[])plain.Clone();
            var frontEnd=new FarFieldAudioFrontEnd();
            using(var enhancer=new FastDpdfNetEnhancer(new SpeechEnhancerOptions(Enabled:true)))
                for(int at=0;at<heard.Length;at+=800)
                {
                    var piece=heard.AsSpan(at,Math.Min(800,heard.Length-at));
                    frontEnd.ProcessInPlace(piece);enhancer.ProcessInPlace(piece);
                }
            void Run(string variant,float[] audio,string language,string? words,bool partial)
            {
                clock.Restart();string text=whisper.Transcribe(audio,language,4,command[2],words,partial);
                Line(group.Key,variant,row[0],audio.Length/16000d,clock.ElapsedMilliseconds,text);
            }
            if(engine.Contains("large")){Run("vivo es",plain,"es",prompt,true);Run("final auto-es",heard,"auto-es",prompt,false);continue;}
            Run("es",plain,"es",null,false);
            Run("es+scout",heard,"es",null,false);
            Run("es+nombres",plain,"es",prompt,false);
            Run("auto",plain,"auto",null,false);
            Run("auto-es+nombres+scout",heard,"auto-es",prompt,false);
            Run("auto+nombres+scout",heard,"auto",prompt,false);
            Run("es corto",plain,"es",null,true);
            foreach(double seconds in new[]{1.0,2.0})if(plain.Length>seconds*16000)
            {
                var start=plain.Take((int)(seconds*16000)).ToArray();
                Run($"parcial {seconds:0} s es",start,"es",null,true);
                Run($"parcial {seconds:0} s auto+nombres",start,"auto",prompt,true);
            }
        }
        Console.WriteLine($"{engine}: {Process.GetCurrentProcess().PeakWorkingSet64/1048576} MiB");
        Line("memory","memory","-",0,Process.GetCurrentProcess().PeakWorkingSet64/1048576,"");
        return 0;
    }
}
