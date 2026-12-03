using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Scout.Core;

namespace Scout;

public partial class MainWindow
{
    static readonly ConcurrentDictionary<string, IReadOnlyList<SpeechVulkanDevice>> cachedLexicalVulkanDevices = new(StringComparer.OrdinalIgnoreCase);
    MediaOcrWorker? mediaContentReader;
    StatusText lexicalMediaDiagnostic="";
    IReadOnlyList<SpeechVulkanDevice>? lexicalVulkanDevices;
    bool lexicalVulkanProbeScheduled;
    static string[] ReadOcrLanguages()
    {
        try{return MediaContentReader.InstalledOcrLanguages;}
        catch{return Array.Empty<string>();}
    }
    void ConfigureMediaExtraction()
    {
        EnsurePdfiumRuntimeProvisioning();
        // A frozen options snapshot prevents settings changes mid-extraction.
        var options = JsonSerializer.Deserialize<MediaOptions>(JsonSerializer.Serialize(settings.Media)) ?? new();
        lexicalMediaDiagnostic="";
        string? activeDevice=semanticWorker?.ActiveDeviceId;
        bool onBattery=SemanticPower.OnBattery()==true;
        // Enable Vulkan GPU speech (and GPU models such as Whisper large v3 turbo) when available,
        // falling back cleanly to CPU when no Vulkan device or backend is present.
        try
        {
            options=SpeechTools.ConfigureLexical(
                options,
                AppContext.BaseDirectory,
                settings.SemanticNativeModelPath,
                settings.SpeechModel,
                activeDevice,
                new ModelStore(ScoutSettings.ModelsDirectory),
                lexicalVulkanDevices,
                settings.SemanticNativeDevice,
                onBattery);
        }
        catch(Exception error) when(error is System.IO.IOException or UnauthorizedAccessException or ArgumentException)
        {options.TimelineManagedAsr=false;lexicalMediaDiagnostic=StatusText.Of(UiStrings.MediaAsrEnginesUnavailable,error.Message);}
        var previousReader = mediaContentReader;
        mediaContentReader = new MediaOcrWorker(options);
        ContentReader.ConfigureMedia(mediaContentReader.ReadDetailed,mediaContentReader.Version);
        if (previousReader is not null)
        {
            _ = Task.Run(async () => { try { await previousReader.DisposeAsync().ConfigureAwait(false); } catch { } });
        }
        if(activeDevice is null
            && lexicalVulkanDevices is null
            && !lexicalVulkanProbeScheduled
            && options.AsrEnabled
            && options.WhisperDependencies.ContainsKey("ggml-vulkan.dll")
            && SemanticDevicePolicy.ParsePreference(settings.SemanticNativeDevice)!=SemanticDevicePreference.Cpu
            && !App.SuppressAutomaticStartup
            && !ManualInitialization
            && !exiting)
        {
            lexicalVulkanProbeScheduled=true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>
            {
                if(exiting||ManualInitialization||App.SuppressAutomaticStartup||semanticWorker?.ActiveDeviceId is not null||lexicalVulkanDevices is not null)return;
                _ = ProbeLexicalVulkanDevicesAsync(CurrentEngineOptions);
            }));
        }
    }
    async Task ProbeLexicalVulkanDevicesAsync(SemanticEngineOptions engine)
    {
        var devices=await Task.Run(()=>ProbeSpeechVulkanDevicesAsync(engine,AppContext.BaseDirectory,CancellationToken.None)).ConfigureAwait(false);
        if(exiting)return;
        if(devices.Any(d=>d.Name.Contains("NVIDIA",StringComparison.OrdinalIgnoreCase)))
        {
            _ = Dispatcher.BeginInvoke(new Action(()=>
            {
                if(!exiting)EnsureAutomaticCudaProvisioning();
            }));
        }
        _ = Dispatcher.BeginInvoke(new Action(()=>
        {
            if(exiting)return;
            lexicalVulkanDevices=devices;
            if(devices.Count>0)ConfigureMediaExtraction();
        }));
    }
    static async Task<IReadOnlyList<SpeechVulkanDevice>> ProbeSpeechVulkanDevicesAsync(SemanticEngineOptions engine,string appBase,CancellationToken token)
    {
        try
        {
            var paths=NativeSemanticEngineAdapter.ResolveRuntimePaths(engine,appBase);
            if(string.IsNullOrWhiteSpace(paths.RuntimePath)||string.IsNullOrWhiteSpace(paths.ModelPath)
                ||!File.Exists(paths.RuntimePath)||!File.Exists(paths.ModelPath))
            {
                return Array.Empty<SpeechVulkanDevice>();
            }
            string cacheKey=Path.GetFullPath(paths.RuntimePath)+"|"+Path.GetFullPath(paths.ModelPath);
            if(cachedLexicalVulkanDevices.TryGetValue(cacheKey,out var cached))
            {
                return cached;
            }
            var runtime=await LlamaPinnedRuntime.CreateAsync(paths.RuntimePath,paths.ModelPath,token).ConfigureAwait(false);
            var devices=(await runtime.EnumerateDevicesAsync(token).ConfigureAwait(false))
                .Select(d=>new SpeechVulkanDevice(d.Id,d.Name,d.Integrated))
                .ToArray();
            cachedLexicalVulkanDevices[cacheKey]=devices;
            return devices;
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested)
        {
            throw;
        }
        catch(Exception error) when(error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or ArgumentException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            return Array.Empty<SpeechVulkanDevice>();
        }
    }
    string MediaCapabilitiesReport()
    {
        var options = settings.Media;
        string languages;
        try{languages=string.Join(", ", MediaContentReader.InstalledOcrLanguages);}
        catch{languages=UiText.Get(UiStrings.MediaReportOcrLanguagesUnavailable);}
        string mediaDiagnostic = lexicalMediaDiagnostic.Show();
        return UiText.Get(UiStrings.MediaReportChannels,UiText.Get(options.OcrEnabled?UiStrings.MediaReportEnabled:UiStrings.MediaReportDisabled),UiText.Get(options.AsrEnabled?UiStrings.MediaReportAsrEnabled:UiStrings.MediaReportDisabled))+
            "\n"+(mediaDiagnostic.Length>0?mediaDiagnostic:options.AsrEnabled?UiText.Get(UiStrings.MediaReportTranscription,UiText.Get(mediaContentReader?.SpeechConfigured==true?UiStrings.MediaReportTranscriptionReady:UiStrings.MediaReportTranscriptionMissing)):UiText.Get(UiStrings.MediaReportTranscriptionOff))+
            "\n"+UiText.Get(UiStrings.MediaReportPdfOcr,UiText.Get(options.PdfSelectiveOcrEnabled?UiStrings.MediaReportPdfOcrEnabled:UiStrings.MediaReportDisabled))+
            "\n"+UiText.Get(UiStrings.MediaReportOcrLanguages,languages)+
            "\n"+UiText.Get(UiStrings.MediaReportMultimodal,UiText.Get(options.NativeMultimodalEnabled?UiStrings.MediaReportMultimodalEnabled:UiStrings.MediaReportMultimodalDisabled))+"\n"+nativeMediaReport.Show()+"\n"+NativeMediaPerformanceReport();
    }
}
