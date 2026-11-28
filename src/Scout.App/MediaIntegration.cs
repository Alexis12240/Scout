using System;
using System.Text.Json;
using Scout.Core;

namespace Scout;

public partial class MainWindow
{
    MediaOcrWorker? mediaContentReader;
    StatusText lexicalMediaDiagnostic="";
    static string[] ReadOcrLanguages()
    {
        try{return MediaContentReader.InstalledOcrLanguages;}
        catch{return Array.Empty<string>();}
    }
    void ConfigureMediaExtraction()
    {
        // A frozen options snapshot prevents settings changes mid-extraction.
        var options = JsonSerializer.Deserialize<MediaOptions>(JsonSerializer.Serialize(settings.Media)) ?? new();
        lexicalMediaDiagnostic="";
        // Literal extraction transcribes on CPU: it takes the best CPU-friendly installed model.
        try{options=SpeechTools.ApplyModel(SpeechTools.ResolveLexical(options,AppContext.BaseDirectory,settings.SemanticNativeModelPath),settings.SpeechModel,false,new ModelStore(ScoutSettings.ModelsDirectory));}
        catch(Exception error) when(error is System.IO.IOException or UnauthorizedAccessException or ArgumentException)
        {options.TimelineManagedAsr=false;lexicalMediaDiagnostic=StatusText.Of(UiStrings.MediaAsrEnginesUnavailable,error.Message);}
        mediaContentReader = new MediaOcrWorker(options);
        ContentReader.ConfigureMedia(mediaContentReader.ReadDetailed,mediaContentReader.Version);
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
