using System;
using System.Text.Json;
using Scout.Core;

namespace Scout;

public partial class MainWindow
{
    MediaOcrWorker? mediaContentReader;
    string lexicalMediaDiagnostic="";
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
        try{options=SpeechTools.ResolveLexical(options,AppContext.BaseDirectory,settings.SemanticNativeModelPath);}
        catch(Exception error) when(error is System.IO.IOException or UnauthorizedAccessException or ArgumentException)
        {options.TimelineManagedAsr=false;lexicalMediaDiagnostic="Motores de transcripción no disponibles: "+error.Message;}
        mediaContentReader = new MediaOcrWorker(options);
        ContentReader.ConfigureMedia(mediaContentReader.ReadDetailed,mediaContentReader.Version);
    }
    string MediaCapabilitiesReport()
    {
        var options = settings.Media;
        string languages;
        try{languages=string.Join(", ", MediaContentReader.InstalledOcrLanguages);}
        catch{languages="no disponibles en esta sesión";}
        return "Canales multimedia locales: OCR " + (options.OcrEnabled ? "habilitado" : "desactivado") +
            " · ASR " + (options.AsrEnabled ? "habilitado; el motor se verifica al extraer, independientemente de la semántica" : "desactivado") +
            "\n"+(lexicalMediaDiagnostic.Length>0?lexicalMediaDiagnostic:options.AsrEnabled?"Transcripción literal: "+(mediaContentReader?.SpeechConfigured==true?"motores locales configurados; pendientes de verificación al procesar":"motor no disponible: prepara FFmpeg, whisper.cpp y su modelo local"):"Transcripción literal desactivada")+
            "\nOCR selectivo por página PDF: "+(options.PdfSelectiveOcrEnabled?"habilitado; usa idiomas instalados":"desactivado")+
            "\nIdiomas OCR instalados: " + languages +
            "\nMultimedia EmbeddingGemma 2: "+(options.NativeMultimodalEnabled?"habilitada para motor nativo; requiere proyector verificado":"desactivada")+"\n"+nativeMediaReport.Untranslated+"\n"+NativeMediaPerformanceReport();
    }
}
